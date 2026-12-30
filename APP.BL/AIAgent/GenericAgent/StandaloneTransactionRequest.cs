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
            // Supplied SQL is configuration data, not a request to construct a Workflow.
            // In particular, SQL errors/comments can mention Workflow or Automation.
            // Keep the original request intact for the specialist's command configuration.
            var text = Regex.Replace(request ?? "",
                @"```[\s\S]*?```|~~~[\s\S]*?~~~|(?<![\p{L}\p{N}_])N?'(?:''|[^'])*'|--[^\r\n]*|/\*[\s\S]*?\*/",
                " ", RegexOptions.IgnoreCase);
            return Regex.IsMatch(text, @"^\s*(?:\d+[.)]\s*)?(?:(?:please|can you|could you|i need you to|i want to)\s+)?(?:create|reuse|build|configure)\b", RegexOptions.IgnoreCase)
                && Regex.IsMatch(text, @"\bmaster[\s-]+detail\s+transaction\b", RegexOptions.IgnoreCase)
                && Regex.IsMatch(text, @"\btable\b", RegexOptions.IgnoreCase)
                && !Regex.IsMatch(text, @"\b(?:workflow|automation)\b", RegexOptions.IgnoreCase);
        }

        private static bool IsContinuation(string text) => Regex.IsMatch(text?.Trim() ?? "",
            @"^(?:\[platform_continue\]|(?:continue|resume|retry|继续|重试)[.!。！\s]*$)", RegexOptions.IgnoreCase);

        private static bool IsPlanApprovalAnswer(JObject message) => message?.Value<bool?>("askUserAnswer") == true
            && Regex.IsMatch(message.Value<string>("content")?.Trim() ?? "",
                @"^(?:Approve(?: plan)?\s*[—-]\s*(?:build, save and add Workflow to menu|continue in Workflow Builder Agent)|approve_agent_plan|approve_trunk_plan)$",
                RegexOptions.IgnoreCase);

        internal static string ResolveGoal(string request, IEnumerable<JObject> messages)
        {
            var goal = request;
            var history = messages?.ToList();
            var lastUser = history?.LastOrDefault(m => m.Value<string>("role") == "user");
            // A generated plan button is not a new substantive user goal. On recovery,
            // retain the transaction request rather than the mistaken Workflow plan/approval.
            var isRecordedAnswer = IsPlanApprovalAnswer(lastUser)
                && string.Equals(lastUser.Value<string>("content")?.Trim(), request?.Trim(), StringComparison.Ordinal);
            if (IsContinuation(goal) || isRecordedAnswer)
                goal = history?.LastOrDefault(m => m.Value<string>("role") == "user"
                    && !IsPlanApprovalAnswer(m)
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
Reuse an existing exact transaction name/root-table match and completed command configuration; do not duplicate a partial result after an earlier error. Read source/commands-knowledge.md before command writes. Use returned field tokens and real root key metadata. Read back saved command owner, type and field bindings. Do not execute business commands to validate metadata.
For Call API (59), use get_data_transfers/get_data_transfer_detail/upsert_data_transfer with the explicit command-owner transactionId. Create or reuse a type-4 setting with internalCode=the real API operation id string. Map each path/query parameter using its actual parameter name and source field; entityId means the existing record's actual root key, not a new field or a hardcoded sample id. For complete response JSON text, use one response row with isBlankTargetField=true, jsonPropertyPathName='$', targetFieldId=the requested text field, and an empty name; set autoCompleteResponseMappings=false. Bind the returned dataTransferSettingId through upsert_command optionsJson. settingParameterId and resultFieldId on the command do not create these mappings. Read back the saved mapping and command. If a Composition is requested, save it with actual child command IDs in order: Call API, then Save (49). Finish and verify all requested commands before returning to the caller.
When the user supplies an inline SQL Query, preserve the complete script as the Execute SQL command's NotificationMessage and replace only placeholder field tokens with actual tokens returned by field tools. A key token alone is not a substitute for that script. Read back the saved SQL and the requested load-existing-record setting; do not return manual UI instructions while these metadata tools are available.
An unrelated Workflow is never a substitute for missing Form HostContext. Do not open old Workflows to obtain context. If an application package is needed, reuse an eligible existing package; ask for the target package/name if none is specified or available rather than inventing a new application name.";
    }
}
