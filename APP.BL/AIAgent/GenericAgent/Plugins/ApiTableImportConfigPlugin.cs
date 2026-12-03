using System;
using System.Collections.Generic;
using System.Linq;
using App.BL.AIAgent.GenericAgent.ApiProvider;
using APP.Components.Dto;
using APP.Components.EntityDto;
using APP.Framework.Plugin;
using ExchangeBL;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent.Plugins
{
    /// <summary>
    /// BuiltIn tools for ApiTableImportSetting (Path B — pure API → staging table import).
    /// LibraryKey: platform-data-integration-config.
    /// </summary>
    public class ApiTableImportConfigPlugin
    {
        public const string LibraryKey = "platform-data-integration-config"; // WorkflowConfigConstants.IntegrationLibraryKey

        [AgentTool("import_cfg_list_api_table_settings",
            "List ApiTableImportSetting rows (Path B pure IMPORT). Returns settingParameterId, actionCode, parent API, provider, generated tables. Read-only.")]
        public string ListApiTableSettings(
            AgentToolContext context = null,
            [AgentParam("Max rows (default 50, max 200).")] int? take = null)
        {
            _ = context;
            try
            {
                var n = take.GetValueOrDefault(50);
                if (n < 1) n = 50;
                if (n > 200) n = 200;
                var list = AppIntergrationSettingBL.RetrieveAllApiStagingTableImportSettingDtoList()
                    ?? new List<AppIntergrationSettingParameterExDto>();
                var rows = list.Take(n).Select(SummarizeListRow).ToList();
                return ApiIntegrationConfigBL.Ok(new { count = rows.Count, total = list.Count, settings = rows });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("import_cfg_get_api_table_setting",
            "Get one ApiTableImportSetting by settingParameterId: parent API, generated tables, node→table mapping summary, sample presence. Read-only.")]
        public string GetApiTableSetting(
            AgentToolContext context = null,
            [AgentParam("SettingParameterId of the ApiTableImportSetting.", isRequired: true)] int? settingParameterId = null)
        {
            _ = context;
            try
            {
                if (!settingParameterId.HasValue || settingParameterId.Value <= 0)
                    return ApiIntegrationConfigBL.Fail("settingParameterId is required.");
                var dto = LoadApiTableImportOrFail(settingParameterId.Value, out var err);
                if (dto == null) return ApiIntegrationConfigBL.Fail(err);
                return ApiIntegrationConfigBL.Ok(SummarizeDetail(dto));
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("import_cfg_create_from_api",
            "Create an ApiTableImportSetting from an existing API Operation (sample JSON → SchemaDataSetMapping → staging tables + scripts). " +
            "Path B prerequisite. Preview → ask_user → confirmed=true. Returns settingParameterId and generated table names.")]
        public string CreateFromApi(
            AgentToolContext context = null,
            [AgentParam("API Operation SettingParameterId (MappingInternalCode=ApiOperation).", isRequired: true)] int? apiOperationId = null,
            [AgentParam("When true, map onto existing tables instead of generating new staging tables (default false).")] bool? importToExistingTable = null,
            [AgentParam("Also run GenerateRuntimeSchema + CreateOrAlter tables (default true).")] bool? createTables = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            try
            {
                if (!apiOperationId.HasValue || apiOperationId.Value <= 0)
                    return ApiIntegrationConfigBL.Fail("apiOperationId is required.");
                var api = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(apiOperationId.Value);
                if (api == null || api.Id == null)
                    return ApiIntegrationConfigBL.Fail($"API Operation {apiOperationId} not found.");
                if (string.Equals(api.MappingInternalCode, EmAppIntergrationSettingParameterUsageType.ApiTableImportSetting.ToString(), StringComparison.OrdinalIgnoreCase))
                    return ApiIntegrationConfigBL.Fail($"SettingParameterId {apiOperationId} is already an ApiTableImportSetting. Pass the parent API Operation id instead.");
                if (string.IsNullOrWhiteSpace(api.JsonSampleData))
                    return ApiIntegrationConfigBL.Fail($"API Operation {apiOperationId} has no JsonSampleData. Capture a sample with api_cfg_capture_sample first.");

                var toExisting = importToExistingTable == true;
                var doTables = createTables != false;
                var preview = new
                {
                    action = "create_api_table_import_setting",
                    apiOperationId = apiOperationId.Value,
                    apiActionCode = api.ActionCode,
                    hasSample = true,
                    importToExistingTable = toExisting,
                    createTables = doTables && !toExisting,
                    note = "Creates MappingInternalCode=ApiTableImportSetting under the same provider, generates SchemaDataSetMapping from sample, optionally creates staging tables."
                };

                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                    return ApiIntegrationConfigBL.Preview(preview, "Will create ApiTableImportSetting from this API. ask_user then confirmed=true.");

                var create = AppIntergrationSettingBL.CreateStatingTableImportSettingFromApiOperation(apiOperationId.Value, toExisting);
                if (!create.IsSuccessfulWithResult || create.Object?.Id == null)
                    return ApiIntegrationConfigBL.Fail(ApiIntegrationConfigBL.ValidationMessages(create.ValidationResult)
                        ?? "CreateStatingTableImportSettingFromApiOperation failed.");

                var dto = create.Object;
                string tablesNote = null;
                if (doTables && !toExisting)
                {
                    var tables = DataExchangeSettingBL.GenerateTableAndScriptsFromSchemaDataSetMappingDto(dto);
                    if (!tables.IsSuccessfulWithResult)
                        return ApiIntegrationConfigBL.Fail(
                            "Import Setting " + dto.Id + " was created, but table generation failed: "
                            + (ApiIntegrationConfigBL.ValidationMessages(tables.ValidationResult) ?? "unknown error")
                            + ". Call import_cfg_ensure_tables later.");
                    dto = tables.Object ?? AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(dto.Id);
                    tablesNote = "tables+scripts generated";
                }

                return ApiIntegrationConfigBL.Ok(new
                {
                    created = true,
                    settingParameterId = Convert.ToInt32(dto.Id),
                    actionCode = dto.ActionCode,
                    tables = dto.SchemaDataSetMappingDto?.GeneratedTableNameList,
                    tablesNote,
                    next = "import_cfg_test_import with one query param, then Workflow add_task actionType 71 with restApiDbImportSettingId (QueryParamMappings use -1 for Iteration KEY)."
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("import_cfg_ensure_tables",
            "For an existing ApiTableImportSetting: generate runtime schema from SchemaDataSetMapping and create/alter staging tables + scripts. Preview → ask_user → confirmed=true.")]
        public string EnsureTables(
            AgentToolContext context = null,
            [AgentParam("ApiTableImportSetting SettingParameterId.", isRequired: true)] int? settingParameterId = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            _ = context;
            try
            {
                var dto = LoadApiTableImportOrFail(settingParameterId, out var err);
                if (dto == null) return ApiIntegrationConfigBL.Fail(err);
                var preview = new
                {
                    action = "ensure_tables",
                    settingParameterId = Convert.ToInt32(dto.Id),
                    tables = dto.SchemaDataSetMappingDto?.GeneratedTableNameList
                };
                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                    return ApiIntegrationConfigBL.Preview(preview, "Will create/alter staging tables for this Import Setting. ask_user then confirmed=true.");

                var result = DataExchangeSettingBL.GenerateTableAndScriptsFromSchemaDataSetMappingDto(dto);
                if (!result.IsSuccessfulWithResult)
                    return ApiIntegrationConfigBL.Fail(ApiIntegrationConfigBL.ValidationMessages(result.ValidationResult) ?? "Table generation failed.");
                var saved = result.Object ?? AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(dto.Id);
                return ApiIntegrationConfigBL.Ok(new
                {
                    ok = true,
                    settingParameterId = Convert.ToInt32(saved.Id),
                    tables = saved.SchemaDataSetMappingDto?.GeneratedTableNameList
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("import_cfg_test_import",
            "Live-test an ApiTableImportSetting: call the API (optional query/path JSON overrides) and write staging tables. " +
            "Pass queryParamsJson like {\"referenceid\":\"3981\"}. Preview → ask_user → confirmed=true. Does not configure Workflow.")]
        public string TestImport(
            AgentToolContext context = null,
            [AgentParam("ApiTableImportSetting SettingParameterId.", isRequired: true)] int? settingParameterId = null,
            [AgentParam("JSON object of query param overrides, e.g. {\"referenceid\":\"3981\"}.")] string queryParamsJson = null,
            [AgentParam("JSON object of path param overrides.")] string pathParamsJson = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            _ = context;
            try
            {
                var dto = LoadApiTableImportOrFail(settingParameterId, out var err);
                if (dto == null) return ApiIntegrationConfigBL.Fail(err);
                if (!TryParseStringDict(queryParamsJson, "queryParamsJson", out var query, out var qErr))
                    return ApiIntegrationConfigBL.Fail(qErr);
                if (!TryParseStringDict(pathParamsJson, "pathParamsJson", out var path, out var pErr))
                    return ApiIntegrationConfigBL.Fail(pErr);

                var preview = new
                {
                    action = "test_import",
                    settingParameterId = Convert.ToInt32(dto.Id),
                    actionCode = dto.ActionCode,
                    queryParams = query,
                    pathParams = path,
                    tables = dto.SchemaDataSetMappingDto?.GeneratedTableNameList,
                    warning = "Writes real rows into staging tables."
                };
                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                    return ApiIntegrationConfigBL.Preview(preview, "Will call the live API and import into staging tables. ask_user then confirmed=true.");

                var result = AppIntergrationSettingBL.ExecuteDataImportOnJsonFileTableImportSetting(
                    Convert.ToInt32(dto.Id),
                    query != null && query.Count > 0 ? query : null,
                    path != null && path.Count > 0 ? path : null,
                    null);
                if (!result.IsSuccessful)
                    return ApiIntegrationConfigBL.Fail(ApiIntegrationConfigBL.ValidationMessages(result.ValidationResult) ?? "Import failed.");
                return ApiIntegrationConfigBL.Ok(new
                {
                    imported = true,
                    settingParameterId = Convert.ToInt32(dto.Id),
                    message = "Execution Completed",
                    next = "If good, Workflow add_task 71 with restApiDbImportSettingId=" + dto.Id + " and queryParamMappingsJson e.g. {\"referenceid\":-1} under Iteration."
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        static AppIntergrationSettingParameterExDto LoadApiTableImportOrFail(int? id, out string error)
        {
            error = null;
            if (!id.HasValue || id.Value <= 0)
            {
                error = "settingParameterId is required.";
                return null;
            }
            var dto = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(id.Value);
            if (dto == null || dto.Id == null)
            {
                error = $"SettingParameterId {id} not found.";
                return null;
            }
            if (!string.Equals(dto.MappingInternalCode, EmAppIntergrationSettingParameterUsageType.ApiTableImportSetting.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                error = $"SettingParameterId {id} is MappingInternalCode='{dto.MappingInternalCode}', not ApiTableImportSetting.";
                return null;
            }
            return dto;
        }

        static object SummarizeListRow(AppIntergrationSettingParameterExDto dto) => new
        {
            settingParameterId = dto?.Id == null ? (int?)null : Convert.ToInt32(dto.Id),
            actionCode = dto?.ActionCode,
            parentOperationId = dto?.OtherSettingsDto?.ParentOperationId,
            parentOperationName = dto?.ParentOperationName,
            providerName = dto?.ProviderName,
            tables = dto?.SchemaDataSetMappingDto?.GeneratedTableNameList
        };

        static object SummarizeDetail(AppIntergrationSettingParameterExDto dto)
        {
            var mapping = dto.SchemaDataSetMappingDto;
            var nodes = mapping?.NodeSettingDtoList?
                .Select(n => new
                {
                    node = n.NodeName,
                    table = n.MappingToTableName,
                    processMode = n.ProcessMode,
                    propertyCount = n.Properties?.Count ?? 0,
                    createColumnCount = n.Properties?.Count(p => p.IsCreateColumn) ?? 0
                })
                .ToList();
            return new
            {
                settingParameterId = Convert.ToInt32(dto.Id),
                actionCode = dto.ActionCode,
                mappingInternalCode = dto.MappingInternalCode,
                parentOperationId = dto.OtherSettingsDto?.ParentOperationId,
                parentOperationName = dto.ParentOperationName,
                providerName = dto.ProviderName,
                tablePrefix = dto.TablePrefix,
                httpMethod = dto.HttpMethd,
                tables = mapping?.GeneratedTableNameList,
                rootNodeName = mapping?.RootNodeName,
                nodes,
                hasSample = !string.IsNullOrWhiteSpace(dto.JsonSampleData),
                pathB = "Workflow Type 71: restApiDbImportSettingId=" + dto.Id + "; QueryParamMapping field id -1 = Iteration KEY."
            };
        }

        static bool TryParseStringDict(string json, string fieldName, out Dictionary<string, string> dict, out string error)
        {
            dict = null;
            error = null;
            if (string.IsNullOrWhiteSpace(json)) return true;
            try
            {
                var jo = JObject.Parse(json);
                dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in jo.Properties())
                {
                    if (string.IsNullOrWhiteSpace(p.Name)) continue;
                    dict[p.Name] = p.Value?.Type == JTokenType.Null ? null : p.Value?.ToString();
                }
                return true;
            }
            catch (Exception ex)
            {
                error = fieldName + " must be a JSON object: " + ex.Message;
                return false;
            }
        }
    }
}
