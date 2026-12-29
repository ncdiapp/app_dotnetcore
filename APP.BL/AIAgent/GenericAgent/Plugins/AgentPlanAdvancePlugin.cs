using System;
using System.Threading.Tasks;
using APP.Framework.Plugin;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent.Plugins
{
    /// <summary>
    /// LLM-driven agent-plan pointer advance. The model decides when Current is satisfied
    /// from chat evidence (Reuse Import Setting, parent API already exists, bind done, …);
    /// platform only validates/persists — it does not invent the next Specialist.
    /// </summary>
    public sealed class AgentPlanAdvancePlugin
    {
        [AgentTool("agent_plan_advance",
            "Advance the approved agent-plan Current pointer when THIS chat's evidence shows the Current step is already satisfied. "
            + "Use after the user reused an existing Import Setting (its parent API is already configured — do NOT Hand off API Provider), "
            + "after bind/config work finished without needing a Specialist, or when skipping a Specialist step that no longer applies. "
            + "Pass a clear reason citing evidence (setting ids, user Reuse choice, parentOperationId, task bind). "
            + "Does NOT open Hand off — after advance, continue Current in this chat or propose_specialist_handoff only if the NEW Current still needs that Specialist.")]
        public async Task<string> AdvancePlan(
            AgentToolContext context = null,
            [AgentParam(
                "Why Current is satisfied — cite evidence (e.g. user Reuse Import Setting #3/#6; parent API already on setting; tasks bound).",
                isRequired: true)]
            string reason = null,
            [AgentParam("Optional free-text evidence / setting ids / task names.")]
            string evidence = null,
            [AgentParam("Optional 0-based step index to jump to (must be > Current). Omit to advance Current+1.")]
            int? toStepIndex = null)
        {
            try
            {
                if (context == null || string.IsNullOrWhiteSpace(context.ChatSessionKey) || context.UserId <= 0)
                    return Fail("No authenticated chat session.");

                var why = (reason ?? "").Trim();
                if (string.IsNullOrWhiteSpace(why))
                    return Fail("reason is required — explain why Current is already satisfied (cite Reuse / binds / parent API).");

                var skill = string.IsNullOrWhiteSpace(context.SkillKey)
                    ? AgentPlanBL.WorkflowSkillKey
                    : context.SkillKey.Trim();
                var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                    context.ChatSessionKey.Trim(), skill, context.UserId, context.DataSourceId);
                var plan = AgentPlanBL.TryFindLatest(detail?.Messages);
                if (plan?.Steps == null || plan.Steps.Count == 0)
                    return Fail("No approved agent plan in this chat — nothing to advance.");

                if (AgentPlanBL.IsPlanCompleteOrFinish(plan))
                {
                    var completionError = ValidateWorkflowCompletion(plan, plan,
                        id => new WorkflowConfigPlugin().Validate(context, id), skill);
                    if (completionError != null) return Fail(completionError);
                    return Ok(new JObject
                    {
                        ["advanced"] = false,
                        ["agentPlanFinished"] = true,
                        ["currentStepIndex"] = plan.CurrentStepIndex,
                        ["currentPointer"] = AgentPlanBL.FormatCurrentPointer(plan),
                        ["note"] = "Plan is already on Done — summarize and finish unless the user asks for more."
                    });
                }

                // Scaffold is platform-owned: only advance past it after real shell apply, not via this tool.
                if (AgentPlanBL.IsCurrentStepScaffold(plan))
                {
                    return Fail(
                        "REFUSED: Current is still Scaffold. "
                        + "Create the Workflow placeholder task tree with workflow_plan_configuration + apply first. "
                        + "Do not skip Scaffold via agent_plan_advance.");
                }

                var cur = Math.Max(0, plan.CurrentStepIndex);
                var target = toStepIndex ?? (cur + 1);
                if (target <= cur)
                    return Fail("toStepIndex must be greater than Current (" + cur + ").");
                if (target > plan.Steps.Count)
                    target = plan.Steps.Count;

                // One step at a time unless explicitly jumping — still clamp large jumps to +1
                // so LLM cannot skip Iteration/Forms by accident without saying so.
                if (!toStepIndex.HasValue && target > cur + 1)
                    target = cur + 1;
                if (toStepIndex.HasValue && target > cur + 1)
                {
                    // Allow explicit multi-skip but require evidence text.
                    var ev = (evidence ?? "").Trim();
                    if (ev.Length < 8 && why.Length < 40)
                    {
                        return Fail(
                            "Jumping more than one step requires a detailed reason and evidence "
                            + "(e.g. both Import tasks reused settings with parent APIs already configured).");
                    }
                }

                var before = AgentPlanBL.GetCurrentStep(plan);
                var allowJump = toStepIndex.HasValue && target > cur + 1;
                if (!AgentPlanBL.TrySyncPlanPointer(
                        plan,
                        AgentPlanBL.PlanSyncReason.ModelAdvance,
                        new AgentPlanBL.PlanSyncEvidence
                        {
                            ToStepIndex = target,
                            AllowMultiStepJump = allowJump
                        },
                        out var advanced)
                    || advanced == null)
                {
                    return Fail("Could not advance agent-plan Current (pointer unchanged).");
                }

                var finishError = ValidateWorkflowCompletion(plan, advanced,
                    id => new WorkflowConfigPlugin().Validate(context, id), skill);
                if (finishError != null) return Fail(finishError);

                var content =
                    "Agent plan advanced by model decision. "
                    + "Reason: " + Trunc(why, 280)
                    + (string.IsNullOrWhiteSpace(evidence) ? "" : (" | Evidence: " + Trunc(evidence.Trim(), 200)));

                await AgentPlanRuntimeBL.EmitAndPersistAsync(context, skill, advanced, content)
                    .ConfigureAwait(false);

                // Do NOT auto Hand off — return EvaluateCurrent for the new pointer.
                var next = AgentPlanRuntimeBL.ResolveNextAction(advanced);
                var curAfter = AgentPlanBL.GetCurrentStep(advanced);
                var note = BuildPostAdvanceNote(next, curAfter, before);

                object mainMenu = null;
                if (next.Kind == AgentPlanRuntimeBL.NextActionKind.Finish)
                {
                    try
                    {
                        int tid = 0;
                        WorkflowConfigPlugin.TryResolveWorkflow(context, null, out tid, out _, out _);
                        if (tid > 0 && WorkflowConfigPlanPlugin.IsWorkflowImportFullyBound(tid))
                        {
                            mainMenu = await WorkflowConfigPlanPlugin.TryPublishMainMenuAsync(context, tid)
                                .ConfigureAwait(false);
                            var menuNote = WorkflowConfigPlanPlugin.FormatPublishedMenuNote(mainMenu);
                            if (!string.IsNullOrWhiteSpace(menuNote))
                                note = menuNote + note;
                        }
                    }
                    catch { /* non-blocking */ }
                }

                return Ok(new JObject
                {
                    ["advanced"] = true,
                    ["fromStepIndex"] = cur,
                    ["fromStepTitle"] = before?.Title,
                    ["currentStepIndex"] = advanced.CurrentStepIndex,
                    ["currentSubStepIndex"] = advanced.CurrentSubStepIndex,
                    ["currentPointer"] = AgentPlanBL.FormatCurrentPointer(advanced),
                    ["currentStepTitle"] = curAfter?.Title,
                    ["currentOwnerSkillKey"] = curAfter?.OwnerSkillKey,
                    ["nextAction"] = next.Kind.ToString(),
                    ["agentPlanFinished"] = next.Kind == AgentPlanRuntimeBL.NextActionKind.Finish,
                    ["specialistHandoffProposed"] = false,
                    ["mainMenu"] = mainMenu == null ? null : JToken.FromObject(mainMenu),
                    ["reason"] = why,
                    ["note"] = note
                });
            }
            catch (Exception ex)
            {
                return Fail(ex.Message);
            }
        }

        internal static string ValidateWorkflowCompletion(AgentPlan plan, AgentPlan advanced, Func<int, string> validate,
            string skillKey = WorkflowConfigConstants.SkillKey)
        {
            if (!WorkflowConfigConstants.IsWorkflowConfigKey(skillKey)
                || !AgentPlanBL.IsWorkflowTrunkPlan(plan) || !AgentPlanBL.IsPlanCompleteOrFinish(advanced)) return null;
            var tid = plan.ScaffoldWorkflowTransactionId;
            if (tid <= 0) return "WORKFLOW_NOT_COMPLETE: saved Workflow id is missing; keep configuring before Done.";
            var result = JObject.Parse(validate(tid));
            if (result.Value<bool?>("ok") == true && result.Value<bool?>("valid") == true) return null;
            return "WORKFLOW_NOT_COMPLETE: saved Workflow " + tid + " failed workflow_validate. "
                + "The plan was not advanced to Done. Fix the saved bindings and verify the requested pipeline before finishing. "
                + result.ToString(Newtonsoft.Json.Formatting.None);
        }

        static string BuildPostAdvanceNote(
            AgentPlanRuntimeBL.NextAction next,
            AgentPlanStep curAfter,
            AgentPlanStep before)
        {
            if (next.Kind == AgentPlanRuntimeBL.NextActionKind.Finish)
                return "Plan Current is Done — briefly summarize and finish unless the user asks for more.";

            if (next.Kind == AgentPlanRuntimeBL.NextActionKind.HandoffSpecialist
                && !string.IsNullOrWhiteSpace(next.SkillKey))
            {
                return "Advanced past '" + Trunc(before?.Title, 80) + "'. "
                       + "NEW Current is '" + Trunc(curAfter?.Title, 80) + "' (owner=" + next.SkillKey + "). "
                       + "Decide from evidence: if THIS step is also already satisfied, call agent_plan_advance again; "
                       + "only propose_specialist_handoff(targetSkillKey=" + next.SkillKey
                       + ") if that Specialist work is still missing. Do NOT re-Approve the trunk plan.";
            }

            return "Advanced past '" + Trunc(before?.Title, 80) + "'. "
                   + "Continue Workflow-owned Current '" + Trunc(curAfter?.Title, 80)
                   + "' in this chat (bind / Iteration / schedule / …). Do NOT re-Approve the trunk plan.";
        }

        static string Trunc(string s, int max)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= max) return s ?? "";
            return s.Substring(0, max) + "…";
        }

        static string Ok(JObject body)
        {
            if (body == null) body = new JObject();
            body["ok"] = true;
            return body.ToString(Newtonsoft.Json.Formatting.None);
        }

        static string Fail(string message) =>
            new JObject { ["ok"] = false, ["error"] = message ?? "" }.ToString(Newtonsoft.Json.Formatting.None);
    }
}
