using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using APP.Components.EntityDto;
using Newtonsoft.Json;

namespace App.BL.AIAgent.GenericAgent
{
    public sealed class PromptLlmCapturedSkill
    {
        public int DataSourceId { get; }
        public int SkillId { get; }
        public string Name { get; }
        public DateTime? UpdatedDate { get; }
        public string ContentHash { get; }
        [JsonIgnore] public string Text { get; }

        internal PromptLlmCapturedSkill(int sourceId, int skillId, AppAISkillDto skill)
        {
            DataSourceId = sourceId; SkillId = skillId; Name = skill.Name; UpdatedDate = skill.UpdatedDate;
            Text = $"Use this skill:\nName: {skill.Name}\nDescription: {skill.Description}\nContent:\n{skill.SkillContent}";
            ContentHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Text))).ToLowerInvariant();
        }
    }

    public sealed class PromptLlmPromptResolution
    {
        public string Prompt { get; set; }
        public IReadOnlyList<PromptLlmCapturedSkill> Skills { get; set; }
    }

    /// <summary>Owned by one invocation, never indexed by a reusable batch number or shared across tenants.</summary>
    internal sealed class PromptLlmSkillSnapshot
    {
        private readonly Dictionary<(int, int), PromptLlmCapturedSkill> captured = new();
        private readonly Func<int, int, AppAISkillDto> load;
        private readonly Action<PromptLlmCapturedSkill> audit;
        private bool sealedSnapshot;

        internal PromptLlmSkillSnapshot(Func<int, int, AppAISkillDto> load, Action<PromptLlmCapturedSkill> audit = null)
        { this.load = load; this.audit = audit; }

        internal PromptLlmCapturedSkill Resolve(CommandLlmSkillRefDto reference)
        {
            lock (captured)
            {
                var key = (reference.DataSourceId, reference.SkillId);
                if (captured.TryGetValue(key, out var existing)) return existing;
                if (sealedSnapshot) throw new InvalidOperationException("Skill was not captured at workflow start. Start a new run to use changed skill references.");
                var skill = load?.Invoke(key.Item1, key.Item2);
                if (skill == null || !skill.IsActive)
                    throw new InvalidOperationException($"Skill is missing or inactive: Skill.{key.Item1}.{key.Item2}");
                if (string.IsNullOrWhiteSpace(skill.SkillContent))
                    throw new InvalidOperationException($"Skill content is empty: Skill.{key.Item1}.{key.Item2}");
                var result = new PromptLlmCapturedSkill(key.Item1, key.Item2, skill);
                captured.Add(key, result);
                audit?.Invoke(result);
                return result;
            }
        }

        internal void Seal() { lock (captured) sealedSnapshot = true; }

        internal static CommandLlmSkillRefDto ParseToken(string token)
        {
            var parts = token.Split('.');
            if (parts.Length != 3 || !parts[0].Equals("Skill", StringComparison.OrdinalIgnoreCase)
                || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var sourceId) || sourceId <= 0
                || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var skillId) || skillId <= 0)
                throw new InvalidOperationException("Invalid skill token. Use {{Skill.DataSourceId.SkillId}}: " + token);
            return new() { DataSourceId = sourceId, SkillId = skillId };
        }

        internal static IEnumerable<CommandLlmSkillRefDto> InlineReferences(string prompt)
            => Regex.Matches(prompt ?? "", @"\{\{\s*(Skill\.[^{}]*?)\s*\}\}", RegexOptions.IgnoreCase)
                .Cast<Match>().Select(m => ParseToken(m.Groups[1].Value.Trim()));

        internal static IEnumerable<CommandLlmSkillRefDto> References(CommandLlmPromptSettingDto setting)
            => (setting.Skills ?? new()).Concat(InlineReferences(setting.PromptTemplate))
                .DistinctBy(s => (s.DataSourceId, s.SkillId));
    }
}
