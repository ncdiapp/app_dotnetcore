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
            "create_workflow {name,applicationId?} (first op only) | attach_external {transaction,task,parent?,position?,skip?,continueOnError?,predictValue?} (run a command of ANOTHER Transaction; task = its command id) | detach_external {transaction,task,parent?} | add_task {key,name,actionType(200|42),parent?,position?,sql?(42),skip?,continueOnError?,predictValue?,description?} | " +
            "attach_task {task,parent?,position?,skip?,continueOnError?,predictValue?} (re-attach an existing/orphan command) | " +
            "detach {task,parent?} | remove_task {task} (deletes the command; must have no children) | reorder {parent?,order:[every current task]} | " +
            "set_edge {task,parent?,skip?,continueOnError?,predictValue?} | set_sql {task,sql} (type 42) | rename_task {task,name}. " +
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
                    baseRevision = WorkflowRevision.Compute(commands);
                    if (!string.IsNullOrWhiteSpace(expectedRevision) && !string.Equals(expectedRevision.Trim(), baseRevision, StringComparison.OrdinalIgnoreCase))
                        return ApiIntegrationConfigBL.Fail($"STALE_REVISION: the Workflow changed (current revision {baseRevision}, you had {expectedRevision.Trim()}). Call wf_get_definition again and rebuild the plan.");
                }

                var simulated = WorkflowChangeApplier.Clone(commands);
                var change = WorkflowChangeApplier.Apply(simulated, ops, new WorkflowChangeOptions { ExternalCommands = WorkflowConfigPlugin.ResolveExternalCommands, WorkflowTransactionId = tid });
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
                    if (!creating)
                    {
                        var currentRevision = WorkflowRevision.Compute(commands, new HashSet<int>(created.Values));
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
                var simResult = WorkflowChangeApplier.Apply(sim, ops, new WorkflowChangeOptions { AdoptedKeyToId = created, ExternalCommands = WorkflowConfigPlugin.ResolveExternalCommands, WorkflowTransactionId = tid });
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

                // Phase 2: re-load (now including the created commands), apply the same operations, save once.
                var fresh = App.BL.AppTransactionBL.GetHierarchyTranscationFromDatabase(tid, null);
                if (fresh == null) return Finish(row, ds, wrote, created, ConfigPlanStatus.Failed, ConfigPlanStatus.Partial, "Could not reload the Workflow.");
                var freshCommands = fresh.CommandActionList ?? new List<AppProjectWorkFlowActionExDto>();
                var real = WorkflowChangeApplier.Apply(freshCommands, ops, new WorkflowChangeOptions { AdoptedKeyToId = created, ExternalCommands = WorkflowConfigPlugin.ResolveExternalCommands, WorkflowTransactionId = tid });
                if (!real.Ok) return Finish(row, ds, wrote, created, ConfigPlanStatus.Failed, ConfigPlanStatus.Partial, "Applying the operations failed: " + real.Error);

                // A plan that only creates the Workflow has nothing left to save (the factory already saved it).
                if (!(creating && ops.Count == 1))
                {
                    var save = AppTransactionCommandBL.SaveOneWorkflowAutomation(fresh);
                    if (save == null || save.ValidationResult.HasErrors)
                        return Finish(row, ds, wrote, created, ConfigPlanStatus.Failed, ConfigPlanStatus.Partial, "Saving the Workflow failed: " + FirstErrors(save?.ValidationResult));
                    wrote = true;
                }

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
                    createdCommandIds = created.Where(kv => kv.Key != CreatedWorkflowKey).ToDictionary(kv => kv.Key, kv => kv.Value),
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
            var name = (op.Name ?? "").Trim();
            if (name.Length == 0) return "create_workflow needs a name.";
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
            n.Add("Applying changes the saved Workflow definition only. It does not run the Workflow.");
            return n;
        }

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



