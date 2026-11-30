using System;

namespace App.BL.AIAgent.GenericAgent
{
    /// <summary>
    /// Identity constants for the App Workflow Agent (Agent Management–configured, shared engine).
    /// No fixed Prompt lives in code: Prompt, Skills, library subscriptions and exclusions are DB data.
    /// Design: Document/AgentDesign/Workflow-Agent-Design.md
    /// </summary>
    public static class WorkflowConfigConstants
    {
        public const string SkillKey = "app-workflow-configurator";
        public const string DisplayName = "App Workflow Agent";

        public const string ConfigLibraryKey = "platform-workflow-config";
        public const string IntegrationLibraryKey = "platform-data-integration-config";
        public const string RuntimeLibraryKey = "platform-workflow-runtime";

        /// <summary>HostContext surface sent by the Workflow editor (design §6.2).</summary>
        public const string HostSurface = "workflow-automation";

        public static bool IsWorkflowConfigKey(string skillKey)
            => string.Equals(skillKey?.Trim(), SkillKey, StringComparison.OrdinalIgnoreCase);
    }
}
