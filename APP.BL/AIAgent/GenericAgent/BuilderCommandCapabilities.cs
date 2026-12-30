using System;
using System.Collections.Generic;
using System.Linq;
using App.BL.TenantBusiness;

namespace App.BL.AIAgent.GenericAgent
{
    /// <summary>App Builder's transaction creation includes configuring its operations.</summary>
    internal static class BuilderCommandCapabilities
    {
        internal static bool Applies(string skillKey) =>
            string.Equals(skillKey, AppBuilderEditorConstants.SkillKey, StringComparison.OrdinalIgnoreCase);

        internal static IEnumerable<AppAgentToolRegisterDto> Select(IEnumerable<AppAgentToolRegisterDto> libraryTools) =>
            libraryTools.Where(t => t.IsActive && (
                t.SkillKey == "platform-form-config" && new[] {
                    "find_fields", "get_unit_fields", "get_commands", "get_command_detail", "upsert_command",
                    "get_data_transfers", "get_data_transfer_detail", "upsert_data_transfer"
                }.Contains(t.ToolName)
                || t.SkillKey == "agent-files" && t.ToolName == "file_read"));
    }
}
