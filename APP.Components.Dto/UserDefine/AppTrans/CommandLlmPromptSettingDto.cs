using System.Collections.Generic;
using System.Linq;

namespace APP.Components.EntityDto
{
    /// <summary>One tool-free LLM request; persisted in the command ActionAttribute JSON.</summary>
    public sealed class CommandLlmPromptSettingDto
    {
        public string PromptTemplate { get; set; }
        public int? ResultFieldId { get; set; }
        public int TimeoutSeconds { get; set; } = 120;
        public List<CommandLlmSkillRefDto> Skills { get; set; } = new();

        public string ValidatePrompt()
        {
            if (string.IsNullOrWhiteSpace(PromptTemplate)) return "LLM prompt text is required.";
            if (Skills?.Any(s => s == null || s.DataSourceId <= 0 || s.SkillId <= 0) == true)
                return "Each selected skill requires a valid data source and skill id.";
            return null;
        }

        public string Validate()
        {
            var promptError = ValidatePrompt();
            if (promptError != null) return promptError;
            if (ResultFieldId.GetValueOrDefault() <= 0) return "LLM result field is required.";
            if (TimeoutSeconds < 1 || TimeoutSeconds > 86400) return "LLM timeout must be 1-86400 seconds.";
            return null;
        }
    }

    public sealed class CommandLlmSkillRefDto
    {
        public int DataSourceId { get; set; }
        public int SkillId { get; set; }
        // Display hint only. Runtime always captures the saved skill's authoritative name/content.
        public string Name { get; set; }
    }

    public sealed class CommandLlmPromptPreviewRequestDto
    {
        public CommandLlmPromptSettingDto Setting { get; set; }
        public Dictionary<int, object> FieldValues { get; set; } = new();
        public string LoopKey { get; set; }
        public int TransactionId { get; set; }
        public string RecordId { get; set; }
    }
}
