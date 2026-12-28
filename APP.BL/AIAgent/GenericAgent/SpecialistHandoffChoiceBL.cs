using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using APP.Framework.Plugin;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent
{
    /// <summary>Use the real Hand-off card instead of an ask_user button with no navigation action.</summary>
    internal static class SpecialistHandoffChoiceBL
    {
        private static readonly (string Key, string[] Names)[] Targets =
        {
            (AppBuilderEditorConstants.SkillKey, new[] { "app builder" }),
            (AgentPlanBL.WorkflowSkillKey, new[] { "app workflow configurator", "workflow configurator", "workflow agent" }),
            (AgentPlanBL.ImportSkillKey, new[] { "app import configurator", "import setting", "import configurator" }),
            (ApiProviderConfigConstants.SkillKey, new[] { "app api configurator", "api provider", "api configurator" }),
            (SearchViewConfigConstants.SkillKey, new[] { "app search view config", "search view" })
        };

        internal static string ResolveTarget(string mode, string optionsJson, string fieldsJson, string contextKey)
        {
            if (!string.Equals(mode, "single_choice", StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(fieldsJson) && fieldsJson.Trim() != "[]")
                || string.Equals(contextKey, GeneralAgentConstants.HandoffConfirmContextKey, StringComparison.OrdinalIgnoreCase))
                return null;
            JArray options;
            try { options = JArray.Parse(optionsJson ?? "[]"); }
            catch { return null; }
            var choices = options.OfType<JObject>()
                .Where(o => Regex.IsMatch(Normalize(o.Value<string>("id")), @"^hand\s*off(?:\s|$)")
                    || Regex.IsMatch(Normalize(o.Value<string>("display")), @"^hand\s*off(?:\s|$)"))
                .Select(o => Normalize(o.Value<string>("id")) + " " + Normalize(o.Value<string>("display"))).ToList();
            if (choices.Count == 0) return null;
            var targets = Targets.Where(t => choices.Any(c => t.Names.Any(n => Regex.IsMatch(c, @"\b" + Regex.Escape(n) + @"\b"))))
                .Select(t => t.Key).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return targets.Count == 1 ? targets[0] : null;
        }

        internal static Task<string> TryRouteAsync(string prompt, string mode, string optionsJson, string fieldsJson,
            string contextKey, AgentToolContext context,
            Func<string, string, string, AgentToolContext, Task<string>> propose)
        {
            var target = ResolveTarget(mode, optionsJson, fieldsJson, contextKey);
            return target == null ? Task.FromResult<string>(null)
                : propose(target, "The requested prerequisite belongs to this specialist.", prompt, context);
        }

        private static string Normalize(string value) => Regex.Replace((value ?? "").ToLowerInvariant(), @"[_\s-]+", " ").Trim();
    }
}
