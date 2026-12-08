using System;
using System.Threading.Tasks;
using APP.Components.EntityDto;
using APP.Framework.Plugin;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent
{
    /// <summary>
    /// Specialist → Specialist hand-off (HITL). Emits the same <c>handoff_proposal</c> UI card
    /// as General Agent. Does NOT open a chat until the user clicks Hand off (CreateSpecialistHandoff).
    /// Prefer this over <c>call_agent</c> for Interactive specialists that need a new app tab.
    /// </summary>
    public static class SpecialistHandoffPlugin
    {
        public static async Task<string> ProposeSpecialistHandoff(
            string targetSkillKey,
            string reason,
            string seedGoal = null,
            AgentToolContext context = null)
        {
            targetSkillKey = (targetSkillKey ?? "").Trim();
            reason = (reason ?? "").Trim();
            seedGoal = (seedGoal ?? "").Trim();

            if (string.IsNullOrWhiteSpace(targetSkillKey))
                return ApiJsonFail("targetSkillKey is required (e.g. app-builder, app-workflow-configurator).");

            if (GeneralAgentConstants.IsGeneralAgentKey(targetSkillKey))
                return ApiJsonFail("Cannot hand off to General Agent. Pick a Specialist SkillKey.");

            var caller = (context?.SkillKey ?? "").Trim();
            if (!string.IsNullOrWhiteSpace(caller)
                && string.Equals(caller, targetSkillKey, StringComparison.OrdinalIgnoreCase))
                return ApiJsonFail("Cannot hand off to the same Specialist that is already running.");

            var dsId = context?.DataSourceId ?? 0;
            var agent = UniversalAgentWorkflowBL.FindActiveSpecialist(dsId, targetSkillKey);
            if (agent == null)
                return ApiJsonFail("Specialist was not found or is inactive: " + targetSkillKey);

            var name = string.IsNullOrWhiteSpace(agent.DisplayName) ? agent.SkillKey : agent.DisplayName.Trim();
            if (string.IsNullOrWhiteSpace(reason))
                reason = name + " owns the next step (tools this agent does not have).";

            var fullReason = reason;
            if (!string.IsNullOrWhiteSpace(seedGoal))
            {
                fullReason = reason + " | Goal: " + (seedGoal.Length > 400 ? seedGoal.Substring(0, 400) : seedGoal);
            }

            var payload = new JObject
            {
                ["targetSkillKey"] = agent.SkillKey,
                ["name"] = name,
                ["reason"] = fullReason.Length > 500 ? fullReason.Substring(0, 500) : fullReason,
                ["description"] = agent.Description ?? "",
                ["sourceSkillKey"] = string.IsNullOrWhiteSpace(caller) ? null : caller
            };

            var callbacks = AgentHitlBridge.Resolve(context?.ChatSessionKey);
            if (callbacks?.OnStep != null)
            {
                await callbacks.OnStep(new AgentStepEvent
                {
                    Type = "handoff_proposal",
                    Description = "Handoff proposed: " + name,
                    Details = payload.ToString(Newtonsoft.Json.Formatting.None),
                    IsSuccess = true
                }).ConfigureAwait(false);
            }

            return new JObject
            {
                ["ok"] = true,
                ["proposed"] = true,
                ["targetSkillKey"] = agent.SkillKey,
                ["targetName"] = name,
                ["next"] =
                    "Shown a Hand-off card. STOP this turn — wait for the user. " +
                    "If they click Hand off, a new app tab opens that Specialist. " +
                    "If they stay here, explain this agent cannot complete that work with its tools."
            }.ToString(Newtonsoft.Json.Formatting.None);
        }

        static string ApiJsonFail(string error) =>
            new JObject { ["ok"] = false, ["error"] = error }.ToString(Newtonsoft.Json.Formatting.None);
    }
}
