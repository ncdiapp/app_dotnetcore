using System.Collections.Generic;

namespace APP.Components.EntityDto
{
    /// <summary>Persisted inside the existing command ActionAttribute JSON.</summary>
    public sealed class CommandAgentSettingDto
    {
        public string EntryAgentSkillKey { get; set; }
        public string PromptTemplate { get; set; }
        public string DecisionInstructions { get; set; }
        public int TimeoutSeconds { get; set; } = 900;
        public int MaxSteps { get; set; } = 200;
        public int MaxHandoffDepth { get; set; } = 8;
        public Dictionary<string, int> InputFieldMappings { get; set; } = new();
        /// <summary>Optional Level-1 field receiving the complete result JSON. Save remains explicit.</summary>
        public int? ResultFieldId { get; set; }

        public string Validate()
        {
            if (string.IsNullOrWhiteSpace(EntryAgentSkillKey)) return "Entry AI Agent is required.";
            if (string.IsNullOrWhiteSpace(PromptTemplate)) return "Agent prompt template is required.";
            if (TimeoutSeconds < 1 || TimeoutSeconds > 86400) return "Agent timeout must be 1–86400 seconds.";
            if (MaxSteps < 1 || MaxSteps > 10000) return "Agent step limit must be 1–10000.";
            if (MaxHandoffDepth < 1 || MaxHandoffDepth > 32) return "Agent handoff depth must be 1–32.";
            return null;
        }
    }
}
