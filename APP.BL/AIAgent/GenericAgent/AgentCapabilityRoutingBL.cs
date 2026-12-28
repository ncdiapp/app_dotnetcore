using System;
using System.Collections.Generic;
using System.Linq;
using APP.Components.EntityDto;
using APP.Framework.Plugin;
using Microsoft.SemanticKernel;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent
{
    /// <summary>Keep Workflow integration work local without disabling other specialist branches.</summary>
    internal static class AgentCapabilityRoutingBL
    {
        internal const string PrerequisiteReasonPrefix = "[MISSING_CAPABILITY_PREREQUISITE] ";
        internal const string PrerequisiteReturnStatus = "(prerequisite complete; original caller step still in progress).";

        internal static bool IsPrerequisiteReturnStamp(string text) =>
            (text ?? "").IndexOf("Returned from", StringComparison.OrdinalIgnoreCase) >= 0
            && text.IndexOf(PrerequisiteReturnStatus, StringComparison.OrdinalIgnoreCase) >= 0;

        internal static bool IsPrerequisiteReason(string reason) =>
            (reason ?? "").StartsWith(PrerequisiteReasonPrefix, StringComparison.Ordinal);

        internal static bool IsPrerequisiteBranch(IEnumerable<JObject> messages) =>
            messages?.FirstOrDefault(m => m != null && m.Value<bool?>("branchReturn") != true
                && !string.IsNullOrWhiteSpace(m.Value<string>("sourceSessionKey")))
                ?.Value<bool?>("prerequisiteRecovery") == true;

        internal static bool IsPrerequisiteBranch(AgentToolContext context)
        {
            if (context == null || context.UserId <= 0 || string.IsNullOrWhiteSpace(context.ChatSessionKey)
                || string.IsNullOrWhiteSpace(context.SkillKey)) return false;
            return IsPrerequisiteBranch(AppGenericAgentSessionBL.LoadBySessionKey(
                context.ChatSessionKey, context.SkillKey, context.UserId, context.DataSourceId)?.Messages);
        }

        internal const string WorkflowIntegrationInstructions = @"

## Workflow integration ownership (supersedes historical API/Import hand-off wording)
Workflow owns normal provider/API configuration, live sample capture, Import Setting mapping/staging/test, and task binding IN THIS CHAT using registered api_cfg_* and import_cfg_* tools.
After the approved placeholder task tree exists, do these steps directly. Do not hand off to API or Import agents merely because an old plan/detail says that they own the step. Keep shell-first, confirmation, live-sample, mapping-choice and FilePath gates.
Resolve providers from actual records; create a missing provider with api_cfg_upsert_provider and use its returned ID. Preserve the user's API headers and destination table. Never guess IDs or response fields.
Forms, Search, application building and other tasks whose required tools are unavailable here still belong to their registered specialists. Propose that hand-off with the current goal, known IDs, constraints and remaining work; do not claim completion or silently omit the task.
If a required API/Import capability is genuinely absent from THIS turn's tools, the capability-recovery rule below still permits a prerequisite hand-off. A database/HTTP failure from an available tool is not proof that its capability is missing.";

        internal const string CapabilityRecoveryInstructions = @"

## Missing capability recovery (applies to every interactive specialist)
For a Specialist-owned Current step in the approved Workflow plan, use normal propose_specialist_handoff(targetSkillKey=the current owner, reason=..., seedGoal=...). Omit requiredToolName: a planned branch is not missing-capability recovery, even when another phase or library registers similar tools.
Use the actual registered tools as the capability inventory. If the next required operation has no tool here, do not simulate it, guess IDs, repeat unrelated tools, give manual instructions as the only fallback, or silently stop.
Call propose_specialist_handoff(requiredToolName=the exact missing tool, targetSkillKey=the specialist that owns it), carrying the original goal, blocked prerequisite, completed outcomes, relevant IDs and remaining steps in reason/seedGoal. The platform verifies that the tool is absent here and registered on the target. For this related prerequisite, a leaf MAY open a nested specialist before its own branch is complete; return to the leaf afterward and resume. Rules against unrelated/new branches do not forbid this prerequisite recovery.
Keep hand-off confirmation and shell-first/order gates. When the needed specialist does not exist or a user decision is pending, explain the concrete blocker and wait; never invent a specialist or bypass an approval.
An available tool returning a database, HTTP, permission or input error is a runtime failure, not a missing tool. Correct a supported cause once or report the blocker; never bounce between agents or retry unchanged failing arguments indefinitely.
Use returnToCaller=true only for a completed branch; never report a blocked/unfinished branch as successful.";

        /// <summary>Normalize Workflow construction plans only; General/standalone specialist plans stay intact.</summary>
        internal static bool NormalizeWorkflowIntegrationSteps(AgentPlan plan)
        {
            if (plan?.Steps == null || !plan.Steps.Any(AgentPlanBL.IsScaffoldStep)) return false;
            bool changed = false;
            foreach (var step in plan.Steps)
            {
                if (step == null || string.Equals(step.Kind, "finish", StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.Equals(step.OwnerSkillKey, AgentPlanBL.ImportSkillKey, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(step.OwnerSkillKey, ApiProviderConfigConstants.SkillKey, StringComparison.OrdinalIgnoreCase))
                    continue;
                step.OwnerSkillKey = AgentPlanBL.WorkflowSkillKey;
                step.OwnerName = WorkflowConfigConstants.DisplayName;
                step.Kind = "trunk";
                changed = true;
            }
            return changed;
        }

        internal static string ValidateMissingCapability(string requiredToolName, IEnumerable<string> callerTools, IEnumerable<string> targetTools)
        {
            var required = (requiredToolName ?? "").Trim();
            if (required.Length == 0) return "requiredToolName is required for prerequisite recovery.";
            var available = new HashSet<string>(callerTools ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            if (available.Count == 0) return "The caller's actual tool inventory is unavailable; prerequisite recovery cannot be verified.";
            if (available.Contains(required))
                return "Tool '" + required + "' is available in this turn. A runtime error is not a missing capability; correct/report the error here.";
            if (!(targetTools ?? Enumerable.Empty<string>()).Contains(required, StringComparer.OrdinalIgnoreCase))
                return "The target specialist does not have registered tool '" + required + "'. Choose the specialist that owns the missing capability.";
            return null;
        }

        internal static bool IsPlannedWorkflowHandoff(AgentPlan plan, string targetSkillKey) =>
            AgentPlanBL.IsWorkflowTrunkPlan(plan) && !AgentPlanBL.IsCurrentStepScaffold(plan)
            && AgentPlanBL.TryGetOutgoingSpecialist(plan, out var owner, out _)
            && string.Equals(owner, targetSkillKey?.Trim(), StringComparison.OrdinalIgnoreCase);

        /// <summary>MCP tools must follow the same phase gate as registered BuiltIn tools.</summary>
        internal static KernelPlugin FilterPluginForWorkflowPhase(KernelPlugin plugin, AgentPlan plan, bool scaffoldOnly)
        {
            if (!scaffoldOnly && plan == null) return plugin;
            return KernelPluginFactory.CreateFromFunctions(plugin.Name, plugin.Description,
                plugin.Where(f => scaffoldOnly ? AgentPlanBL.IsScaffoldPhaseToolAllowed(f.Name)
                    : AgentPlanBL.IsFillPhaseToolAllowed(f.Name, plan)));
        }

        /// <summary>A missing library subscription must not also remove the recovery mechanism.</summary>
        internal static bool EnsureInteractiveHandoffTool(Kernel kernel, AgentToolContext context, bool scaffoldOnly)
        {
            if (context == null || context.IsDeterministic || scaffoldOnly || BackgroundAgentExecution.Current != null)
                return false;
            if (kernel.Plugins.Any(p => p.Any(f => string.Equals(f.Name, "propose_specialist_handoff", StringComparison.OrdinalIgnoreCase))))
                return false;
            kernel.Plugins.AddFromFunctions("specialist_recovery", new[]
            {
                KernelFunctionFactory.CreateFromMethod(
                    (string targetSkillKey = null, string reason = null, string seedGoal = null, bool returnToCaller = false, string requiredToolName = null) =>
                        SpecialistHandoffPlugin.ProposeSpecialistHandoff(targetSkillKey, reason, seedGoal, returnToCaller, context, requiredToolName),
                    "propose_specialist_handoff",
                    "Propose a confirmed hand-off to the current planned specialist, or for a required capability missing here. Omit requiredToolName for a planned branch; supply it only for a missing capability. Carry goal, IDs and remaining work. returnToCaller=true only after branch completion.")
            });
            return true;
        }
    }
}
