using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using App.BL.AppMgr.AiSkill;
using App.BL.AIAgent.GenericAgent.ApiProvider;
using App.BL.AIAgent.GenericAgent.WorkflowConfig;
using APP.Components.EntityDto;
using APP.Framework.Plugin;

namespace App.BL.AIAgent.GenericAgent.Plugins
{
    public partial class WorkflowConfigPlugin
    {
        [AgentTool("workflow_find_prompt_skills", "Find real active Skill Management records on tenant-accessible data sources. Returns source/skill IDs and the exact {{Skill.source.id}} token for Prompt AI LLM. A skill name in prose does not load a skill. Read-only; never invent token IDs.")]
        public string FindPromptSkills(AgentToolContext context = null,
            [AgentParam("Skill name or slug, e.g. sql-server-entity-table-generator.", isRequired: true)] string query = null,
            [AgentParam("Optional accessible skill data source; omit to search all tenant-accessible sources.")] int? dataSourceId = null)
        {
            try
            {
                if (context == null || context.UserId <= 0) return ApiIntegrationConfigBL.Fail("Authenticated user required.");
                if (string.IsNullOrWhiteSpace(query)) return ApiIntegrationConfigBL.Fail("query is required.");
                var sources = AppDataSourceRegisterBL.GetTenantAccessibleDataSourceIds();
                if (dataSourceId.HasValue && !sources.Contains(dataSourceId.Value))
                    return ApiIntegrationConfigBL.Fail("Skill data source is unavailable to the current tenant.");
                var rows = new List<object>();
                var unavailableSources = new List<int>();
                var needle = NormalizeSkillName(query);
                if (needle.Length == 0) return ApiIntegrationConfigBL.Fail("query must include a skill name.");
                foreach (var sourceId in sources.Where(id => !dataSourceId.HasValue || id == dataSourceId.Value).OrderBy(id => id))
                {
                    try
                    {
                        foreach (var skill in AppAISkillBL.GetActiveSkillCatalog(sourceId)
                            .Where(s => NormalizeSkillName(s.Name).Contains(needle, StringComparison.Ordinal)).Take(30))
                        {
                            var saved = AppAISkillBL.GetSkillById(sourceId, skill.SkillId);
                            if (saved?.IsActive != true || string.IsNullOrWhiteSpace(saved.SkillContent)) continue;
                            rows.Add(new { dataSourceId = sourceId, skillId = skill.SkillId, name = skill.Name,
                                token = "{{Skill." + sourceId + "." + skill.SkillId + "}}" });
                        }
                    }
                    catch { unavailableSources.Add(sourceId); }
                }
                return ApiIntegrationConfigBL.Ok(new { skills = rows, unavailableSources,
                    next = rows.Count == 1 ? "Insert the returned token into llmPrompt.promptTemplate and insert the real input field token separately."
                        : "Choose the intended saved skill; do not guess IDs. Unavailable sources are not evidence that no skill exists." });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        internal static string NormalizeSkillName(string name)
            => Regex.Replace(name ?? "", @"[^\p{L}\p{Nd}]", "").ToLowerInvariant();

        [AgentTool("workflow_verify_api_llm_sql_pipeline", "Read back and verify a saved API -> Save -> Prompt AI LLM -> Save -> Execute SQL pipeline. Checks real operation types, whole JSON response mapping, input and skill tokens, SQL output binding and sequential fail-on-error edges. Does not run HTTP/LLM/SQL. Only valid=true verifies these saved bindings; structural validation alone cannot verify this recipe.")]
        public string VerifyApiLlmSqlPipeline(AgentToolContext context = null,
            [AgentParam("Workflow definition id; omitted = editor workflow.")] int? workflowTransactionId = null,
            [AgentParam("Call API command id.", isRequired: true)] int apiCommandId = 0,
            [AgentParam("Prompt AI LLM command id.", isRequired: true)] int llmCommandId = 0,
            [AgentParam("Execute SQL command id.", isRequired: true)] int sqlCommandId = 0,
            [AgentParam("Field receiving the complete API JSON.", isRequired: true)] int metadataFieldId = 0,
            [AgentParam("Separate field receiving the generated SQL.", isRequired: true)] int sqlFieldId = 0,
            [AgentParam("Exact saved Skill token from workflow_find_prompt_skills.", isRequired: true)] string requiredSkillToken = null,
            [AgentParam("Workflow field mapped to the API path parameter.", isRequired: true)] int inputFieldId = 0,
            [AgentParam("API path parameter name, e.g. entityId.", isRequired: true)] string pathParameterName = null)
        {
            try
            {
                if (!TryResolveWorkflow(context, workflowTransactionId, out var tid, out var dto, out var error))
                    return ApiIntegrationConfigBL.Fail(error);
                var commands = (dto.CommandActionList ?? new List<AppProjectWorkFlowActionExDto>()).ToList();
                var api = commands.FirstOrDefault(c => c.Id != null && Convert.ToInt32(c.Id) == apiCommandId);
                AppTransactionDataTransferSettingExDto transfer = null;
                if (api?.DataTransferSettingId > 0 && DataTransferSettingExists(api.DataTransferSettingId.Value, tid))
                    transfer = AppTransactionDataTransferSettingBL.RetrieveOneAppTransactionDataTransferSettingExDto(api.DataTransferSettingId.Value);
                var errors = WorkflowApiLlmSqlPipeline.Verify(commands, transfer, apiCommandId, llmCommandId, sqlCommandId,
                    metadataFieldId, sqlFieldId, requiredSkillToken);
                var fields = WorkflowParameterModel.RootUnit(dto)?.AppTransactionFieldList?.ToList() ?? new List<AppTransactionFieldExDto>();
                foreach (var fid in new[] { metadataFieldId, sqlFieldId })
                {
                    try { PromptLlmExecutionBL.ValidateResultField(fields.FirstOrDefault(f => Convert.ToInt32(f.Id) == fid)); }
                    catch (InvalidOperationException ex) { errors.Add("Field " + fid + ": " + ex.Message); }
                }
                if (!fields.Any(f => Convert.ToInt32(f.Id) == inputFieldId)
                    || string.IsNullOrWhiteSpace(pathParameterName)
                    || transfer?.AppTransactionSaveAsMappingList?.Any(m => m.IsBlankTargetField != true && m.SourceFiledId == inputFieldId
                        && string.Equals(m.Name, AppMasterDetailApiFormDataLoadBL.ApiPathParamPrefix + pathParameterName, StringComparison.OrdinalIgnoreCase)) != true)
                    errors.Add("API path parameter must be mapped from the actual workflow input field using 'Path Parameter - name'.");
                if (!int.TryParse(transfer?.InternalCode, out var operationId)
                    || AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(operationId)?.Id == null)
                    errors.Add("Data Transfer must reference an existing registered API operation.");
                var load = PromptLlmExecutionBL.CreateSkillLoader();
                var snapshot = new PromptLlmSkillSnapshot(load);
                foreach (var reference in PromptLlmSkillSnapshot.InlineReferences(requiredSkillToken))
                    snapshot.Resolve(reference);
                var llm = commands.FirstOrDefault(c => c.Id != null && Convert.ToInt32(c.Id) == llmCommandId);
                if (llm?.ActionAttribute?.LlmPrompt != null)
                {
                    try
                    {
                        // Use the executor's real parser/skill loader, with sample field values; no LLM call occurs.
                        PromptLlmExecutionBL.ResolvePrompt(llm.ActionAttribute.LlmPrompt,
                            fields.ToDictionary(f => Convert.ToInt32(f.Id), f => (object)("<Field " + f.Id + ">")),
                            "<LoopKey>", tid, "<RecordId>", snapshot);
                    }
                    catch (InvalidOperationException ex) { errors.Add(ex.Message); }
                }
                errors.AddRange(WorkflowValidator.Validate(commands, ResolveExternalCommands)
                    .Where(i => i.Severity == "error").Select(i => i.Message));
                return ApiIntegrationConfigBL.Ok(new { workflowTransactionId = tid, valid = errors.Count == 0,
                    errors, executionTested = false,
                    next = errors.Count == 0 ? "Saved pipeline bindings verified. This does not prove HTTP/LLM/SQL execution."
                        : "Continue configuring these gaps; do not report this Workflow as complete." });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }
    }
}
