using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent
{
    internal static class AgentToolTurnBoundary
    {
        /// <summary>A refused handoff is tool feedback, not a displayed card or a user wait.</summary>
        internal static bool ShouldStop(string toolName, string result)
        {
            JObject value;
            try { value = JObject.Parse(result ?? ""); }
            catch { return false; }
            if (Is(value, "ok", false) || Is(value, "IsSuccess", false)) return false;
            return Is(value, "specialistHandoffProposed", true)
                || Is(value, "alreadyReturned", true)
                || (Is(value, "ok", true) && Is(value, "proposed", true)
                    && (string.Equals(toolName, "propose_specialist_handoff", System.StringComparison.OrdinalIgnoreCase)
                        || string.Equals(toolName, "ProposeSpecialistHandoff", System.StringComparison.OrdinalIgnoreCase)
                        || !string.IsNullOrWhiteSpace(value.Value<string>("targetSkillKey"))));
        }

        private static bool Is(JObject value, string key, bool expected) =>
            value[key]?.Type == JTokenType.Boolean && value[key].Value<bool>() == expected;
    }
}
