using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using App.BL.AIAgent.GenericAgent.ApiProvider;
using App.BL.AIAgent.GenericAgent.ConfigPlan;
using App.BL.AIAgent.GenericAgent.WorkflowConfig;
using APP.Components.Dto;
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
    /// The model can neither mark a plan as confirmed nor skip the confirmation: approval is read from the interactive
    /// ask callback inside <see cref="ApplyConfigurationPlan"/>, never from a tool argument.
    /// Writes reuse the shared platform services (CreateOneTransactionCommand / SaveOneWorkflowAutomation), the same ones the Workflow editor calls.
    /// LibraryKey: platform-workflow-config.
    /// </summary>
    public class WorkflowConfigPlanPlugin
    {
        private const string Kind = "workflow";
        private const int MaxPreviewIssues = 15;
        private const int MaxSummaryChars = 200;
        private const int MaxModelSteps = 12;

        [AgentTool("wf_plan_configuration",
            "Build a configuration PLAN for ONE Workflow (nothing is written). changesJson = JSON array of operations, max 30, applied in order. " +
            "To CREATE a new Workflow make the FIRST operation create_workflow {name,applicationId?} and omit workflowTransactionId: the new Workflow gets the " +
            "default parameters and a root Composition, and the following operations (add_task with parent omitted = root, ...) configure it in the same plan. " +
            "Tasks are referenced by command id or by the key of an earlier add_task. Operations: " +
            "create_workflow {name,applicationId?} (first op only) | attach_external {transaction,task,parent?,position?,skip?,continueOnError?,predictValue?} (run a command of ANOTHER Transaction; task = its command id) | detach_external {transaction,task,parent?} | add_task {key,name,actionType(200|42|49|50|205|44|45|43|59),parent?,position?,sql?(42),dataTransferSettingId?(required for 43/59),skip?,continueOnError?,predictValue?,description?} | " +
            "attach_task {task,parent?,position?,skip?,continueOnError?,predictValue?} (re-attach an existing/orphan command) | " +
            "detach {task,parent?} | remove_task {task} (deletes the command; must have no children) | reorder {parent?,order:[every current task]} | " +
            "set_edge {task,parent?,skip?,continueOnError?,predictValue?} | set_sql {task,sql} (type 42) | rename_task {task,name} | " +
            "remove_param {param} (deletes a temp parameter; refused while this Workflow's commands still use it) | set_binding {task,dataTransferSettingId} (bind an existing Execute Data Transfer 43 / Call API Operation 59 command to an existing Data Transfer setting) | add_param {key,name,defaultValue?,batchLogDescription?} (new temp parameter: text, no database column) | set_param {param,name?,defaultValue?,batchLogDescription?} (param = field id from wf_get_definition includeParameters=true, an add_param key, or the exact name; the formula token never changes; not available in a plan that creates the Workflow). " +
            "parent omitted = root. Returns planRef, planHash, base revision, per-step preview and the validation result AFTER the change. " +
            "Plans that would introduce validation errors are rejected. Show the preview to the user, then call wf_apply_configuration_plan.")]
        public string PlanConfiguration(
            AgentToolContext context = null,
            [AgentParam("Workflow TransactionId (configuration id). Required for an existing Workflow; OMIT when the first operation is create_workflow.")] int? workflowTransactionId = null,
            [AgentParam("JSON array of operations (see tool description).", isRequired: true)] string changesJson = null,
            [AgentParam("Optional: revision returned by wf_get_definition; the plan is rejected when the Workflow changed since.")] string expectedRevision = null)
        {
            try
            {
                if (context == null || context.UserId <= 0) return ApiIntegrationConfigBL.Fail("No authenticated user in this chat; cannot build a plan.");
                var ops = WorkflowChangeApplier.ParseOps(changesJson, out var parseErr);
                if (ops == null) return ApiIntegrationConfigBL.Fail(parseErr);

                int tid;
                string workflowName;
                List<AppProjectWorkFlowActionExDto> commands;
                string baseRevision;
                List<WorkflowParam> baseParams = null; // null = parameter ops not available (plan creates the Workflow)
                var creating = IsCreating(ops);
                if (creating)
                {
                    if (workflowTransactionId.HasValue && workflowTransactionId.Value > 0)
                        return ApiIntegrationConfigBL.Fail("Omit workflowTransactionId when the first operation is create_workflow: the plan creates a NEW Workflow.");
                    var createErr = CheckCanCreate(context, ops[0]);
                    if (createErr != null) return ApiIntegrationConfigBL.Fail(createErr);
                    tid = 0;
                    workflowName = ops[0].Name.Trim();
                    commands = new List<AppProjectWorkFlowActionExDto> { SyntheticRoot(workflowName) };
                    baseRevision = NewWorkflowRevision;
                }
                else
                {
                    if (!WorkflowConfigPlugin.TryResolveWorkflow(context, workflowTransactionId, out tid, out var dto, out var err))
                        return ApiIntegrationConfigBL.Fail(err);
                    workflowName = dto.TransactionName;
                    commands = (dto.CommandActionList ?? new List<AppProjectWorkFlowActionExDto>()).ToList();
                    baseParams = WorkflowParameterModel.From(dto);
                    baseRevision = WorkflowRevision.Compute(commands);
                    if (!string.IsNullOrWhiteSpace(expectedRevision) && !string.Equals(expectedRevision.Trim(), baseRevision, StringComparison.OrdinalIgnoreCase))
                        return ApiIntegrationConfigBL.Fail($"STALE_REVISION: the Workflow changed (current revision {baseRevision}, you had {expectedRevision.Trim()}). Call wf_get_definition again and rebuild the plan.");
                }

                var simulated = WorkflowChangeApplier.Clone(commands);
                var change = WorkflowChangeApplier.Apply(simulated, ops, new WorkflowChangeOptions { ExternalCommands = WorkflowConfigPlugin.ResolveExternalCommands, WorkflowTransactionId = tid, DataTransferSettingExists = WorkflowConfigPlugin.DataTransferSettingExists, Parameters = baseParams == null ? null : WorkflowParameterModel.Clone(baseParams) });
                if (!change.Ok) return ApiIntegrationConfigBL.Fail(change.Error);

                var removalErr = CheckRemovalReferences(context, tid, change.RemovedCommandIds);
                if (removalErr != null) return ApiIntegrationConfigBL.Fail(removalErr);

                var before = WorkflowValidator.Validate(commands, WorkflowConfigPlugin.ResolveExternalCommands);
                var after = WorkflowValidator.Validate(simulated, WorkflowConfigPlugin.ResolveExternalCommands);
                var introduced = IntroducedErrors(before, after);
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
                    NextStep = "Show the user the steps and the validation result. To execute, call wf_apply_configuration_plan with planRef and planHash: " +
                               "the platform asks the user for confirmation itself. Do not ask a separate confirmation question and never claim the plan was applied before that tool returns."
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("request_workflow_reload",
            "After wf_apply_configuration_plan succeeded (status applied or partial), ask the open Workflow editor to reload from the database " +
            "(the user may be asked to save or discard unsaved editor changes first). Only works when this chat runs inside the Workflow editor; " +
            "otherwise it returns an error you can ignore. Call it once per applied plan.")]
        public async Task<string> RequestWorkflowReload(AgentToolContext context = null)
        {
            var callbacks = AgentHitlBridge.Resolve(context?.ChatSessionKey);
            if (callbacks?.OnHostTool == null)
                return ApiIntegrationConfigBL.Fail("This tool only runs inside an open Workflow editor.");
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
        [AgentTool("wf_save_as",
            "Copy a SAVED Workflow into a NEW Workflow with a new name (same as the editor's Save As). The PLATFORM asks the user to confirm; " +
            "the source Workflow is not changed and unsaved editor changes are not copied. Refused when the name already exists in the target Application. " +
            "Returns the new workflowTransactionId. Does not run the Workflow and does not add it to a menu.")]
        public async Task<string> SaveAs(
            AgentToolContext context = null,
            [AgentParam("Source Workflow TransactionId; omitted = the Workflow open in the editor.")] int? workflowTransactionId = null,
            [AgentParam("Name of the NEW Workflow (ask the user; never invent it).", isRequired: true)] string newName = null,
            [AgentParam("Target Application id; omitted = the source Workflow's Application.")] int? applicationId = null)
        {
            try
            {
                if (context == null || context.UserId <= 0) return ApiIntegrationConfigBL.Fail("No authenticated user in this chat.");
                if (!WorkflowConfigPlugin.TryResolveWorkflow(context, workflowTransactionId, out var tid, out var dto, out var err))
                    return ApiIntegrationConfigBL.Fail(err);
                var name = (newName ?? "").Trim();
                if (name.Length == 0) return ApiIntegrationConfigBL.Fail("newName is required: ask the user for the name of the new Workflow.");
                if (name.Length > WorkflowChangeApplier.MaxNameChars) return ApiIntegrationConfigBL.Fail($"newName is longer than {WorkflowChangeApplier.MaxNameChars} characters.");
                int? targetApp = applicationId ?? (dto.SaasApplicationId.HasValue ? Convert.ToInt32(dto.SaasApplicationId) : (int?)null);
                var problem = CheckTargetApplicationAndName(name, targetApp);
                if (problem != null) return ApiIntegrationConfigBL.Fail(problem);

                var onAsk = AgentHitlBridge.Resolve(context.ChatSessionKey)?.OnAskUser;
                if (onAsk == null) return ApiIntegrationConfigBL.Fail("No interactive confirmation channel is available in this chat. Nothing was copied.");
                var evt = new AgentAskUserEvent
                {
                    Prompt = $"Save Workflow {tid} '{dto.TransactionName}' as a NEW Workflow '{name}'" +
                             (targetApp.HasValue ? $" in Application {targetApp}" : " (no Application)") +
                             "?\nThe saved definition is copied; the original is not changed.",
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

                var res = App.BL.AppApplicationImportBL.SaveAsOneWorkflowAutomation(tid, "", name, targetApp);
                if (res == null || res.ValidationResult.HasErrors || res.Object == null || TransactionIdOf(res.Object) <= 0)
                    return ApiIntegrationConfigBL.Fail("Save As failed: " + FirstErrors(res?.ValidationResult));
                return ApiIntegrationConfigBL.Ok(new
                {
                    copied = true,
                    sourceWorkflowTransactionId = tid,
                    newWorkflowTransactionId = TransactionIdOf(res.Object),
                    name,
                    applicationId = targetApp,
                    NextStep = "Tell the user the new Workflow id. Use wf_get_definition / wf_validate on it if asked. The editor stays on the original Workflow."
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }
        [AgentTool("wf_get_configuration_plan",
            "Read a configuration plan: status (planned | applying | applied | partial | failed | declined | superseded), preview steps, created ids and the stored result. Read-only.")]
        public string GetConfigurationPlan(
            AgentToolContext context = null,
            [AgentParam("planRef returned by wf_plan_configuration.", isRequired: true)] string planRef = null)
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

        [AgentTool("wf_apply_configuration_plan",
            "Execute a configuration plan built by wf_plan_configuration. The PLATFORM asks the user to approve (you cannot approve for them). " +
            "Verifies identity, plan hash and that the Workflow is unchanged, writes in order, reads back and validates. " +
            "Safe to call again after status=partial (resumes without duplicating created tasks). Returns the real command ids, the new revision and the validation result.")]
        public async Task<string> ApplyConfigurationPlan(
            AgentToolContext context = null,
            [AgentParam("planRef returned by wf_plan_configuration.", isRequired: true)] string planRef = null,
            [AgentParam("planHash returned by wf_plan_configuration (must match the stored plan).", isRequired: true)] string planHash = null)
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
                    return ApiIntegrationConfigBL.Fail("This plan is being applied right now (or an earlier apply was interrupted). Check wf_get_configuration_plan before retrying.");
                if (row.Status != ConfigPlanStatus.Planned && row.Status != ConfigPlanStatus.Partial)
                    return ApiIntegrationConfigBL.Fail($"Plan status is '{row.Status}' and cannot be applied. Build a new plan with wf_plan_configuration.");
                if (DateTime.UtcNow > row.ExpiresAt)
                    return ApiIntegrationConfigBL.Fail("The plan has expired. Re-read the Workflow and build a new plan.");

                var expectedHash = AgentConfigPlanStore.ComputeHash(row.PlanRef, row.SkillKey, row.UserId, row.ObjectKind, row.ObjectId, row.BaseRevision, row.PlanJson);
                if (!string.Equals(expectedHash, row.PlanHash, StringComparison.OrdinalIgnoreCase))
                    return ApiIntegrationConfigBL.Fail("PLAN_INTEGRITY: the stored plan does not match its hash; refusing to apply.");
                if (string.IsNullOrWhiteSpace(planHash) || !string.Equals(planHash.Trim(), row.PlanHash, StringComparison.OrdinalIgnoreCase))
                    return ApiIntegrationConfigBL.Fail("planHash does not match the plan the user was shown. Use the planHash returned by wf_plan_configuration.");

                var ops = WorkflowChangeApplier.ParseOps(row.PlanJson, out var opsErr);
                if (ops == null) return ApiIntegrationConfigBL.Fail("Stored plan is unreadable: " + opsErr);
                var created = ParseCreated(row.CreatedIdsJson);

                var creating = IsCreating(ops);
                // A plan that creates a Workflow has no base revision to compare; once the Workflow exists (resume) we load and use it.
                var needCreateWorkflow = creating && !created.ContainsKey(CreatedWorkflowKey);
                int tid;
                string workflowName;
                List<AppProjectWorkFlowActionExDto> commands;
                List<WorkflowParam> baseParams = null; // null = parameter ops not available (the plan creates the Workflow)
                if (needCreateWorkflow)
                {
                    var createErr = CheckCanCreate(context, ops[0]);
                    if (createErr != null) return ApiIntegrationConfigBL.Fail(createErr);
                    tid = 0;
                    workflowName = ops[0].Name.Trim();
                    commands = new List<AppProjectWorkFlowActionExDto> { SyntheticRoot(workflowName) };
                }
                else
                {
                    var objectId = creating ? created[CreatedWorkflowKey] : row.ObjectId;
                    if (!WorkflowConfigPlugin.TryResolveWorkflow(context, objectId, out tid, out var dto, out var wfErr))
                        return ApiIntegrationConfigBL.Fail(wfErr);
                    workflowName = dto.TransactionName;
                    commands = (dto.CommandActionList ?? new List<AppProjectWorkFlowActionExDto>()).ToList();
                    baseParams = WorkflowParameterModel.From(dto);
                    if (!creating)
                    {
                        var currentRevision = WorkflowRevision.Compute(commands, new HashSet<int>(CreatedCommandIdValues(created)));
                        if (!string.Equals(currentRevision, row.BaseRevision, StringComparison.OrdinalIgnoreCase))
                        {
                            if (row.Status == ConfigPlanStatus.Planned)
                                AgentConfigPlanStore.SaveProgress(row.PlanRef, ds, ConfigPlanStatus.Superseded, null, null);
                            return ApiIntegrationConfigBL.Fail($"CONFLICT: the Workflow changed after the plan was built (plan base {row.BaseRevision}, now {currentRevision}). Nothing was written. Re-read it with wf_get_definition and build a new plan.");
                        }
                    }
                }

                // Dry run on a clone: the real application below runs the identical code.
                var sim = WorkflowChangeApplier.Clone(commands);
                var simResult = WorkflowChangeApplier.Apply(sim, ops, new WorkflowChangeOptions { AdoptedKeyToId = created, ExternalCommands = WorkflowConfigPlugin.ResolveExternalCommands, WorkflowTransactionId = tid, DataTransferSettingExists = WorkflowConfigPlugin.DataTransferSettingExists, Parameters = baseParams == null ? null : WorkflowParameterModel.Clone(baseParams) });
                if (!simResult.Ok) return ApiIntegrationConfigBL.Fail("The plan no longer applies cleanly: " + simResult.Error);

                // Callers in other Workflows may have been added since the plan was built: check again before anything is written.
                var removalErr = CheckRemovalReferences(context, tid, simResult.RemovedCommandIds);
                if (removalErr != null) return ApiIntegrationConfigBL.Fail(removalErr);

                // ── the single whole-package confirmation (server-mediated, not a tool argument) ──
                if (!row.ConfirmedAt.HasValue)
                {
                    var decision = await AskUserToApprove(context, row, workflowName, simResult, needCreateWorkflow ? 0 : tid).ConfigureAwait(false);
                    if (decision.Error != null) return ApiIntegrationConfigBL.Fail(decision.Error);
                    if (!decision.Approved)
                    {
                        if (decision.Declined) AgentConfigPlanStore.SaveProgress(row.PlanRef, ds, ConfigPlanStatus.Declined, null, null);
                        return ApiIntegrationConfigBL.Ok(new
                        {
                            applied = false,
                            declined = decision.Declined,
                            message = decision.Declined
                                ? "The user declined the plan. Nothing was changed."
                                : "No approval was given (cancelled or timed out). Nothing was changed; the plan stays available until it expires."
                        });
                    }
                    AgentConfigPlanStore.SaveProgress(row.PlanRef, ds, row.Status, null, null, markConfirmed: true, confirmedByUserId: context.UserId);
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
                var real = WorkflowChangeApplier.Apply(freshCommands, ops, new WorkflowChangeOptions { AdoptedKeyToId = created, ExternalCommands = WorkflowConfigPlugin.ResolveExternalCommands, WorkflowTransactionId = tid, DataTransferSettingExists = WorkflowConfigPlugin.DataTransferSettingExists, Parameters = freshParams });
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

                // Phase 3: read back and validate.
                var back = App.BL.AppTransactionBL.GetHierarchyTranscationFromDatabase(tid, null);
                var backCommands = (back?.CommandActionList ?? new List<AppProjectWorkFlowActionExDto>()).ToList();
                var issues = WorkflowValidator.Validate(backCommands, WorkflowConfigPlugin.ResolveExternalCommands);
                var tree = WorkflowTreeBuilder.Build(backCommands, WorkflowConfigPlugin.ResolveExternalCommands);

                var result = new
                {
                    applied = true,
                    planRef = row.PlanRef,
                    workflowTransactionId = tid,
                    stepsTotal = real.Steps.Count,
                    steps = real.Steps.Take(MaxModelSteps).Select(s => new { s.Index, s.Op, summary = Trunc(s.Summary, MaxSummaryChars) }).ToList(),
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
                    NextStep = "Report the result honestly (counts, ids, validation). If this chat runs inside the Workflow editor, call request_workflow_reload once so the editor shows the change. Call wf_get_definition if the user wants to see the resulting tree."
                };
                var resultJson = JsonConvert.SerializeObject(result);
                AgentConfigPlanStore.SaveProgress(row.PlanRef, ds, ConfigPlanStatus.Applied, JsonConvert.SerializeObject(created), resultJson, markApplied: true);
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

        private sealed class Decision { public bool Approved; public bool Declined; public string Error; }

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
                   (refs.Count > 3 ? "; ..." : "") + ". Nothing was planned. Use detach instead, or change those Workflows first (see wf_where_used).";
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

        /// <summary>Shared by create_workflow and wf_save_as: the Application must be visible to the user, and the name must be free in it.</summary>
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

        private static async Task<Decision> AskUserToApprove(AgentToolContext context, AgentConfigPlanRow row, string workflowName, WorkflowChangeResult sim, int existingWorkflowId)
        {
            var onAsk = AgentHitlBridge.Resolve(context?.ChatSessionKey)?.OnAskUser;
            if (onAsk == null)
                return new Decision { Error = "No interactive confirmation channel is available in this chat, so the plan cannot be approved. Nothing was changed." };

            var sb = new StringBuilder();
            if (existingWorkflowId > 0) sb.Append("Apply this configuration to Workflow ").Append(existingWorkflowId).Append(" '").Append(workflowName).Append("'?\n");
            else sb.Append("Create the new Workflow '").Append(workflowName).Append("' with this configuration?\n");
            foreach (var s in sim.Steps.Take(15)) sb.Append(s.Index).Append(". ").Append(Trunc(s.Summary, 320)).Append('\n');
            if (sim.Steps.Count > 15) sb.Append("... and ").Append(sim.Steps.Count - 15).Append(" more step(s).\n");
            sb.Append("(plan ").Append(row.PlanRef).Append(", fingerprint ").Append(row.PlanHash.Substring(0, 8)).Append(")");

            var evt = new AgentAskUserEvent
            {
                Prompt = sb.ToString(),
                Mode = "single_choice",
                Ui = "button_group",
                Layout = "horizontal",
                Options = new List<LookupItemDto>
                {
                    new LookupItemDto { Id = "apply", Display = "Apply" },
                    new LookupItemDto { Id = "cancel", Display = "Cancel" }
                }
            };
            AgentAskUserResponse resp;
            try { resp = await onAsk(evt).ConfigureAwait(false); }
            catch (Exception ex) { return new Decision { Error = "Confirmation failed (" + ex.Message + "). Nothing was changed." }; }

            if (resp == null || resp.Cancelled) return new Decision();
            var selected = resp.SelectedIds ?? new List<string>();
            if (selected.Count == 1 && string.Equals(selected[0], "apply", StringComparison.OrdinalIgnoreCase)) return new Decision { Approved = true };
            if (selected.Any(s => string.Equals(s, "cancel", StringComparison.OrdinalIgnoreCase))) return new Decision { Declined = true };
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
                    IsLogCommandStartEnd = false,
                    IsLogErrorDetails = true,
                    ChildActionList = nt.ActionType == WorkflowContractCatalog.CompositionActionType ? new List<ChildTransactionCommandDto>() : null
                }
            };
            if (nt.ActionType == WorkflowContractCatalog.ExecuteSqlActionType) cmd.NotificationMessage = nt.Sql ?? "";
            if (nt.DataTransferSettingId.HasValue) cmd.DataTransferSettingId = nt.DataTransferSettingId;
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
                    ? "Some commands were already created and are kept (unreferenced until the plan completes). Nothing was rolled back. Call wf_apply_configuration_plan again with the same planRef/planHash to resume, or rebuild the plan."
                    : "Nothing was written."
            };
            var json = JsonConvert.SerializeObject(result);
            AgentConfigPlanStore.SaveProgress(row.PlanRef, ds, status, created.Count > 0 ? JsonConvert.SerializeObject(created) : null, json);
            return ApiIntegrationConfigBL.Fail(message + (anyWritten
                ? " (partially applied: created commands " + string.Join(", ", created.Select(kv => kv.Key + "=" + kv.Value)) + "; call wf_apply_configuration_plan again to resume)"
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

        private static List<WorkflowIssue> IntroducedErrors(IList<WorkflowIssue> before, IList<WorkflowIssue> after)
        {
            var known = new HashSet<string>(before.Where(i => i.Severity == "error").Select(Key));
            return after.Where(i => i.Severity == "error" && !known.Contains(Key(i))).ToList();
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
            if (change.RemovedCommandIds.Count > 0)
                n.Add($"{change.RemovedCommandIds.Count} command(s) will be permanently deleted ({string.Join(", ", change.RemovedCommandIds)}); other Workflows' external Transaction edges to them were checked and none exist.");
            if (change.ExternalEdgesAdded > 0)
                n.Add($"{change.ExternalEdgesAdded} external Transaction task(s) are attached. They run in a new-record context with an empty record key and do not load an existing record unless a Batch path supplies keys.");
            if (change.NewParams.Count > 0)
                n.Add($"{change.NewParams.Count} new temp parameter(s) will be created (text, no database column); they exist only while the Workflow runs and do not add a table column.");
            if (change.RemovedParamIds.Count > 0)
                n.Add($"{change.RemovedParamIds.Count} parameter(s) will be permanently deleted. References in this Workflow's own commands were checked and none exist; use in OTHER Workflows, Data Transfer / API mappings and Windows Scheduler settings is NOT checked.");
            n.Add("Applying changes the saved Workflow definition only. It does not run the Workflow.");
            return n;
        }

        /// <summary>Real ids of created COMMANDS (plan keys that are neither the workflow nor a parameter field).</summary>
        private static IEnumerable<int> CreatedCommandIdValues(Dictionary<string, int> created) =>
            created.Where(kv => !IsProgressAuxKey(kv.Key)).Select(kv => kv.Value);

        /// <summary>Progress keys that do not hold a command id: created parameters and deleted parameters.</summary>
        private static bool IsProgressAuxKey(string key) =>
            key.StartsWith(WorkflowChangeApplier.ParamKeyPrefix, StringComparison.OrdinalIgnoreCase)
            || key.StartsWith(WorkflowChangeApplier.RemovedParamKeyPrefix, StringComparison.OrdinalIgnoreCase);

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



