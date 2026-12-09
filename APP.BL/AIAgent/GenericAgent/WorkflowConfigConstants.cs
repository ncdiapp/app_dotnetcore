using System;

namespace App.BL.AIAgent.GenericAgent
{
    /// <summary>
    /// Identity constants for the Workflow Builder Agent (Agent Management–configured, shared engine).
    /// No fixed Prompt lives in code: Prompt, Skills, library subscriptions and exclusions are DB data.
    /// Design: Document/AgentDesign/Workflow-Agent-Design.md
    /// </summary>
    public static class WorkflowConfigConstants
    {
        public const string SkillKey = "app-workflow-configurator";
        public const string DisplayName = "Workflow Builder Agent";

        public const string ConfigLibraryKey = "platform-workflow-config";
        public const string IntegrationLibraryKey = "platform-data-integration-config";
        public const string RuntimeLibraryKey = "platform-workflow-runtime";

        /// <summary>HostContext surface sent by the Workflow editor (design §6.2).</summary>
        public const string HostSurface = "workflow-automation";

        /// <summary>
        /// Chat key prefix: workflow-config:{userId}:{workflowTransactionId}:{scope}.
        /// workflowTransactionId = 0 is the Workflow Management list dock (unbound).
        /// </summary>
        public const string ChatKeyPrefix = "workflow-config:";

        public static string MakeChatKey(int userId, int workflowTransactionId, string scope)
        {
            var s = string.IsNullOrWhiteSpace(scope) ? "default" : scope.Trim();
            var key = $"{ChatKeyPrefix}{userId}:{workflowTransactionId}:{s}";
            return key.Length <= 200 ? key : key.Substring(0, 200);
        }

        public static bool IsWorkflowConfigChatKeyForUser(string sessionKey, int userId) =>
            !string.IsNullOrWhiteSpace(sessionKey)
            && sessionKey.StartsWith($"{ChatKeyPrefix}{userId}:", StringComparison.OrdinalIgnoreCase);

        public static bool IsWorkflowConfigKey(string skillKey)
            => string.Equals(skillKey?.Trim(), SkillKey, StringComparison.OrdinalIgnoreCase);
    }
}
