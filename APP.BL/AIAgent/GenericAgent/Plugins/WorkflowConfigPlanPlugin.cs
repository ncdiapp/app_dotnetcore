using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using App.BL.AIAgent.GenericAgent.ApiProvider;
using App.BL.AIAgent.GenericAgent.ConfigPlan;
using App.BL.AIAgent.GenericAgent.WorkflowConfig;
using App.BL.WorkflowScheduler;
using APP.Components.Dto;
using APP.Components.Dto.WorkflowScheduler;
using APP.Components.EntityDto;
using APP.Framework.Plugin;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent.Plugins
{
    /// <summary>
    /// Whole-package configuration for Workflow Automation (design §8.2 / §14.2): the model proposes a plan, the SERVER
    /// builds an immutable preview (planRef + planHash + base revision), the PLATFORM asks the user once, and apply
    /// re-verifies identity / hash / revision before writing.
    /// The model cannot mark a plan as confirmed: the server reads either the persisted Steps approval for
    /// routine configuration of its new Workflow, or the interactive callback; never a tool argument.
    /// Writes reuse the shared platform services (CreateOneTransactionCommand / SaveOneWorkflowAutomation), the same ones the Workflow editor calls.
    /// LibraryKey: platform-workflow-config.
    /// </summary>
    public class WorkflowConfigPlanPlugin
    {
        private const string Kind = "workflow";
        private const int MaxPreviewIssues = 15;
        private const int MaxSummaryChars = 200;
        private const int MaxModelSteps = 12;

        [AgentTool("workflow_plan_configuration",
            "Build a configuration PLAN for ONE Workflow (nothing is written). changesJson = JSON array of operations, max 30, applied in order. " +
            "To CREATE a new Workflow make the FIRST operation create_workflow {name,applicationId?} and omit workflowTransactionId: the new Workflow gets the " +
            "default parameters and a root Composition, and the following operations (add_task with parent omitted = root, ...) configure it in the same plan. " +
            "Tasks are referenced by command id or by the key of an earlier add_task. Operations: " +
            "create_workflow {name,applicationId?} (first op only) | attach_external {transaction,task,parent?,position?,skip?,continueOnError?,predictValue?} (run a command of ANOTHER Transaction; task = its command id) | detach_external {transaction,task,parent?} | add_task {key,name,actionType(200|42|49|50|205|44|45|43|59|71|66|76|87|88),llmPrompt?(88: promptTemplate,resultFieldId,timeoutSeconds,skills:[{dataSourceId,skillId,name?}]),aiAgent?(87: entryAgentSkillKey,promptTemplate,decisionInstructions,timeoutSeconds,maxSteps,maxHandoffDepth,inputFieldMappings,resultFieldId),parent?,position?,sql?(42),dataTransferSettingId?(required for 43/59),restApiDbImportSettingId? (optional for 71 — scaffold first, bind after API/Import Setting return),jsonImportSettingId?/filePath? (optional for 66/76 — scaffold first, bind after Import Setting return),queryParamMappingsJson?/pathParamMappingsJson? (71; {\"referenceid\":-1}=Iteration KEY),skip?,continueOnError?,predictValue?,description?} | " +
            "attach_task {task,parent?,position?,skip?,continueOnError?,predictValue?} (re-attach an existing/orphan command) | " +
            "detach {task,parent?} | remove_task {task} (deletes the command; must have no children) | reorder {parent?,order:[every current task]} | " +
            "set_edge {task,parent?,transaction?(required for external child),skip?,continueOnError?,predictValue?} | set_sql {task,sql} (type 42) | rename_task {task,name} | " +
            "remove_param {param} (deletes a temp parameter; refused while this Workflow's commands still use it) | set_binding {task,dataTransferSettingId} (bind an existing Execute Data Transfer 43 / Call API Operation 59 command to an existing Data Transfer setting) | add_param {key,name,defaultValue?,batchLogDescription?} (new temp parameter: text, no database column) | set_param {param,name?,defaultValue?,batchLogDescription?} (param = field id from workflow_get_tasks_hierarchy includeParameters=true, an add_param key, or the exact name; the formula token never changes; not available in a plan that creates the Workflow) | " +
            "publish_to_menu {applicationId?} (after confirmation, same as editor Add To Main Menu — publish Form/Search under left Workflow Automation submenu; applicationId for Search ownership when Workflow has none) | upsert_start_trigger {name,scheduleType,startTime,repeatEvery?} (legacy plan op: creates a BACKEND schedule job; prefer dedicated tools workflow_setup_scheduler / workflow_run_scheduler_now for full date/TZ, activate, and Run Now; name is letters, digits, spaces, hyphens, underscores; scheduleType is MINUTE, HOURLY, DAILY, WEEKLY, MONTHLY or ONCE; startTime is HH:mm). " +
            "During approved shell creation only, 59/88/42 may omit dataTransferSettingId/llmPrompt/sql: save a placeholder of the REAL operation type, then fill it. Never substitute Composition or SELECT 1. " +
            "parent omitted = root. Returns planRef, planHash, base revision, per-step preview and the validation result AFTER the change. " +
            "Plans that would introduce validation errors are rejected. Show the preview to the user, then call workflow_apply_configuration_plan.")]
        public string PlanConfiguration(
            AgentToolContext context = null,
            [AgentParam("Workflow TransactionId (configuration id). Required for an existing Workflow; OMIT when the first operation is create_workflow.")] int? workflowTransactionId = null,
            [AgentParam("JSON array of operations (see tool description).", isRequired: true)] string changesJson = null,
            [AgentParam("Optional: revision returned by workflow_get_tasks_hierarchy; the plan is rejected when the Workflow changed since.")] string expectedRevision = null)
        {
            try
            {
                if (context == null || context.UserId <= 0) return ApiIntegrationConfigBL.Fail("No authenticated user in this chat; cannot build a plan.");
                var ops = WorkflowChangeApplier.ParseOps(changesJson, out var parseErr);
                if (ops == null) return ApiIntegrationConfigBL.Fail(parseErr);
                var ownerError = WorkflowPeerTransactionPlan.RejectOwnedCommand(WorkflowBuildApproval.Load(context), ops);
                if (ownerError != null) return ApiIntegrationConfigBL.Fail(ownerError);

                int tid;
                string workflowName;
                List<AppProjectWorkFlowActionExDto> commands;
                string baseRevision;
                List<WorkflowParam> baseParams = null; // null = parameter ops not available (plan creates the Workflow)
                var creating = IsCreating(ops);
                // Scaffold (Create Automation + placeholder tasks) is bound to ONE new parent Workflow.
                var scaffoldPlan = AgentPlanBL.TryGetScaffoldPlan(
                    context.ChatSessionKey, AgentPlanBL.WorkflowSkillKey, context.UserId, context.DataSourceId);
                int? currentApplicationId = null;
                if (creating)
                {
                    if (workflowTransactionId.HasValue && workflowTransactionId.Value > 0)
                        return ApiIntegrationConfigBL.Fail("Omit workflowTransactionId when the first operation is create_workflow: the plan creates a NEW Workflow.");
                    if (scaffoldPlan != null && scaffoldPlan.ScaffoldWorkflowTransactionId > 0)
                        return ApiIntegrationConfigBL.Fail(
                            "REFUSED (Scaffold): this plan already created parent Workflow " + scaffoldPlan.ScaffoldWorkflowTransactionId
                            + ". Do NOT create_workflow again — add placeholder tasks / attach_external to that Workflow (workflowTransactionId="
                            + scaffoldPlan.ScaffoldWorkflowTransactionId + ", no create_workflow op).");
                    var createErr = CheckCanCreate(context, ops[0]);
                    if (createErr != null) return ApiIntegrationConfigBL.Fail(createErr);
                    tid = 0;
                    workflowName = ops[0].Name.Trim();
                    currentApplicationId = ops[0].ApplicationId;
                    commands = new List<AppProjectWorkFlowActionExDto> { SyntheticRoot(workflowName) };
                    baseRevision = NewWorkflowRevision;
                }
                else
                {
                    if (!WorkflowConfigPlugin.TryResolveWorkflow(context, workflowTransactionId, out tid, out var dto, out var err))
                        return ApiIntegrationConfigBL.Fail(err);
                    if (scaffoldPlan != null
                        && (scaffoldPlan.ScaffoldWorkflowTransactionId <= 0 || scaffoldPlan.ScaffoldWorkflowTransactionId != tid))
                    {
                        return ApiIntegrationConfigBL.Fail(
                            "REFUSED (Scaffold): Current is Create Automation + placeholder tasks. Only the NEW parent Workflow of this plan may be changed here"
                            + (scaffoldPlan.ScaffoldWorkflowTransactionId > 0
                                ? " (workflowTransactionId=" + scaffoldPlan.ScaffoldWorkflowTransactionId + ")."
                                : ": create it first with create_workflow as the first op (omit workflowTransactionId).")
                            + " Workflow " + tid + " is an existing Workflow (e.g. a child). Read its root command id with workflow_get_tasks_hierarchy only; do not plan changes on it or open it.");
                    }
                    workflowName = dto.TransactionName;
                    currentApplicationId = dto.SaasApplicationId;
                    commands = (dto.CommandActionList ?? new List<AppProjectWorkFlowActionExDto>()).ToList();
                    baseParams = WorkflowParameterModel.From(dto);
                    baseRevision = WorkflowRevision.Compute(commands);
                    if (!string.IsNullOrWhiteSpace(expectedRevision) && !string.Equals(expectedRevision.Trim(), baseRevision, StringComparison.OrdinalIgnoreCase))
                        return ApiIntegrationConfigBL.Fail($"STALE_REVISION: the Workflow changed (current revision {baseRevision}, you had {expectedRevision.Trim()}). Call workflow_get_tasks_hierarchy again and rebuild the plan.");
                }

                var simulated = WorkflowChangeApplier.Clone(commands);
                var change = WorkflowChangeApplier.Apply(simulated, ops, new WorkflowChangeOptions { AllowTaskScaffolds = scaffoldPlan != null && HasApprovedWorkflowTrunkPlan(context), ExternalCommands = WorkflowConfigPlugin.ResolveExternalCommands, WorkflowTransactionId = tid, CurrentApplicationId = currentApplicationId, DataTransferSettingExists = id => WorkflowConfigPlugin.DataTransferSettingExists(id, tid), DataTransferSettingTransferType = WorkflowConfigPlugin.DataTransferSettingTransferType, ApiTableImportSettingExists = WorkflowConfigPlugin.ApiTableImportSettingExists, JsonFileTableImportSettingExists = WorkflowConfigPlugin.JsonFileTableImportSettingExists, Parameters = baseParams == null ? null : WorkflowParameterModel.Clone(baseParams) });
                if (!change.Ok) return ApiIntegrationConfigBL.Fail(change.Error);

                var childScaffoldError = WorkflowLoopChildContract.ScaffoldError(scaffoldPlan, simulated, WorkflowConfigPlugin.ResolveExternalCommands);
                if (childScaffoldError != null) return ApiIntegrationConfigBL.Fail(childScaffoldError);

                var removalErr = CheckRemovalReferences(context, tid, change.RemovedCommandIds);
                if (removalErr != null) return ApiIntegrationConfigBL.Fail(removalErr);

                var before = WorkflowValidator.Validate(commands, WorkflowConfigPlugin.ResolveExternalCommands);
                var after = WorkflowValidator.Validate(simulated, WorkflowConfigPlugin.ResolveExternalCommands);
                var introduced = IntroducedErrors(before, after, change);
                if (introduced.Count > 0)
                    return ApiIntegrationConfigBL.Fail("PLAN_WOULD_BREAK_WORKFLOW: after these changes the Workflow would have new validation errors: " +
                        string.Join(" | ", introduced.Take(5).Select(i => $"[{i.Code}] {i.Message}")) + ". Fix the operations (for example give every Execute SQL task its SQL) and plan again.");

                var planJson = JsonConvert.SerializeObject(ops);
                var planRef = AgentConfigPlanStore.NewPlanRef();
                var hash = AgentConfigPlanStore.ComputeHash(planRef, context.SkillKey, context.UserId, Kind, tid, baseRevision, planJson);

                var steps = change.Steps.Select(s => new { s.Index, s.Op, summary = Trunc(s.Summary, MaxSummaryChars) }).ToList();
                var notices = BuildNotices(change);
                var preview = new
                {
                    workflowTransactionId = tid,
                    creatingNewWorkflow = creating,
                    name = workflowName,
                    steps,
                    newTasks = change.NewTasks.Select(t => new { t.Key, t.Name, t.ActionType }).ToList(),
                    newParameters = change.NewParams.Select(p => new { p.Key, name = p.DisplayName }).ToList(),
                    removedParameterFieldIds = change.RemovedParamIds,
                    removedCommandIds = change.RemovedCommandIds,
                    validationBefore = Counts(before),
                    validationAfter = Counts(after),
                    remainingIssues = after.Where(i => i.Severity != "info").Take(MaxPreviewIssues)
                        .Select(i => new { i.Severity, i.Code, i.CommandId, message = Trunc(i.Message, 160) }).ToList(),
                    notices
                };

                var row = new AgentConfigPlanRow
                {
                    PlanRef = planRef, SkillKey = context.SkillKey ?? "", UserId = context.UserId, ObjectKind = Kind, ObjectId = tid,
                    BaseRevision = baseRevision, PlanHash = hash, PlanJson = planJson, PreviewJson = JsonConvert.SerializeObject(preview),
                    Status = ConfigPlanStatus.Planned, CreatedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.Add(AgentConfigPlanStore.PlanLifetime)
                };
                if (!AgentConfigPlanStore.Insert(row, context.DataSourceId, out var storeErr)) return ApiIntegrationConfigBL.Fail(storeErr);

                return ApiIntegrationConfigBL.Ok(new
                {
                    planRef,
                    planHash = hash,
                    baseRevision,
                    expiresAtUtc = row.ExpiresAt,
                    // Full steps are stored with the plan and shown to the user in the confirmation prompt; the model gets a capped view (tool-result size cap).
                    preview = new
                    {
                        preview.workflowTransactionId,
                        preview.creatingNewWorkflow,
                        preview.name,
                        stepsTotal = steps.Count,
                        steps = steps.Take(MaxModelSteps).ToList(),
                        preview.newTasks,
                        preview.newParameters,
                        preview.removedParameterFieldIds,
                        preview.removedCommandIds,
                        preview.validationBefore,
                        preview.validationAfter,
                        preview.remainingIssues,
                        preview.notices
                    },
                    NextStep = "Call workflow_apply_configuration_plan with planRef and planHash next. " +
                               "The server auto-applies approved scaffold and routine configuration of that plan's new Workflow. " +
                               "Other changes receive one Apply/Revise card. Do not ask a separate confirmation; never claim applied before that tool returns."
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("request_workflow_reload",
            "After workflow_apply_configuration_plan succeeded (status applied or partial), ask the host page to reload from the database. " +
            "Inside the Workflow editor the user may be asked to save or discard unsaved changes first. " +
            "On Workflow Management (list) the left grid refreshes immediately so new/updated Workflows appear. " +
            "Call it once per applied plan. If no Workflow host is open it returns an error you can ignore.")]
        public async Task<string> RequestWorkflowReload(AgentToolContext context = null)
        {
            var callbacks = AgentHitlBridge.Resolve(context?.ChatSessionKey);
            if (callbacks?.OnHostTool == null)
                return ApiIntegrationConfigBL.Fail("This tool only runs inside Workflow Management or an open Workflow editor.");
            var evt = new FormHostToolEvent
            {
                RequestId = Guid.NewGuid().ToString("N"),
                ToolName = "request_workflow_reload",
                ArgsJson = "{}"
            };
            try
            {
                var result = await callbacks.OnHostTool(evt).ConfigureAwait(false);
                return string.IsNullOrWhiteSpace(result) ? ApiIntegrationConfigBL.Fail("Empty host result.") : result;
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("workflow_publish_to_main_menu",
            "Same as Workflow Editor 'Add To Main Menu': add this Workflow under the system left-sidebar parent "
            + "'Workflow Automation' (before Workflow Management). "
            + "Internally ensures run Form/Search scaffolding — do NOT tell the user you Created a Search View "
            + "for imported table data; say only that the Workflow was added to Workflow Automation menu. "
            + "Idempotent if already published. applicationId optional when Workflow already has SaasApplicationId. "
            + "Auto-applies (no Apply card) after saved configuration passes validation; never executes the Workflow. "
            + "Required final step for a successfully configured new Workflow unless the user explicitly opts out of menu publication.")]
        public async Task<string> PublishToMainMenu(
            AgentToolContext context = null,
            [AgentParam("Workflow TransactionId; omit = Workflow open in the editor.")] int? workflowTransactionId = null,
            [AgentParam("Application id for Search/DataSet ownership when Workflow has none.")] int? applicationId = null)
        {
            try
            {
                if (context == null || context.UserId <= 0)
                    return ApiIntegrationConfigBL.Fail("No authenticated user in this chat.");
                if (!WorkflowConfigPlugin.TryResolveWorkflow(context, workflowTransactionId, out var tid, out var dto, out var err))
                    return ApiIntegrationConfigBL.Fail(err);

                var wfName = string.IsNullOrWhiteSpace(dto?.TransactionName)
                    ? ("Workflow " + tid)
                    : dto.TransactionName.Trim();
                // Publish the completed saved definition, not an unfinished scaffold. This is read-only
                // validation; adding its menu entry must never execute the workflow to test it.
                var validation = JObject.Parse(new WorkflowConfigPlugin().Validate(context, tid));
                if (validation.Value<bool?>("ok") != true || validation.Value<bool?>("valid") != true)
                    return ApiIntegrationConfigBL.Fail("Workflow configuration validation failed. Fix workflow_validate errors before adding it to the menu.");
                var ok = PublishWorkflowToMainMenuCore(tid, applicationId ?? dto?.SaasApplicationId, out var pubErr, dto?.TransactionName);
                if (!ok) return ApiIntegrationConfigBL.Fail(pubErr ?? "Add To Main Menu under Workflow Automation failed.");

                await TryRequestSidebarMenuReloadAsync(context).ConfigureAwait(false);
                await TryRequestWorkflowReloadAsync(context).ConfigureAwait(false);

                var menuPath = "Workflow Automation / " + wfName;
                var summary =
                    "Added Workflow '" + wfName + "' to Workflow Automation menu (Add To Main Menu). "
                    + "Menu path: " + menuPath + ". "
                    + "✗ Do NOT describe this as Created Search View for imported tables.";

                // List→loop→detail: reconcile first — Rest API "fully bound" must not skip Done.
                object listLoopContinue = await AgentPlanRuntimeBL.ReconcileApiListLoopDetailAsync(context, tid)
                    .ConfigureAwait(false);
                object trunkContinue = null;
                string next;
                if (listLoopContinue != null)
                {
                    var finished = (listLoopContinue as JObject)?.Value<bool?>("agentPlanFinished") == true;
                    next = summary + " "
                           + (finished
                               ? ("List→loop→detail is complete. Steps Current is Done. "
                                  + "REQUIRED: briefly summarize and finish — do NOT stay on Automate.")
                               : AgentPlanRuntimeBL.FormatNextAfterContinue(listLoopContinue as JObject));
                }
                else if (IsWorkflowImportFullyBound(tid))
                {
                    trunkContinue = await AgentPlanRuntimeBL.AdvanceAfterImportBoundAsync(context, tid).ConfigureAwait(false);
                    next = summary + " " + BuildNextAfterImportBind(trunkContinue as JObject, publishedMenu: true);
                }
                else
                    next = summary + " Continue the remaining agent plan steps (whatever the plan lists next — not hard-wired).";

                return ApiIntegrationConfigBL.Ok(new
                {
                    published = true,
                    addedToMainMenu = true,
                    action = "add_to_main_menu",
                    parentMenu = "Workflow Automation",
                    workflowTransactionId = tid,
                    menuPath,
                    summary,
                    listLoopContinue,
                    trunkContinue,
                    NextStep = next
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("workflow_pick_live_import_source",
            "Open App File Management picker for live Import FilePath (after ask_user chose app_file_mgt_file or app_file_mgt_folder). " +
            "mode=file → pick/upload one file; returns filePath=appfile:{fileId}. " +
            "mode=folder → pick a folder; returns filePath=appfilefolder:{folderId} (or ask the user for folderId if UI cannot pick folders). " +
            "Then workflow_config_one_task optionsJson.filePath=that value. Do NOT invent ids. For disk/URL/FTP paths use ask_user(text) instead of this tool.")]
        public async Task<string> PickLiveImportSource(
            AgentToolContext context = null,
            [AgentParam("file | folder (default file).")] string mode = null)
        {
            var m = (mode ?? "file").Trim().ToLowerInvariant();
            if (m != "file" && m != "folder")
                return ApiIntegrationConfigBL.Fail("mode must be file or folder.");
            var callbacks = AgentHitlBridge.Resolve(context?.ChatSessionKey);
            if (callbacks?.OnHostTool == null)
            {
                if (m == "folder")
                    return ApiIntegrationConfigBL.Fail(
                        "App File folder picker unavailable. ask_user(mode=text) for the App File Management folder Id, then set filePath=appfilefolder:{folderId}.");
                return ApiIntegrationConfigBL.Fail(
                    "App File picker unavailable in this run. ask_user(mode=text) for App File Management file Id, then set filePath=appfile:{fileId}.");
            }
            var evt = new FormHostToolEvent
            {
                RequestId = Guid.NewGuid().ToString("N"),
                ToolName = "workflow_pick_live_import_source",
                ArgsJson = JsonConvert.SerializeObject(new { mode = m })
            };
            try
            {
                var result = await callbacks.OnHostTool(evt).ConfigureAwait(false);
                return string.IsNullOrWhiteSpace(result) ? ApiIntegrationConfigBL.Fail("Empty host result.") : result;
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("workflow_open",
            "Open the Workflow Automation editor (or monitor/logs) in the app so the user can see the task tree while you keep configuring. " +
            "view: editor (preferred after create_workflow / apply) | monitor | logs. " +
            "From Agent Management chat, view=editor opens the editor tab and continues this chat in the Configurator dock beside the tree. " +
            "Inside the editor, view=editor is a no-op (already open). This only opens a window; it does not start or change a run.")]
        public async Task<string> OpenWorkflowView(
            AgentToolContext context = null,
            [AgentParam("editor | monitor | logs.")] string view = null,
            [AgentParam("Workflow TransactionId. Required from Agent Management chat; omit inside the editor to use the open Workflow.")] int? workflowTransactionId = null,
            [AgentParam("Optional record id for the execution monitor.")] string recordId = null)
        {
            var v = (view ?? "editor").Trim().ToLowerInvariant();
            if (v != "editor" && v != "monitor" && v != "logs")
                return ApiIntegrationConfigBL.Fail("view must be editor, monitor, or logs. A separate run form is not available.");
            var callbacks = AgentHitlBridge.Resolve(context?.ChatSessionKey);
            if (callbacks?.OnHostTool == null)
                return ApiIntegrationConfigBL.Fail("No interactive host is available to open a Workflow window in this run.");
            // Scaffold: never open an existing/child Workflow (e.g. 2246) — only the parent this plan created.
            if (context != null && workflowTransactionId.HasValue && workflowTransactionId.Value > 0)
            {
                var scaffoldPlan = AgentPlanBL.TryGetScaffoldPlan(
                    context.ChatSessionKey, AgentPlanBL.WorkflowSkillKey, context.UserId, context.DataSourceId);
                if (scaffoldPlan != null
                    && (scaffoldPlan.ScaffoldWorkflowTransactionId <= 0
                        || scaffoldPlan.ScaffoldWorkflowTransactionId != workflowTransactionId.Value))
                {
                    return ApiIntegrationConfigBL.Fail(
                        "REFUSED (Scaffold): do not open Workflow " + workflowTransactionId.Value
                        + " now. Only the parent Workflow created by this plan"
                        + (scaffoldPlan.ScaffoldWorkflowTransactionId > 0
                            ? " (" + scaffoldPlan.ScaffoldWorkflowTransactionId + ")"
                            : " (not created yet — run create_workflow via workflow_plan_configuration first)")
                        + " may be opened. Existing Workflows are read-only via workflow_get_tasks_hierarchy.");
                }
            }
            if (string.Equals(v, "editor", StringComparison.OrdinalIgnoreCase)
                && (!workflowTransactionId.HasValue || workflowTransactionId.Value <= 0)
                && !WorkflowConfigPlugin.ReadHostWorkflowId(context).HasValue)
            {
                return ApiIntegrationConfigBL.Fail("workflowTransactionId is required when opening the editor from Agent chat.");
            }
            var evt = new FormHostToolEvent
            {
                RequestId = Guid.NewGuid().ToString("N"),
                ToolName = "workflow_open",
                ArgsJson = JsonConvert.SerializeObject(new { view = v, workflowTransactionId, recordId })
            };
            try
            {
                var result = await callbacks.OnHostTool(evt).ConfigureAwait(false);
                return string.IsNullOrWhiteSpace(result) ? ApiIntegrationConfigBL.Fail("Empty host result.") : result;
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        /// <summary>Option keys workflow_config_one_task refuses: structure (type, order, children, rename) belongs to workflow_plan_configuration.</summary>
        private static readonly string[] StructuralOptionKeys =
            { "name", "actiontype", "actionflowoforder", "flowoforder", "childactionlist", "commandtransactionid", "id", "commandid" };

        [AgentTool("workflow_config_one_task",
            "Configure DETAILS of Workflow/peer command(s). Prefer ONE call for Iteration + peer KEY map: " +
            "commandId=<Loop Composition>, optionsJson={ iteration:{enabled:true,sourceType:'dataset',dataSetId,keyFieldName}, " +
            "peerKeyMap:{commandId:<peer Composition id>, batchLoopKeyMapToFieldId:<fieldId>} }. " +
            "Covered by the active new-Workflow build approval; otherwise the platform asks ONCE for both. Do not split Loop Iteration and peer KEY into two confirms. " +
            "Also supports single-target: iteration{} on Loop, or batchLoopKeyMapToFieldId on peer commandId. " +
            "Other options: dataTransferSettingId (43/59), restApiDbImportSettingId (71), " +
            "jsonImportSettingId / excelImportSettingId / filePath / ftpUserName / ftpPassword (66/67/76/77 Import file tasks), " +
            "tableUpsertSql:{tableNameInput:{source:'constant',value:'dbo.Table'},jsonArrayInput:{source:'field',fieldId:123},resultFieldId:456} (89 Generate Table Upsert SQL From Json Array; source can also be iterationKey). " +
            "llmPrompt:{promptTemplate,resultFieldId,timeoutSeconds,skills:[{dataSourceId,skillId,name?}]} (88 Prompt AI LLM, single tool-free request), aiAgent (87 Call Local AI Agent), messaging, Navigate Search, formulas, UI flags. " +
            "Import task bind (jsonImportSettingId / excelImportSettingId / restApiDbImportSettingId / filePath / ftp*) " +
            "auto-applies after the user already picked source/path — no Apply card. " +
            "Routine configuration of the new Workflow covered by an active approved build plan also auto-applies, including loop/KEY and outcome logging. " +
            "For Import FilePath: run the interactive source-type ask_user gate first (never invent paths); use workflow_pick_live_import_source for App File MGT; " +
            "then workflow_config_one_task filePath writes immediately. " +
            "Never creates/deletes/retypes commands — use workflow_plan_configuration for structure.")]
        public async Task<string> ConfigOneTask(
            AgentToolContext context = null,
            [AgentParam("Workflow TransactionId; omitted = the Workflow open in the editor.")] int? workflowTransactionId = null,
            [AgentParam("Command id: Workflow-owned Loop/task, or attach_external peer command.", isRequired: true)] int? commandId = null,
            [AgentParam("SQL body for type 42, or message body for messaging types. NOT for type 57.")] string notificationMessage = null,
            [AgentParam("JSON options. Prefer iteration{} + peerKeyMap{} together for Path A Loop setup.")] string optionsJson = null)
        {
            try
            {
                if (context == null || context.UserId <= 0) return ApiIntegrationConfigBL.Fail("No authenticated user in this chat.");
                if (!commandId.HasValue || commandId.Value <= 0) return ApiIntegrationConfigBL.Fail("commandId is required.");
                if (notificationMessage == null && string.IsNullOrWhiteSpace(optionsJson))
                    return ApiIntegrationConfigBL.Fail("Nothing to change: give notificationMessage and/or optionsJson.");
                if (!WorkflowConfigPlugin.TryResolveWorkflow(context, workflowTransactionId, out var tid, out var dto, out var err))
                    return ApiIntegrationConfigBL.Fail(err);

                var targetTxId = tid;
                var own = (dto.CommandActionList ?? new List<AppProjectWorkFlowActionExDto>())
                    .FirstOrDefault(c => c?.Id != null && Convert.ToInt32(c.Id) == commandId.Value);
                var isExternalPeer = false;
                if (own == null)
                {
                    if (!TryResolveAttachedExternalCommand(dto, commandId.Value, out targetTxId, out own, out var extErr))
                        return ApiIntegrationConfigBL.Fail(
                            $"Command {commandId} is not a command of Workflow {tid} and is not attach_external'd under it. {extErr}");
                    isExternalPeer = true;
                }
                JObject opts = null;
                JObject peerKeyMap = null;
                string primaryOptionsJson = optionsJson;
                if (!string.IsNullOrWhiteSpace(optionsJson))
                {
                    try { opts = JObject.Parse(optionsJson); }
                    catch (Exception ex) { return ApiIntegrationConfigBL.Fail("optionsJson is not valid JSON: " + ex.Message); }
                    var rootDetailError = ValidateRootDetailOptions(own, isExternalPeer, notificationMessage, opts);
                    if (rootDetailError != null) return ApiIntegrationConfigBL.Fail(rootDetailError);
                    foreach (var p in opts.Properties())
                        if (StructuralOptionKeys.Contains(p.Name.ToLowerInvariant()))
                            return ApiIntegrationConfigBL.Fail($"optionsJson.{p.Name} is structural and cannot be changed here. Use workflow_plan_configuration (rename_task / reorder / add_task / attach_task ...).");
                    if (opts["actionAttribute"] is JObject aa && aa.Properties().Any(p => p.Name.Equals("childActionList", StringComparison.OrdinalIgnoreCase)))
                        return ApiIntegrationConfigBL.Fail("actionAttribute.childActionList is structural. Use workflow_plan_configuration.");
                    var settingTok = opts["dataTransferSettingId"] ?? opts["DataTransferSettingId"] ?? opts["dataTransferId"] ?? opts["DataTransferId"];
                    if (settingTok != null && settingTok.Type != JTokenType.Null && int.TryParse(settingTok.ToString(), out var sid) && sid > 0
                        && !WorkflowConfigPlugin.DataTransferSettingExists(sid, targetTxId))
                        return ApiIntegrationConfigBL.Fail(
                            $"Data Transfer setting {sid} does not exist for Transaction {targetTxId} (a setting belongs to the Transaction that owns the command).");

                    // Path A: Iteration on Loop + peer KEY map in one confirm.
                    peerKeyMap = opts["peerKeyMap"] as JObject ?? opts["PeerKeyMap"] as JObject;
                    if (peerKeyMap != null)
                    {
                        var peerOptionError = ValidatePeerKeyMapOptions(peerKeyMap);
                        if (peerOptionError != null) return ApiIntegrationConfigBL.Fail(peerOptionError);
                        opts.Remove("peerKeyMap");
                        opts.Remove("PeerKeyMap");
                        primaryOptionsJson = opts.ToString(Newtonsoft.Json.Formatting.None);
                    }

                    // Plan-order: do not configure Iteration while Current is still list/API fill.
                    var orderGate = WorkflowFillReuseGateBL.TryRefuseOutOfOrderConfig(context, opts, own.Name);
                    if (orderGate != null) return orderGate;

                    // Reuse gates: never silently bind old Import Setting / DataSet from list_*.
                    if (WorkflowFillReuseGateBL.TryReadImportSettingId(opts, out var bindSid))
                    {
                        var importGate = await WorkflowFillReuseGateBL.TryGateImportSettingBindAsync(
                            context, bindSid, own.Name).ConfigureAwait(false);
                        if (importGate != null) return importGate;
                    }
                    if (WorkflowFillReuseGateBL.TryReadIterationDataSet(opts, out var dsId, out var keyCol))
                    {
                        var dsGate = await WorkflowFillReuseGateBL.TryGateIterationDataSetAsync(
                            context, dsId, keyCol, own.Name).ConfigureAwait(false);
                        if (dsGate != null) return dsGate;
                    }
                }

                // Before / after through the shared command service (preview = dryRun, nothing is written).
                if (own.ActionAttribute?.IsWorkflowRootCommand == true && opts == null)
                    return ApiIntegrationConfigBL.Fail("Workflow root details require supported Iteration, input mapping or logging options; root SQL/structure cannot be changed here.");
                var before = JObject.Parse(FormConfigCommandDataTransferService.GetCommandDetail(targetTxId, commandId.Value));
                if (before.Value<bool?>("ok") != true) return before.ToString();
                var preview = JObject.Parse(FormConfigCommandDataTransferService.UpsertCommand(targetTxId, commandId, null, null, notificationMessage, primaryOptionsJson, false, true));
                if (preview.Value<bool?>("ok") != true) return preview.ToString();

                var diff = DiffCommandHuman(before["command"] as JObject, preview["proposed"]?["command"] as JObject);
                var warnings = (preview["warnings"] as JArray)?.Select(w => w.ToString()).ToList() ?? new List<string>();

                int? peerCmdId = null;
                int peerTxId = 0;
                AppProjectWorkFlowActionExDto peerCmd = null;
                string peerOptionsJson = null;
                JObject peerBefore = null;
                JObject peerPreview = null;
                List<string> peerDiff = new List<string>();
                if (peerKeyMap != null)
                {
                    var peerIdTok = peerKeyMap["commandId"] ?? peerKeyMap["CommandId"] ?? peerKeyMap["peerCommandId"];
                    if (peerIdTok == null || !int.TryParse(peerIdTok.ToString(), out var pid) || pid <= 0)
                        return ApiIntegrationConfigBL.Fail("optionsJson.peerKeyMap.commandId must be the attach_external peer Composition command id.");
                    peerCmdId = pid;
                    if (!TryResolveAttachedExternalCommand(dto, pid, out peerTxId, out peerCmd, out var peerErr))
                    {
                        peerCmd = (dto.CommandActionList ?? new List<AppProjectWorkFlowActionExDto>())
                            .FirstOrDefault(c => c?.Id != null && Convert.ToInt32(c.Id) == pid);
                        peerTxId = tid;
                        if (peerCmd == null)
                            return ApiIntegrationConfigBL.Fail(
                                $"peerKeyMap.commandId {pid} is not attach_external'd under Workflow {tid} and is not a Workflow-owned command. {peerErr}");
                    }

                    var peerOpts = new JObject();
                    var mapTok = peerKeyMap["batchLoopKeyMapToFieldId"] ?? peerKeyMap["BatchLoopKeyMapToFieldId"]
                                 ?? peerKeyMap["batchLoopKeyMapToTransFieldId"];
                    var mapNameTok = peerKeyMap["batchLoopKeyMapToFieldName"] ?? peerKeyMap["BatchLoopKeyMapToFieldName"];
                    if (mapTok != null) peerOpts["batchLoopKeyMapToFieldId"] = mapTok.DeepClone();
                    else if (mapNameTok != null) peerOpts["batchLoopKeyMapToFieldName"] = mapNameTok.DeepClone();
                    else
                        return ApiIntegrationConfigBL.Fail("optionsJson.peerKeyMap needs batchLoopKeyMapToFieldId or batchLoopKeyMapToFieldName.");
                    peerOptionsJson = peerOpts.ToString(Newtonsoft.Json.Formatting.None);

                    peerBefore = JObject.Parse(FormConfigCommandDataTransferService.GetCommandDetail(peerTxId, pid));
                    if (peerBefore.Value<bool?>("ok") != true) return peerBefore.ToString();
                    peerPreview = JObject.Parse(FormConfigCommandDataTransferService.UpsertCommand(peerTxId, pid, null, null, null, peerOptionsJson, false, true));
                    if (peerPreview.Value<bool?>("ok") != true) return peerPreview.ToString();
                    peerDiff = DiffCommandHuman(peerBefore["command"] as JObject, peerPreview["proposed"]?["command"] as JObject);
                    var peerWarn = (peerPreview["warnings"] as JArray)?.Select(w => w.ToString()).ToList() ?? new List<string>();
                    warnings.AddRange(peerWarn);
                }

                var approvedBuildPlan = WorkflowBuildApproval.Load(context);
                var hasBuildApproval = WorkflowBuildApproval.Covers(approvedBuildPlan, tid);
                if (diff.Count == 0 && peerDiff.Count == 0)
                {
                    // Values already saved — still sync Steps (list→loop→detail) or live-import bind advance.
                    var listLoopNoChange = await AgentPlanRuntimeBL.ReconcileApiListLoopDetailAsync(context, tid)
                        .ConfigureAwait(false);
                    object publishedMenuNoChange = null;
                    if (!hasBuildApproval && IsWorkflowImportFullyBound(tid))
                    {
                        // Legacy import path; active builds publish explicitly after all final validation succeeds.
                        publishedMenuNoChange = await TryPublishMainMenuAsync(context, tid).ConfigureAwait(false);
                    }

                    if (listLoopNoChange != null)
                    {
                        await TryRequestWorkflowReloadAsync(context).ConfigureAwait(false);
                        var finishedNoChange = listLoopNoChange.Value<bool?>("agentPlanFinished") == true;
                        var menuNote0 = FormatPublishedMenuNote(publishedMenuNoChange);
                        return ApiIntegrationConfigBL.Ok(new
                        {
                            configured = false,
                            message = "The command already has these values; nothing to change.",
                            warnings,
                            mainMenu = publishedMenuNoChange,
                            listLoopContinue = listLoopNoChange,
                            NextStep = finishedNoChange
                                ? ("List→loop→detail is complete. Steps Current is Done. "
                                   + menuNote0
                                   + "REQUIRED: briefly summarize and finish — do NOT stay on Automate.")
                                : (menuNote0 + AgentPlanRuntimeBL.FormatNextAfterContinue(listLoopNoChange))
                        });
                    }

                    if (publishedMenuNoChange != null || (!hasBuildApproval && IsWorkflowImportFullyBound(tid)))
                    {
                        if (publishedMenuNoChange == null)
                            publishedMenuNoChange = await TryPublishMainMenuAsync(context, tid).ConfigureAwait(false);

                        var trunkContinueNoChange = await AgentPlanRuntimeBL.AdvanceAfterImportBoundAsync(context, tid).ConfigureAwait(false);
                        await TryRequestWorkflowReloadAsync(context).ConfigureAwait(false);
                        var next0 = BuildNextAfterImportBind(trunkContinueNoChange as JObject, publishedMenuNoChange != null);

                        return ApiIntegrationConfigBL.Ok(new
                        {
                            configured = false,
                            message = "The command already has these values; nothing to change.",
                            warnings,
                            mainMenu = publishedMenuNoChange,
                            trunkContinue = trunkContinueNoChange,
                            NextStep = next0
                        });
                    }

                    return ApiIntegrationConfigBL.Ok(new { configured = false, message = "The command already has these values; nothing to change.", warnings });
                }

                // Import setting id + FilePath: auto-apply only when setting is trusted (this-session create/return
                // or user already chose Reuse) and/or FilePath gate already ran — never silent-bind list_* leftovers.
                var autoBindImportSetting = ShouldAutoApplyImportTaskBindOrFilePath(
                    context, own.ActionType, opts, peerCmdId.HasValue, notificationMessage);
                var autoBuild = WorkflowBuildApproval.AllowsTask(approvedBuildPlan, tid,
                    isExternalPeer, own.ActionAttribute?.IsWorkflowRootCommand == true, notificationMessage, opts);
                // peerKeyMap has already been resolved above to an attached command. Only a child root's
                // invocation mapping is included; other shared peer commands need their own approval.
                if (peerCmdId.HasValue && (peerTxId == tid || peerCmd?.ActionAttribute?.IsWorkflowRootCommand != true))
                    autoBuild = false;
                if (!autoBindImportSetting && !autoBuild)
                {
                    var onAsk = AgentHitlBridge.Resolve(context.ChatSessionKey)?.OnAskUser;
                    if (onAsk == null) return ApiIntegrationConfigBL.Fail("No interactive confirmation channel is available in this chat. Nothing was changed.");
                    var sb = new StringBuilder();
                    if (peerCmdId.HasValue)
                        sb.Append("## Apply Loop + peer KEY settings\n");
                    else
                    {
                        sb.Append("Update task '").Append(own.Name).Append("'");
                        if (isExternalPeer)
                            sb.Append(" (on Material/peer Form ").Append(targetTxId).Append(", linked from this Workflow)");
                        else
                            sb.Append(" in this Workflow");
                        sb.Append("?\n");
                    }
                    if (diff.Count > 0)
                    {
                        sb.Append("### Loop / task '").Append(own.Name).Append("'\n");
                        foreach (var d in diff.Take(8)) sb.Append("- ").Append(d).Append('\n');
                        if (diff.Count > 8) sb.Append("- … and ").Append(diff.Count - 8).Append(" more detail(s).\n");
                    }
                    if (peerDiff.Count > 0 && peerCmd != null)
                    {
                        sb.Append("### Peer task '").Append(peerCmd.Name).Append("' (Form ").Append(peerTxId).Append(")\n");
                        foreach (var d in peerDiff.Take(8)) sb.Append("- ").Append(d).Append('\n');
                    }
                    if (warnings.Count > 0) sb.Append("Note: ").Append(Trunc(string.Join(" | ", warnings.Take(2)), 280)).Append('\n');
                    sb.Append("Choose Apply to save, or Revise if this is wrong.");
                    var evt = new AgentAskUserEvent
                    {
                        Prompt = sb.ToString().TrimEnd(),
                        Mode = "text",
                        Fields = new List<AgentAskUserField>
                        {
                            new AgentAskUserField
                            {
                                Name = "decision",
                                Label = "Decision",
                                Required = true,
                                Type = "radio",
                                Options = new List<LookupItemDto>
                                {
                                    new LookupItemDto { Id = "apply", Display = "Apply" },
                                    new LookupItemDto { Id = "revise", Display = "Revise — describe below" },
                                    new LookupItemDto { Id = "cancel", Display = "Cancel" }
                                }
                            },
                            new AgentAskUserField
                            {
                                Name = "note",
                                Label = "Correction / note (for Revise)",
                                Required = false,
                                Type = "text"
                            }
                        }
                    };
                    AgentAskUserResponse resp;
                    try { resp = await onAsk(evt).ConfigureAwait(false); }
                    catch (Exception ex) { return ApiIntegrationConfigBL.Fail("Confirmation failed (" + ex.Message + "). Nothing was changed."); }
                    var decision = InterpretConfirmDecision(resp);
                    if (!decision.Approved)
                    {
                        return ApiIntegrationConfigBL.Ok(new
                        {
                            configured = false,
                            reviseRequested = decision.ReviseRequested,
                            userFeedback = decision.UserFeedback,
                            message = decision.ReviseRequested
                                ? ("The user asked to revise"
                                   + (string.IsNullOrWhiteSpace(decision.UserFeedback) ? "." : ": " + Trunc(decision.UserFeedback, 500))
                                   + " Nothing was changed.")
                                : "The user did not confirm. Nothing was changed."
                        });
                    }
                }

                var allChanges = new List<string>(diff);
                if (diff.Count > 0 || !string.IsNullOrWhiteSpace(primaryOptionsJson) || notificationMessage != null)
                {
                    var saved = JObject.Parse(FormConfigCommandDataTransferService.UpsertCommand(targetTxId, commandId, null, null, notificationMessage, primaryOptionsJson, true, false));
                    if (saved.Value<bool?>("ok") != true) return saved.ToString();
                }
                if (peerCmdId.HasValue && peerDiff.Count > 0)
                {
                    var peerSaved = JObject.Parse(FormConfigCommandDataTransferService.UpsertCommand(peerTxId, peerCmdId.Value, null, null, null, peerOptionsJson, true, false));
                    if (peerSaved.Value<bool?>("ok") != true) return peerSaved.ToString();
                    allChanges.AddRange(peerDiff);
                }

                // After Import bind + FilePath are ready: same as editor Add To Main Menu (Workflow Automation submenu).
                // Legacy imports may publish here; active builds use the final validated publication step.
                object publishedMenu = null;
                object trunkContinue = null;
                object listLoopContinue = await AgentPlanRuntimeBL.ReconcileApiListLoopDetailAsync(context, tid)
                    .ConfigureAwait(false);

                if (!hasBuildApproval && IsWorkflowImportFullyBound(tid))
                    publishedMenu = await TryPublishMainMenuAsync(context, tid).ConfigureAwait(false);

                if (listLoopContinue == null && IsWorkflowImportFullyBound(tid))
                {
                    // Live-import trunk (non list-loop): advance past Bind + FilePath.
                    trunkContinue = await AgentPlanRuntimeBL.AdvanceAfterImportBoundAsync(context, tid).ConfigureAwait(false);
                    await TryRequestWorkflowReloadAsync(context).ConfigureAwait(false);
                }

                string next;
                if (listLoopContinue != null)
                {
                    await TryRequestWorkflowReloadAsync(context).ConfigureAwait(false);
                    var finished = (listLoopContinue as JObject)?.Value<bool?>("agentPlanFinished") == true;
                    var menuNote = FormatPublishedMenuNote(publishedMenu);
                    next = finished
                        ? ("List→loop→detail is complete. Steps Current is Done. "
                           + menuNote
                           + "REQUIRED: briefly summarize what was built (list import → Iteration → detail KEY map) "
                           + "and that the user can run/schedule the Workflow. Do NOT stay on Automate.")
                        : ("Editor reload requested. Tell the user what changed. "
                           + menuNote
                           + AgentPlanRuntimeBL.FormatNextAfterContinue(listLoopContinue as JObject));
                }
                else if (autoBindImportSetting || trunkContinue != null)
                    next = BuildNextAfterImportBind(trunkContinue as JObject, publishedMenu != null);
                else
                {
                    await TryRequestWorkflowReloadAsync(context).ConfigureAwait(false);
                    next = autoBuild
                        ? "Saved under the approved Workflow build plan. Continue remaining configuration now; read back and validate before completion. Do not ask Apply again or run the Workflow."
                        : "Editor reload requested. Tell the user what changed. Use workflow_validate if asked.";
                }

                return ApiIntegrationConfigBL.Ok(new
                {
                    configured = true,
                    autoApplied = autoBindImportSetting || autoBuild ? true : (bool?)null,
                    workflowTransactionId = tid,
                    commandTransactionId = targetTxId,
                    commandId,
                    isExternalPeer,
                    peerCommandId = peerCmdId,
                    peerTransactionId = peerCmdId.HasValue ? (int?)peerTxId : null,
                    changes = allChanges,
                    warnings,
                    mainMenu = publishedMenu,
                    trunkContinue,
                    agentPlanContinue = listLoopContinue,
                    NextStep = next
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        /// <summary>
        /// Import-task options the user already supplied via Import Setting return and/or the FilePath gate
        /// (source-type ask_user + picker / typed path). Auto-apply — no second Apply card.
        /// Other options use the normal confirmation unless covered by the new Workflow's active build approval.
        /// </summary>
        static bool ShouldAutoApplyImportTaskBindOrFilePath(
            AgentToolContext context,
            int? actionType,
            JObject opts,
            bool hasPeerKeyMap,
            string notificationMessage)
        {
            if (hasPeerKeyMap) return false;
            if (!string.IsNullOrWhiteSpace(notificationMessage)) return false;
            if (opts == null || !opts.Properties().Any()) return false;
            if (!actionType.HasValue) return false;

            var at = actionType.Value;
            var isFileImport =
                at == WorkflowContractCatalog.JsonImportActionType
                || at == WorkflowContractCatalog.ExcelImportActionType
                || at == WorkflowContractCatalog.MultiJsonImportActionType
                || at == WorkflowContractCatalog.MultiExcelImportActionType;
            var isApiImport = at == WorkflowContractCatalog.RestApiImportActionType;
            if (!isFileImport && !isApiImport) return false;

            var settingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "jsonImportSettingId",
                "excelImportSettingId",
                "restApiDbImportSettingId"
            };
            var pathKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "filePath",
                "ftpUserName",
                "ftpPassword"
            };

            var sawUseful = false;
            foreach (var p in opts.Properties())
            {
                if (p.Value == null || p.Value.Type == JTokenType.Null) return false;

                if (settingKeys.Contains(p.Name))
                {
                    if (!int.TryParse(p.Value.ToString(), out var sid) || sid <= 0) return false;
                    // Only auto-apply binds the user/platform already approved for THIS chat.
                    if (!WorkflowFillReuseGateBL.IsTrustedImportSetting(context, sid))
                        return false;
                    sawUseful = true;
                    continue;
                }

                if (pathKeys.Contains(p.Name))
                {
                    if (isApiImport) return false; // API Import (71) has no FilePath
                    var s = (p.Value.Type == JTokenType.String ? p.Value.Value<string>() : p.Value.ToString())?.Trim();
                    if (string.IsNullOrWhiteSpace(s)) return false;
                    if (string.Equals(p.Name, "filePath", StringComparison.OrdinalIgnoreCase)
                        && IsPlaceholderImportFilePath(s))
                        return false;
                    sawUseful = true;
                    continue;
                }

                return false;
            }
            return sawUseful;
        }

        static bool IsPlaceholderImportFilePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return true;
            var p = path.Trim();
            return string.Equals(p, "pending", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(p, "placeholder", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(p, "tbd", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(p, "todo", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(p, "(empty)", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>True when every Import-type task on the Workflow has setting id + real FilePath (API: setting only).</summary>
        internal static bool IsWorkflowImportFullyBound(int workflowTransactionId)
        {
            if (workflowTransactionId <= 0) return false;
            try
            {
                var dto = App.BL.AppTransactionBL.GetHierarchyTranscationFromDatabase(workflowTransactionId, null);
                var commands = dto?.CommandActionList;
                if (commands == null || commands.Count == 0) return false;

                var anyImport = false;
                foreach (var c in commands)
                {
                    if (c == null) continue;
                    var attr = c.ActionAttribute;
                    if (c.ActionType == WorkflowContractCatalog.JsonImportActionType
                        || c.ActionType == WorkflowContractCatalog.MultiJsonImportActionType)
                    {
                        anyImport = true;
                        var id = attr?.JsonImportSettingId;
                        var path = (attr?.FilePath ?? "").Trim();
                        if (!id.HasValue || id.Value <= 0 || IsPlaceholderImportFilePath(path))
                            return false;
                    }
                    else if (c.ActionType == WorkflowContractCatalog.ExcelImportActionType
                             || c.ActionType == WorkflowContractCatalog.MultiExcelImportActionType)
                    {
                        anyImport = true;
                        var id = attr?.ExcelImportSettingId;
                        var path = (attr?.FilePath ?? "").Trim();
                        if (!id.HasValue || id.Value <= 0 || IsPlaceholderImportFilePath(path))
                            return false;
                    }
                    else if (c.ActionType == WorkflowContractCatalog.RestApiImportActionType)
                    {
                        anyImport = true;
                        var id = attr?.RestApiDbImportSettingId;
                        if (!id.HasValue || id.Value <= 0) return false;
                    }
                }
                return anyImport;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Same as editor Add To Main Menu under Workflow Automation. Returns payload for tool NextStep / mainMenu.
        /// Idempotent. Null when Workflow is not ready (caller should gate with <see cref="IsWorkflowImportFullyBound"/>).
        /// </summary>
        internal static async Task<object> TryPublishMainMenuAsync(AgentToolContext context, int workflowTransactionId)
        {
            if (workflowTransactionId <= 0) return null;
            try
            {
                var freshDto = App.BL.AppTransactionBL.GetHierarchyTranscationFromDatabase(workflowTransactionId, null);
                var pubOk = PublishWorkflowToMainMenuCore(
                    workflowTransactionId,
                    freshDto?.SaasApplicationId,
                    out var pubErr,
                    freshDto?.TransactionName);
                var pubName = string.IsNullOrWhiteSpace(freshDto?.TransactionName)
                    ? ("Workflow " + workflowTransactionId)
                    : freshDto.TransactionName.Trim();
                var payload = new
                {
                    attempted = true,
                    published = pubOk,
                    addedToMainMenu = pubOk,
                    action = "add_to_main_menu",
                    parentMenu = "Workflow Automation",
                    error = pubOk ? null : pubErr,
                    menuPath = pubOk ? ("Workflow Automation / " + pubName) : null,
                    summary = pubOk
                        ? ("Added Workflow '" + pubName
                           + "' to Workflow Automation menu (Add To Main Menu). "
                           + "✗ Do NOT describe this as Created Search View for imported tables.")
                        : null
                };
                if (pubOk)
                    await TryRequestSidebarMenuReloadAsync(context).ConfigureAwait(false);
                return payload;
            }
            catch
            {
                return null;
            }
        }

        internal static string FormatPublishedMenuNote(object publishedMenu)
        {
            if (publishedMenu == null) return "";
            try
            {
                var jo = publishedMenu as JObject ?? JObject.FromObject(publishedMenu);
                if (jo.Value<bool?>("published") == true || jo.Value<bool?>("addedToMainMenu") == true)
                {
                    var path = (jo.Value<string>("menuPath") ?? "Workflow Automation").Trim();
                    return "Platform Added Workflow to Main Menu (path: " + path + "). "
                           + "✗ FORBIDDEN: say Created Search View for imported tables. ";
                }
                var err = (jo.Value<string>("error") ?? "").Trim();
                if (!string.IsNullOrWhiteSpace(err))
                    return "Add To Main Menu was attempted but failed (" + TruncForMenu(err, 160)
                           + "). Call workflow_publish_to_main_menu. ";
            }
            catch { /* ignore */ }
            return "";
        }

        static string TruncForMenu(string s, int max)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= max) return s ?? "";
            return s.Substring(0, max) + "…";
        }

        /// <summary>
        /// Editor "Add To Main Menu": Form+Search + shortcut under Workflow Automation (before Workflow Management).
        /// Idempotent when already published. Optionally assigns SaasApplicationId when missing.
        /// </summary>
        internal static bool PublishWorkflowToMainMenuCore(
            int workflowTransactionId,
            int? applicationId,
            out string error,
            string menuName = null)
        {
            error = null;
            if (workflowTransactionId <= 0)
            {
                error = "workflowTransactionId is required.";
                return false;
            }

            try
            {
                var dto = App.BL.AppTransactionBL.GetHierarchyTranscationFromDatabase(workflowTransactionId, null);
                if (dto == null)
                {
                    error = "Workflow " + workflowTransactionId + " was not found.";
                    return false;
                }

                if (ShouldDeferMenuPublication(WorkflowValidator.Validate(
                    dto.CommandActionList ?? new List<AppProjectWorkFlowActionExDto>(), WorkflowConfigPlugin.ResolveExternalCommands), false))
                {
                    error = "Complete Workflow task configuration (including Iteration DataSet/KEY), then validate and publish to the menu.";
                    return false;
                }

                if ((!dto.SaasApplicationId.HasValue || dto.SaasApplicationId.Value <= 0)
                    && applicationId.HasValue && applicationId.Value > 0)
                {
                    dto.SaasApplicationId = applicationId.Value;
                    dto.IsModified = true;
                    var save = AppTransactionCommandBL.SaveOneWorkflowAutomation(dto);
                    if (save == null || save.ValidationResult.HasErrors)
                    {
                        error = "Could not assign Application before publish: " + FirstErrors(save?.ValidationResult);
                        return false;
                    }
                }

                var name = string.IsNullOrWhiteSpace(menuName)
                    ? (string.IsNullOrWhiteSpace(dto.TransactionName) ? ("Workflow " + workflowTransactionId) : dto.TransactionName.Trim())
                    : menuName.Trim();
                var result = AppTreeListMenuBL.AddWorkflowToMainMenu(workflowTransactionId, name);
                if (result?.ValidationResult != null && result.ValidationResult.HasErrors)
                {
                    error = FirstErrors(result.ValidationResult);
                    return false;
                }
                AppCacheManagerBL.RefreshOneHierarchyTransaction(workflowTransactionId);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        static async Task TryRequestSidebarMenuReloadAsync(AgentToolContext context)
        {
            var callbacks = AgentHitlBridge.Resolve(context?.ChatSessionKey);
            if (callbacks?.OnHostTool == null) return;
            try
            {
                await callbacks.OnHostTool(new FormHostToolEvent
                {
                    RequestId = Guid.NewGuid().ToString("N"),
                    ToolName = "request_sidebar_menu_reload",
                    ArgsJson = "{}"
                }).ConfigureAwait(false);
            }
            catch
            {
                /* non-blocking — menu appears on next refresh */
            }
        }

        /// <summary>
        /// Host reload without telling the LLM to call request_workflow_reload (that popup
        /// steals focus from the App Builder Hand-off card after Import bind).
        /// </summary>
        static async Task TryRequestWorkflowReloadAsync(AgentToolContext context)
        {
            var callbacks = AgentHitlBridge.Resolve(context?.ChatSessionKey);
            if (callbacks?.OnHostTool == null) return;
            try
            {
                await callbacks.OnHostTool(new FormHostToolEvent
                {
                    RequestId = Guid.NewGuid().ToString("N"),
                    ToolName = "request_workflow_reload",
                    ArgsJson = "{}"
                }).ConfigureAwait(false);
            }
            catch
            {
                /* non-blocking — editor may still be stale until next manual reload */
            }
        }

        /// <summary>
        /// After Import bind: Hand-off / plan next first. Do NOT instruct the model to call
        /// request_workflow_reload — platform already requested host reload.
        /// </summary>
        static string BuildNextAfterImportBind(JObject trunkContinue, bool publishedMenu)
        {
            var next = AgentPlanRuntimeBL.FormatNextAfterContinue(trunkContinue);
            if (string.IsNullOrWhiteSpace(next))
                next = "Follow the remaining agent plan steps.";
            if (publishedMenu)
                next = "Platform already Added Workflow to Workflow Automation menu (Add To Main Menu). "
                       + "✗ FORBIDDEN: say Created Search View for imported tables. "
                       + next;
            // When Hand-off was shown, do not also ask for reload — that popup buries the card.
            if (trunkContinue?.Value<bool?>("specialistHandoffProposed") == true
                || !string.IsNullOrWhiteSpace(trunkContinue?.Value<string>("nextSkillKey")))
                return next.Trim();
            return ("Editor reload requested. " + next).Trim();
        }

        /// <summary>
        /// Finds a peer command that is attach_external'd under this Workflow (any Composition ChildActionList edge).
        /// </summary>
        internal static bool TryResolveAttachedExternalCommand(
            AppTransactionExDto workflow,
            int commandId,
            out int ownerTransactionId,
            out AppProjectWorkFlowActionExDto command,
            out string error)
        {
            ownerTransactionId = 0;
            command = null;
            error = null;
            if (workflow?.CommandActionList == null)
            {
                error = "Workflow has no commands.";
                return false;
            }

            int? foundExtTx = null;
            foreach (var parent in workflow.CommandActionList)
            {
                var edges = parent?.ActionAttribute?.ChildActionList;
                if (edges == null) continue;
                foreach (var edge in edges)
                {
                    if (edge == null || !edge.ExternalTransactionId.HasValue || edge.ExternalTransactionId.Value <= 0)
                        continue;
                    if (!edge.CommandId.HasValue || edge.CommandId.Value != commandId)
                        continue;
                    foundExtTx = edge.ExternalTransactionId.Value;
                    break;
                }
                if (foundExtTx.HasValue) break;
            }

            if (!foundExtTx.HasValue)
            {
                error = "Only Workflow-owned commands or attach_external peer commands can be configured here.";
                return false;
            }

            ownerTransactionId = foundExtTx.Value;
            try
            {
                AppCacheManagerBL.RefreshOneHierarchyTransaction(ownerTransactionId);
                var peer = App.BL.AppTransactionBL.GetHierarchyTranscationFromDatabase(ownerTransactionId);
                command = (peer?.CommandActionList ?? new List<AppProjectWorkFlowActionExDto>())
                    .FirstOrDefault(c => c?.Id != null && Convert.ToInt32(c.Id) == commandId);
            }
            catch (Exception ex)
            {
                error = "Could not load peer Transaction " + ownerTransactionId + ": " + ex.Message;
                return false;
            }

            if (command == null)
            {
                error = $"Peer Transaction {ownerTransactionId} has no command {commandId}.";
                return false;
            }
            return true;
        }

        /// <summary>Raw property-level diff (tests / diagnostics).</summary>
        internal static List<string> DiffCommand(JObject before, JObject after)
        {
            var res = new List<string>();
            if (before == null || after == null) return res;
            string V(JToken t) => t == null || t.Type == JTokenType.Null ? "(empty)" : Trunc(t.ToString(Formatting.None).Trim('"'), 80);
            void Cmp(string label, JToken a, JToken b)
            {
                if (JToken.DeepEquals(a ?? JValue.CreateNull(), b ?? JValue.CreateNull())) return;
                res.Add($"{label}: {V(a)} -> {V(b)}");
            }
            foreach (var p in after.Properties())
            {
                if (p.Name == "actionAttribute")
                {
                    var ba = before["actionAttribute"] as JObject; var aa = p.Value as JObject;
                    if (aa == null) continue;
                    foreach (var q in aa.Properties())
                    {
                        if (q.Name.Equals("childActionList", StringComparison.OrdinalIgnoreCase)) continue; // structure; display names may be re-enriched
                        Cmp(q.Name, ba?[q.Name], q.Value);
                    }
                }
                else Cmp(p.Name, before[p.Name], p.Value);
            }
            return res;
        }

        /// <summary>
        /// Plain-language confirm lines for ordinary users — never dump the whole ActionAttribute DTO.
        /// Collapses Iteration / KEY-map / logging into short sentences.
        /// </summary>
        internal static List<string> DiffCommandHuman(JObject before, JObject after)
        {
            var res = new List<string>();
            if (before == null || after == null) return res;

            static string S(JToken t)
            {
                if (t == null || t.Type == JTokenType.Null) return null;
                var s = t.Type == JTokenType.String ? t.Value<string>() : t.ToString(Formatting.None).Trim('"');
                return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
            }
            static bool? B(JToken t)
            {
                if (t == null || t.Type == JTokenType.Null) return null;
                if (t.Type == JTokenType.Boolean) return t.Value<bool>();
                if (bool.TryParse(t.ToString(), out var v)) return v;
                return null;
            }
            static bool Same(JToken a, JToken b) => JToken.DeepEquals(a ?? JValue.CreateNull(), b ?? JValue.CreateNull());

            var ba = before["actionAttribute"] as JObject;
            var aa = after["actionAttribute"] as JObject;

            // Top-level (skip noise)
            foreach (var p in after.Properties())
            {
                if (string.Equals(p.Name, "actionAttribute", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(p.Name, "commandId", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(p.Name, "commandTransactionId", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(p.Name, "displayName", StringComparison.OrdinalIgnoreCase)) continue;
                if (Same(before[p.Name], p.Value)) continue;
                if (string.Equals(p.Name, "notificationMessage", StringComparison.OrdinalIgnoreCase))
                {
                    res.Add("SQL / message body updated");
                    continue;
                }
                if (string.Equals(p.Name, "notificationSubject", StringComparison.OrdinalIgnoreCase))
                {
                    res.Add("Subject: " + (S(p.Value) ?? "(cleared)"));
                    continue;
                }
                if (string.Equals(p.Name, "dataTransferSettingId", StringComparison.OrdinalIgnoreCase))
                {
                    res.Add("Bind Data Transfer setting " + (S(p.Value) ?? "(none)"));
                    continue;
                }
                if (string.Equals(p.Name, "messageTemplateId", StringComparison.OrdinalIgnoreCase))
                {
                    res.Add("Message template " + (S(p.Value) ?? "(none)"));
                    continue;
                }
                if (string.Equals(p.Name, "name", StringComparison.OrdinalIgnoreCase))
                {
                    res.Add("Rename to '" + (S(p.Value) ?? "") + "'");
                    continue;
                }
                res.Add(p.Name + ": " + Trunc(S(before[p.Name]) ?? "(empty)", 40) + " → " + Trunc(S(p.Value) ?? "(empty)", 40));
            }

            if (aa == null) return res;

            // Iteration Main Loop — one sentence, not 6 DTO fields
            var batchKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "IsBatchCommand", "BatchCommandSourceFromType", "BatchCommandDataSetId",
                "BatchCommandSourceDataSetFieldName", "BatchCommandSearchId", "BatchCommandSourceViewFieldId",
                "ForeachLoopSourceUnitId"
            };
            bool batchChanged = batchKeys.Any(k => !Same(ba?[k], aa[k]));
            if (batchChanged)
            {
                var enabled = B(aa["IsBatchCommand"]) == true;
                if (!enabled)
                    res.Add("Turn off Iteration Main Loop");
                else
                {
                    var srcType = S(aa["BatchCommandSourceFromType"]);
                    string detail;
                    if (srcType == "1")
                        detail = "DataSet " + (S(aa["BatchCommandDataSetId"]) ?? "?")
                                 + ", KEY column '" + (S(aa["BatchCommandSourceDataSetFieldName"]) ?? "?") + "'";
                    else if (srcType == "2")
                        detail = "Search " + (S(aa["BatchCommandSearchId"]) ?? "?")
                                 + ", KEY view field " + (S(aa["BatchCommandSourceViewFieldId"]) ?? "?");
                    else if (srcType == "3")
                        detail = "Child unit " + (S(aa["ForeachLoopSourceUnitId"]) ?? "?");
                    else
                        detail = "source type " + (srcType ?? "?");
                    res.Add("Enable Iteration Main Loop (" + detail + ")");
                }
            }

            if (!Same(ba?["BatchLoopKeyMapToTransFieldId"], aa["BatchLoopKeyMapToTransFieldId"]))
            {
                var map = S(aa["BatchLoopKeyMapToTransFieldId"]);
                res.Add(string.IsNullOrEmpty(map)
                    ? "Clear Iteration KEY → Form field map (use record id)"
                    : "Map Iteration KEY → Form field id " + map);
            }

            if (!Same(ba?["IsLogCommandStartEnd"], aa["IsLogCommandStartEnd"])
                || !Same(ba?["IsLogErrorDetails"], aa["IsLogErrorDetails"]))
            {
                if (B(aa["IsLogCommandStartEnd"]) == true || B(aa["IsLogErrorDetails"]) == true)
                    res.Add("Turn on operation logging");
                else if (B(aa["IsLogCommandStartEnd"]) == false && B(aa["IsLogErrorDetails"]) == false)
                    res.Add("Turn off operation logging");
            }

            if (!Same(ba?["RestApiDbImportSettingId"], aa["RestApiDbImportSettingId"]))
            {
                var sidLabel = S(aa["RestApiDbImportSettingId"]) ?? "(none)";
                if (int.TryParse(sidLabel, out var sidNum) && sidNum > 0)
                {
                    try
                    {
                        var dto = AppIntergrationSettingBL
                            .RetrieveOneAppIntergrationSettingParameterExDto(sidNum, false);
                        var code = (dto?.ActionCode ?? "").Trim();
                        if (!string.IsNullOrWhiteSpace(code))
                            sidLabel = "#" + sidNum + " " + code;
                    }
                    catch { /* label best-effort */ }
                }
                res.Add("Import Setting " + sidLabel + " (confirm this is for THIS Workflow — not an old leftover)");
            }

            if (!Same(ba?["QueryParamMappingList"], aa["QueryParamMappingList"]))
                res.Add("Update query parameter mappings");
            if (!Same(ba?["PathParamMappingList"], aa["PathParamMappingList"]))
                res.Add("Update path parameter mappings");
            if (!Same(ba?["ExecutionFormulaUI"], aa["ExecutionFormulaUI"])
                || !Same(ba?["ExecutionFormula"], aa["ExecutionFormula"]))
                res.Add("Update command formula");
            if (!Same(ba?["LinkedSearchId"], aa["LinkedSearchId"]))
                res.Add("Linked Search " + (S(aa["LinkedSearchId"]) ?? "(none)"));
            if (!Same(ba?["IsNeedToOpenNewForm"], aa["IsNeedToOpenNewForm"]))
                res.Add((B(aa["IsNeedToOpenNewForm"]) == true ? "Open" : "Do not open") + " target form after Data Transfer");

            // Remaining attribute keys (skip structure + already summarized + pure defaults noise)
            var skip = new HashSet<string>(batchKeys, StringComparer.OrdinalIgnoreCase)
            {
                "ChildActionList", "BatchLoopKeyMapToTransFieldId",
                "IsLogCommandStartEnd", "IsLogErrorDetails",
                "RestApiDbImportSettingId", "QueryParamMappingList", "PathParamMappingList",
                "ExecutionFormulaUI", "ExecutionFormula", "LinkedSearchId", "IsNeedToOpenNewForm",
                "IsWorkflowRootCommand", "DebugKeyList", "DictDataFiledIdColumnName",
                "DictBatchSearchCrietraIdAndTransFieldId", "SqlStatement", "IntegrationConfigJson"
            };
            foreach (var q in aa.Properties())
            {
                if (skip.Contains(q.Name)) continue;
                if (Same(ba?[q.Name], q.Value)) continue;
                // Skip false/null noise when both sides are empty-ish
                var av = S(ba?[q.Name]);
                var bv = S(q.Value);
                if (string.IsNullOrEmpty(av) && (string.IsNullOrEmpty(bv) || bv == "false" || bv == "0" || bv == "1"))
                {
                    // Still show meaningful enum-ish flips from empty→true
                    if (bv == "true") { /* fall through */ }
                    else continue;
                }
                res.Add(q.Name + ": " + Trunc(av ?? "(empty)", 36) + " → " + Trunc(bv ?? "(empty)", 36));
            }

            return res;
        }

        [AgentTool("workflow_save_as",
            "Copy a SAVED Workflow into a NEW Workflow with a new name (same as the editor's Save As). The PLATFORM asks the user to confirm; " +
            "the source Workflow is not changed and unsaved editor changes are not copied. The copy stays under Workflow Management with no Application " +
            "(Add To App Menu / publish_to_menu assigns Application later). Refused when the name already exists among unassigned Workflows. " +
            "Returns the new workflowTransactionId. Does not run the Workflow and does not add it to a menu.")]
        public async Task<string> SaveAs(
            AgentToolContext context = null,
            [AgentParam("Source Workflow TransactionId; omitted = the Workflow open in the editor.")] int? workflowTransactionId = null,
            [AgentParam("Name of the NEW Workflow (ask the user; never invent it).", isRequired: true)] string newName = null)
        {
            try
            {
                if (context == null || context.UserId <= 0) return ApiIntegrationConfigBL.Fail("No authenticated user in this chat.");
                if (!WorkflowConfigPlugin.TryResolveWorkflow(context, workflowTransactionId, out var tid, out var dto, out var err))
                    return ApiIntegrationConfigBL.Fail(err);
                var name = (newName ?? "").Trim();
                if (name.Length == 0) return ApiIntegrationConfigBL.Fail("newName is required: ask the user for the name of the new Workflow.");
                if (name.Length > WorkflowChangeApplier.MaxNameChars) return ApiIntegrationConfigBL.Fail($"newName is longer than {WorkflowChangeApplier.MaxNameChars} characters.");
                // Save As does not assign an Application — same as creating a Workflow under Workflow Management.
                var problem = CheckTargetApplicationAndName(name, null);
                if (problem != null) return ApiIntegrationConfigBL.Fail(problem);

                var onAsk = AgentHitlBridge.Resolve(context.ChatSessionKey)?.OnAskUser;
                if (onAsk == null) return ApiIntegrationConfigBL.Fail("No interactive confirmation channel is available in this chat. Nothing was copied.");
                var evt = new AgentAskUserEvent
                {
                    Prompt = $"Save Workflow {tid} '{dto.TransactionName}' as a NEW Workflow '{name}'" +
                             "?\nThe saved definition is copied under Workflow Management (no Application). The original is not changed.",
                    Mode = "single_choice", Ui = "button_group", Layout = "horizontal",
                    Options = new List<LookupItemDto>
                    {
                        new LookupItemDto { Id = "apply", Display = "Save As" },
                        new LookupItemDto { Id = "cancel", Display = "Cancel" }
                    }
                };
                AgentAskUserResponse resp;
                try { resp = await onAsk(evt).ConfigureAwait(false); }
                catch (Exception ex) { return ApiIntegrationConfigBL.Fail("Confirmation failed (" + ex.Message + "). Nothing was copied."); }
                var sel = resp?.SelectedIds ?? new List<string>();
                if (resp == null || resp.Cancelled || !(sel.Count == 1 && string.Equals(sel[0], "apply", StringComparison.OrdinalIgnoreCase)))
                    return ApiIntegrationConfigBL.Ok(new { copied = false, message = "The user did not confirm. Nothing was copied." });

                var res = App.BL.AppApplicationImportBL.SaveAsOneWorkflowAutomation(tid, "", name, null);
                if (res == null || res.ValidationResult.HasErrors)
                    return ApiIntegrationConfigBL.Fail("Save As failed: " + FirstErrors(res?.ValidationResult));

                int newId = 0;
                if (res.Object?.Id != null)
                {
                    newId = Convert.ToInt32(res.Object.Id);
                }
                else
                {
                    // Fallback: find by name among unassigned Workflows if Object was not populated.
                    try
                    {
                        var created = (App.BL.AppTransactionBL.RetrieveSaasApplicationWorkflowAutomationList(null) ?? new List<AppTransactionDto>())
                            .Where(t => t?.Id != null && string.Equals((t.TransactionName ?? "").Trim(), name, StringComparison.OrdinalIgnoreCase)
                                        && t.SaasApplicationId == null)
                            .Select(t => Convert.ToInt32(t.Id)).OrderByDescending(x => x).FirstOrDefault();
                        newId = created;
                    }
                    catch { /* reported below as unknown id */ }
                }
                return ApiIntegrationConfigBL.Ok(new
                {
                    copied = true,
                    sourceWorkflowTransactionId = tid,
                    newWorkflowTransactionId = newId > 0 ? (int?)newId : null,
                    idNote = newId > 0 ? null : "The copy was created but its id could not be looked up; tell the user to find it by name under Workflow Management.",
                    name,
                    applicationId = (int?)null,
                    NextStep = "Tell the user the new Workflow id. Use workflow_get_tasks_hierarchy / workflow_validate on it if asked. Use publish_to_menu later to assign an Application. The editor stays on the original Workflow."
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }
        [AgentTool("workflow_get_configuration_plan",
            "Read a configuration plan: status (planned | applying | applied | partial | failed | declined | superseded), preview steps, created ids and the stored result. Read-only.")]
        public string GetConfigurationPlan(
            AgentToolContext context = null,
            [AgentParam("planRef returned by workflow_plan_configuration.", isRequired: true)] string planRef = null)
        {
            try
            {
                var row = LoadOwnedPlan(context, planRef, out var err);
                if (row == null) return ApiIntegrationConfigBL.Fail(err);
                return ApiIntegrationConfigBL.Ok(new
                {
                    row.PlanRef,
                    row.Status,
                    workflowTransactionId = row.ObjectId > 0 ? row.ObjectId : (TryJsonWorkflowId(row.CreatedIdsJson) ?? 0),
                    row.PlanHash,
                    row.BaseRevision,
                    expired = DateTime.UtcNow > row.ExpiresAt && (row.Status == ConfigPlanStatus.Planned || row.Status == ConfigPlanStatus.Partial),
                    confirmed = row.ConfirmedAt.HasValue,
                    applied = row.Status == ConfigPlanStatus.Applied,
                    createdCommandIds = TryJson(row.CreatedIdsJson),
                    preview = TryJson(row.PreviewJson),
                    result = TryJson(row.ResultJson)
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("workflow_apply_configuration_plan",
            "Execute a configuration plan built by workflow_plan_configuration. The server reuses the active build approval for routine configuration of its new Workflow; otherwise the PLATFORM asks the user (you cannot approve for them). " +
            "Verifies identity, plan hash and that the Workflow is unchanged, writes in order, reads back and validates. " +
            "Safe to call again after status=partial (resumes without duplicating created tasks). Returns the real command ids, the new revision and the validation result.")]
        public async Task<string> ApplyConfigurationPlan(
            AgentToolContext context = null,
            [AgentParam("planRef returned by workflow_plan_configuration.", isRequired: true)] string planRef = null,
            [AgentParam("planHash returned by workflow_plan_configuration (must match the stored plan).", isRequired: true)] string planHash = null)
        {
            AgentConfigPlanRow row = null;
            int ds = context?.DataSourceId ?? 0;
            bool wrote = false;
            try
            {
                row = LoadOwnedPlan(context, planRef, out var err);
                if (row == null) return ApiIntegrationConfigBL.Fail(err);

                if (row.Status == ConfigPlanStatus.Applied)
                    return ApiIntegrationConfigBL.Ok(new { alreadyApplied = true, row.PlanRef, result = TryJson(row.ResultJson) });
                if (row.Status == ConfigPlanStatus.Applying)
                    return ApiIntegrationConfigBL.Fail("This plan is being applied right now (or an earlier apply was interrupted). Check workflow_get_configuration_plan before retrying.");
                if (row.Status != ConfigPlanStatus.Planned && row.Status != ConfigPlanStatus.Partial)
                    return ApiIntegrationConfigBL.Fail($"Plan status is '{row.Status}' and cannot be applied. Build a new plan with workflow_plan_configuration.");
                if (DateTime.UtcNow > row.ExpiresAt)
                    return ApiIntegrationConfigBL.Fail("The plan has expired. Re-read the Workflow and build a new plan.");

                var expectedHash = AgentConfigPlanStore.ComputeHash(row.PlanRef, row.SkillKey, row.UserId, row.ObjectKind, row.ObjectId, row.BaseRevision, row.PlanJson);
                if (!string.Equals(expectedHash, row.PlanHash, StringComparison.OrdinalIgnoreCase))
                    return ApiIntegrationConfigBL.Fail("PLAN_INTEGRITY: the stored plan does not match its hash; refusing to apply.");
                if (string.IsNullOrWhiteSpace(planHash) || !string.Equals(planHash.Trim(), row.PlanHash, StringComparison.OrdinalIgnoreCase))
                    return ApiIntegrationConfigBL.Fail("planHash does not match the plan the user was shown. Use the planHash returned by workflow_plan_configuration.");

                var ops = WorkflowChangeApplier.ParseOps(row.PlanJson, out var opsErr);
                if (ops == null) return ApiIntegrationConfigBL.Fail("Stored plan is unreadable: " + opsErr);
                var ownerError = WorkflowPeerTransactionPlan.RejectOwnedCommand(WorkflowBuildApproval.Load(context), ops);
                if (ownerError != null) return ApiIntegrationConfigBL.Fail(ownerError);
                var created = ParseCreated(row.CreatedIdsJson);

                var creating = IsCreating(ops);
                // A plan that creates a Workflow has no base revision to compare; once the Workflow exists (resume) we load and use it.
                var needCreateWorkflow = creating && !created.ContainsKey(CreatedWorkflowKey);
                int tid;
                string workflowName;
                List<AppProjectWorkFlowActionExDto> commands;
                List<WorkflowParam> baseParams = null; // null = parameter ops not available (the plan creates the Workflow)
                int? currentApplicationId = null;
                if (needCreateWorkflow)
                {
                    var createErr = CheckCanCreate(context, ops[0]);
                    if (createErr != null) return ApiIntegrationConfigBL.Fail(createErr);
                    tid = 0;
                    workflowName = ops[0].Name.Trim();
                    currentApplicationId = ops[0].ApplicationId;
                    commands = new List<AppProjectWorkFlowActionExDto> { SyntheticRoot(workflowName) };
                }
                else
                {
                    var objectId = creating ? created[CreatedWorkflowKey] : row.ObjectId;
                    if (!WorkflowConfigPlugin.TryResolveWorkflow(context, objectId, out tid, out var dto, out var wfErr))
                        return ApiIntegrationConfigBL.Fail(wfErr);
                    workflowName = dto.TransactionName;
                    currentApplicationId = dto.SaasApplicationId;
                    commands = (dto.CommandActionList ?? new List<AppProjectWorkFlowActionExDto>()).ToList();
                    baseParams = WorkflowParameterModel.From(dto);
                    if (!creating)
                    {
                        var currentRevision = WorkflowRevision.Compute(commands, new HashSet<int>(CreatedCommandIdValues(created)));
                        if (!string.Equals(currentRevision, row.BaseRevision, StringComparison.OrdinalIgnoreCase))
                        {
                            if (row.Status == ConfigPlanStatus.Planned)
                                AgentConfigPlanStore.SaveProgress(row.PlanRef, ds, ConfigPlanStatus.Superseded, null, null);
                            return ApiIntegrationConfigBL.Fail($"CONFLICT: the Workflow changed after the plan was built (plan base {row.BaseRevision}, now {currentRevision}). Nothing was written. Re-read it with workflow_get_tasks_hierarchy and build a new plan.");
                        }
                    }
                }

                // Dry run on a clone: the real application below runs the identical code.
                var sim = WorkflowChangeApplier.Clone(commands);
                var simResult = WorkflowChangeApplier.Apply(sim, ops, new WorkflowChangeOptions { AllowTaskScaffolds = HasApprovedWorkflowTrunkPlan(context) && AgentPlanBL.TryGetScaffoldPlan(context.ChatSessionKey, AgentPlanBL.WorkflowSkillKey, context.UserId, context.DataSourceId) != null, AdoptedKeyToId = created, ExternalCommands = WorkflowConfigPlugin.ResolveExternalCommands, WorkflowTransactionId = tid, CurrentApplicationId = currentApplicationId, DataTransferSettingExists = id => WorkflowConfigPlugin.DataTransferSettingExists(id, tid), DataTransferSettingTransferType = WorkflowConfigPlugin.DataTransferSettingTransferType, ApiTableImportSettingExists = WorkflowConfigPlugin.ApiTableImportSettingExists, JsonFileTableImportSettingExists = WorkflowConfigPlugin.JsonFileTableImportSettingExists, Parameters = baseParams == null ? null : WorkflowParameterModel.Clone(baseParams) });
                if (!simResult.Ok) return ApiIntegrationConfigBL.Fail("The plan no longer applies cleanly: " + simResult.Error);
                var childScaffoldError = WorkflowLoopChildContract.ScaffoldError(
                    AgentPlanBL.TryGetScaffoldPlan(context.ChatSessionKey, AgentPlanBL.WorkflowSkillKey, context.UserId, context.DataSourceId),
                    sim, WorkflowConfigPlugin.ResolveExternalCommands);
                if (childScaffoldError != null) return ApiIntegrationConfigBL.Fail(childScaffoldError);

                // Callers in other Workflows may have been added since the plan was built: check again before anything is written.
                var removalErr = CheckRemovalReferences(context, tid, simResult.RemovedCommandIds);
                if (removalErr != null) return ApiIntegrationConfigBL.Fail(removalErr);

                // ── the single whole-package confirmation (server-mediated, not a tool argument) ──
                // Reuse the Steps approval for scaffold and routine configuration of its new parent.
                // Destructive changes, publication and schedules keep the concrete Apply card.
                if (!row.ConfirmedAt.HasValue)
                {
                    var autoScaffold = ShouldAutoApproveTrunkScaffold(context, ops)
                        || WorkflowBuildApproval.AllowsChanges(WorkflowBuildApproval.Load(context), tid, ops);
                    if (autoScaffold)
                    {
                        AgentConfigPlanStore.SaveProgress(
                            row.PlanRef, ds, row.Status, null, null,
                            markConfirmed: true, confirmedByUserId: context.UserId);
                    }
                    else
                    {
                    var decision = await AskUserToApprove(context, row, workflowName, simResult, needCreateWorkflow ? 0 : tid).ConfigureAwait(false);
                    if (decision.Error != null) return ApiIntegrationConfigBL.Fail(decision.Error);
                    if (!decision.Approved)
                    {
                        if (decision.Declined || decision.ReviseRequested)
                            AgentConfigPlanStore.SaveProgress(row.PlanRef, ds, ConfigPlanStatus.Declined, null, null);
                        var reviseNote = string.IsNullOrWhiteSpace(decision.UserFeedback) ? null : decision.UserFeedback.Trim();
                        return ApiIntegrationConfigBL.Ok(new
                        {
                            applied = false,
                            declined = decision.Declined || decision.ReviseRequested,
                            reviseRequested = decision.ReviseRequested,
                            userFeedback = reviseNote,
                            message = decision.ReviseRequested
                                ? ("The user rejected this plan and asked to revise"
                                   + (reviseNote == null ? "." : ": " + Trunc(reviseNote, 500))
                                   + " Nothing was changed. Fix API / Data Model / tasks per their note, then ask_user again if needed and build a new plan.")
                                : decision.Declined
                                    ? "The user declined the plan. Nothing was changed."
                                    : "No approval was given (cancelled or timed out). Nothing was changed; the plan stays available until it expires."
                        });
                    }
                    AgentConfigPlanStore.SaveProgress(row.PlanRef, ds, row.Status, null, null, markConfirmed: true, confirmedByUserId: context.UserId);
                    }

                    // The user may have taken a while: check again that the Workflow is still what the preview was built on.
                    if (!creating && row.Status == ConfigPlanStatus.Planned
                        && WorkflowConfigPlugin.TryResolveWorkflow(context, row.ObjectId, out _, out var dtoNow, out _))
                    {
                        var nowRevision = WorkflowRevision.Compute((dtoNow.CommandActionList ?? new List<AppProjectWorkFlowActionExDto>()).ToList());
                        if (!string.Equals(nowRevision, row.BaseRevision, StringComparison.OrdinalIgnoreCase))
                        {
                            AgentConfigPlanStore.SaveProgress(row.PlanRef, ds, ConfigPlanStatus.Superseded, null, null);
                            return ApiIntegrationConfigBL.Fail($"CONFLICT: the Workflow changed while the plan was waiting for approval (plan base {row.BaseRevision}, now {nowRevision}). Nothing was written. Re-read it with workflow_get_tasks_hierarchy and build a new plan.");
                        }
                    }
                }

                if (!AgentConfigPlanStore.TryTransition(row.PlanRef, ds, ConfigPlanStatus.Applying, ConfigPlanStatus.Planned, ConfigPlanStatus.Partial))
                    return ApiIntegrationConfigBL.Fail("The plan is already being applied by another request.");

                // Phase 0 (create_workflow only): create the Workflow itself exactly like the editor's first save.
                if (needCreateWorkflow)
                {
                    var wfRes = WorkflowDefinitionFactory.CreateWorkflow(workflowName, ops[0].ApplicationId);
                    if (wfRes == null || wfRes.ValidationResult.HasErrors || wfRes.Object == null || TransactionIdOf(wfRes.Object) <= 0)
                        return Finish(row, ds, wrote, created, ConfigPlanStatus.Failed, ConfigPlanStatus.Partial, "Could not create the Workflow: " + FirstErrors(wfRes?.ValidationResult));
                    wrote = true;
                    tid = TransactionIdOf(wfRes.Object);
                    created[CreatedWorkflowKey] = tid;
                    AgentConfigPlanStore.SaveProgress(row.PlanRef, ds, ConfigPlanStatus.Applying, JsonConvert.SerializeObject(created), null);
                }

                // Phase 1: create the new commands (real ids are needed before edges can reference them).
                foreach (var nt in simResult.NewTasks)
                {
                    if (created.ContainsKey(nt.Key)) continue;
                    var res = AppTransactionCommandBL.CreateOneTransactionCommand(BuildNewCommand(tid, nt));
                    if (res == null || res.ValidationResult.HasErrors || res.Object == null)
                    {
                        var msg = "Could not create task '" + nt.Name + "': " + FirstErrors(res?.ValidationResult);
                        return Finish(row, ds, wrote, created, ConfigPlanStatus.Failed, ConfigPlanStatus.Partial, msg);
                    }
                    wrote = true;
                    created[nt.Key] = WorkflowChangeApplier.IdOf(res.Object);
                    AgentConfigPlanStore.SaveProgress(row.PlanRef, ds, ConfigPlanStatus.Applying, JsonConvert.SerializeObject(created), null);
                }

                // Phase 1b: create the new temp parameters with the platform field service (the same call as the editor's "Add Temp Field").
                foreach (var np in simResult.NewParams)
                {
                    var pkey = WorkflowChangeApplier.ParamKeyPrefix + np.Key;
                    if (created.ContainsKey(pkey)) continue;
                    var holder = App.BL.AppTransactionBL.GetHierarchyTranscationFromDatabase(tid, null);
                    var unit = WorkflowParameterModel.RootUnit(holder);
                    if (unit == null) return Finish(row, ds, wrote, created, ConfigPlanStatus.Failed, ConfigPlanStatus.Partial, "The Workflow has no parameter unit; cannot add parameter '" + np.DisplayName + "'.");
                    var field = WorkflowParameterModel.BuildNewField(tid, unit, np);
                    var fres = App.BL.AppTransactionBL.CreateNewAppTransactionFieldExDto(field);
                    if (fres == null || fres.ValidationResult.HasErrors || field.Id == null)
                        return Finish(row, ds, wrote, created, ConfigPlanStatus.Failed, ConfigPlanStatus.Partial, "Could not create parameter '" + np.DisplayName + "': " + FirstErrors(fres?.ValidationResult));
                    wrote = true;
                    created[pkey] = Convert.ToInt32(field.Id);
                    AgentConfigPlanStore.SaveProgress(row.PlanRef, ds, ConfigPlanStatus.Applying, JsonConvert.SerializeObject(created), null);
                }

                // Phase 2: re-load (now including the created commands), apply the same operations, save once.
                var fresh = App.BL.AppTransactionBL.GetHierarchyTranscationFromDatabase(tid, null);
                if (fresh == null) return Finish(row, ds, wrote, created, ConfigPlanStatus.Failed, ConfigPlanStatus.Partial, "Could not reload the Workflow.");
                var freshCommands = fresh.CommandActionList ?? new List<AppProjectWorkFlowActionExDto>();
                var freshParams = creating && needCreateWorkflow ? null : WorkflowParameterModel.From(fresh);
                if (fresh.SaasApplicationId.HasValue) currentApplicationId = fresh.SaasApplicationId;
                var publishOp = ops.FirstOrDefault(o => string.Equals(o.Op, "publish_to_menu", StringComparison.OrdinalIgnoreCase));
                if (publishOp?.ApplicationId != null && fresh.SaasApplicationId == null)
                    fresh.SaasApplicationId = publishOp.ApplicationId;
                var real = WorkflowChangeApplier.Apply(freshCommands, ops, new WorkflowChangeOptions { AllowTaskScaffolds = HasApprovedWorkflowTrunkPlan(context) && AgentPlanBL.TryGetScaffoldPlan(context.ChatSessionKey, AgentPlanBL.WorkflowSkillKey, context.UserId, context.DataSourceId) != null, AdoptedKeyToId = created, ExternalCommands = WorkflowConfigPlugin.ResolveExternalCommands, WorkflowTransactionId = tid, CurrentApplicationId = currentApplicationId, DataTransferSettingExists = id => WorkflowConfigPlugin.DataTransferSettingExists(id, tid), DataTransferSettingTransferType = WorkflowConfigPlugin.DataTransferSettingTransferType, ApiTableImportSettingExists = WorkflowConfigPlugin.ApiTableImportSettingExists, JsonFileTableImportSettingExists = WorkflowConfigPlugin.JsonFileTableImportSettingExists, Parameters = freshParams });
                if (!real.Ok) return Finish(row, ds, wrote, created, ConfigPlanStatus.Failed, ConfigPlanStatus.Partial, "Applying the operations failed: " + real.Error);
                var paramsWritten = freshParams == null ? 0 : WorkflowParameterModel.WriteBack(fresh, freshParams);

                // A plan that only creates the Workflow has nothing left to save (the factory already saved it).
                if (!(creating && ops.Count == 1))
                {
                    var save = AppTransactionCommandBL.SaveOneWorkflowAutomation(fresh);
                    if (save == null || save.ValidationResult.HasErrors)
                        return Finish(row, ds, wrote, created, ConfigPlanStatus.Failed, ConfigPlanStatus.Partial, "Saving the Workflow failed: " + FirstErrors(save?.ValidationResult));
                    wrote = true;
                }

                // Phase 2b: delete the parameters that remove_param removes (platform delete incl. layout items and mapping rows),
                // AFTER the Workflow was saved without references to them. Progress is recorded so a retry does not fail on a missing field.
                foreach (var rid in real.RemovedParamIds)
                {
                    var rkey = WorkflowChangeApplier.RemovedParamKeyPrefix + rid;
                    if (created.ContainsKey(rkey)) continue;
                    FormConfigUnitFieldService.DeleteFieldAndRefs(rid);
                    wrote = true;
                    created[rkey] = rid;
                    AgentConfigPlanStore.SaveProgress(row.PlanRef, ds, ConfigPlanStatus.Applying, JsonConvert.SerializeObject(created), null);
                }
                if (real.RemovedParamIds.Count > 0) AppCacheManagerBL.RefreshOneHierarchyTransaction(tid);

                // Phase 2c: menu and Windows Scheduler. Preview only described them; they run after the user confirmed and the Workflow is saved.
                AppCacheManagerBL.RefreshOneHierarchyTransaction(tid);
                // Publish the completed Workflow, not the initial task scaffold.
                var menuPublicationDeferred = ops.Any(o => string.Equals(o.Op, "publish_to_menu", StringComparison.OrdinalIgnoreCase))
                    && ShouldDeferMenuPublication(
                    WorkflowValidator.Validate(freshCommands, WorkflowConfigPlugin.ResolveExternalCommands),
                    real.NewTasks.Any(t => t.ConfigurationDeferred));
                foreach (var op in ops.Where(o => string.Equals(o.Op, "publish_to_menu", StringComparison.OrdinalIgnoreCase)))
                {
                    if (menuPublicationDeferred) continue;
                    // Same as editor Add To Main Menu → Workflow Automation left submenu.
                    var menu = PublishWorkflowToMainMenuCore(tid, op.ApplicationId, out var menuErr);
                    if (!menu)
                        return Finish(row, ds, wrote, created, ConfigPlanStatus.Failed, ConfigPlanStatus.Partial,
                            "Adding the Workflow to Workflow Automation menu failed: " + (menuErr ?? "unknown error"));
                    wrote = true;
                    created["__menu"] = op.ApplicationId ?? fresh.SaasApplicationId ?? 0;
                    AgentConfigPlanStore.SaveProgress(row.PlanRef, ds, ConfigPlanStatus.Applying, JsonConvert.SerializeObject(created), null);
                }
                foreach (var op in ops.Where(o => string.Equals(o.Op, "upsert_start_trigger", StringComparison.OrdinalIgnoreCase)))
                {
                    var skey = "__sched:" + (op.Name ?? "").Trim();
                    if (created.ContainsKey(skey)) continue;
                    // Backend AppWorkflowScheduleJob (not OS schtasks). Prefer dedicated workflow_setup_scheduler for full TZ/date control.
                    if (!TryBuildLegacyStartTriggerJob(tid, op, out var schedReq, out var schedErr))
                        return Finish(row, ds, wrote, created, ConfigPlanStatus.Failed, ConfigPlanStatus.Partial,
                            "Creating the backend schedule job failed: " + schedErr);
                    try
                    {
                        var identity = WorkflowScheduleJobBL.RequireCurrentIdentity();
                        var saved = await WorkflowScheduleJobBL.SetupJobAsync(schedReq, identity).ConfigureAwait(false);
                        wrote = true;
                        created[skey] = (int)Math.Min(int.MaxValue, saved.JobId);
                        AgentConfigPlanStore.SaveProgress(row.PlanRef, ds, ConfigPlanStatus.Applying, JsonConvert.SerializeObject(created), null);
                    }
                    catch (Exception ex)
                    {
                        return Finish(row, ds, wrote, created, ConfigPlanStatus.Failed, ConfigPlanStatus.Partial,
                            "Creating the backend schedule job failed: " + ex.Message);
                    }
                }

                // Phase 3: read back and validate.
                var back = App.BL.AppTransactionBL.GetHierarchyTranscationFromDatabase(tid, null);
                var backCommands = (back?.CommandActionList ?? new List<AppProjectWorkFlowActionExDto>()).ToList();
                var issues = WorkflowValidator.Validate(backCommands, WorkflowConfigPlugin.ResolveExternalCommands);
                var tree = WorkflowTreeBuilder.Build(backCommands, WorkflowConfigPlugin.ResolveExternalCommands);

                // Scaffold apply: move agent-plan Current off Scaffold only after THIS Workflow got placeholder tasks.
                JObject scaffoldAdvance = null;
                try
                {
                    scaffoldAdvance = await AgentPlanRuntimeBL.TryAdvancePastScaffoldAfterApplyAsync(
                        context, tid, backCommands, creating).ConfigureAwait(false);
                }
                catch
                {
                    scaffoldAdvance = null;
                }

                // Keep Agent Plan Steps Current in sync with the Workflow tree (list→loop→detail).
                var listLoopPlan = await AgentPlanRuntimeBL.ReconcileApiListLoopDetailAsync(
                    context, tid, backCommands).ConfigureAwait(false);
                var listLoopNext = AgentPlanRuntimeBL.FormatNextAfterContinue(listLoopPlan);
                var scaffoldNext = AgentPlanRuntimeBL.FormatNextAfterContinue(scaffoldAdvance);

                var openHint = creating
                    ? ("Report the result honestly (counts, ids, validation). IMMEDIATELY call workflow_open(view=editor, workflowTransactionId="
                       + tid
                       + ") so the Workflow editor opens beside this chat and the user can see the task tree while you continue. "
                       + "Do not propose Import Setting handoff before workflow_open. Inside an already-open editor, call request_workflow_reload instead.")
                    : ("Report the result honestly (counts, ids, validation). If this chat runs inside the Workflow editor, call request_workflow_reload once so the editor shows the change. "
                       + "If the user is still in Agent Management chat (no editor open), call workflow_open(view=editor, workflowTransactionId="
                       + tid
                       + ") so they can see the tree while you continue. Call workflow_get_tasks_hierarchy if the user wants to see the resulting tree.");
                var nextAfterApply = listLoopPlan != null
                    ? (openHint + " " + listLoopNext)
                    : (!string.IsNullOrWhiteSpace(scaffoldNext) ? (openHint + " " + scaffoldNext) : openHint);
                if (menuPublicationDeferred)
                    nextAfterApply += " Menu publication is deferred until configuration is complete. "
                        + "Create a separate business Iteration DataSet (omit dataSetId), finish configuration, "
                        + "then call workflow_validate and workflow_publish_to_main_menu. "
                        + "Do not create or edit the menu Search/View/DataSet yourself.";

                var result = new
                {
                    applied = true,
                    planRef = row.PlanRef,
                    workflowTransactionId = tid,
                    stepsTotal = real.Steps.Count,
                    steps = real.Steps.Take(MaxModelSteps).Select(s => new { s.Index, s.Op, summary =
                        menuPublicationDeferred && string.Equals(s.Op, "publish_to_menu", StringComparison.OrdinalIgnoreCase)
                            ? "Deferred: publish through workflow_publish_to_main_menu after configuration is complete."
                            : Trunc(s.Summary, MaxSummaryChars) }).ToList(),
                    menuPublicationDeferred,
                    createdWorkflow = creating,
                    createdCommandIds = created.Where(kv => kv.Key != CreatedWorkflowKey && !IsProgressAuxKey(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value),
                    createdParameterFieldIds = created.Where(kv => kv.Key.StartsWith(WorkflowChangeApplier.ParamKeyPrefix, StringComparison.OrdinalIgnoreCase)).ToDictionary(kv => kv.Key.Substring(WorkflowChangeApplier.ParamKeyPrefix.Length), kv => kv.Value),
                    parametersChanged = paramsWritten,
                    removedParameterFieldIds = real.RemovedParamIds,
                    removedCommandIds = real.RemovedCommandIds,
                    newRevision = WorkflowRevision.Compute(backCommands),
                    validation = Counts(issues),
                    issues = issues.Where(i => i.Severity != "info").Take(MaxPreviewIssues)
                        .Select(i => new { i.Severity, i.Code, i.CommandId, message = Trunc(i.Message, 160) }).ToList(),
                    treeNodeCount = tree.NodeCount,
                    orphanCommandIds = tree.OrphanCommandIds,
                    structurallyValid = !issues.Any(i => i.Severity == "error"),
                    agentPlanContinue = listLoopPlan ?? scaffoldAdvance,
                    NextStep = nextAfterApply
                };
                var resultJson = JsonConvert.SerializeObject(result);
                AgentConfigPlanStore.SaveProgress(row.PlanRef, ds, ConfigPlanStatus.Applied, JsonConvert.SerializeObject(created), resultJson, markApplied: true);
                if (ShouldContinueWorkflowAfterScaffold(scaffoldAdvance, backCommands))
                {
                    // The shell turn's tool inventory is deliberately restricted. Resume fill in a new turn.
                    try
                    {
                        var onStep = AgentHitlBridge.Resolve(context.ChatSessionKey)?.OnStep;
                        if (onStep != null)
                        {
                            await onStep(new AgentStepEvent
                            {
                                Type = "workflow_scaffold_ready", ToolName = "workflow_apply_configuration_plan",
                                Description = "Task skeleton saved. Continue configuring the remaining tasks.",
                                Details = tid.ToString(), IsSuccess = true
                            }).ConfigureAwait(false);
                            // The client queues the fill turn with the full tool inventory.
                            if (BackgroundAgentExecution.Current == null) AgentHitlBridge.RequestEndTurn(context.ChatSessionKey);
                        }
                    }
                    catch { /* A host notification must not undo an applied plan. */ }
                }
                return ApiIntegrationConfigBL.Ok(result);
            }
            catch (Exception ex)
            {
                if (row != null)
                    return Finish(row, ds, wrote, ParseCreated(row.CreatedIdsJson), ConfigPlanStatus.Failed, ConfigPlanStatus.Partial, ex.Message);
                return ApiIntegrationConfigBL.Fail(ex.Message);
            }
        }

        // ── helpers ────────────────────────────────────────────────────────────

        internal static bool ShouldDeferMenuPublication(IEnumerable<WorkflowIssue> issues, bool hasDeferredTask)
            => hasDeferredTask || issues.Any(i => i.Severity == "error" || i.Code == "ITERATION_LOOP_NOT_CONFIGURED");

        internal static bool ShouldContinueWorkflowAfterScaffold(JObject continuation, IReadOnlyList<AppProjectWorkFlowActionExDto> commands)
            => continuation != null && (continuation.Value<bool?>("workflowOwnedNext") == true
                    || string.Equals(continuation.Value<string>("nextAction"), "HandoffSpecialist", StringComparison.OrdinalIgnoreCase)
                    || (string.Equals(continuation.Value<string>("nextAction"), "EvaluateCurrent", StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(continuation.Value<string>("nextSkillKey"))))
                && continuation.Value<bool?>("agentPlanFinished") != true && continuation.Value<bool?>("specialistHandoffProposed") != true
                && commands != null && commands.Count > 1;

        internal static string ValidatePeerKeyMapOptions(JObject options)
        {
            var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "commandId", "peerCommandId", "batchLoopKeyMapToFieldId", "batchLoopKeyMapToTransFieldId", "batchLoopKeyMapToFieldName"
            };
            var unknown = options.Properties().Where(p => !allowed.Contains(p.Name)).Select(p => p.Name).ToList();
            return unknown.Count == 0 ? null : "Unsupported peerKeyMap option(s): " + string.Join(", ", unknown)
                + ". peerKeyMap only maps the KEY. Set failure handling via workflow_plan_configuration set_edge "
                + "{parent:<loop>,transaction:<child Workflow>,task:<child root>,continueOnError:true}. "
                + "Set child logging via workflow_config_one_task(workflowTransactionId=<parent Workflow>,commandId=<child root>,"
                + "optionsJson={actionAttribute:{IsLogCommandStartEnd:true,IsLogErrorDetails:true}}).";
        }

        internal static string ValidateRootDetailOptions(AppProjectWorkFlowActionExDto command, bool attachedExternal,
            string notificationMessage, JObject options)
        {
            if (command?.ActionAttribute?.IsWorkflowRootCommand != true) return null;
            const string error = "Workflow root configuration here is limited to Iteration (parent), KEY-to-input mapping (attached child) and logging. Change task structure through workflow_plan_configuration.";
            if (notificationMessage != null || options == null) return error;
            var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "actionAttribute" };
            if (attachedExternal)
                allowed.UnionWith(new[] { "batchLoopKeyMapToFieldId", "batchLoopKeyMapToTransFieldId", "batchLoopKeyMapToFieldName" });
            else allowed.UnionWith(new[] { "iteration", "isBatchCommand", "peerKeyMap" });
            foreach (var property in options.Properties())
            {
                if (!allowed.Contains(property.Name)) return error;
                if (!property.Name.Equals("actionAttribute", StringComparison.OrdinalIgnoreCase)) continue;
                if (property.Value is not JObject attributes || attributes.Properties().Any(p =>
                    !p.Name.Equals("IsLogCommandStartEnd", StringComparison.OrdinalIgnoreCase)
                    && !p.Name.Equals("IsLogErrorDetails", StringComparison.OrdinalIgnoreCase))) return error;
            }
            return null;
        }

        private sealed class Decision
        {
            public bool Approved;
            public bool Declined;
            public bool ReviseRequested;
            public string UserFeedback;
            public string Error;
        }

        /// <summary>BaseRevision of a plan that creates a Workflow (there is nothing to compare against).</summary>
        private const string NewWorkflowRevision = "new";
        /// <summary>Key in CreatedIdsJson holding the id of the Workflow created by the plan (cannot clash with add_task keys: those never start with '_').</summary>
        private const string CreatedWorkflowKey = "__workflow";
        private const int SyntheticRootId = WorkflowChangeApplier.SyntheticRootId;

        private static bool IsCreating(IReadOnlyList<WorkflowChangeOp> ops) =>
            ops != null && ops.Count > 0 && ops[0].Op == WorkflowChangeApplier.CreateWorkflowOp;

        /// <summary>Stand-in for the root command of a Workflow that does not exist yet, so the remaining operations can be previewed.</summary>
        private static AppProjectWorkFlowActionExDto SyntheticRoot(string workflowName)
        {
            var root = WorkflowDefinitionFactory.NewRootCommand(workflowName);
            root.Id = SyntheticRootId;
            return root;
        }

        /// <summary>
        /// remove_task deletes commands permanently. Refuse when another Workflow still runs one of them through an external
        /// Transaction edge, and fail closed when the check itself cannot run. Null = fine.
        /// </summary>
        private static string CheckRemovalReferences(AgentToolContext context, int workflowId, IReadOnlyCollection<int> removedCommandIds)
        {
            var ids = (removedCommandIds ?? new List<int>()).Where(i => i > 0).ToList();
            if (ids.Count == 0 || workflowId <= 0) return null;
            var refs = WorkflowUsageFinder.Find(context?.DataSourceId ?? 0, workflowId, ids, out var scanErr);
            if (refs == null)
                return "REMOVAL_UNCHECKED: " + scanErr + " Removing commands is refused until references can be checked. Use detach instead, or retry.";
            if (refs.Count == 0) return null;
            var first = refs.Take(3).Select(r => $"command {r.TargetCommandId} is run by Workflow {r.OwnerTransactionId}" +
                (string.IsNullOrWhiteSpace(r.OwnerName) ? "" : $" '{r.OwnerName}'") + $" (command {r.OwnerCommandId})");
            return $"REMOVAL_REFERENCED: {refs.Count} reference(s) from other Workflows would break: {string.Join("; ", first)}" +
                   (refs.Count > 3 ? "; ..." : "") + ". Nothing was planned. Use detach instead, or change those Workflows first (see workflow_get_where_used_by_other_workflows).";
        }

        private static int TransactionIdOf(AppTransactionExDto dto)
        {
            try { return dto?.Id == null ? 0 : Convert.ToInt32(dto.Id); } catch { return 0; }
        }

        private static int? TryJsonWorkflowId(string createdIdsJson)
        {
            var created = ParseCreated(createdIdsJson);
            return created.TryGetValue(CreatedWorkflowKey, out var id) ? id : (int?)null;
        }

        /// <summary>Returns an error text when a plan must not create this Workflow, else null. Runs at plan time and again at apply time.</summary>
        private static string CheckCanCreate(AgentToolContext context, WorkflowChangeOp op)
        {
            if (WorkflowConfigPlugin.ReadHostWorkflowId(context).HasValue)
                return "This chat is bound to an open Workflow. Creating another Workflow from here would cross scopes; ask the user to open a new chat (not tied to a Workflow) to create one.";
            return CheckTargetApplicationAndName(op.Name, op.ApplicationId);
        }

        /// <summary>Shared by create_workflow and workflow_save_as: the Application must be visible to the user, and the name must be free in it.</summary>
        private static string CheckTargetApplicationAndName(string rawName, int? applicationId)
        {
            var op = new { Name = rawName, ApplicationId = applicationId };
            var name = (op.Name ?? "").Trim();
            if (name.Length == 0) return "A name is required.";
            if (op.ApplicationId.HasValue)
            {
                // Same list the chat's application picker uses: the Workflow may only go into an Application the user can see in this tenant.
                try
                {
                    var apps = AppSaasUserApplicationPackageBL.GetSaasApplicationList(excludeChildMenu: true) ?? new List<AppMenuSimpleDto>();
                    if (!apps.Any(a => a?.Id != null && Convert.ToInt32(a.Id) == op.ApplicationId.Value))
                        return $"Application {op.ApplicationId} does not exist or is not available to you. Use list_tenant_saas_applications to pick one, or omit applicationId.";
                }
                catch (Exception ex)
                {
                    return "Could not verify that Application " + op.ApplicationId + " is available to you (" + ex.Message + "). Nothing was created.";
                }
            }
            var existing = App.BL.AppTransactionBL.RetrieveSaasApplicationWorkflowAutomationList(op.ApplicationId) ?? new List<AppTransactionDto>();
            var same = existing.FirstOrDefault(t => t != null && string.Equals((t.TransactionName ?? "").Trim(), name, StringComparison.OrdinalIgnoreCase)
                                                    && (op.ApplicationId.HasValue || t.SaasApplicationId == null));
            if (same != null)
                return $"A Workflow named '{name}' already exists{(op.ApplicationId.HasValue ? $" in Application {op.ApplicationId}" : "")} (workflowTransactionId {Convert.ToInt32(same.Id)}). " +
                       "Use that Workflow, or choose a different name. Nothing was created.";
            return null;
        }

        /// <summary>Strip JSON blobs / DTO dumps from plan step summaries for ordinary-user confirm cards.</summary>
        internal static string HumanizePlanStepSummary(string summary)
        {
            if (string.IsNullOrWhiteSpace(summary)) return "(step)";
            var s = summary.Trim();
            // Drop embedded JSON objects/arrays that make confirms unreadable.
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\{[^{}]{0,800}\}", "…");
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\[[^\[\]]{0,400}\]", "…");
            s = s.Replace("actionAttribute", "settings", StringComparison.OrdinalIgnoreCase);
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\s{2,}", " ").Trim();
            return s;
        }

        /// <summary>
        /// After the user approved a Workflow trunk agent plan, skip a second Apply card for
        /// scaffold-only ops: create_workflow, add_task placeholders (Composition / Import types),
        /// and/or attach_external (loop→existing child shell). Any other op still requires Apply confirm.
        /// </summary>
        static bool ShouldAutoApproveTrunkScaffold(AgentToolContext context, List<WorkflowChangeOp> ops)
        {
            if (ops == null || ops.Count == 0) return false;
            if (!HasApprovedWorkflowTrunkPlan(context)) return false;

            foreach (var op in ops)
            {
                if (op == null) return false;
                var name = (op.Op ?? "").Trim();
                if (string.Equals(name, WorkflowChangeApplier.CreateWorkflowOp, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.Equals(name, "attach_external", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.Equals(name, "add_param", StringComparison.OrdinalIgnoreCase)
                    && AgentPlanBL.SessionCurrentIsScaffold(context.ChatSessionKey, AgentPlanBL.WorkflowSkillKey, context.UserId, context.DataSourceId))
                    continue;
                if (string.Equals(name, "add_task", StringComparison.OrdinalIgnoreCase))
                {
                    var at = op.ActionType;
                    if (!at.HasValue) return false;
                    if (AgentPlanBL.SessionCurrentIsScaffold(context.ChatSessionKey, AgentPlanBL.WorkflowSkillKey, context.UserId, context.DataSourceId)
                        && (at == 49 || at == WorkflowContractCatalog.CallApiOperationActionType
                            || at == WorkflowContractCatalog.PromptAiLlmActionType || at == WorkflowContractCatalog.ExecuteSqlActionType)
                        && op.Sql == null && op.LlmPrompt == null && op.DataTransferSettingId == null)
                        continue;
                    if (at.Value == WorkflowContractCatalog.CompositionActionType
                        || at.Value == WorkflowContractCatalog.JsonImportActionType
                        || at.Value == WorkflowContractCatalog.ExcelImportActionType
                        || at.Value == WorkflowContractCatalog.MultiJsonImportActionType
                        || at.Value == WorkflowContractCatalog.MultiExcelImportActionType
                        || at.Value == WorkflowContractCatalog.RestApiImportActionType)
                        continue;
                    return false;
                }
                return false;
            }
            return true;
        }

        static bool HasApprovedWorkflowTrunkPlan(AgentToolContext context)
        {
            if (context == null || string.IsNullOrWhiteSpace(context.ChatSessionKey)) return false;
            var userId = context.UserId;
            var dsId = context.DataSourceId;
            if (userId <= 0 || dsId <= 0) return false;

            try
            {
                // Editor-bound key first; also try unbound list key if present in handoff history.
                var skill = AgentPlanBL.WorkflowSkillKey;
                var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                    context.ChatSessionKey.Trim(), skill, userId, dsId);
                var plan = AgentPlanBL.TryFindLatest(detail?.Messages);
                if (plan != null && AgentPlanBL.IsWorkflowTrunkPlan(plan))
                    return true;

                // Return/copy path may leave trunk on a sibling session — scan recent user messages for approve marker + plan.
                var msgs = detail?.Messages;
                if (msgs != null)
                {
                    foreach (var m in msgs)
                    {
                        if (m == null) continue;
                        var c = (m.Value<string>("content") ?? "").Trim();
                        if (c.IndexOf("approve_agent_plan", StringComparison.OrdinalIgnoreCase) >= 0
                            || c.IndexOf("Approve plan — continue in Workflow", StringComparison.OrdinalIgnoreCase) >= 0
                            || c.IndexOf("Approve plan — scaffold", StringComparison.OrdinalIgnoreCase) >= 0)
                            return true;
                    }
                }
            }
            catch
            {
                return false;
            }
            return false;
        }

        private static async Task<Decision> AskUserToApprove(AgentToolContext context, AgentConfigPlanRow row, string workflowName, WorkflowChangeResult sim, int existingWorkflowId)
        {
            var onAsk = AgentHitlBridge.Resolve(context?.ChatSessionKey)?.OnAskUser;
            if (onAsk == null)
                return new Decision { Error = "No interactive confirmation channel is available in this chat, so the plan cannot be approved. Nothing was changed." };

            var sb = new StringBuilder();
            if (existingWorkflowId > 0)
                sb.Append("## Apply Workflow plan — '").Append(workflowName).Append("'\n");
            else
                sb.Append("## Create Workflow — '").Append(workflowName).Append("'\n");
            sb.Append("Review once. Apply to save, or Revise with the lines to change.\n\n### Steps\n");
            // Plain short lines — avoid dumping raw DTO / long technical payloads into the confirm card.
            foreach (var s in sim.Steps.Take(12))
                sb.Append(s.Index).Append(". ").Append(Trunc(HumanizePlanStepSummary(s.Summary), 160)).Append('\n');
            if (sim.Steps.Count > 12) sb.Append("… and ").Append(sim.Steps.Count - 12).Append(" more step(s).\n");

            var evt = new AgentAskUserEvent
            {
                Prompt = sb.ToString(),
                Mode = "text",
                Fields = new List<AgentAskUserField>
                {
                    new AgentAskUserField
                    {
                        Name = "decision",
                        Label = "Decision",
                        Required = true,
                        Type = "radio",
                        Options = new List<LookupItemDto>
                        {
                            new LookupItemDto { Id = "apply", Display = "Apply" },
                            new LookupItemDto { Id = "revise", Display = "Revise — plan/API/Data Model is wrong (describe below)" },
                            new LookupItemDto { Id = "cancel", Display = "Cancel" }
                        }
                    },
                    new AgentAskUserField
                    {
                        Name = "note",
                        Label = "Correction / note (required for Revise)",
                        Required = false,
                        Type = "text"
                    }
                }
            };
            AgentAskUserResponse resp;
            try { resp = await onAsk(evt).ConfigureAwait(false); }
            catch (Exception ex) { return new Decision { Error = "Confirmation failed (" + ex.Message + "). Nothing was changed." }; }

            return InterpretConfirmDecision(resp);
        }

        /// <summary>
        /// Shared Apply / Revise / Cancel parsing for plan confirms (Fields.decision + optional note, or legacy SelectedIds).
        /// </summary>
        private static Decision InterpretConfirmDecision(AgentAskUserResponse resp)
        {
            if (resp == null || resp.Cancelled) return new Decision();

            string decision = null;
            if (resp.Answers != null)
            {
                foreach (var kv in resp.Answers)
                {
                    if (string.Equals(kv.Key, "decision", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(kv.Value))
                    {
                        decision = kv.Value.Trim();
                        break;
                    }
                }
            }
            if (string.IsNullOrWhiteSpace(decision) && resp.SelectedIds != null && resp.SelectedIds.Count == 1)
                decision = resp.SelectedIds[0]?.Trim();

            string note = null;
            if (resp.Answers != null)
            {
                foreach (var kv in resp.Answers)
                {
                    if (string.Equals(kv.Key, "note", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(kv.Value))
                    {
                        note = kv.Value.Trim();
                        break;
                    }
                }
            }
            if (string.IsNullOrWhiteSpace(note) && !string.IsNullOrWhiteSpace(resp.FreeText))
                note = resp.FreeText.Trim();

            if (string.Equals(decision, "apply", StringComparison.OrdinalIgnoreCase))
                return new Decision { Approved = true };
            if (string.Equals(decision, "revise", StringComparison.OrdinalIgnoreCase)
                || string.Equals(decision, "wrong", StringComparison.OrdinalIgnoreCase))
            {
                return new Decision
                {
                    Declined = true,
                    ReviseRequested = true,
                    UserFeedback = string.IsNullOrWhiteSpace(note)
                        ? "User chose Revise but left the note empty — ask what is wrong (API, Data Model, Iteration, etc.)."
                        : note
                };
            }
            if (string.Equals(decision, "cancel", StringComparison.OrdinalIgnoreCase))
                return new Decision { Declined = true };
            return new Decision();
        }

        private static AppProjectWorkFlowActionExDto BuildNewCommand(int workflowId, WorkflowChangeResult.NewTask nt)
        {
            var cmd = new AppProjectWorkFlowActionExDto
            {
                CommandTransactionId = workflowId,
                ActionGuid = Guid.NewGuid(),
                ActionFlowOrder = 1,
                Name = nt.Name,
                ActionType = nt.ActionType,
                Description = nt.Description,
                ActionAttribute = new AppActionAttributeDto
                {
                    LinkToUI = false,
                    IsLogCommandStartEnd = true,
                    IsLogErrorDetails = true,
                    ChildActionList = nt.ActionType == WorkflowContractCatalog.CompositionActionType ? new List<ChildTransactionCommandDto>() : null
                }
            };
            if (nt.ActionType == WorkflowContractCatalog.ExecuteSqlActionType) cmd.NotificationMessage = nt.Sql ?? "";
            if (nt.ActionType == WorkflowContractCatalog.PromptAiLlmActionType)
                cmd.ActionAttribute.LlmPrompt = nt.LlmPrompt;
            if (nt.ActionType == WorkflowContractCatalog.TableUpsertSqlActionType)
                cmd.ActionAttribute.TableUpsertSql = nt.TableUpsertSql;
            if (nt.ActionType == WorkflowContractCatalog.CallAiAgentActionType)
            {
                cmd.ActionAttribute ??= new AppActionAttributeDto();
                cmd.ActionAttribute.AiAgent = nt.AiAgent;
            }
            if (nt.DataTransferSettingId.HasValue) cmd.DataTransferSettingId = nt.DataTransferSettingId;
            if (nt.ActionType == WorkflowContractCatalog.RestApiImportActionType && nt.RestApiDbImportSettingId.HasValue)
            {
                cmd.ActionAttribute ??= new AppActionAttributeDto();
                cmd.ActionAttribute.RestApiDbImportSettingId = nt.RestApiDbImportSettingId;
                if (WorkflowChangeApplier.TryParseParamMappings(nt.QueryParamMappingsJson, "queryParamMappingsJson", out var qMaps, out _)
                    && qMaps != null)
                    cmd.ActionAttribute.QueryParamMappingList = qMaps;
                if (WorkflowChangeApplier.TryParseParamMappings(nt.PathParamMappingsJson, "pathParamMappingsJson", out var pMaps, out _)
                    && pMaps != null)
                    cmd.ActionAttribute.PathParamMappingList = pMaps;
            }
            if ((nt.ActionType == WorkflowContractCatalog.JsonImportActionType
                 || nt.ActionType == WorkflowContractCatalog.MultiJsonImportActionType)
                && nt.JsonImportSettingId.HasValue)
            {
                cmd.ActionAttribute ??= new AppActionAttributeDto();
                cmd.ActionAttribute.JsonImportSettingId = nt.JsonImportSettingId;
                if (!string.IsNullOrWhiteSpace(nt.FilePath))
                    cmd.ActionAttribute.FilePath = nt.FilePath.Trim();
                if (nt.ActionType == WorkflowContractCatalog.MultiJsonImportActionType)
                    cmd.ActionAttribute.IsImportMultiFilesFromOneFolder = true;
            }
            return cmd;
        }

        private static string Finish(AgentConfigPlanRow row, int ds, bool wrote, Dictionary<string, int> created,
            string statusIfNothingWritten, string statusIfWritten, string message)
        {
            var anyWritten = wrote || created.Count > 0;
            var status = anyWritten ? statusIfWritten : statusIfNothingWritten;
            var result = new
            {
                applied = false,
                status,
                error = message,
                createdCommandIds = created,
                note = anyWritten
                    ? "Some commands were already created and are kept (unreferenced until the plan completes). Nothing was rolled back. Call workflow_apply_configuration_plan again with the same planRef/planHash to resume, or rebuild the plan."
                    : "Nothing was written."
            };
            var json = JsonConvert.SerializeObject(result);
            AgentConfigPlanStore.SaveProgress(row.PlanRef, ds, status, created.Count > 0 ? JsonConvert.SerializeObject(created) : null, json);
            return ApiIntegrationConfigBL.Fail(message + (anyWritten
                ? " (partially applied: created commands " + string.Join(", ", created.Select(kv => kv.Key + "=" + kv.Value)) + "; call workflow_apply_configuration_plan again to resume)"
                : " (nothing was written)"));
        }

        private static AgentConfigPlanRow LoadOwnedPlan(AgentToolContext context, string planRef, out string error)
        {
            error = null;
            if (context == null || context.UserId <= 0) { error = "No authenticated user in this chat."; return null; }
            if (string.IsNullOrWhiteSpace(planRef)) { error = "planRef is required."; return null; }
            var row = AgentConfigPlanStore.Get(planRef, context.DataSourceId);
            if (row == null || row.ObjectKind != Kind) { error = "Plan not found."; return null; }
            if (row.UserId != context.UserId) { error = "Plan not found."; return null; } // do not reveal other users' plans
            if (!string.Equals(row.SkillKey ?? "", context.SkillKey ?? "", StringComparison.OrdinalIgnoreCase)) { error = "Plan not found."; return null; }
            return row;
        }

        /// <summary>
        /// Maps legacy plan op upsert_start_trigger (HH:mm only) onto today's local date in the server time zone.
        /// Dedicated workflow_setup_scheduler accepts full startAtLocal + timeZoneId.
        /// </summary>
        private static bool TryBuildLegacyStartTriggerJob(
            int workflowTransactionId,
            WorkflowChangeOp op,
            out WorkflowScheduleJobDto request,
            out string error)
        {
            request = null;
            error = null;
            var name = (op.Name ?? "").Trim();
            if (name.Length == 0) { error = "name is required."; return false; }

            var typeRaw = (op.ScheduleType ?? "").Trim().ToUpperInvariant();
            WorkflowScheduleType type;
            switch (typeRaw)
            {
                case "ONCE": type = WorkflowScheduleType.Once; break;
                case "MINUTE": type = WorkflowScheduleType.Minute; break;
                case "HOURLY": type = WorkflowScheduleType.Hourly; break;
                case "DAILY": type = WorkflowScheduleType.Daily; break;
                case "WEEKLY": type = WorkflowScheduleType.Weekly; break;
                case "MONTHLY": type = WorkflowScheduleType.Monthly; break;
                default:
                    error = "scheduleType must be MINUTE, HOURLY, DAILY, WEEKLY, MONTHLY or ONCE.";
                    return false;
            }

            if (!TimeSpan.TryParseExact((op.StartTime ?? "").Trim(), @"hh\:mm",
                    System.Globalization.CultureInfo.InvariantCulture, out var tod)
                && !TimeSpan.TryParse((op.StartTime ?? "").Trim(),
                    System.Globalization.CultureInfo.InvariantCulture, out tod))
            {
                error = "startTime is required as HH:mm.";
                return false;
            }

            var repeat = 1;
            if (!string.IsNullOrWhiteSpace(op.RepeatEvery)
                && (!int.TryParse(op.RepeatEvery.Trim(), out repeat) || repeat <= 0))
            {
                error = "repeatEvery must be a positive integer.";
                return false;
            }

            var startLocal = DateTime.SpecifyKind(DateTime.Today.Add(tod), DateTimeKind.Unspecified);
            // If today's wall clock already passed for ONCE/near-term, bump one day so Preview has a next occurrence.
            if (startLocal < DateTime.Now)
                startLocal = startLocal.AddDays(1);

            var weekDays = new List<DayOfWeek>();
            if (type == WorkflowScheduleType.Weekly)
                weekDays.Add(startLocal.DayOfWeek);
            var monthDays = new List<int>();
            if (type == WorkflowScheduleType.Monthly)
                monthDays.Add(Math.Clamp(startLocal.Day, 1, 31));

            request = new WorkflowScheduleJobDto
            {
                WorkflowTransactionId = workflowTransactionId,
                JobName = name,
                IsActive = true,
                Schedule = new WorkflowScheduleDefinition
                {
                    ScheduleType = type,
                    StartAtLocal = startLocal,
                    TimeZoneId = TimeZoneInfo.Local.Id,
                    RepeatEvery = repeat,
                    WeekDays = weekDays,
                    MonthDays = monthDays,
                    OverlapPolicy = WorkflowOverlapPolicy.QueueOne,
                    MisfirePolicy = WorkflowMisfirePolicy.RunOnce
                },
                RetryPolicy = WorkflowRetryPolicy.ManualOnly,
                ParameterSnapshotJson = "{}"
            };
            return true;
        }

        private static List<WorkflowIssue> IntroducedErrors(
            IList<WorkflowIssue> before,
            IList<WorkflowIssue> after,
            WorkflowChangeResult change = null)
        {
            var known = new HashSet<string>(before.Where(i => i.Severity == "error").Select(Key));
            var newImportIds = new HashSet<int>();
            if (change?.NewTasks != null)
            {
                foreach (var t in change.NewTasks)
                {
                    if (t != null && WorkflowValidator.IsLiveImportDeferredBindActionType(t.ActionType))
                        newImportIds.Add(t.TempId);
                }
            }
            return after
                .Where(i => i.Severity == "error"
                            && !known.Contains(Key(i))
                            && !WorkflowValidator.IsDeferredImportScaffoldError(i, newImportIds)
                            && !WorkflowValidator.IsDeferredTaskScaffoldError(i, change?.NewTasks))
                .ToList();
        }

        private static string Key(WorkflowIssue i) => i.Code + "#" + i.CommandId + "#" + i.OwnerTransactionId;

        private static object Counts(IList<WorkflowIssue> issues) => new
        {
            errors = issues.Count(i => i.Severity == "error"),
            warnings = issues.Count(i => i.Severity == "warning"),
            info = issues.Count(i => i.Severity == "info")
        };

        private static List<string> BuildNotices(WorkflowChangeResult change)
        {
            var n = new List<string>();
            if (change.NewTasks.Any(t => t.ConfigurationDeferred))
                n.Add("Typed task placeholders have incomplete configuration. Continue configuring API mappings, LLM skill/field tokens and SQL bindings. Validation errors remain until configured; this is not a completed/runnable Workflow.");
            if (change.RemovedCommandIds.Count > 0)
                n.Add($"{change.RemovedCommandIds.Count} command(s) will be permanently deleted ({string.Join(", ", change.RemovedCommandIds)}); other Workflows' external Transaction edges to them were checked and none exist.");
            if (change.ExternalEdgesAdded > 0)
                n.Add($"{change.ExternalEdgesAdded} external Transaction task(s) are attached. They run in a new-record context with an empty record key and do not load an existing record unless a Batch path supplies keys.");
            if (change.NewParams.Count > 0)
                n.Add($"{change.NewParams.Count} new temp parameter(s) will be created (text, no database column); they exist only while the Workflow runs and do not add a table column.");
            if (change.RemovedParamIds.Count > 0)
                n.Add($"{change.RemovedParamIds.Count} parameter(s) will be permanently deleted. References in this Workflow's own commands were checked and none exist; use in OTHER Workflows, Data Transfer / API mappings and Windows Scheduler settings is NOT checked.");
            if (change.NewTasks != null
                && change.NewTasks.Any(t => t != null
                    && WorkflowValidator.IsLiveImportDeferredBindActionType(t.ActionType)
                    && (!t.JsonImportSettingId.HasValue || t.JsonImportSettingId.Value <= 0
                        || string.IsNullOrWhiteSpace(t.FilePath))))
            {
                n.Add("Import task(s) are scaffolded without JsonImportSettingId and/or FilePath — that is OK for live-import. "
                      + "After Import Setting returns, bind with workflow_config_one_task (jsonImportSettingId / filePath); do not invent paths.");
            }
            n.Add("Applying changes the saved Workflow definition only. It does not run the Workflow.");
            return n;
        }

        /// <summary>Real ids of created COMMANDS (plan keys that are neither the workflow nor a parameter field).</summary>
        private static IEnumerable<int> CreatedCommandIdValues(Dictionary<string, int> created) =>
            created.Where(kv => !IsProgressAuxKey(kv.Key)).Select(kv => kv.Value);

        /// <summary>Progress keys that do not hold a command id: created parameters and deleted parameters.</summary>
        private static bool IsProgressAuxKey(string key) =>
            key.StartsWith(WorkflowChangeApplier.ParamKeyPrefix, StringComparison.OrdinalIgnoreCase)
            || key.StartsWith(WorkflowChangeApplier.RemovedParamKeyPrefix, StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("__menu", StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("__sched:", StringComparison.OrdinalIgnoreCase);

        private static Dictionary<string, int> ParseCreated(string json)
        {
            var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(json)) return d;
            try
            {
                var src = JsonConvert.DeserializeObject<Dictionary<string, int>>(json);
                if (src != null) foreach (var kv in src) d[kv.Key] = kv.Value;
            }
            catch { /* treat as nothing created */ }
            return d;
        }

        private static JToken TryJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try { return JToken.Parse(json); } catch { return json; }
        }

        private static string FirstErrors(APP.Framework.Validation.ValidationResult vr)
        {
            if (vr == null) return "unknown error";
            var msgs = vr.Items.Where(i => i.ItemType == APP.Framework.Validation.ValidationItemType.Error).Select(i => i.Message).Take(2).ToList();
            return msgs.Count == 0 ? "unknown error" : Trunc(string.Join("; ", msgs), 300);
        }

        private static string Trunc(string s, int max) => string.IsNullOrEmpty(s) || s.Length <= max ? s : s.Substring(0, max) + "…";
    }
}



