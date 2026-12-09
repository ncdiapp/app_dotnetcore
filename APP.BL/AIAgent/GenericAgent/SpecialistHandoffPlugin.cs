using System;
using System.Linq;
using System.Threading.Tasks;
using App.BL.AIAgent.GenericAgent.Plugins;
using App.BL.AIAgent.GenericAgent.WorkflowConfig;
using APP.Components.EntityDto;
using APP.Framework.Plugin;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent
{
    /// <summary>
    /// Specialist hand-off (HITL). Emits the same <c>handoff_proposal</c> UI card
    /// as General Agent. Does NOT switch until the user clicks Hand off (CreateSpecialistHandoff).
    /// Supports branch return to the caller (including General Agent) via <c>returnToCaller</c>.
    /// </summary>
    public static class SpecialistHandoffPlugin
    {
        public static async Task<string> ProposeSpecialistHandoff(
            string targetSkillKey,
            string reason,
            string seedGoal = null,
            bool returnToCaller = false,
            AgentToolContext context = null)
        {
            targetSkillKey = (targetSkillKey ?? "").Trim();
            reason = (reason ?? "").Trim();
            seedGoal = (seedGoal ?? "").Trim();

            var callerSkill = (context?.SkillKey ?? "").Trim();
            TryResolveCaller(context, out var sourceSkillKey, out var sourceSessionKey, out var sourceLabel);

            // Flow-tree: finish this branch → return to whoever opened this chat.
            if (returnToCaller
                || string.Equals(targetSkillKey, "caller", StringComparison.OrdinalIgnoreCase)
                || string.Equals(targetSkillKey, "return", StringComparison.OrdinalIgnoreCase)
                || string.Equals(targetSkillKey, "source", StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(sourceSkillKey)
                    && string.Equals(targetSkillKey, sourceSkillKey, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(sourceSkillKey)
                    && GeneralAgentConstants.IsGeneralAgentKey(targetSkillKey)
                    && GeneralAgentConstants.IsGeneralAgentKey(sourceSkillKey)))
            {
                if (string.IsNullOrWhiteSpace(sourceSessionKey) || string.IsNullOrWhiteSpace(sourceSkillKey))
                    return ApiJsonFail(
                        "No caller recorded on this chat (missing sourceSessionKey). " +
                        "This chat was not opened via Hand-off, so there is nowhere to return. " +
                        "Summarize outcomes and wait, or propose a Specialist for a clear next trunk step.");

                return await EmitReturnProposalAsync(
                    sourceSkillKey,
                    sourceSessionKey,
                    sourceLabel,
                    reason,
                    seedGoal,
                    callerSkill,
                    context).ConfigureAwait(false);
            }

            if (string.IsNullOrWhiteSpace(targetSkillKey))
                return ApiJsonFail(
                    "targetSkillKey is required (Specialist SkillKey), or set returnToCaller=true to resume the caller.");

            if (GeneralAgentConstants.IsGeneralAgentKey(targetSkillKey))
                return ApiJsonFail(
                    "Cannot open a new General Agent chat via hand-off. " +
                    "To resume the caller after this branch, call propose_specialist_handoff(returnToCaller=true, reason=..., seedGoal=outcomes).");

            if (!string.IsNullOrWhiteSpace(callerSkill)
                && string.Equals(callerSkill, targetSkillKey, StringComparison.OrdinalIgnoreCase))
                return ApiJsonFail("Cannot hand off to the same Specialist that is already running.");

            // Live-import trunk: Workflow must have an Import-type task before Import Setting branch.
            if (string.Equals(callerSkill, UniversalTrunkPlanBL.WorkflowSkillKey, StringComparison.OrdinalIgnoreCase)
                && string.Equals(targetSkillKey, UniversalTrunkPlanBL.ImportSkillKey, StringComparison.OrdinalIgnoreCase))
            {
                var gate = TryRefuseWorkflowToImportWithoutImportTask(context);
                if (gate != null) return gate;
            }

            var dsId = context?.DataSourceId ?? 0;
            var agent = UniversalAgentWorkflowBL.FindActiveSpecialist(dsId, targetSkillKey);
            if (agent == null)
                return ApiJsonFail("Specialist was not found or is inactive: " + targetSkillKey);

            var name = string.IsNullOrWhiteSpace(agent.DisplayName) ? agent.SkillKey : agent.DisplayName.Trim();
            if (string.IsNullOrWhiteSpace(reason))
                reason = name + " owns the next step (tools this agent does not have).";

            var fullReason = reason;
            if (!string.IsNullOrWhiteSpace(seedGoal))
                fullReason = reason + " | Goal: " + (seedGoal.Length > 400 ? seedGoal.Substring(0, 400) : seedGoal);

            var payload = new JObject
            {
                ["targetSkillKey"] = agent.SkillKey,
                ["name"] = name,
                ["reason"] = fullReason.Length > 500 ? fullReason.Substring(0, 500) : fullReason,
                ["description"] = agent.Description ?? "",
                ["sourceSkillKey"] = string.IsNullOrWhiteSpace(callerSkill) ? null : callerSkill,
                ["returnToCaller"] = false
            };

            await EmitProposalAsync(payload, "Handoff proposed: " + name, context).ConfigureAwait(false);

            return new JObject
            {
                ["ok"] = true,
                ["proposed"] = true,
                ["returnToCaller"] = false,
                ["targetSkillKey"] = agent.SkillKey,
                ["targetName"] = name,
                ["next"] =
                    "Shown a Hand-off card. STOP this turn — wait for the user. " +
                    "If they click Hand off, a new app tab opens that Specialist. " +
                    "If they stay here, explain this agent cannot complete that work with its tools."
            }.ToString(Newtonsoft.Json.Formatting.None);
        }

        private static async Task<string> EmitReturnProposalAsync(
            string sourceSkillKey,
            string sourceSessionKey,
            string sourceLabel,
            string reason,
            string seedGoal,
            string callerSkill,
            AgentToolContext context)
        {
            var name = string.IsNullOrWhiteSpace(sourceLabel) ? "Caller" : sourceLabel.Trim();
            if (GeneralAgentConstants.IsGeneralAgentKey(sourceSkillKey))
                name = "General Agent";

            if (string.IsNullOrWhiteSpace(reason))
                reason = "This branch is done — resume the trunk plan at " + name + ".";

            var fullReason = reason;
            if (!string.IsNullOrWhiteSpace(seedGoal))
                fullReason = reason + " | Outcomes: " + (seedGoal.Length > 400 ? seedGoal.Substring(0, 400) : seedGoal);

            var payload = new JObject
            {
                ["targetSkillKey"] = GeneralAgentConstants.IsGeneralAgentKey(sourceSkillKey)
                    ? GeneralAgentConstants.SkillKey
                    : sourceSkillKey,
                ["targetSessionKey"] = sourceSessionKey,
                ["name"] = name,
                ["reason"] = fullReason.Length > 500 ? fullReason.Substring(0, 500) : fullReason,
                ["description"] = "Return to the chat that opened this branch and continue the original trunk plan.",
                ["sourceSkillKey"] = string.IsNullOrWhiteSpace(callerSkill) ? null : callerSkill,
                ["returnToCaller"] = true
            };

            await EmitProposalAsync(payload, "Return proposed: " + name, context).ConfigureAwait(false);

            return new JObject
            {
                ["ok"] = true,
                ["proposed"] = true,
                ["returnToCaller"] = true,
                ["targetSkillKey"] = payload["targetSkillKey"]?.ToString(),
                ["targetSessionKey"] = sourceSessionKey,
                ["targetName"] = name,
                ["next"] =
                    "Shown a Return-to-caller Hand-off card. STOP this turn — wait for the user. " +
                    "If they click Hand off / Return, the caller chat resumes with branch outcomes and continues the trunk plan."
            }.ToString(Newtonsoft.Json.Formatting.None);
        }

        private static async Task EmitProposalAsync(JObject payload, string description, AgentToolContext context)
        {
            var callbacks = AgentHitlBridge.Resolve(context?.ChatSessionKey);
            if (callbacks?.OnStep == null) return;
            await callbacks.OnStep(new AgentStepEvent
            {
                Type = "handoff_proposal",
                Description = description,
                Details = payload.ToString(Newtonsoft.Json.Formatting.None),
                IsSuccess = true
            }).ConfigureAwait(false);
        }

        /// <summary>
        /// Caller identity is stamped on the first Hand-off seed message (sourceAgent / sourceSessionKey).
        /// </summary>
        internal static bool TryResolveCaller(
            AgentToolContext context,
            out string sourceSkillKey,
            out string sourceSessionKey,
            out string sourceLabel)
        {
            sourceSkillKey = "";
            sourceSessionKey = "";
            sourceLabel = "";
            if (context == null || string.IsNullOrWhiteSpace(context.ChatSessionKey))
                return false;

            var userId = context.UserId;
            var dsId = context.DataSourceId;
            var skill = (context.SkillKey ?? "").Trim();
            if (userId <= 0 || string.IsNullOrWhiteSpace(skill))
                return false;

            var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                context.ChatSessionKey.Trim(), skill, userId, dsId);
            var messages = detail?.Messages;
            if (messages == null || messages.Count == 0)
                return false;

            foreach (var m in messages)
            {
                if (m == null) continue;
                var sess = (m.Value<string>("sourceSessionKey") ?? m.Value<string>("SourceSessionKey") ?? "").Trim();
                if (string.IsNullOrWhiteSpace(sess)) continue;
                var agent = (m.Value<string>("sourceAgent") ?? m.Value<string>("SourceAgent") ?? "").Trim();
                sourceSessionKey = sess;
                sourceSkillKey = NormalizeCallerSkillKey(agent);
                sourceLabel = ResolveCallerLabel(dsId, sourceSkillKey, agent);
                return true;
            }
            return false;
        }

        internal static string NormalizeCallerSkillKey(string sourceAgent)
        {
            var a = (sourceAgent ?? "").Trim();
            if (string.IsNullOrWhiteSpace(a)
                || string.Equals(a, "UniversalAgent", StringComparison.OrdinalIgnoreCase)
                || GeneralAgentConstants.IsGeneralAgentKey(a))
                return GeneralAgentConstants.SkillKey;
            return a;
        }

        static string ResolveCallerLabel(int dataSourceId, string skillKey, string rawAgent)
        {
            if (GeneralAgentConstants.IsGeneralAgentKey(skillKey))
                return "General Agent";
            var agent = UniversalAgentWorkflowBL.FindActiveSpecialist(dataSourceId, skillKey);
            if (agent != null)
                return string.IsNullOrWhiteSpace(agent.DisplayName) ? agent.SkillKey : agent.DisplayName.Trim();
            return string.IsNullOrWhiteSpace(rawAgent) ? skillKey : rawAgent.Trim();
        }

        /// <summary>
        /// Workflow → Import Setting is only valid after an Import-type task (66/76/71) exists on the Workflow.
        /// Root Composition alone leaves the Tasks grid empty and skips Step 1 of the live-import trunk.
        /// </summary>
        static string TryRefuseWorkflowToImportWithoutImportTask(AgentToolContext context)
        {
            if (!WorkflowConfigPlugin.TryResolveWorkflow(context, null, out var tid, out var dto, out var err))
            {
                // No Workflow bound / named yet — still refuse: create_workflow + add_task first.
                return ApiJsonFail(
                    "REFUSED: cannot hand off to Import Setting Configurator yet. " +
                    "Create/open the Workflow and add_task Import-type (JSON 66 / Excel 76 / API 71), " +
                    "then workflow_apply_configuration_plan. " +
                    (string.IsNullOrWhiteSpace(err) ? "" : "(" + err + ") ") +
                    "Only after the Import task exists call propose_specialist_handoff(app-import-configurator).");
            }

            var commands = dto?.CommandActionList;
            var hasImportTask = commands != null && commands.Any(c =>
                c?.ActionType == WorkflowContractCatalog.JsonImportActionType
                || c?.ActionType == WorkflowContractCatalog.MultiJsonImportActionType
                || c?.ActionType == WorkflowContractCatalog.RestApiImportActionType);

            if (hasImportTask) return null;

            return ApiJsonFail(
                "REFUSED: Workflow " + tid + " has no Import-type task yet (need ActionType 66 JSON / 76 Multi-JSON / 71 API). " +
                "A root Composition alone is not enough — the Tasks list stays empty until you add a child Import task. " +
                "Call workflow_plan_configuration with add_task actionType 66|76|71, then workflow_apply_configuration_plan, " +
                "then request_workflow_reload / workflow_open so the left Tasks tree shows it. " +
                "Only then propose_specialist_handoff(app-import-configurator). Do not plan-without-apply.");
        }

        static string ApiJsonFail(string error) =>
            new JObject { ["ok"] = false, ["error"] = error }.ToString(Newtonsoft.Json.Formatting.None);
    }
}
