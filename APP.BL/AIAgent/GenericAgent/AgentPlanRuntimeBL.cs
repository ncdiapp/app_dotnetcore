using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using APP.Components.EntityDto;
using APP.Framework.Plugin;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent
{
    /// <summary>
    /// Runtime orchestrator for the AI Agent plan tree:
    /// advance Current, resolve next action (Finish / Handoff / ContinueInPlace),
    /// emit+persist plan, and optionally auto-propose Specialist Hand off.
    /// Plan model / templates stay in <see cref="AgentPlanBL"/>; gates stay in handoff plugins.
    /// </summary>
    /// <summary>Same assembly as plan model; keep internal until AgentPlan is published as a public contract.</summary>
    internal static class AgentPlanRuntimeBL
    {
        public enum NextActionKind
        {
            Finish = 0,
            HandoffSpecialist = 1,
            ContinueInPlace = 2,
            NoPlan = 3
        }

        public sealed class NextAction
        {
            public NextActionKind Kind { get; set; }
            public string SkillKey { get; set; }
            public string StepTitle { get; set; }
            public string OwnerName { get; set; }
            public string StepDetail { get; set; }
            public AgentPlan Plan { get; set; }
        }

        /// <summary>Pure resolve: what should the trunk do at Current after the pointer is already advanced.</summary>
        public static NextAction ResolveNextAction(AgentPlan plan)
        {
            if (plan == null)
            {
                return new NextAction { Kind = NextActionKind.NoPlan };
            }

            if (AgentPlanBL.IsPlanCompleteOrFinish(plan))
            {
                return new NextAction { Kind = NextActionKind.Finish, Plan = plan };
            }

            if (AgentPlanBL.TryGetOutgoingSpecialist(plan, out var skill, out var step))
            {
                return new NextAction
                {
                    Kind = NextActionKind.HandoffSpecialist,
                    SkillKey = skill,
                    StepTitle = string.IsNullOrWhiteSpace(step?.Title) ? skill : step.Title.Trim(),
                    OwnerName = string.IsNullOrWhiteSpace(step?.OwnerName) ? skill : step.OwnerName.Trim(),
                    StepDetail = (step?.Detail ?? "").Trim(),
                    Plan = plan
                };
            }

            var cur = AgentPlanBL.GetCurrentStep(plan);
            return new NextAction
            {
                Kind = NextActionKind.ContinueInPlace,
                StepTitle = cur?.Title,
                OwnerName = cur?.OwnerName,
                StepDetail = cur?.Detail,
                SkillKey = cur?.OwnerSkillKey,
                Plan = plan
            };
        }

        /// <summary>Advance plan after a Specialist Return (Import / App Builder / …).</summary>
        public static AgentPlan AdvanceAfterBranchReturn(AgentPlan plan, string completedBranchSkillKey) =>
            AgentPlanBL.AdvanceAfterBranchReturn(plan, completedBranchSkillKey);

        /// <summary>
        /// After Import bind + FilePath: advance past Bind, persist/emit, then auto-propose Hand off
        /// when Current is a Specialist — otherwise Finish or ContinueInPlace (plan-driven).
        /// </summary>
        public static async Task<JObject> AdvanceAfterImportBoundAsync(
            AgentToolContext context,
            int workflowTransactionId)
        {
            if (context == null || string.IsNullOrWhiteSpace(context.ChatSessionKey) || context.UserId <= 0)
                return null;

            try
            {
                var skill = string.IsNullOrWhiteSpace(context.SkillKey)
                    ? AgentPlanBL.WorkflowSkillKey
                    : context.SkillKey.Trim();
                var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                    context.ChatSessionKey.Trim(), skill, context.UserId, context.DataSourceId);
                var plan = AgentPlanBL.TryFindLatest(detail?.Messages);
                if (plan == null)
                {
                    return new JObject
                    {
                        ["agentPlanAdvanced"] = false,
                        ["agentPlanFinished"] = false,
                        ["specialistHandoffProposed"] = false,
                        ["nextAction"] = NextActionKind.NoPlan.ToString(),
                        ["note"] = "No agent plan in session — bind done. Follow the user's remaining goals "
                                   + "(finish, another Specialist, schedule, more Workflow tasks). "
                                   + "Do NOT invent App Builder / Forms unless the user or plan asks."
                    };
                }

                // Existing fully-bound Workflow must not mark Scaffold Done / skip create_workflow.
                if (AgentPlanBL.IsCurrentStepScaffold(plan))
                {
                    return new JObject
                    {
                        ["agentPlanAdvanced"] = false,
                        ["agentPlanFinished"] = false,
                        ["specialistHandoffProposed"] = false,
                        ["workflowOwnedNext"] = true,
                        ["nextAction"] = NextActionKind.ContinueInPlace.ToString(),
                        ["currentStepIndex"] = plan.CurrentStepIndex,
                        ["note"] = "Agent-plan Current is still Create Automation + placeholder tasks. "
                                   + "Do NOT treat an existing Workflow as shell-done. "
                                   + "Call workflow_plan_configuration (create_workflow + add_task placeholders) first."
                    };
                }

                var advanced = AgentPlanBL.AdvancePastBindFilePathStep(plan);
                await EmitAndPersistAsync(
                    context,
                    skill,
                    advanced,
                    "Agent plan updated after Import bind + FilePath"
                    + (workflowTransactionId > 0 ? (" on Workflow " + workflowTransactionId) : "")
                    + ". Decide next from evidence (plan-driven) — do not assume API Hand off.")
                    .ConfigureAwait(false);

                // LLM-driven: do NOT auto Hand off Current owner (Reuse Import Setting often
                // already implies parent API — model must call agent_plan_advance or hand off).
                return await ApplyNextActionAsync(
                    context,
                    advanced,
                    workflowTransactionId,
                    reasonPrefix: "Bind + FilePath (+ menu) done on Workflow " + workflowTransactionId,
                    autoProposeHandoff: false)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return new JObject
                {
                    ["error"] = ex.Message,
                    ["agentPlanFinished"] = false,
                    ["specialistHandoffProposed"] = false
                };
            }
        }

        /// <summary>
        /// Given an already-advanced plan, resolve next action and optionally propose Specialist Hand off.
        /// When <paramref name="autoProposeHandoff"/> is false, returns an EvaluateCurrent note so the
        /// LLM can call <c>agent_plan_advance</c> (evidence already satisfied) or propose Hand off itself.
        /// </summary>
        public static async Task<JObject> ApplyNextActionAsync(
            AgentToolContext context,
            AgentPlan advanced,
            int workflowTransactionId = 0,
            string reasonPrefix = null,
            bool autoProposeHandoff = true)
        {
            var next = ResolveNextAction(advanced);
            if (next.Kind == NextActionKind.Finish || next.Kind == NextActionKind.NoPlan)
            {
                return new JObject
                {
                    ["agentPlanAdvanced"] = true,
                    ["agentPlanFinished"] = next.Kind == NextActionKind.Finish,
                    ["specialistHandoffProposed"] = false,
                    ["nextAction"] = next.Kind.ToString(),
                    ["currentStepIndex"] = advanced?.CurrentStepIndex,
                    ["note"] = next.Kind == NextActionKind.Finish
                        ? "Remaining agent plan is Done — summarize and finish unless the user asks for more."
                        : AgentPlanBL.FormatPlanDrivenNextHint(advanced)
                };
            }

            if (next.Kind == NextActionKind.HandoffSpecialist
                && !string.IsNullOrWhiteSpace(next.SkillKey)
                && context != null)
            {
                // Evidence on the Workflow: REST Import tasks already bound → API Specialist often
                // unnecessary (Reuse Import Setting carries parent API). Let the LLM advance/skip.
                if (IsApiProviderSkill(next.SkillKey)
                    && WorkflowRestImportsAlreadyBound(workflowTransactionId, context))
                {
                    return EvaluateCurrentResult(
                        advanced,
                        next,
                        reasonPrefix,
                        "Import-type REST tasks already have Import Setting ids bound. "
                        + "Parent APIs are usually already configured on those settings. "
                        + "If THIS chat evidence shows the user Reused existing Import Settings (or API is otherwise done), "
                        + "call agent_plan_advance(reason=…) to skip API Provider — do NOT Hand off app-api-configurator. "
                        + "Only propose_specialist_handoff(app-api-configurator) if a NEW/changed API is still required.");
                }

                if (!autoProposeHandoff)
                {
                    return EvaluateCurrentResult(
                        advanced,
                        next,
                        reasonPrefix,
                        "Current owner is " + next.SkillKey + " ('" + Trunc(next.StepTitle, 100) + "'). "
                        + "Decide from THIS chat evidence: if already satisfied (e.g. user Reused Import Setting "
                        + "with parent API), call agent_plan_advance(reason=…). "
                        + "Only propose_specialist_handoff(targetSkillKey=" + next.SkillKey
                        + ") if that Specialist work is still missing. Do NOT re-Approve the trunk plan.");
                }

                var prefix = string.IsNullOrWhiteSpace(reasonPrefix)
                    ? "Agent-plan Current step is ready"
                    : reasonPrefix.Trim();
                var seed = (workflowTransactionId > 0
                               ? ("Workflow Transaction ID " + workflowTransactionId + "; ")
                               : "")
                           + "agent-plan step: " + next.StepTitle
                           + (string.IsNullOrWhiteSpace(next.StepDetail) ? "" : (" — " + Trunc(next.StepDetail, 240)))
                           + "; returnToCaller when this branch is done.";
                var handoffRaw = await SpecialistHandoffPlugin.ProposeSpecialistHandoff(
                    next.SkillKey,
                    prefix + ". Agent-plan Current step is '" + next.StepTitle + "' — hand off " + next.OwnerName + ".",
                    seedGoal: seed,
                    returnToCaller: false,
                    context: context).ConfigureAwait(false);

                var proposed = !string.IsNullOrWhiteSpace(handoffRaw)
                    && handoffRaw.IndexOf("\"proposed\":true", StringComparison.OrdinalIgnoreCase) >= 0
                    && handoffRaw.IndexOf("\"ok\":false", StringComparison.OrdinalIgnoreCase) < 0;

                return new JObject
                {
                    ["agentPlanAdvanced"] = true,
                    ["agentPlanFinished"] = false,
                    ["specialistHandoffProposed"] = proposed,
                    ["nextAction"] = NextActionKind.HandoffSpecialist.ToString(),
                    ["nextSkillKey"] = next.SkillKey,
                    ["nextStepTitle"] = next.StepTitle,
                    ["currentStepIndex"] = advanced?.CurrentStepIndex,
                    ["currentSubStepIndex"] = advanced?.CurrentSubStepIndex,
                    ["currentPointer"] = AgentPlanBL.FormatCurrentPointer(advanced),
                    ["handoffResult"] = proposed ? "proposed" : Trunc(handoffRaw, 300)
                };
            }

            return new JObject
            {
                ["agentPlanAdvanced"] = true,
                ["agentPlanFinished"] = false,
                ["specialistHandoffProposed"] = false,
                ["workflowOwnedNext"] = true,
                ["nextAction"] = NextActionKind.ContinueInPlace.ToString(),
                ["nextStepTitle"] = next.StepTitle,
                ["currentStepIndex"] = advanced?.CurrentStepIndex,
                ["currentSubStepIndex"] = advanced?.CurrentSubStepIndex,
                ["currentPointer"] = AgentPlanBL.FormatCurrentPointer(advanced),
                ["note"] = "Next agent-plan step is Workflow-owned — continue it in this chat "
                           + "(e.g. schedule, more tasks, validate). Do not invent a Specialist."
            };
        }

        static JObject EvaluateCurrentResult(
            AgentPlan advanced,
            NextAction next,
            string reasonPrefix,
            string note)
        {
            var prefix = string.IsNullOrWhiteSpace(reasonPrefix) ? "" : (reasonPrefix.Trim() + ". ");
            return new JObject
            {
                ["agentPlanAdvanced"] = true,
                ["agentPlanFinished"] = false,
                ["specialistHandoffProposed"] = false,
                ["llmDecideNext"] = true,
                ["nextAction"] = "EvaluateCurrent",
                ["nextSkillKey"] = next?.SkillKey,
                ["nextStepTitle"] = next?.StepTitle,
                ["currentStepIndex"] = advanced?.CurrentStepIndex,
                ["currentSubStepIndex"] = advanced?.CurrentSubStepIndex,
                ["currentPointer"] = AgentPlanBL.FormatCurrentPointer(advanced),
                ["note"] = prefix + (note ?? "").Trim()
            };
        }

        static bool IsApiProviderSkill(string skillKey)
        {
            var key = (skillKey ?? "").Trim();
            if (string.IsNullOrWhiteSpace(key)) return false;
            return ApiProviderConfigConstants.IsApiProviderConfigKey(key);
        }

        /// <summary>
        /// True when every REST API Import task (71) on the Workflow already has a setting id bound.
        /// </summary>
        public static bool WorkflowRestImportsAlreadyBound(int workflowTransactionId, AgentToolContext context = null)
        {
            try
            {
                var tid = workflowTransactionId;
                if (tid <= 0 && context != null)
                    Plugins.WorkflowConfigPlugin.TryResolveWorkflow(context, null, out tid, out _, out _);
                if (tid <= 0) return false;

                var dto = App.BL.AppTransactionBL.GetHierarchyTranscationFromDatabase(tid, null);
                var commands = dto?.CommandActionList;
                if (commands == null || commands.Count == 0) return false;

                var anyRest = false;
                foreach (var c in commands)
                {
                    if (c == null) continue;
                    if (c.ActionType != WorkflowConfig.WorkflowContractCatalog.RestApiImportActionType)
                        continue;
                    anyRest = true;
                    var id = c.ActionAttribute?.RestApiDbImportSettingId;
                    if (!id.HasValue || id.Value <= 0) return false;
                }
                return anyRest;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// True when Workflow still has Import work after an Import Setting Return:
        /// unbound 71/66/76 setting ids, JSON/Excel FilePath missing, or list→loop incomplete.
        /// Used to prevent "plan Done" short-circuit that kills the trunk mid-bind.
        /// </summary>
        public static bool WorkflowImportBindStillNeeded(int workflowTransactionId, AgentToolContext context = null)
        {
            try
            {
                var tid = workflowTransactionId;
                if (tid <= 0 && context != null)
                    Plugins.WorkflowConfigPlugin.TryResolveWorkflow(context, null, out tid, out _, out _);
                if (tid <= 0) return false;

                var dto = App.BL.AppTransactionBL.GetHierarchyTranscationFromDatabase(tid, null);
                var commands = dto?.CommandActionList;
                if (commands == null || commands.Count == 0) return false;

                foreach (var c in commands)
                {
                    if (c == null) continue;
                    var at = c.ActionType;
                    var isRest = at == WorkflowConfig.WorkflowContractCatalog.RestApiImportActionType;
                    var isJson = at == WorkflowConfig.WorkflowContractCatalog.JsonImportActionType
                        || at == WorkflowConfig.WorkflowContractCatalog.MultiJsonImportActionType;
                    var isExcel = at == WorkflowConfig.WorkflowContractCatalog.ExcelImportActionType
                        || at == WorkflowConfig.WorkflowContractCatalog.MultiExcelImportActionType;
                    if (!isRest && !isJson && !isExcel) continue;

                    var attr = c.ActionAttribute;
                    if (isRest)
                    {
                        var id = attr?.RestApiDbImportSettingId;
                        if (!id.HasValue || id.Value <= 0) return true;
                        continue;
                    }

                    var settingId = isJson ? attr?.JsonImportSettingId : attr?.ExcelImportSettingId;
                    if (!settingId.HasValue || settingId.Value <= 0) return true;
                    var filePath = (attr?.FilePath ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(filePath)
                        || string.Equals(filePath, "pending", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(filePath, "placeholder", StringComparison.OrdinalIgnoreCase))
                        return true;
                }

                return WorkflowListLoopStillIncomplete(tid, context, commands);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// True when list Import is already bound but a loop Composition still has IsBatchCommand off —
        /// Workflow must configure Iteration before Hand off Import Setting for the detail child.
        /// </summary>
        public static bool WorkflowNeedsIterationBeforeDetailImport(
            int workflowTransactionId,
            AgentToolContext context = null)
        {
            try
            {
                var tid = workflowTransactionId;
                if (tid <= 0 && context != null)
                    Plugins.WorkflowConfigPlugin.TryResolveWorkflow(context, null, out tid, out _, out _);
                if (tid <= 0) return false;

                var dto = App.BL.AppTransactionBL.GetHierarchyTranscationFromDatabase(tid, null);
                var cmds = dto?.CommandActionList;
                if (cmds == null || cmds.Count == 0) return false;

                var loopNotReady = cmds.Any(c =>
                {
                    if (c == null) return false;
                    if (c.ActionType != WorkflowConfig.WorkflowContractCatalog.CompositionActionType)
                        return false;
                    if (c.ActionAttribute?.IsWorkflowRootCommand == true) return false;
                    if (c.ActionAttribute?.IsBatchCommand == true) return false;
                    var name = (c.Name ?? "").Trim();
                    var looksLoop = name.IndexOf("loop", StringComparison.OrdinalIgnoreCase) >= 0
                                    || name.IndexOf("iterat", StringComparison.OrdinalIgnoreCase) >= 0
                                    || name.IndexOf("batch", StringComparison.OrdinalIgnoreCase) >= 0;
                    // Also treat non-root Composition with Import-type children as a loop shell
                    // (name may omit "Loop"/"Iteration" but detail Import still sits under it).
                    if (!looksLoop && !CompositionHasImportChild(cmds, c))
                        return false;
                    return true;
                });
                if (!loopNotReady) return false;

                // At least one Import already bound (list) → next is Iteration, not another Import Hand off.
                foreach (var c in cmds)
                {
                    if (c == null) continue;
                    var at = c.ActionType;
                    if (at == WorkflowConfig.WorkflowContractCatalog.RestApiImportActionType)
                    {
                        var id = c.ActionAttribute?.RestApiDbImportSettingId;
                        if (id.HasValue && id.Value > 0) return true;
                    }
                    else if (at == WorkflowConfig.WorkflowContractCatalog.JsonImportActionType
                             || at == WorkflowConfig.WorkflowContractCatalog.MultiJsonImportActionType)
                    {
                        var id = c.ActionAttribute?.JsonImportSettingId;
                        if (id.HasValue && id.Value > 0) return true;
                    }
                    else if (at == WorkflowConfig.WorkflowContractCatalog.ExcelImportActionType
                             || at == WorkflowConfig.WorkflowContractCatalog.MultiExcelImportActionType)
                    {
                        var id = c.ActionAttribute?.ExcelImportSettingId;
                        if (id.HasValue && id.Value > 0) return true;
                    }
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        static bool CompositionHasImportChild(
            IReadOnlyList<APP.Components.EntityDto.AppProjectWorkFlowActionExDto> cmds,
            APP.Components.EntityDto.AppProjectWorkFlowActionExDto composition)
        {
            if (cmds == null || composition == null) return false;
            var edges = composition.ActionAttribute?.ChildActionList;
            if (edges == null || edges.Count == 0) return false;

            var byId = new Dictionary<int, APP.Components.EntityDto.AppProjectWorkFlowActionExDto>();
            foreach (var c in cmds)
            {
                if (c == null) continue;
                int id;
                try { id = Convert.ToInt32(c.Id); }
                catch { continue; }
                if (id <= 0 || byId.ContainsKey(id)) continue;
                byId[id] = c;
            }

            foreach (var edge in edges)
            {
                if (edge == null || edge.ExternalTransactionId.HasValue) continue;
                if (!edge.CommandId.HasValue || edge.CommandId.Value <= 0) continue;
                if (!byId.TryGetValue(edge.CommandId.Value, out var child) || child == null) continue;
                var at = child.ActionType;
                if (at == WorkflowConfig.WorkflowContractCatalog.RestApiImportActionType
                    || at == WorkflowConfig.WorkflowContractCatalog.JsonImportActionType
                    || at == WorkflowConfig.WorkflowContractCatalog.MultiJsonImportActionType
                    || at == WorkflowConfig.WorkflowContractCatalog.ExcelImportActionType
                    || at == WorkflowConfig.WorkflowContractCatalog.MultiExcelImportActionType)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// List→loop→detail shell incomplete: loop Composition without IsBatchCommand,
        /// unbound detail under a loop-named parent, or detail missing Iteration KEY map.
        /// </summary>
        public static bool WorkflowListLoopStillIncomplete(
            int workflowTransactionId,
            AgentToolContext context = null,
            IReadOnlyList<APP.Components.EntityDto.AppProjectWorkFlowActionExDto> commands = null)
        {
            try
            {
                var cmds = commands;
                if (cmds == null || cmds.Count == 0)
                {
                    var tid = workflowTransactionId;
                    if (tid <= 0 && context != null)
                        Plugins.WorkflowConfigPlugin.TryResolveWorkflow(context, null, out tid, out _, out _);
                    if (tid <= 0) return false;
                    var dto = App.BL.AppTransactionBL.GetHierarchyTranscationFromDatabase(tid, null);
                    cmds = dto?.CommandActionList;
                }
                if (cmds == null || cmds.Count == 0) return false;

                var loopLike = cmds.Where(c =>
                {
                    if (c == null) return false;
                    if (c.ActionType != WorkflowConfig.WorkflowContractCatalog.CompositionActionType)
                        return false;
                    if (c.ActionAttribute?.IsWorkflowRootCommand == true) return false;
                    var name = (c.Name ?? "").Trim();
                    return name.IndexOf("loop", StringComparison.OrdinalIgnoreCase) >= 0
                           || name.IndexOf("iterat", StringComparison.OrdinalIgnoreCase) >= 0
                           || name.IndexOf("batch", StringComparison.OrdinalIgnoreCase) >= 0;
                }).ToList();
                if (loopLike.Count == 0) return false;

                foreach (var loop in loopLike)
                {
                    if (loop.ActionAttribute?.IsBatchCommand != true)
                        return true; // loop shell present but Iteration Main Loop not enabled
                }

                var type71 = cmds.Where(c =>
                    c != null
                    && c.ActionType == WorkflowConfig.WorkflowContractCatalog.RestApiImportActionType)
                    .ToList();
                if (type71.Count < 2) return false; // single-import Workflow — not list→loop

                var insideLoopBound = type71
                    .Where(c => c.ActionAttribute?.RestApiDbImportSettingId > 0
                                && WorkflowConfig.WorkflowValidator.IsUnderIterationMainLoop(
                                    cmds, Convert.ToInt32(c.Id)))
                    .ToList();
                var insideLoopAny = type71
                    .Where(c => WorkflowConfig.WorkflowValidator.IsUnderIterationMainLoop(
                        cmds, Convert.ToInt32(c.Id)))
                    .ToList();

                // Child Import under Iteration exists but unbound, or KEY map missing.
                if (insideLoopAny.Count > 0 && insideLoopBound.Count == 0)
                    return true;
                if (insideLoopBound.Count > 0
                    && !insideLoopBound.Any(WorkflowConfig.WorkflowValidator.UsesIterationKeyParam))
                    return true;

                // Loop enabled but no child Import under it yet (tree incomplete).
                if (insideLoopAny.Count == 0 && type71.Count >= 2)
                    return true;

                return false;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// After Import Setting Return: if pointer landed on Done/finish but bind work remains,
        /// pull Current back onto the last Workflow-owned work step so Plan Rail + continue stay alive.
        /// </summary>
        public static AgentPlan ClampImportReturnAwayFromPrematureDone(AgentPlan plan, bool bindStillNeeded)
        {
            if (plan?.Steps == null || plan.Steps.Count == 0 || !bindStillNeeded)
                return plan;
            if (!AgentPlanBL.IsPlanCompleteOrFinish(plan))
                return plan;

            var lastWork = -1;
            for (var i = 0; i < plan.Steps.Count; i++)
            {
                var s = plan.Steps[i];
                if (s == null) continue;
                if (string.Equals(s.Kind, "finish", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.IsNullOrWhiteSpace(s.OwnerSkillKey)
                    && ((s.Title ?? "").IndexOf("Done", StringComparison.OrdinalIgnoreCase) >= 0
                        || string.Equals(s.Kind, "done", StringComparison.OrdinalIgnoreCase)))
                    continue;
                lastWork = i;
            }
            if (lastWork < 0) return plan;
            if (Math.Max(0, plan.CurrentStepIndex) <= lastWork) return plan;
            var clone = AgentPlanBL.Clone(plan) ?? plan;
            clone.CurrentStepIndex = lastWork;
            AgentPlanBL.ResetSubStepForCurrent(clone);
            return clone;
        }

        /// <summary>Emit agent_plan step event + persist assistant message with agentPlan JSON.</summary>
        public static async Task EmitAndPersistAsync(
            AgentToolContext context,
            string skillKey,
            AgentPlan plan,
            string content)
        {
            if (plan == null || context == null || string.IsNullOrWhiteSpace(context.ChatSessionKey))
                return;

            var skill = string.IsNullOrWhiteSpace(skillKey)
                ? AgentPlanBL.WorkflowSkillKey
                : skillKey.Trim();

            AgentPlanBL.NormalizeSubStepsInPlace(plan);

            var callbacks = AgentHitlBridge.Resolve(context.ChatSessionKey);
            if (callbacks?.OnStep != null)
            {
                try
                {
                    await callbacks.OnStep(new AgentStepEvent
                    {
                        Type = AgentPlanBL.StepEventType,
                        ToolName = "agent_plan",
                        Description = string.IsNullOrWhiteSpace(plan.Title) ? "Agent plan" : plan.Title.Trim(),
                        Details = AgentPlanBL.ToStepEventJson(plan),
                        IsSuccess = true
                    }).ConfigureAwait(false);
                }
                catch { /* non-blocking */ }
            }

            if (context.UserId <= 0) return;
            try
            {
                AppGenericAgentSessionBL.AppendMessage(
                    context.ChatSessionKey.Trim(),
                    skill,
                    context.UserId,
                    context.DataSourceId,
                    new JObject
                    {
                        ["role"] = "assistant",
                        ["content"] = string.IsNullOrWhiteSpace(content) ? "Agent plan updated." : content.Trim(),
                        ["agentPlan"] = JObject.FromObject(plan)
                    });
            }
            catch { /* non-blocking */ }
        }

        /// <summary>
        /// Turn-start recovery: plan Current is already a Specialist (e.g. Forms / App Builder)
        /// but the Hand-off card was never shown or was lost after bind. Re-propose and return true
        /// so the engine can STOP (do not rely on the LLM to call propose_specialist_handoff).
        /// </summary>
        public static async Task<bool> TryRecoverOutgoingSpecialistHandoffAsync(AgentToolContext context)
        {
            if (context == null || string.IsNullOrWhiteSpace(context.ChatSessionKey) || context.UserId <= 0)
                return false;

            try
            {
                var skill = string.IsNullOrWhiteSpace(context.SkillKey)
                    ? AgentPlanBL.WorkflowSkillKey
                    : context.SkillKey.Trim();
                if (!string.Equals(skill, AgentPlanBL.WorkflowSkillKey, StringComparison.OrdinalIgnoreCase))
                    return false;

                var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                    context.ChatSessionKey.Trim(), skill, context.UserId, context.DataSourceId);
                var plan = AgentPlanBL.TryFindLatest(detail?.Messages);
                if (plan == null || !AgentPlanBL.TryGetOutgoingSpecialist(plan, out var nextSkill, out var step))
                    return false;

                // Still on Scaffold — never recover a leaf Hand-off; trunk must create_workflow + add_task first.
                if (AgentPlanBL.IsCurrentStepScaffold(plan))
                    return false;

                // Import Setting Current is opened by the live-import trunk itself — don't steal that turn.
                if (string.Equals(nextSkill, AgentPlanBL.ImportSkillKey, StringComparison.OrdinalIgnoreCase)
                    || ImportConfigConstants.IsImportConfigKey(nextSkill))
                    return false;

                // API Provider: never auto-recover Hand off — Reuse Import Setting often means API
                // is already done; LLM must agent_plan_advance or propose Hand off from evidence.
                if (IsApiProviderSkill(nextSkill))
                    return false;

                int tid = 0;
                AppTransactionExDto wfDto = null;
                try
                {
                    Plugins.WorkflowConfigPlugin.TryResolveWorkflow(context, null, out tid, out wfDto, out _);
                }
                catch { /* host may not have a Workflow yet */ }

                // No placeholder task tree yet — do not auto-propose API/Forms Hand-off after Approve.
                if (tid <= 0 || !SpecialistHandoffPlugin.WorkflowHasPlaceholderTaskShellForRecover(wfDto))
                    return false;

                var result = await ApplyNextActionAsync(
                    context,
                    plan,
                    tid,
                    reasonPrefix: "Plan Current is already '"
                                  + (string.IsNullOrWhiteSpace(step?.Title) ? nextSkill : step.Title.Trim())
                                  + "' — recovering Hand-off card").ConfigureAwait(false);

                return result != null && result.Value<bool?>("specialistHandoffProposed") == true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// After workflow_apply of create_workflow / placeholder add_task: advance Current past Scaffold
        /// when THIS Workflow now has a placeholder task tree. Does not run for empty/root-only trees.
        /// </summary>
        public static async Task<JObject> TryAdvancePastScaffoldAfterApplyAsync(
            AgentToolContext context,
            int workflowTransactionId,
            IReadOnlyList<AppProjectWorkFlowActionExDto> commands,
            bool createdWorkflow)
        {
            if (context == null || string.IsNullOrWhiteSpace(context.ChatSessionKey) || context.UserId <= 0)
                return null;
            if (workflowTransactionId <= 0) return null;

            try
            {
                var skill = string.IsNullOrWhiteSpace(context.SkillKey)
                    ? AgentPlanBL.WorkflowSkillKey
                    : context.SkillKey.Trim();
                var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                    context.ChatSessionKey.Trim(), skill, context.UserId, context.DataSourceId);
                var plan = AgentPlanBL.TryFindLatest(detail?.Messages);
                if (plan == null || !AgentPlanBL.IsCurrentStepScaffold(plan))
                    return null;

                var cmds = commands?.ToList() ?? new List<AppProjectWorkFlowActionExDto>();
                if (cmds.Count == 0)
                {
                    var dto = App.BL.AppTransactionBL.GetHierarchyTranscationFromDatabase(
                        workflowTransactionId, null);
                    cmds = (dto?.CommandActionList ?? new List<AppProjectWorkFlowActionExDto>()).ToList();
                }

                // Placeholder tree = Import-type task(s) and/or more than root Composition alone.
                // createdWorkflow with only root is not enough — wait until add_task lands.
                _ = createdWorkflow;
                var placeholderReady = cmds.Any(c =>
                                               c != null
                                               && (c.ActionType == WorkflowConfig.WorkflowContractCatalog.JsonImportActionType
                                                   || c.ActionType == WorkflowConfig.WorkflowContractCatalog.ExcelImportActionType
                                                   || c.ActionType == WorkflowConfig.WorkflowContractCatalog.MultiJsonImportActionType
                                                   || c.ActionType == WorkflowConfig.WorkflowContractCatalog.MultiExcelImportActionType
                                                   || c.ActionType == WorkflowConfig.WorkflowContractCatalog.RestApiImportActionType))
                                       || cmds.Count > 1;
                if (!placeholderReady)
                    return null;

                var advanced = AgentPlanBL.AdvancePastScaffoldStep(plan);
                await EmitAndPersistAsync(
                    context,
                    skill,
                    advanced,
                    "Agent plan advanced past Create Automation + placeholder tasks after Workflow "
                    + workflowTransactionId
                    + " placeholder task tree was applied. Continue the Current fill step.")
                    .ConfigureAwait(false);

                // After shell: let the LLM fill/reuse — do NOT auto Hand off API/Import.
                return await ApplyNextActionAsync(
                    context,
                    advanced,
                    workflowTransactionId,
                    reasonPrefix: "Create Automation + placeholder tasks applied on Workflow " + workflowTransactionId,
                    autoProposeHandoff: false)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return new JObject
                {
                    ["error"] = ex.Message,
                    ["agentPlanAdvanced"] = false
                };
            }
        }

        /// <summary>
        /// After Workflow writes for list→loop→detail: move Steps Current to match the real tree
        /// (so chat does not stay on "Prepare detail" when Automation is already built).
        /// </summary>
        public static async Task<JObject> ReconcileApiListLoopDetailAsync(
            AgentToolContext context,
            int workflowTransactionId,
            IReadOnlyList<AppProjectWorkFlowActionExDto> commands = null)
        {
            if (context == null || string.IsNullOrWhiteSpace(context.ChatSessionKey) || context.UserId <= 0)
                return null;

            try
            {
                var skill = string.IsNullOrWhiteSpace(context.SkillKey)
                    ? AgentPlanBL.WorkflowSkillKey
                    : context.SkillKey.Trim();
                var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                    context.ChatSessionKey.Trim(), skill, context.UserId, context.DataSourceId);
                var plan = AgentPlanBL.TryFindLatest(detail?.Messages);
                if (plan == null
                    || !string.Equals(plan.TemplateKey, AgentPlanBL.TemplateWorkflowApiListLoopDetail,
                        StringComparison.OrdinalIgnoreCase))
                    return null;

                var cmds = commands;
                if (cmds == null || cmds.Count == 0)
                {
                    if (workflowTransactionId <= 0)
                    {
                        Plugins.WorkflowConfigPlugin.TryResolveWorkflow(
                            context, null, out workflowTransactionId, out _, out _);
                    }
                    if (workflowTransactionId <= 0) return null;
                    var dto = App.BL.AppTransactionBL.GetHierarchyTranscationFromDatabase(
                        workflowTransactionId, null);
                    cmds = (dto?.CommandActionList ?? new List<AppProjectWorkFlowActionExDto>()).ToList();
                }

                var suggested = AgentPlanBL.SuggestApiListLoopDetailCurrentIndex(plan, cmds);
                if (suggested == null) return null;

                var advanced = AgentPlanBL.AdvanceToStepIndex(plan, suggested.Value);
                await EmitAndPersistAsync(
                    context,
                    skill,
                    advanced,
                    "Agent plan advanced to match Workflow list→loop→detail progress"
                    + (workflowTransactionId > 0 ? (" on Workflow " + workflowTransactionId) : "")
                    + ".").ConfigureAwait(false);

                return await ApplyNextActionAsync(
                    context,
                    advanced,
                    workflowTransactionId,
                    reasonPrefix: "List→loop→detail Workflow already matches later plan steps")
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return new JObject
                {
                    ["error"] = ex.Message,
                    ["agentPlanAdvanced"] = false
                };
            }
        }

        /// <summary>
        /// After Return (or auto-continue of a Returned-from turn): resolve plan Current and
        /// auto-propose Specialist Hand off / Finish when possible so the trunk does not stall
        /// waiting for the LLM to "remember" CONTINUE.
        /// Returns null when there is nothing to force (ContinueInPlace / NoPlan — caller injects hard rules).
        /// When non-null with specialistHandoffProposed or agentPlanFinished, the engine should STOP.
        /// </summary>
        public static async Task<JObject> TryForceContinueAfterReturnAsync(
            AgentToolContext context,
            int workflowTransactionId = 0,
            string returnedSkillKey = null)
        {
            if (context == null || string.IsNullOrWhiteSpace(context.ChatSessionKey) || context.UserId <= 0)
                return null;

            try
            {
                var skill = string.IsNullOrWhiteSpace(context.SkillKey)
                    ? AgentPlanBL.WorkflowSkillKey
                    : context.SkillKey.Trim();
                if (!string.Equals(skill, AgentPlanBL.WorkflowSkillKey, StringComparison.OrdinalIgnoreCase))
                    return null;

                var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                    context.ChatSessionKey.Trim(), skill, context.UserId, context.DataSourceId);
                var plan = AgentPlanBL.TryFindLatest(detail?.Messages);
                if (plan == null)
                {
                    return new JObject
                    {
                        ["agentPlanAdvanced"] = false,
                        ["agentPlanFinished"] = false,
                        ["specialistHandoffProposed"] = false,
                        ["workflowOwnedNext"] = true,
                        ["nextAction"] = NextActionKind.ContinueInPlace.ToString(),
                        ["note"] = "No agent plan — continue Workflow trunk from the Returned-from outcomes."
                    };
                }

                if (workflowTransactionId <= 0)
                {
                    try
                    {
                        Plugins.WorkflowConfigPlugin.TryResolveWorkflow(
                            context, null, out workflowTransactionId, out _, out _);
                    }
                    catch { /* host may not bind a Workflow yet */ }
                }

                var prefix = string.IsNullOrWhiteSpace(returnedSkillKey)
                    ? "Returned from Specialist — force plan-driven continue"
                    : ("Returned from " + returnedSkillKey.Trim() + " — force plan-driven continue");

                return await ApplyNextActionAsync(
                    context,
                    plan,
                    workflowTransactionId,
                    reasonPrefix: prefix).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return new JObject
                {
                    ["error"] = ex.Message,
                    ["agentPlanFinished"] = false,
                    ["specialistHandoffProposed"] = false,
                    ["nextAction"] = NextActionKind.ContinueInPlace.ToString()
                };
            }
        }

        /// <summary>Tool NextStep text from <see cref="AdvanceAfterImportBoundAsync"/> / <see cref="ApplyNextActionAsync"/> result.</summary>
        public static string FormatNextAfterContinue(JObject tc)
        {
            if (tc == null)
                return "Follow the remaining agent plan (plan-driven). Do not hard-wire App Builder.";

            if (tc.Value<bool?>("specialistHandoffProposed") == true)
            {
                var name = tc.Value<string>("nextStepTitle") ?? tc.Value<string>("nextSkillKey") ?? "next Specialist";
                return "REQUIRED: Hand-off card for '" + name + "' was shown — STOP and wait for Hand off. "
                       + "Do NOT invent that work here. Do NOT summarize Done without that card.";
            }

            var finished = tc.Value<bool?>("agentPlanFinished") == true
                           || tc.Value<bool?>("trunkFinished") == true;
            if (finished)
                return "Remaining agent plan is Done — briefly summarize and finish unless the user asks for more.";

            // LLM must decide: advance vs Hand off (do not treat nextSkillKey as mandatory Hand off).
            if (tc.Value<bool?>("llmDecideNext") == true
                || string.Equals(tc.Value<string>("nextAction"), "EvaluateCurrent", StringComparison.OrdinalIgnoreCase))
            {
                var noteEval = tc.Value<string>("note");
                return string.IsNullOrWhiteSpace(noteEval)
                    ? "Evaluate Current from chat evidence: agent_plan_advance if satisfied, else propose_specialist_handoff only if still needed."
                    : noteEval.Trim();
            }

            if (!string.IsNullOrWhiteSpace(tc.Value<string>("nextSkillKey"))
                && !finished)
            {
                var key = tc.Value<string>("nextSkillKey");
                return "REQUIRED NOW: propose_specialist_handoff(targetSkillKey=" + key
                       + ", returnToCaller=false) for the Current agent-plan step. STOP after the card.";
            }

            if (tc.Value<bool?>("workflowOwnedNext") == true)
            {
                var title = (tc.Value<string>("nextStepTitle") ?? "").Trim();
                if (title.IndexOf("iterat", StringComparison.OrdinalIgnoreCase) >= 0
                    || title.IndexOf("loop", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return "Current is Workflow-owned Iteration/Loop ('" + Trunc(title, 100) + "'). "
                           + "REQUIRED NOW: enable IsBatchCommand + Iteration DataSet/KEY on the Loop Composition "
                           + "(from list Import staging). ✗ FORBIDDEN: FilePath for API (71); ✗ FORBIDDEN: "
                           + "Hand off detail Import Setting before Iteration is ON.";
                }
                return "Continue the Current Workflow-owned agent-plan step in this chat "
                       + (string.IsNullOrWhiteSpace(title) ? "(schedule / more tasks / etc.)." : ("('" + Trunc(title, 100) + "')."));
            }

            var note = tc.Value<string>("note");
            return string.IsNullOrWhiteSpace(note)
                ? "Follow the remaining agent plan steps."
                : note.Trim();
        }

        /// <summary>
        /// Resume instructions after a non-Import Specialist Return to the Workflow trunk.
        /// </summary>
        public static string FormatResumeAfterSpecialistReturn(AgentPlan advancedPlan, string completedBranchSkillKey)
        {
            var sameKey = string.IsNullOrWhiteSpace(completedBranchSkillKey)
                ? "that Specialist"
                : completedBranchSkillKey.Trim();
            return "Branch complete. Follow the Remaining agent plan above (plan-driven). "
                   + "✗ FORBIDDEN: propose_specialist_handoff(" + sameKey + ") again (empty Hand off ping-pong). "
                   + "✗ FORBIDDEN: propose_specialist_handoff(app-import-configurator) again unless the plan Current step is Import Setting. "
                   + AgentPlanBL.FormatPlanDrivenNextHint(advancedPlan);
        }

        static string Trunc(string s, int max) =>
            string.IsNullOrEmpty(s) || s.Length <= max ? s : s.Substring(0, max) + "…";
    }
}
