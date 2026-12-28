using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using APP.Framework.Plugin;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent
{
    internal static class StandaloneTransactionRequest
    {
        internal static bool Matches(string request)
        {
            var text = request ?? "";
            return Regex.IsMatch(text, @"^\s*(?:\d+[.)]\s*)?(?:(?:please|can you|could you|i need you to|i want to)\s+)?(?:create|reuse|build|configure)\b", RegexOptions.IgnoreCase)
                && Regex.IsMatch(text, @"\bmaster[\s-]+detail\s+transaction\b", RegexOptions.IgnoreCase)
                && Regex.IsMatch(text, @"\btable\b", RegexOptions.IgnoreCase)
                && !Regex.IsMatch(text, @"\b(?:workflow|automation)\b", RegexOptions.IgnoreCase);
        }

        private static bool IsContinuation(string text) => Regex.IsMatch(text?.Trim() ?? "",
            @"^(?:\[platform_continue\]|(?:continue|resume|retry|继续|重试)[.!。！\s]*$)", RegexOptions.IgnoreCase);

        internal static string ResolveGoal(string request, IEnumerable<JObject> messages)
        {
            var goal = request;
            if (IsContinuation(goal))
                goal = messages?.LastOrDefault(m => m.Value<string>("role") == "user"
                    && !IsContinuation(m.Value<string>("content")))?.Value<string>("content");
            return Matches(goal) ? goal.Trim() : null;
        }

        internal static bool IsBuilderHandoff(AgentToolContext context, string target)
        {
            if (context?.UserId <= 0 || string.IsNullOrWhiteSpace(context?.ChatSessionKey)
                || !string.Equals(context.SkillKey, AgentPlanBL.WorkflowSkillKey, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(target, AppBuilderEditorConstants.SkillKey, StringComparison.OrdinalIgnoreCase)) return false;
            var messages = AppGenericAgentSessionBL.LoadBySessionKey(context.ChatSessionKey, context.SkillKey,
                context.UserId, context.DataSourceId)?.Messages;
            return ResolveGoal("continue", messages) != null;
        }

        internal static Task<string> TryRouteAsync(string request, IEnumerable<JObject> messages, AgentToolContext context,
            Func<string, Task<string>> propose)
        {
            if (context == null || context.IsDeterministic
                || !string.Equals(context.SkillKey, AgentPlanBL.WorkflowSkillKey, StringComparison.OrdinalIgnoreCase))
                return Task.FromResult<string>(null);
            var goal = ResolveGoal(request, messages);
            return goal == null ? Task.FromResult<string>(null) : propose(goal + "\n\n"
                + "Complete only this standalone transaction request. First resolve the exact transaction name and root table; "
                + "reuse an existing matching transaction and command, including any partially completed result in the caller evidence. "
                + "Do not create, open or configure a Workflow. Use the real transactionId for field and command tools. "
                + "Save and read back the requested configuration without executing business SQL.");
        }

        internal const string BuilderInstructions = @"

## Transaction metadata without an open editor
For standalone transaction/command requests, resolve or create the requested business transaction, then pass its actual transactionId explicitly to find_fields, get_unit_fields, get_commands, get_command_detail and upsert_command. These tools support an explicit business transaction on App Builder even without an open Form editor.
Reuse an existing exact transaction name/root-table match and completed command configuration; do not duplicate a partial result after an earlier error. Read source/commands-knowledge.md before command writes. Use returned field tokens and real root key metadata. Read back saved command owner, type and SQL-field binding. Do not run stored SQL to validate metadata.
An unrelated Workflow is never a substitute for missing Form HostContext. Do not open old Workflows to obtain context. If an application package is needed, reuse an eligible existing package; ask for the target package/name if none is specified or available rather than inventing a new application name.";
    }
}
