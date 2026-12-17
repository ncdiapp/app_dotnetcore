namespace APP.Components.EntityDto
{
    /// <summary>One tool-free LLM request; persisted in the command ActionAttribute JSON.</summary>
    public sealed class CommandLlmPromptSettingDto
    {
        public string PromptTemplate { get; set; }
        public int? ResultFieldId { get; set; }
        public int TimeoutSeconds { get; set; } = 120;

        public string Validate()
        {
            if (string.IsNullOrWhiteSpace(PromptTemplate)) return "LLM prompt text is required.";
            if (ResultFieldId.GetValueOrDefault() <= 0) return "LLM result field is required.";
            if (TimeoutSeconds < 1 || TimeoutSeconds > 86400) return "LLM timeout must be 1-86400 seconds.";
            return null;
        }
    }
}
