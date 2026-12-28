using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using APP.Components.EntityDto;

namespace App.BL.AIAgent.GenericAgent.WorkflowConfig
{
    /// <summary>Checks saved data flow for the API JSON -> LLM -> generated SQL recipe; never executes it.</summary>
    internal static class WorkflowApiLlmSqlPipeline
    {
        internal static List<string> Verify(IReadOnlyList<AppProjectWorkFlowActionExDto> commands,
            AppTransactionDataTransferSettingExDto transfer, int apiId, int llmId, int sqlId,
            int metadataFieldId, int sqlFieldId, string skillToken)
        {
            var errors = new List<string>();
            commands ??= Array.Empty<AppProjectWorkFlowActionExDto>();
            AppProjectWorkFlowActionExDto Find(int id) => commands.FirstOrDefault(c => c.Id != null && Convert.ToInt32(c.Id) == id);
            var api = Find(apiId); var llm = Find(llmId); var sql = Find(sqlId);
            if (api?.ActionType != 59) errors.Add("API task must be Call API Operation (59), not a Composition placeholder.");
            if (llm?.ActionType != 88) errors.Add("LLM task must be Prompt AI LLM (88).");
            if (sql?.ActionType != 42) errors.Add("SQL task must be Execute SQL (42).");
            if (metadataFieldId <= 0 || sqlFieldId <= 0 || metadataFieldId == sqlFieldId)
                errors.Add("Metadata and SQL must use two distinct existing text fields.");
            if (api?.DataTransferSettingId == null || transfer?.Id == null
                || api.DataTransferSettingId != Convert.ToInt32(transfer.Id) || transfer.TransferTypeId != 4)
                errors.Add("Call API must bind a saved type-4 Data Transfer setting.");
            if (!(transfer?.AppTransactionSaveAsMappingList?.Any(m => m.IsBlankTargetField == true
                && m.TargetFiledId == metadataFieldId && (m.JsonPropertyPathName ?? "").Trim() == "$") ?? false))
                errors.Add("API response must map JSON path '$' to the metadata field as complete JSON text.");
            var cfg = llm?.ActionAttribute?.LlmPrompt;
            var configError = cfg?.Validate() ?? (cfg == null ? "Prompt AI LLM settings are missing." : null);
            if (configError != null) errors.Add(configError);
            if (!ReferencesField(cfg?.PromptTemplate, metadataFieldId))
                errors.Add("LLM prompt must contain the metadata field token, e.g. {{Field.ID}}; its display name does not pass its value.");
            if (cfg?.ResultFieldId != sqlFieldId) errors.Add("LLM resultFieldId must be the SQL output field.");
            try
            {
                var requested = PromptLlmSkillSnapshot.InlineReferences(skillToken).ToList();
                if (requested.Count != 1 || !Regex.IsMatch(skillToken ?? "", @"^\s*\{\{\s*Skill\.\d+\.\d+\s*\}\}\s*$", RegexOptions.IgnoreCase))
                    errors.Add("requiredSkillToken must be one real {{Skill.DataSourceId.SkillId}} token returned by workflow_find_prompt_skills.");
                else if (!PromptLlmSkillSnapshot.InlineReferences(cfg?.PromptTemplate).Any(s =>
                    s.DataSourceId == requested[0].DataSourceId && s.SkillId == requested[0].SkillId))
                    errors.Add("LLM prompt is missing the required Skill token; writing a skill name does not load its content.");
            }
            catch (InvalidOperationException ex) { errors.Add(ex.Message); }
            if (!Regex.IsMatch(sql?.NotificationMessage ?? "", @"^\s*\[(?:Global)?TF_" + sqlFieldId + @"_[^\]\r\n]+\]\s*$"))
                errors.Add("Execute SQL NotificationMessage must be the SQL output field token alone, e.g. [GlobalTF_ID_DbName]; SELECT 1 or a comment is not a binding.");

            // This recipe is sequential: verify its actual executable edges rather than task names/order in the catalog.
            var parent = commands.FirstOrDefault(c => c.ActionType == 200 && c.ActionAttribute?.ChildActionList?.Any(e => e.CommandId == apiId) == true
                && c.ActionAttribute.ChildActionList.Any(e => e.CommandId == llmId) && c.ActionAttribute.ChildActionList.Any(e => e.CommandId == sqlId));
            var edges = parent?.ActionAttribute?.ChildActionList?.OrderBy(e => e.Sort).ToList();
            if (edges == null) errors.Add("API, LLM and SQL must share a sequential Composition for this recipe.");
            else
            {
                bool ReachesParent(AppProjectWorkFlowActionExDto current, HashSet<int> visited)
                {
                    if (current == null || !visited.Add(Convert.ToInt32(current.Id))) return false;
                    if (ReferenceEquals(current, parent)) return true;
                    if (current.ActionType != 200 || current.ActionAttribute?.ChildCommandsSwitchConditionFieldId != null) return false;
                    return current.ActionAttribute?.ChildActionList?.Any(e => e.CommandId.HasValue && !e.IsSkip
                        && e.IsGoToNextCommandWithError != true && e.PredictValue == null && !e.ExternalTransactionId.HasValue
                        && !string.IsNullOrWhiteSpace(e.CommandDisplay) && ReachesParent(Find(e.CommandId.Value), visited)) == true;
                }
                if (!ReachesParent(commands.FirstOrDefault(c => c.ActionAttribute?.IsWorkflowRootCommand == true), new()))
                    errors.Add("Pipeline Composition is not reachable unconditionally from the workflow root.");
                var a = edges.FindIndex(e => e.CommandId == apiId);
                var l = edges.FindIndex(e => e.CommandId == llmId);
                var s = edges.FindIndex(e => e.CommandId == sqlId);
                if (!(a < l && l < s)) errors.Add("Executable order must be API -> Save -> LLM -> Save -> SQL.");
                else
                {
                    bool HasSave(int from, int to) => edges.Skip(from + 1).Take(to - from - 1)
                        .Any(e => !e.IsSkip && e.IsGoToNextCommandWithError != true && e.PredictValue == null
                            && !string.IsNullOrWhiteSpace(e.CommandDisplay) && e.CommandId.HasValue && Find(e.CommandId.Value)?.ActionType == 49);
                    if (!HasSave(a, l) || !HasSave(l, s)) errors.Add("A runnable Save (49) is required after API and after LLM.");
                    if (edges.Skip(a).Take(s - a + 1).Any(e => e.IsSkip || e.IsGoToNextCommandWithError == true
                        || e.PredictValue != null || string.IsNullOrWhiteSpace(e.CommandDisplay) || e.ExternalTransactionId.HasValue)
                        || parent.ActionAttribute.ChildCommandsSwitchConditionFieldId.HasValue)
                        errors.Add("Pipeline edges must run sequentially without skip, switch conditions, external owners or continue-on-error.");
                }
            }
            return errors;
        }

        internal static bool ReferencesField(string prompt, int id) => id > 0 && Regex.IsMatch(prompt ?? "",
            @"(?i:\{\{\s*Field\." + id + @"\s*\}\})|\[TF_" + id + @"(?:_[^\]\r\n]*)?\]");
    }
}
