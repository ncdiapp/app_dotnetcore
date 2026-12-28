using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using App.BL;
using App.BL.AIAgent.GenericAgent.ApiProvider;
using APP.Components.Dto;
using APP.Components.EntityDto;
using APP.Framework;
using APP.Framework.Plugin;
using ExchangeBL;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent.Plugins
{
    /// <summary>
    /// BuiltIn tools for JSON / API (SchemaDataSetMapping) Import Settings + Excel Phase 2 summaries.
    /// LibraryKey: platform-data-integration-config.
    /// Never returns full SchemaDataSetMapping (can be multi-MB).
    /// </summary>
    public class ApiTableImportConfigPlugin
    {
        public const string LibraryKey = "platform-data-integration-config";

        // ─── List / get (kind=api|json) ───────────────────────────────────────

        [AgentTool("import_cfg_list_settings",
            "List Import Settings. kind=api|json (default api). Returns settingParameterId, actionCode, tablePrefix, tables. Read-only. Prefer over legacy import_cfg_list_api_table_settings. " +
            "Optional context only — Workflow decides create vs modify in the handoff. " +
            "On CREATE: resolve ApiOperation by user/handoff URL (import_cfg_resolve_api_for_create) then create_from_api — " +
            "✗ FORBIDDEN: use ParentOperationId from a listed leftover (often deleted). " +
            "On MODIFY: load the Workflow-named settingParameterId. Do not invent create vs modify from this list.")]
        public string ListSettings(
            AgentToolContext context = null,
            [AgentParam("api | json (default api).")] string kind = null,
            [AgentParam("Max rows (default 50, max 200).")] int? take = null)
        {
            try
            {
                var refuse = ImportCreateBranchGateBL.TryRefuseLeftoverImportTool(context, "import_cfg_list_settings");
                if (refuse != null) return refuse;
                var k = NormalizeKind(kind) ?? ImportSettingConfigBL.KindApi;
                var n = ClampTake(take, 50, 200);
                List<AppIntergrationSettingParameterExDto> list;
                if (k == ImportSettingConfigBL.KindJson)
                    list = AppIntergrationSettingBL.RetrieveAllJsonFileTableImportSettingDtoList()
                        ?? new List<AppIntergrationSettingParameterExDto>();
                else
                    list = AppIntergrationSettingBL.RetrieveAllApiStagingTableImportSettingDtoList()
                        ?? new List<AppIntergrationSettingParameterExDto>();
                var rows = list.Take(n).Select(SummarizeListRow).ToList();
                return ApiIntegrationConfigBL.Ok(new { kind = k, count = rows.Count, total = list.Count, settings = rows });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("import_cfg_list_api_table_settings",
            "List ApiTableImportSetting rows (Path B). Alias of import_cfg_list_settings kind=api. Read-only.")]
        public string ListApiTableSettings(
            AgentToolContext context = null,
            [AgentParam("Max rows (default 50, max 200).")] int? take = null)
            => ListSettings(context, ImportSettingConfigBL.KindApi, take);

        [AgentTool("import_cfg_get_setting",
            "Get one Import Setting (JSON or API) by settingParameterId: kind, tables, compact node summary (no full Properties). Read-only. Prefer import_cfg_get_mapping_summary for node focus. " +
            "Optional reference only — if this fails (broken/orphaned setting), CONTINUE create_from_api / create_from_json_file; do not stop the branch.")]
        public string GetSetting(
            AgentToolContext context = null,
            [AgentParam("SettingParameterId.", isRequired: true)] int? settingParameterId = null)
        {
            try
            {
                var refuse = ImportCreateBranchGateBL.TryRefuseLeftoverImportTool(
                    context, "import_cfg_get_setting", settingParameterId);
                if (refuse != null) return refuse;
                var dto = LoadJsonOrApiImportOrFail(settingParameterId, out var err);
                if (dto == null) return ApiIntegrationConfigBL.FailContinueCreate(err);
                return ApiIntegrationConfigBL.Ok(SummarizeDetail(dto));
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.FailContinueCreate(ex.Message); }
        }

        [AgentTool("import_cfg_get_api_table_setting",
            "Get one ApiTableImportSetting. Alias of import_cfg_get_setting for API Path B. Read-only.")]
        public string GetApiTableSetting(
            AgentToolContext context = null,
            [AgentParam("SettingParameterId of the ApiTableImportSetting.", isRequired: true)] int? settingParameterId = null)
            => GetSetting(context, settingParameterId);

        // ─── Analyze / summary ───────────────────────────────────────────────

        [AgentTool("import_cfg_analyze_sample",
            "Analyze sample JSON into a compact tree with suggested ProcessMode (CreateTable / AggregateToParent / Ignore). " +
            "Pass settingParameterId (uses its JsonSampleData), or sampleJson, or apiOperationId. " +
            "JSON file samples ≤500 KB; API samples keep 500KB analyze cap. Never returns full mapping. Read-only.")]
        public string AnalyzeSample(
            AgentToolContext context = null,
            [AgentParam("Existing Import Setting id (reads JsonSampleData).")] int? settingParameterId = null,
            [AgentParam("API Operation SettingParameterId (reads its JsonSampleData).")] int? apiOperationId = null,
            [AgentParam("Raw sample JSON string (keep small; do not paste 50MB).")] string sampleJson = null,
            [AgentParam("Max tree depth (default 6).")] int? maxDepth = null)
        {
            _ = context;
            try
            {
                string sample = sampleJson;
                string source = "sampleJson";
                // Default raw paste to JSON-file sample limits; API sources override below.
                var kind = ImportSettingConfigBL.KindJson;
                if (string.IsNullOrWhiteSpace(sample) && settingParameterId.HasValue && settingParameterId.Value > 0)
                {
                    var dto = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(settingParameterId.Value);
                    if (dto == null) return ApiIntegrationConfigBL.Fail($"SettingParameterId {settingParameterId} not found.");
                    sample = dto.JsonSampleData;
                    source = "setting:" + settingParameterId.Value;
                    kind = ImportSettingConfigBL.KindOf(dto) ?? ImportSettingConfigBL.KindJson;
                }
                if (string.IsNullOrWhiteSpace(sample) && apiOperationId.HasValue && apiOperationId.Value > 0)
                {
                    var api = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(apiOperationId.Value);
                    if (api == null) return ApiIntegrationConfigBL.Fail($"API Operation {apiOperationId} not found.");
                    sample = api.JsonSampleData;
                    source = "apiOperation:" + apiOperationId.Value;
                    kind = ImportSettingConfigBL.KindApi;
                }
                if (string.IsNullOrWhiteSpace(sample))
                    return ApiIntegrationConfigBL.Fail("Provide settingParameterId, apiOperationId, or sampleJson.");

                // JSON file Import Setting: 500 KB. API Import Setting: keep prior 500KB analyze cap.
                if (kind == ImportSettingConfigBL.KindJson
                    && ImportSettingConfigBL.IsOversizedJsonFileSample(sample.Length))
                    return ApiIntegrationConfigBL.Fail(ImportSettingConfigBL.OversizedJsonFileSampleError(sample.Length));
                if (kind == ImportSettingConfigBL.KindApi
                    && sample.Length > ImportSettingConfigBL.MaxApiSampleChars)
                    return ApiIntegrationConfigBL.Fail("Sample too large for analyze (>500KB). Use a smaller sample or setting with trimmed JsonSampleData.");

                var analysis = ImportSettingConfigBL.AnalyzeSampleJson(sample, maxDepth.GetValueOrDefault(6));
                return ApiIntegrationConfigBL.Ok(new { source, analysis });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("import_cfg_get_mapping_summary",
            "Compact SchemaDataSetMapping summary for a setting: nodes[{node,processMode,table,logicalKeys,createColCount}]. " +
            "Optional node= exact NodeName returns that node's columns. NEVER returns full mapping. Read-only.")]
        public string GetMappingSummary(
            AgentToolContext context = null,
            [AgentParam("SettingParameterId.", isRequired: true)] int? settingParameterId = null,
            [AgentParam("Exact NodeName for column details.")] string node = null,
            [AgentParam("Max nodes (default 80, max 200).")] int? takeNodes = null)
        {
            try
            {
                var refuse = ImportCreateBranchGateBL.TryRefuseLeftoverImportTool(
                    context, "import_cfg_get_mapping_summary", settingParameterId);
                if (refuse != null) return refuse;
                var dto = LoadJsonOrApiImportOrFail(settingParameterId, out var err);
                if (dto == null) return ApiIntegrationConfigBL.FailContinueCreate(err);
                return ApiIntegrationConfigBL.Ok(ImportSettingConfigBL.MappingSummary(dto, node, takeNodes));
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.FailContinueCreate(ex.Message); }
        }

        [AgentTool("import_cfg_list_staging_tables",
            "List staging tables for an Import Setting (GeneratedTableNameList + row counts when possible). Read-only. " +
            "If load fails on an old setting, CONTINUE create_from_api — do not stop the branch.")]
        public string ListStagingTables(
            AgentToolContext context = null,
            [AgentParam("SettingParameterId.", isRequired: true)] int? settingParameterId = null)
        {
            try
            {
                var refuse = ImportCreateBranchGateBL.TryRefuseLeftoverImportTool(
                    context, "import_cfg_list_staging_tables", settingParameterId);
                if (refuse != null) return refuse;
                var dto = LoadJsonOrApiImportOrFail(settingParameterId, out var err);
                if (dto == null) return ApiIntegrationConfigBL.FailContinueCreate(err);
                var tables = ImportSettingConfigBL.ListStagingTables(dto);
                return ApiIntegrationConfigBL.Ok(new
                {
                    settingParameterId = Convert.ToInt32(dto.Id),
                    kind = ImportSettingConfigBL.KindOf(dto),
                    tablePrefix = dto.TablePrefix,
                    dataSourceId = dto.DataSourceId,
                    tables
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.FailContinueCreate(ex.Message); }
        }

        [AgentTool("import_cfg_preview_table_columns",
            "List columns of one staging table (INFORMATION_SCHEMA) to verify Aggregate/rollup columns. Read-only.")]
        public string PreviewTableColumns(
            AgentToolContext context = null,
            [AgentParam("SettingParameterId.", isRequired: true)] int? settingParameterId = null,
            [AgentParam("Full staging table name (e.g. JsonImportT2___profiles).", isRequired: true)] string tableName = null)
        {
            _ = context;
            try
            {
                var dto = LoadJsonOrApiImportOrFail(settingParameterId, out var err);
                if (dto == null) return ApiIntegrationConfigBL.FailContinueCreate(err);
                return ApiIntegrationConfigBL.Ok(ImportSettingConfigBL.PreviewTableColumns(dto, tableName));
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.FailContinueCreate(ex.Message); }
        }

        // ─── Create ──────────────────────────────────────────────────────────

        [AgentTool("import_cfg_resolve_api_for_create",
            "CREATE Import Setting helper: find live ApiOperation(s) by the user/handoff API URL. " +
            "Returns apiOperationId + hasSample + url. Prefer hasSample=true, then capture_sample if needed, then create_from_api. " +
            "✗ FORBIDDEN: resolve from import_cfg_list_settings / old Import Setting ParentOperationId (often deleted).")]
        public string ResolveApiForCreate(
            AgentToolContext context = null,
            [AgentParam("API URL from user request / handoff (full or distinctive path substring).", isRequired: true)] string apiUrl = null,
            [AgentParam("Max matches (default 20).")] int? take = null)
        {
            _ = context;
            try
            {
                var hint = (apiUrl ?? "").Trim();
                if (string.IsNullOrWhiteSpace(hint))
                    return ApiIntegrationConfigBL.FailCreateFromApiContinue(
                        "apiUrl is required.",
                        "Pass the List/Detail API URL from the handoff / user request. "
                        + "Then pick a live apiOperationId and import_cfg_create_from_api.");

                var n = Math.Clamp(take ?? 20, 1, 50);
                var matches = ApiIntegrationConfigBL.FindApiOperationsByUrlContains(hint, n);
                var rows = matches.Select(a => new
                {
                    apiOperationId = Convert.ToInt32(a.Id),
                    actionCode = a.ActionCode,
                    httpMethod = a.HttpMethd,
                    apiUrl = ApiIntegrationConfigBL.ApiUrlOf(a),
                    hasSample = !string.IsNullOrWhiteSpace(a.JsonSampleData),
                    sampleChars = a.JsonSampleData?.Length ?? 0,
                    providerId = a.IntergrationSettingId
                }).OrderByDescending(r => r.hasSample).ToList();

                if (rows.Count == 0)
                {
                    return ApiIntegrationConfigBL.Ok(new
                    {
                        count = 0,
                        apiUrl = hint,
                        apis = rows,
                        next = "No live ApiOperation matched this URL. "
                               + "api_cfg_upsert_api(apiConfig.apiUrl=this URL, …) → api_cfg_capture_sample → "
                               + "import_cfg_create_from_api. ✗ FORBIDDEN: use ParentOperationId from an old Import Setting."
                    });
                }

                var best = rows[0];
                return ApiIntegrationConfigBL.Ok(new
                {
                    count = rows.Count,
                    apiUrl = hint,
                    preferredApiOperationId = best.apiOperationId,
                    preferredHasSample = best.hasSample,
                    apis = rows,
                    next = best.hasSample
                        ? "REQUIRED NOW: import_cfg_create_from_api(apiOperationId=" + best.apiOperationId
                          + ", confirmed=true) — or preview first. Do NOT take ids from import_cfg_list_settings."
                        : "REQUIRED NOW: api_cfg_capture_sample(apiOperationId=" + best.apiOperationId
                          + ", confirmed=true) then import_cfg_create_from_api(apiOperationId="
                          + best.apiOperationId + ", confirmed=true)."
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("import_cfg_create_from_api",
            "Create a NEW ApiTableImportSetting from an existing API Operation (sample → SchemaDataSetMapping → staging tables). " +
            "Pass apiOperationId of a live ApiOperation, or apiUrl (from user/handoff) to resolve one. " +
            "Empty JsonSampleData → platform AUTO live-captures (Send Request); if that fails → ask_user Create new API vs Open existing (api_cfg_open). " +
            "✗ FORBIDDEN: pass an Import Setting id or ParentOperationId copied from import_cfg_list_settings leftovers. " +
            "Preview → ask_user → confirmed=true. " +
            "After create the PLATFORM asks Open Import Setting Editor vs Auto-suggest (same as JSON) — do not skip or invent mapping behind the user's back.")]
        public async Task<string> CreateFromApi(
            AgentToolContext context = null,
            [AgentParam("API Operation SettingParameterId (MappingInternalCode=ApiOperation).")] int? apiOperationId = null,
            [AgentParam("User/handoff API URL — resolves a live ApiOperation when id missing/orphaned.")] string apiUrl = null,
            [AgentParam("When true, map onto existing tables instead of generating new staging tables (default false).")] bool? importToExistingTable = null,
            [AgentParam("Also run GenerateRuntimeSchema + CreateOrAlter tables (default true).")] bool? createTables = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            try
            {
                var urlHint = (apiUrl ?? "").Trim();
                AppIntergrationSettingParameterExDto api = null;

                if (apiOperationId.HasValue && apiOperationId.Value > 0)
                    api = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(apiOperationId.Value);

                // Orphaned / wrong id (Import Setting leftover parent) → resolve by user URL.
                var idMissing = api?.Id == null;
                var idIsImportSetting = api != null && string.Equals(
                    api.MappingInternalCode,
                    EmAppIntergrationSettingParameterUsageType.ApiTableImportSetting.ToString(),
                    StringComparison.OrdinalIgnoreCase);

                if ((idMissing || idIsImportSetting) && !string.IsNullOrWhiteSpace(urlHint))
                {
                    var matches = ApiIntegrationConfigBL.FindApiOperationsByUrlContains(urlHint, 20);
                    api = matches
                        .OrderByDescending(a => !string.IsNullOrWhiteSpace(a.JsonSampleData))
                        .FirstOrDefault();
                    if (api?.Id != null)
                        apiOperationId = Convert.ToInt32(api.Id);
                }

                if (string.IsNullOrWhiteSpace(urlHint))
                {
                    var hints = ImportCreateBranchGateBL.GetApiUrlHints(context);
                    if (hints.Count > 0) urlHint = hints[0];
                }

                if (!apiOperationId.HasValue || apiOperationId.Value <= 0 || api?.Id == null)
                {
                    var hint = !string.IsNullOrWhiteSpace(urlHint)
                        ? urlHint
                        : "";
                    if (!string.IsNullOrWhiteSpace(hint))
                    {
                        var matches = ApiIntegrationConfigBL.FindApiOperationsByUrlContains(hint, 20);
                        if (matches.Count == 0)
                        {
                            return await ImportCreateBranchGateBL.OfferCreateNewOrOpenApiAsync(
                                    context, hint, null,
                                    "No live ApiOperation matched URL " + hint)
                                .ConfigureAwait(false);
                        }
                        api = matches
                            .OrderByDescending(a => !string.IsNullOrWhiteSpace(a.JsonSampleData))
                            .FirstOrDefault();
                        if (api?.Id != null)
                            apiOperationId = Convert.ToInt32(api.Id);
                    }
                }

                if (!apiOperationId.HasValue || apiOperationId.Value <= 0 || api?.Id == null)
                {
                    var hint = !string.IsNullOrWhiteSpace(urlHint)
                        ? urlHint
                        : "the List/Detail API URL from the handoff / user request";
                    return ApiIntegrationConfigBL.FailCreateFromApiContinue(
                        idMissing && apiOperationId.HasValue
                            ? $"API Operation {apiOperationId} not found (deleted/orphaned)."
                            : "apiOperationId is required (or pass apiUrl to resolve).",
                        "REQUIRED NOW: import_cfg_resolve_api_for_create(apiUrl=" + hint + ") "
                        + "or api_cfg_list_apis(urlContains=…). Use a LIVE ApiOperation id. "
                        + "If none: platform will ask Create new API vs Open existing. "
                        + "✗ FORBIDDEN: ParentOperationId from import_cfg_list_settings leftovers.");
                }

                if (idIsImportSetting && string.IsNullOrWhiteSpace(urlHint))
                    return ApiIntegrationConfigBL.FailCreateFromApiContinue(
                        $"SettingParameterId {apiOperationId} is an ApiTableImportSetting, not an ApiOperation.",
                        "REQUIRED NOW: import_cfg_resolve_api_for_create(apiUrl=<user/handoff URL>) "
                        + "then create_from_api(apiOperationId=…). ✗ FORBIDDEN: use Import Setting id as apiOperationId.");

                // Re-load after possible URL resolve
                api = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(apiOperationId.Value);
                if (api?.Id == null)
                    return ApiIntegrationConfigBL.FailCreateFromApiContinue(
                        $"API Operation {apiOperationId} not found.",
                        "REQUIRED NOW: import_cfg_resolve_api_for_create(apiUrl=<handoff URL>) — find a live ApiOperation. "
                        + "✗ FORBIDDEN: keep retrying a deleted id from an old Import Setting.");

                if (string.Equals(api.MappingInternalCode, EmAppIntergrationSettingParameterUsageType.ApiTableImportSetting.ToString(), StringComparison.OrdinalIgnoreCase))
                    return ApiIntegrationConfigBL.FailCreateFromApiContinue(
                        $"SettingParameterId {apiOperationId} is already an ApiTableImportSetting. Pass the parent API Operation id instead.",
                        "REQUIRED NOW: import_cfg_resolve_api_for_create(apiUrl=<handoff URL>) for a live ApiOperation id.");

                // Simple API fix: auto live Send Request (same as api_cfg_capture_sample) when sample empty.
                var needsSample = string.IsNullOrWhiteSpace(api.JsonSampleData)
                    || ApiLiveSampleGateBL.NeedsLiveCapture(context?.ChatSessionKey, apiOperationId.Value)
                    || ApiLiveSampleGateBL.RefuseMappingWithoutLiveSample(context?.ChatSessionKey, api) != null;
                if (needsSample)
                {
                    var capture = ApiIntegrationConfigBL.TryLiveCaptureSample(apiOperationId.Value);
                    if (capture.Ok)
                    {
                        ApiLiveSampleGateBL.MarkCaptured(context?.ChatSessionKey, apiOperationId.Value);
                        api = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(apiOperationId.Value)
                              ?? api;
                    }
                    else
                    {
                        var altUrl = !string.IsNullOrWhiteSpace(urlHint)
                            ? urlHint
                            : ApiIntegrationConfigBL.ApiUrlOf(api);
                        var alts = string.IsNullOrWhiteSpace(altUrl)
                            ? new List<AppIntergrationSettingParameterExDto>()
                            : ApiIntegrationConfigBL.FindApiOperationsByUrlContains(altUrl, 20)
                                .Where(a => a?.Id != null && Convert.ToInt32(a.Id) != apiOperationId.Value)
                                .ToList();
                        AppIntergrationSettingParameterExDto recovered = null;
                        foreach (var alt in alts)
                        {
                            var altId = Convert.ToInt32(alt.Id);
                            if (!string.IsNullOrWhiteSpace(alt.JsonSampleData))
                            {
                                recovered = alt;
                                break;
                            }
                            var altCap = ApiIntegrationConfigBL.TryLiveCaptureSample(altId);
                            if (altCap.Ok)
                            {
                                ApiLiveSampleGateBL.MarkCaptured(context?.ChatSessionKey, altId);
                                recovered = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(altId);
                                break;
                            }
                        }

                        if (recovered?.Id != null)
                        {
                            api = recovered;
                            apiOperationId = Convert.ToInt32(recovered.Id);
                        }
                        else
                        {
                            return await ImportCreateBranchGateBL.OfferCreateNewOrOpenApiAsync(
                                    context,
                                    altUrl,
                                    apiOperationId,
                                    capture.Error ?? "Live capture sample failed")
                                .ConfigureAwait(false);
                        }
                    }
                }

                if (string.IsNullOrWhiteSpace(api.JsonSampleData))
                {
                    return await ImportCreateBranchGateBL.OfferCreateNewOrOpenApiAsync(
                            context,
                            !string.IsNullOrWhiteSpace(urlHint) ? urlHint : ApiIntegrationConfigBL.ApiUrlOf(api),
                            apiOperationId,
                            "API still has empty JsonSampleData after live capture")
                        .ConfigureAwait(false);
                }

                var sampleError = ApiLiveSampleGateBL.RefuseMappingWithoutLiveSample(context?.ChatSessionKey, api);
                if (sampleError != null) return ApiIntegrationConfigBL.FailCreateFromApiContinue(sampleError);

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
                var settingId = Convert.ToInt32(dto.Id);
                // Platform GATE (not model ask_user): same as JSON — Open Editor vs Auto-suggest before mapping/tables.
                var gate = await ImportMappingUiGateBL.OfferAsync(
                        context, settingId, "API Import Setting", dto)
                    .ConfigureAwait(false);
                object opened = null;
                string next;
                // Defer staging-table create until Auto-suggest (or later ensure_tables after Open-Editor plan).
                if (ImportMappingUiGateBL.IsAutoSuggest(gate) && doTables && !toExisting)
                {
                    var tables = DataExchangeSettingBL.GenerateTableAndScriptsFromSchemaDataSetMappingDto(dto);
                    if (!tables.IsSuccessfulWithResult)
                        return ApiIntegrationConfigBL.Fail(
                            "Import Setting " + dto.Id + " was created, but table generation failed: "
                            + (ApiIntegrationConfigBL.ValidationMessages(tables.ValidationResult) ?? "unknown error")
                            + ". Call import_cfg_ensure_tables later.");
                    dto = tables.Object ?? AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(dto.Id);
                    tablesNote = "tables+scripts generated (after Auto-suggest GATE)";
                }
                else if (ImportMappingUiGateBL.IsOpenEditor(gate))
                {
                    tablesNote = "tables deferred until user confirms mapping in Import Setting Editor";
                }

                if (ImportMappingUiGateBL.IsOpenEditor(gate))
                {
                    opened = await TryOpenImportSettingEditorAsync(context, settingId, ImportSettingConfigBL.KindApi)
                        .ConfigureAwait(false);
                    var openedOk = opened != null && (
                        (opened as JObject)?.Value<bool?>("ok") == true
                        || (opened as JObject)?.Value<bool?>("opened") == true
                        || (opened as JObject)?.Value<bool?>("handedOff") == true);
                    if (!openedOk && opened is string os)
                        openedOk = os.IndexOf("\"opened\":true", StringComparison.OrdinalIgnoreCase) >= 0
                                   || os.IndexOf("\"handedOff\":true", StringComparison.OrdinalIgnoreCase) >= 0;
                    // Anonymous host payloads deserialize as JObject usually; also accept dynamic shapes.
                    if (!openedOk)
                    {
                        try
                        {
                            var jo = opened as JObject ?? JObject.FromObject(opened);
                            openedOk = jo.Value<bool?>("ok") == true
                                       || jo.Value<bool?>("opened") == true
                                       || jo.Value<bool?>("handedOff") == true;
                            opened = jo;
                        }
                        catch { /* keep openedOk false */ }
                    }
                    if (!openedOk)
                    {
                        return ApiIntegrationConfigBL.Fail(
                            "IMPORT_UI_OPEN_FAILED: user chose Open Import Setting Editor for setting #"
                            + settingId
                            + " but the Import Setting UI did not open. "
                            + "✗ FORBIDDEN: continue propose_mapping / apply_mapping_patch / ensure_tables in chat. "
                            + "Fix host dock / retry import_cfg_open(settingParameterId=" + settingId
                            + ", kind=api), then propose_mapping in the editor.");
                    }
                    next = "User chose Open Import Setting Editor — UI opened. "
                           + "STOP all further tools in THIS Workflow chat now (handedOff). "
                           + "Editor Configurator continues: propose_mapping → user confirms tables/columns → apply. "
                           + "✗ FORBIDDEN: apply_mapping_patch / ensure_tables here without that confirm.";
                }
                else if (ImportMappingUiGateBL.IsAutoSuggest(gate))
                {
                    next = "User chose Auto-suggest mapping in chat. "
                           + "IMMEDIATELY import_cfg_propose_mapping(settingParameterId=" + settingId
                           + ") — platform AUTO-APPLIES recommended mapping, then ensure_tables → test_import. "
                           + "✗ Do not ask Open Editor again.";
                }
                else
                {
                    next = "ApiTableImportSetting created (settingParameterId=" + settingId + ") but mapping UI GATE was not answered. "
                           + "REQUIRED: call import_cfg_propose_mapping — platform will re-ask Open Editor vs Auto-suggest. "
                           + "✗ FORBIDDEN: invent/apply mapping without that GATE.";
                }

                WorkflowFillReuseGateBL.MarkTrustedImportSetting(context, settingId);

                return ApiIntegrationConfigBL.Ok(new
                {
                    created = true,
                    kind = ImportSettingConfigBL.KindApi,
                    settingParameterId = settingId,
                    actionCode = dto.ActionCode,
                    tables = dto.SchemaDataSetMappingDto?.GeneratedTableNameList,
                    tablesNote,
                    mappingUiGate = gate,
                    importSettingOpened = opened,
                    next
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("import_cfg_pick_json_sample",
            "Resolve a JSON sample for create_from_json_file. JSON AI sample hard limit: 500 KB. " +
            "Default: call with NO suggestedPath to open the File Management picker (Upload new file — stays in File MGT, default folder, user may Change folder — OR Select existing from File Management). " +
            "Pass suggestedPath only when the user already typed an absolute path " +
            "(e.g. C:\\Users\\…\\file.json): if the APP server can read that path, returns localFilePath without opening the upload dialog; " +
            "otherwise opens the browser picker. Do NOT ask_user for a file path instead of opening the picker. " +
            "Do NOT ask the user to paste JSON. Then create_from_json_file(fileId or localFilePath). Dock only.")]
        public async Task<string> PickJsonSample(
            AgentToolContext context = null,
            [AgentParam("Absolute path the user named (Downloads / desktop). Prefer passing this whenever they gave a path.")] string suggestedPath = null)
        {
            // Same-machine / server-readable path: skip the upload dialog entirely.
            if (!string.IsNullOrWhiteSpace(suggestedPath))
            {
                var path = suggestedPath.Trim().Trim('"');
                if (System.IO.File.Exists(path))
                {
                    var fi = new System.IO.FileInfo(path);
                    if (ImportSettingConfigBL.IsOversizedJsonFileSample(fi.Length))
                        return ApiIntegrationConfigBL.Fail(ImportSettingConfigBL.OversizedJsonFileSampleError(fi.Length, fi.Name));
                    return ApiIntegrationConfigBL.Ok(new
                    {
                        ok = true,
                        source = "server-disk",
                        localFilePath = path,
                        fileName = fi.Name,
                        bytes = fi.Length,
                        next = "IMMEDIATELY call import_cfg_create_from_json_file(localFilePath=this path) — platform creates now (no Confirm card). No browser upload needed."
                    });
                }
            }

            var callbacks = AgentHitlBridge.Resolve(context?.ChatSessionKey);
            if (callbacks?.OnHostTool == null)
                return ApiIntegrationConfigBL.Fail(
                    "File Management picker is unavailable in this run (no host tool bridge). "
                    + "Stay on Import Setting Agent — do NOT hand off to App Builder. "
                    + "Ask the user to retry in Interactive chat, or pass an existing AppFile fileId / server-readable localFilePath."
                    + (string.IsNullOrWhiteSpace(suggestedPath)
                        ? ""
                        : " suggestedPath was not found on the APP server: " + suggestedPath.Trim().Trim('"')));
            var evt = new FormHostToolEvent
            {
                RequestId = Guid.NewGuid().ToString("N"),
                ToolName = "import_cfg_pick_json_sample",
                ArgsJson = JsonConvert.SerializeObject(new
                {
                    suggestedPath = string.IsNullOrWhiteSpace(suggestedPath) ? null : suggestedPath.Trim().Trim('"')
                })
            };
            try
            {
                var result = await callbacks.OnHostTool(evt).ConfigureAwait(false);
                return string.IsNullOrWhiteSpace(result) ? ApiIntegrationConfigBL.Fail("Empty host result.") : result;
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("import_cfg_create_from_json_file",
            "Create JsonFileTableImportSetting from AppFile fileId (REQUIRED after import_cfg_pick_json_sample) " +
            "OR localFilePath readable on the APP server. JSON AI sample hard limit: 500 KB " +
            "(structure sample only; runtime bulk import may use a larger filePath later). " +
            "✗ FORBIDDEN: sampleJson / invented JSON / model-authored fields — schema must come from a real user file. " +
            "Optional tablePrefix (default JsonImport), dataSourceId. " +
            "After pick_json_sample the user already chose the file — platform CREATES immediately (no Confirm card). " +
            "Pass dryRun=true only for a preview. Do NOT ask_user Confirm & Start Creating.")]
        public string CreateFromJsonFile(
            AgentToolContext context = null,
            [AgentParam("AppFile id of a JSON sample (from import_cfg_pick_json_sample).")] int? fileId = null,
            [AgentParam("Absolute path on the APP server machine (same host as API). Client Downloads paths usually fail — use pick tool instead.")] string localFilePath = null,
            [AgentParam("DEPRECATED — refused. Do not invent/paste sampleJson; use fileId or localFilePath.")] string sampleJson = null,
            [AgentParam("Staging TablePrefix (default JsonImport).")] string tablePrefix = null,
            [AgentParam("DataSourceRegisterId; default tenant default.")] int? dataSourceId = null,
            [AgentParam("Also create staging tables (default true).")] bool? createTables = null,
            [AgentParam("Action/display code override.")] string actionCode = null,
            [AgentParam("Ignored when fileId/localFilePath present — create is auto. Kept for older prompts.")] bool? confirmed = null,
            [AgentParam("true = preview only (no create)")] bool? dryRun = null)
        {
            _ = context;
            try
            {
                var hasFileId = fileId.HasValue && fileId.Value > 0;
                var hasLocalPath = !string.IsNullOrWhiteSpace(localFilePath);

                // Hard gate: never create schema from model-authored / pasted sampleJson.
                // Fields, table columns, and mappings must come from a real user sample file.
                if (!hasFileId && !hasLocalPath)
                {
                    if (!string.IsNullOrWhiteSpace(sampleJson))
                        return ApiIntegrationConfigBL.Fail(
                            "REFUSED: create_from_json_file(sampleJson=…) is forbidden — do not invent or paste sample JSON. "
                            + "Call import_cfg_pick_json_sample() with NO suggestedPath (opens Upload / Select in File MGT), "
                            + "then create_from_json_file(fileId=…). "
                            + "Only if the user already typed a server-readable absolute path: pick(suggestedPath) → create_from_json_file(localFilePath=…).");
                    return ApiIntegrationConfigBL.Fail(
                        "Provide fileId (preferred) or localFilePath on the APP server. "
                        + "Call import_cfg_pick_json_sample first for browser upload / File MGT select.");
                }

                if (!string.IsNullOrWhiteSpace(sampleJson) && !hasFileId)
                {
                    // Ignore leftover sampleJson when localFilePath is supplied — disk file is the source of truth.
                    sampleJson = null;
                }

                if (string.IsNullOrWhiteSpace(sampleJson) && !hasFileId && hasLocalPath)
                {
                    var path = localFilePath.Trim().Trim('"');
                    if (!System.IO.File.Exists(path))
                        return ApiIntegrationConfigBL.Fail(
                            "localFilePath not found on the APP server: " + path
                            + ". Browser/client paths (e.g. C:\\Users\\…\\Downloads) are not readable unless API runs on that same machine. Call import_cfg_pick_json_sample to upload instead.");
                    var fi = new System.IO.FileInfo(path);
                    if (ImportSettingConfigBL.IsOversizedJsonFileSample(fi.Length))
                        return ApiIntegrationConfigBL.Fail(ImportSettingConfigBL.OversizedJsonFileSampleError(fi.Length, fi.Name));
                    sampleJson = System.IO.File.ReadAllText(path);
                }

                if (!string.IsNullOrWhiteSpace(sampleJson)
                    && ImportSettingConfigBL.IsOversizedJsonFileSample(sampleJson.Length))
                    return ApiIntegrationConfigBL.Fail(ImportSettingConfigBL.OversizedJsonFileSampleError(sampleJson.Length));

                if (hasFileId)
                {
                    var sizeErr = RejectOversizedJsonAppFile(fileId.Value);
                    if (sizeErr != null) return sizeErr;
                }

                // Sample pick already confirmed the file — skip second Confirm & Start Creating card.
                if (dryRun == true)
                {
                    return ApiIntegrationConfigBL.Preview(new
                    {
                        action = "create_json_file_table_import_setting",
                        fileId = hasFileId ? fileId : null,
                        localFilePath = hasLocalPath ? localFilePath.Trim().Trim('"') : null,
                        hasSampleJson = !string.IsNullOrWhiteSpace(sampleJson),
                        sampleChars = sampleJson?.Length ?? 0,
                        tablePrefix = string.IsNullOrWhiteSpace(tablePrefix) ? "JsonImport" : tablePrefix.Trim(),
                        dataSourceId,
                        createTables = createTables != false,
                        actionCode
                    }, "dryRun preview only — call again without dryRun to create (no ask_user Confirm needed).");
                }
                _ = confirmed; // accepted for older agent prompts; not required after pick

                AppIntergrationSettingParameterExDto dto;
                if (hasFileId)
                {
                    var create = AppIntergrationSettingBL.CreateJsonFileDatabaseTableImportSettingByFileId(fileId.Value, dataSourceId, false);
                    if (!create.IsSuccessfulWithResult || create.Object?.Id == null)
                        return ApiIntegrationConfigBL.Fail(ApiIntegrationConfigBL.ValidationMessages(create.ValidationResult)
                            ?? "Create JsonFileTableImportSetting failed.");
                    dto = create.Object;
                }
                else
                {
                    var pathForName = string.IsNullOrWhiteSpace(localFilePath) ? null : localFilePath.Trim().Trim('"');
                    var originalFileName = !string.IsNullOrWhiteSpace(pathForName)
                        ? System.IO.Path.GetFileName(pathForName)
                        : null;
                    var defaultAction = !string.IsNullOrWhiteSpace(originalFileName)
                        ? System.IO.Path.GetFileNameWithoutExtension(originalFileName) + "_json"
                        : "JsonImport_" + DateTime.UtcNow.ToString("yyyyMMddHHmmss");
                    var neo = new AppIntergrationSettingParameterExDto
                    {
                        JsonSampleData = sampleJson,
                        DataSourceId = dataSourceId,
                        ActionCode = string.IsNullOrWhiteSpace(actionCode) ? defaultAction : actionCode.Trim(),
                        TablePrefix = string.IsNullOrWhiteSpace(tablePrefix) ? "JsonImport" : tablePrefix.Trim(),
                        ExternalFieldName = originalFileName ?? ""
                    };
                    var create = AppIntergrationSettingBL.CreateJsonDatabaseTableImportSettingFromJsonText(neo);
                    if (!create.IsSuccessfulWithResult || create.Object?.Id == null)
                        return ApiIntegrationConfigBL.Fail(ApiIntegrationConfigBL.ValidationMessages(create.ValidationResult)
                            ?? "Create JsonFileTableImportSetting failed.");
                    dto = create.Object;
                }
                if (!string.IsNullOrWhiteSpace(tablePrefix) && !string.Equals(dto.TablePrefix, tablePrefix.Trim(), StringComparison.Ordinal))
                {
                    dto.TablePrefix = tablePrefix.Trim();
                    dto.IsModified = true;
                    var save = AppIntergrationSettingBL.SaveAppIntergrationSettingParameterExDto(dto);
                    if (save.IsSuccessfulWithResult) dto = save.Object;
                }
                if (!string.IsNullOrWhiteSpace(actionCode) && !string.Equals(dto.ActionCode, actionCode.Trim(), StringComparison.Ordinal))
                {
                    dto.ActionCode = actionCode.Trim();
                    dto.IsModified = true;
                    var save = AppIntergrationSettingBL.SaveAppIntergrationSettingParameterExDto(dto);
                    if (save.IsSuccessfulWithResult) dto = save.Object;
                }

                string tablesNote = null;
                if (createTables != false)
                {
                    var tables = DataExchangeSettingBL.GenerateTableAndScriptsFromSchemaDataSetMappingDto(dto);
                    if (!tables.IsSuccessfulWithResult)
                        tablesNote = "created but table generation failed: "
                            + (ApiIntegrationConfigBL.ValidationMessages(tables.ValidationResult) ?? "unknown")
                            + ". Call import_cfg_ensure_tables later.";
                    else
                    {
                        dto = tables.Object ?? AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(dto.Id);
                        tablesNote = "tables+scripts generated";
                    }
                }

                var createdJsonId = Convert.ToInt32(dto.Id);
                WorkflowFillReuseGateBL.MarkTrustedImportSetting(context, createdJsonId);

                return ApiIntegrationConfigBL.Ok(new
                {
                    created = true,
                    kind = ImportSettingConfigBL.KindJson,
                    settingParameterId = createdJsonId,
                    actionCode = dto.ActionCode,
                    tablePrefix = dto.TablePrefix,
                    tables = dto.SchemaDataSetMappingDto?.GeneratedTableNameList,
                    tablesNote,
                    next = "Setting created (settingParameterId=" + createdJsonId + "). " +
                           "If HostContext.mode=list: request_import_setting_reload NOW. " +
                           "REQUIRED GATE ask_user ONCE (exactly 2, mode=single_choice, ui=button_group) — UI build vs auto build: " +
                           "Prompt MUST be: 'Choose how to configure schema mapping:' (never say 'How would you like to proceed'). " +
                           "optionsJson: [{id:'open_editor',display:'Open Import Setting Editor — visual mapping UI'}," +
                           "{id:'auto_suggest',display:'Auto-suggest mapping here — stay in chat, apply agent recommendations'}]. " +
                           "If Open → import_cfg_open then propose_mapping (editor keeps plan ask). " +
                           "If Auto → IMMEDIATELY import_cfg_propose_mapping — platform AUTO-APPLIES recommended mapping (no second ask_user for plans / Open UI). " +
                           "Then follow next → ensure_tables → test_import. " +
                           "✗ FORBIDDEN: after Auto-suggest, ask_user again for plan_full/plan_core or Open Editor vs follow suggestions. " +
                           "✗ Do NOT propose_specialist_handoff(returnToCaller=true) until ensure_tables has GeneratedTableNameList. " +
                           "✗ Do NOT skip this GATE before propose_mapping (unless HostContext.mode=editor already)."
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        // ─── Mapping propose / apply / reset ─────────────────────────────────

        [AgentTool("import_cfg_propose_mapping",
            "Propose ProcessMode + Logical Keys (logicalKeys per CreateTable from field names / sample uniqueness). " +
            "Never CreateTable for nodes with zero scalar/column fields — those are Ignore. " +
            "Platform enforces Open Editor vs Auto-suggest GATE first (JSON and API). " +
            "Auto-suggest / chat-only: platform AUTO-APPLIES only after that GATE. " +
            "Editor open / Open Editor chosen: return plans for ask_user (tables/columns/Logical Keys) — do NOT silent-apply. " +
            "Do NOT mix 'Open Import Setting Editor' into the plan ask.")]
        public async Task<string> ProposeMapping(
            AgentToolContext context = null,
            [AgentParam("SettingParameterId.", isRequired: true)] int? settingParameterId = null,
            [AgentParam("User preference e.g. lean, full, 'only profiles+images'.")] string preference = null)
        {
            try
            {
                var dto = LoadJsonOrApiImportOrFail(settingParameterId, out var err);
                if (dto == null) return ApiIntegrationConfigBL.Fail(err);

                var settingId = Convert.ToInt32(dto.Id);
                var kind = ImportSettingConfigBL.KindOf(dto) ?? "Import Setting";
                var proposalObj = ImportSettingConfigBL.ProposeMapping(dto, preference);
                var editorOpen = ImportSettingConfigBL.IsImportSettingEditorHost(
                    FormHostContextStore.Get(context?.ChatSessionKey));

                // Hard GATE: never silent-apply mapping until user chose Open Editor vs Auto-suggest.
                var gate = await ImportMappingUiGateBL.EnsureBeforeChatAutoApplyAsync(
                    context, settingId, kind + " Import Setting", dto).ConfigureAwait(false);

                if (ImportMappingUiGateBL.IsOpenEditor(gate) || editorOpen)
                {
                    object opened = null;
                    if (!editorOpen)
                    {
                        opened = await TryOpenImportSettingEditorAsync(context, settingId, kind)
                            .ConfigureAwait(false);
                        var openJo = opened as JObject;
                        if (openJo == null && opened != null)
                        {
                            try { openJo = JObject.FromObject(opened); opened = openJo; } catch { /* ignore */ }
                        }
                        var openOk = openJo != null && (
                            openJo.Value<bool?>("ok") == true
                            || openJo.Value<bool?>("opened") == true
                            || openJo.Value<bool?>("handedOff") == true);
                        if (!openOk && !editorOpen)
                        {
                            return ApiIntegrationConfigBL.Fail(
                                "IMPORT_UI_OPEN_FAILED: Open Editor was chosen but Import Setting UI is not open. "
                                + "Retry import_cfg_open(settingParameterId=" + settingId + "). "
                                + "✗ FORBIDDEN: auto-apply mapping in chat.");
                        }
                    }

                    // Platform asks mapping plan (do not rely on model ask_user / silent apply).
                    var planPick = await OfferOpenEditorMappingPlanAsync(context, settingId, proposalObj, dto)
                        .ConfigureAwait(false);
                    if (planPick == null)
                    {
                        var joPending = proposalObj == null
                            ? new JObject()
                            : (proposalObj as JObject) ?? JObject.FromObject(proposalObj);
                        joPending["mappingUiGate"] = ImportMappingUiGateBL.OpenEditorId;
                        joPending["autoApplied"] = false;
                        joPending["settingParameterId"] = settingId;
                        if (opened != null) joPending["importSettingOpened"] = JToken.FromObject(opened);
                        joPending["next"] =
                            "Open Editor path — waiting for mapping plan confirm. "
                            + "Do NOT apply_mapping_patch / ensure_tables yet.";
                        return ApiIntegrationConfigBL.Ok(joPending);
                    }

                    if (string.Equals(planPick, "configure_myself", StringComparison.OrdinalIgnoreCase))
                    {
                        ImportMappingUiGateBL.MarkMappingPlanConfirmed(context?.ChatSessionKey, settingId);
                        return ApiIntegrationConfigBL.Ok(new
                        {
                            proposed = true,
                            autoApplied = false,
                            mappingUiGate = ImportMappingUiGateBL.OpenEditorId,
                            settingParameterId = settingId,
                            userWillConfigureInEditor = true,
                            next = "User will adjust tables/columns in the left editor. STOP and wait. "
                                   + "When they say ready: import_cfg_ensure_tables after inspect."
                        });
                    }

                    // plan_full / plan_core — apply now after explicit platform confirm.
                    ImportMappingUiGateBL.MarkMappingPlanConfirmed(context?.ChatSessionKey, settingId);
                    var pref = string.Equals(planPick, "plan_core", StringComparison.OrdinalIgnoreCase)
                        ? "lean"
                        : null;
                    var planned = ImportSettingConfigBL.ProposeMapping(dto, pref);
                    var planPatches = ImportSettingConfigBL.ExtractPatchesArray(planned);
                    if (planPatches == null || planPatches.Count == 0)
                        return ApiIntegrationConfigBL.Fail("Mapping plan produced no patches.");
                    var planFail = ImportSettingConfigBL.ApplyMappingPatch(
                        dto, planPatches, null, out var planApplied, out var planBigint);
                    if (planFail != null) return ApiIntegrationConfigBL.Fail(planFail);
                    var planFresh = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(dto.Id);
                    return ApiIntegrationConfigBL.Ok(new
                    {
                        proposed = true,
                        autoApplied = true,
                        mappingUiGate = ImportMappingUiGateBL.OpenEditorId,
                        mappingPlan = planPick,
                        settingParameterId = settingId,
                        patchesApplied = planApplied,
                        bigintOverwritesFromSample = planBigint,
                        summary = ImportSettingConfigBL.MappingSummary(planFresh ?? dto, null, 40),
                        importSettingOpened = opened,
                        next = ImportSettingConfigBL.PostMappingSyncAskNext(true)
                    });
                }

                if (!ImportMappingUiGateBL.IsAutoSuggest(gate))
                {
                    return ApiIntegrationConfigBL.Fail(
                        "MAPPING_UI_GATE_REQUIRED: ask the user Open Import Setting Editor vs Auto-suggest mapping "
                        + "(platform GATE) before applying ProcessMode/columns. "
                        + "Retry import_cfg_propose_mapping after the user answers — do not invent mapping silently.");
                }

                // Auto-suggest / chat-only: user already chose recommended path at GATE — apply now.
                {
                    var patches = ImportSettingConfigBL.ExtractPatchesArray(proposalObj);
                    if (patches == null || patches.Count == 0)
                        return ApiIntegrationConfigBL.Fail(
                            "propose_mapping produced no patches to auto-apply. Retry with preference or open the editor.");

                    var fail = ImportSettingConfigBL.ApplyMappingPatch(dto, patches, null, out var applied, out var bigintOverwrites);
                    if (fail != null) return ApiIntegrationConfigBL.Fail(fail);

                    var fresh = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(dto.Id);
                    object hostReload = null;
                    var callbacks = AgentHitlBridge.Resolve(context?.ChatSessionKey);
                    if (callbacks?.OnHostTool != null)
                    {
                        try
                        {
                            var reloadEvt = new FormHostToolEvent
                            {
                                RequestId = Guid.NewGuid().ToString("N"),
                                ToolName = "request_import_setting_reload",
                                ArgsJson = JsonConvert.SerializeObject(new { immediate = true })
                            };
                            var hostRaw = await callbacks.OnHostTool(reloadEvt).ConfigureAwait(false);
                            if (!string.IsNullOrWhiteSpace(hostRaw))
                            {
                                try { hostReload = JsonConvert.DeserializeObject(hostRaw); }
                                catch { hostReload = hostRaw; }
                            }
                        }
                        catch (Exception hex)
                        {
                            hostReload = new { ok = false, error = hex.Message };
                        }
                    }

                    return ApiIntegrationConfigBL.Ok(new
                    {
                        proposed = true,
                        autoApplied = true,
                        mappingUiGate = ImportMappingUiGateBL.AutoSuggestId,
                        settingParameterId = settingId,
                        patchesApplied = applied,
                        bigintOverwritesFromSample = bigintOverwrites,
                        summary = ImportSettingConfigBL.MappingSummary(fresh ?? dto, null, 40),
                        leftEditorReloaded = hostReload,
                        importSettingEditorOpen = false,
                        next = "Auto-suggest path — mapping AUTO-APPLIED (no plan ask_user). " +
                               "✗ FORBIDDEN: ask_user Open Editor vs Auto-suggest / plan_full / configure-myself again. " +
                               ImportSettingConfigBL.PostMappingSyncAskNext(false)
                    });
                }
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("import_cfg_apply_mapping_patch",
            "Apply mapping patches: processMode, logicalKeys, rollUpToParentNodeName, mappingToTableName, columns; optional tablePrefix. " +
            "Preferred: pass patchesJson from the last import_cfg_propose_mapping.patches. " +
            "If the user JUST chose a mapping plan (plan_full / plan_core / Auto-suggest) you may omit patchesJson and pass planPreference=plan_full|plan_core — " +
            "or omit both and the tool regenerates the full recommended proposal. " +
            "Call with confirmed=true immediately after plan pick — do NOT ask 'Confirm Mapping Patches' again. " +
            "Chat-only / Auto-suggest: then continue Sync → test_import. Does NOT return full SchemaDataSetMapping.")]
        public async Task<string> ApplyMappingPatch(
            AgentToolContext context = null,
            [AgentParam("SettingParameterId.", isRequired: true)] int? settingParameterId = null,
            [AgentParam("JSON array of {node, processMode, rollUpToParentNodeName?, mappingToTableName?, logicalKeys?: string[], columns?}. From propose_mapping.patches.")] string patchesJson = null,
            [AgentParam("Optional TablePrefix override.")] string tablePrefix = null,
            [AgentParam("When patchesJson omitted after plan pick: plan_full (default) | plan_core (lean).")] string planPreference = null,
            [AgentParam("true = apply now (use true right after user picked a mapping plan).")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            try
            {
                var refuse = ImportCreateBranchGateBL.TryRefuseLeftoverImportTool(
                    context, "import_cfg_apply_mapping_patch", settingParameterId);
                if (refuse != null) return refuse;
                var dto = LoadJsonOrApiImportOrFail(settingParameterId, out var err);
                if (dto == null) return ApiIntegrationConfigBL.Fail(err);

                var settingIdForGate = Convert.ToInt32(dto.Id);
                var openEditorBlock = ImportMappingUiGateBL.RefuseWriteUntilOpenEditorPlanConfirmed(
                    context?.ChatSessionKey, settingIdForGate, "apply_mapping_patch");
                if (openEditorBlock != null)
                    return ApiIntegrationConfigBL.Fail(openEditorBlock);

                JArray patches = null;
                if (!string.IsNullOrWhiteSpace(patchesJson))
                {
                    try { patches = JArray.Parse(patchesJson); }
                    catch (Exception ex) { return ApiIntegrationConfigBL.Fail("patchesJson must be a JSON array: " + ex.Message); }
                }

                // Agent often calls apply(confirmed=true) after plan pick without re-passing patchesJson.
                string patchesSource = "patchesJson";
                if ((patches == null || patches.Count == 0) && string.IsNullOrWhiteSpace(tablePrefix))
                {
                    var pref = (planPreference ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(pref)
                        || pref.Equals("plan_full", StringComparison.OrdinalIgnoreCase)
                        || pref.Equals("full", StringComparison.OrdinalIgnoreCase)
                        || pref.Equals("auto_suggest", StringComparison.OrdinalIgnoreCase)
                        || pref.Equals("recommended", StringComparison.OrdinalIgnoreCase))
                        pref = null; // full recommended
                    else if (pref.Equals("plan_core", StringComparison.OrdinalIgnoreCase)
                             || pref.Equals("core", StringComparison.OrdinalIgnoreCase)
                             || pref.Equals("lean", StringComparison.OrdinalIgnoreCase))
                        pref = "lean";

                    var proposed = ImportSettingConfigBL.ProposeMapping(dto, pref);
                    patches = ImportSettingConfigBL.ExtractPatchesArray(proposed);
                    patchesSource = string.IsNullOrWhiteSpace(planPreference) ? "auto:propose_mapping(full)" : ("auto:propose_mapping(" + planPreference.Trim() + ")");
                    if (patches == null || patches.Count == 0)
                        return ApiIntegrationConfigBL.Fail(
                            "patchesJson is required (or pass planPreference=plan_full|plan_core). "
                            + "Call import_cfg_propose_mapping first, then apply with that patches array + confirmed=true.");
                }

                var preview = new
                {
                    action = "apply_mapping_patch",
                    settingParameterId = Convert.ToInt32(dto.Id),
                    patchCount = patches?.Count ?? 0,
                    patchesSource,
                    tablePrefix,
                    sample = patches?.Take(5)
                };
                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                    return ApiIntegrationConfigBL.Preview(preview,
                        "Will save SchemaDataSetMapping patches. " +
                        "If the user already picked a mapping plan in ask_user, call again with confirmed=true NOW — do not ask 'Confirm Mapping Patches' again.");

                var fail = ImportSettingConfigBL.ApplyMappingPatch(dto, patches, tablePrefix, out var applied, out var bigintOverwrites);
                if (fail != null) return ApiIntegrationConfigBL.Fail(fail);

                var fresh = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(dto.Id);

                // Reload left editor NOW so Create Table / Logical Keys / bigint Overwrite are visible before Review/Sync ask_user.
                object hostReload = null;
                var callbacks = AgentHitlBridge.Resolve(context?.ChatSessionKey);
                if (callbacks?.OnHostTool != null)
                {
                    try
                    {
                        var reloadEvt = new FormHostToolEvent
                        {
                            RequestId = Guid.NewGuid().ToString("N"),
                            ToolName = "request_import_setting_reload",
                            ArgsJson = JsonConvert.SerializeObject(new { immediate = true })
                        };
                        var hostRaw = await callbacks.OnHostTool(reloadEvt).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(hostRaw))
                        {
                            try { hostReload = JsonConvert.DeserializeObject(hostRaw); }
                            catch { hostReload = hostRaw; }
                        }
                    }
                    catch (Exception hex)
                    {
                        hostReload = new { ok = false, error = hex.Message };
                    }
                }

                var editorOpen = ImportSettingConfigBL.IsImportSettingEditorHost(
                    FormHostContextStore.Get(context?.ChatSessionKey));
                return ApiIntegrationConfigBL.Ok(new
                {
                    applied = true,
                    settingParameterId = Convert.ToInt32(dto.Id),
                    patchesApplied = applied,
                    tablePrefix = fresh?.TablePrefix,
                    bigintOverwritesFromSample = bigintOverwrites,
                    summary = ImportSettingConfigBL.MappingSummary(fresh ?? dto, null, 40),
                    leftEditorReloaded = hostReload,
                    importSettingEditorOpen = editorOpen,
                    next = "Do NOT put Overwrite Type details into ask_user options. " +
                           "Briefly note Logical Keys; Overwrite Type is already applied from sample (see bigintOverwritesFromSample). " +
                           "NEVER change Overwrite Type / mapping during Import — fix at mapping step, then Sync, then Import. " +
                           ImportSettingConfigBL.PostMappingSyncAskNext(editorOpen)
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("import_cfg_reset_from_sample",
            "Regenerate SchemaDataSetMapping from current JsonSampleData (UI Reset To Default Mapping). Destructive to custom ProcessModes. Preview → ask_user → confirmed=true.")]
        public string ResetFromSample(
            AgentToolContext context = null,
            [AgentParam("SettingParameterId.", isRequired: true)] int? settingParameterId = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            try
            {
                var refuse = ImportCreateBranchGateBL.TryRefuseLeftoverImportTool(
                    context, "import_cfg_reset_from_sample", settingParameterId);
                if (refuse != null) return refuse;
                var dto = LoadJsonOrApiImportOrFail(settingParameterId, out var err);
                if (dto == null) return ApiIntegrationConfigBL.Fail(err);
                if (string.IsNullOrWhiteSpace(dto.JsonSampleData))
                    return ApiIntegrationConfigBL.Fail("Setting has no JsonSampleData.");

                var preview = new
                {
                    action = "reset_from_sample",
                    settingParameterId = Convert.ToInt32(dto.Id),
                    warning = "Rebuilds mapping from sample; custom ProcessMode/Aggregate choices are lost."
                };
                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                    return ApiIntegrationConfigBL.Preview(preview, "Will reset SchemaDataSetMapping from sample. ask_user then confirmed=true.");

                var result = DataExchangeSettingBL.GenerateDefaultSchemaAndDataSetMappingFromSampleJson(dto);
                if (!result.IsSuccessfulWithResult)
                    return ApiIntegrationConfigBL.Fail(ApiIntegrationConfigBL.ValidationMessages(result.ValidationResult) ?? "Reset failed.");
                var saved = result.Object ?? AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(dto.Id);
                return ApiIntegrationConfigBL.Ok(new
                {
                    reset = true,
                    settingParameterId = Convert.ToInt32(saved.Id),
                    summary = ImportSettingConfigBL.MappingSummary(saved, null, 40)
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("import_cfg_update_sample",
            "Replace JsonSampleData from fileId (preferred for JSON File Import Setting) or sampleJson (API Import Setting only). " +
            "JSON File: call import_cfg_pick_json_sample then update_sample(fileId) — never invent/paste sampleJson. " +
            "Does not auto-reset mapping. Preview → ask_user → confirmed=true.")]
        public string UpdateSample(
            AgentToolContext context = null,
            [AgentParam("SettingParameterId.", isRequired: true)] int? settingParameterId = null,
            [AgentParam("API Import Setting only — refused for JSON File Import Setting. Prefer fileId.")] string sampleJson = null,
            [AgentParam("AppFile id to load as sample (required for JSON File Import Setting).")] int? fileId = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            try
            {
                var refuse = ImportCreateBranchGateBL.TryRefuseLeftoverImportTool(
                    context, "import_cfg_update_sample", settingParameterId);
                if (refuse != null) return refuse;
                var dto = LoadJsonOrApiImportOrFail(settingParameterId, out var err);
                if (dto == null) return ApiIntegrationConfigBL.Fail(err);

                var kind = ImportSettingConfigBL.KindOf(dto);
                var hasFileId = fileId.HasValue && fileId.Value > 0;

                // JSON File Import Setting: sample must come from AppFile — block model-invented JSON.
                if (kind == ImportSettingConfigBL.KindJson && !hasFileId)
                {
                    if (!string.IsNullOrWhiteSpace(sampleJson))
                        return ApiIntegrationConfigBL.Fail(
                            "REFUSED: update_sample(sampleJson=…) is forbidden for JSON File Import Setting — do not invent or paste sample JSON. "
                            + "Call import_cfg_pick_json_sample() then update_sample(fileId=…).");
                    return ApiIntegrationConfigBL.Fail(
                        "For JSON File Import Setting provide fileId from import_cfg_pick_json_sample.");
                }

                string nextSample = null;
                if (hasFileId)
                {
                    var fileExDto = AppFileBL.RetrieveOneLatestAppFileExDto(fileId.Value);
                    if (fileExDto == null || string.IsNullOrEmpty(fileExDto.OriginalFilePath))
                        return ApiIntegrationConfigBL.Fail("File not found or has no path.");
                    var full = AppCompanyBL.GetMyCompanyImagePath() + fileExDto.OriginalFilePath;
                    var buffer = StreamHelper.FileToByteArray(full);
                    if (buffer == null) return ApiIntegrationConfigBL.Fail("Cannot read file.");
                    nextSample = System.Text.Encoding.UTF8.GetString(buffer);
                }
                else
                {
                    nextSample = sampleJson;
                }
                if (string.IsNullOrWhiteSpace(nextSample))
                    return ApiIntegrationConfigBL.Fail(
                        kind == ImportSettingConfigBL.KindApi
                            ? "Provide sampleJson or fileId."
                            : "Provide fileId from import_cfg_pick_json_sample.");

                if (kind == ImportSettingConfigBL.KindJson
                    && ImportSettingConfigBL.IsOversizedJsonFileSample(nextSample.Length))
                    return ApiIntegrationConfigBL.Fail(ImportSettingConfigBL.OversizedJsonFileSampleError(nextSample.Length));
                if (kind == ImportSettingConfigBL.KindApi
                    && nextSample.Length > ImportSettingConfigBL.MaxApiSampleChars)
                    return ApiIntegrationConfigBL.Fail("Sample too large (>500KB) for JsonSampleData. Keep a small sample; use filePath for bulk test import.");

                var preview = new
                {
                    action = "update_sample",
                    settingParameterId = Convert.ToInt32(dto.Id),
                    sampleChars = nextSample.Length,
                    note = "Mapping is NOT reset. Call import_cfg_reset_from_sample if structure changed."
                };
                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                    return ApiIntegrationConfigBL.Preview(preview, "Will update JsonSampleData. ask_user then confirmed=true.");

                dto.JsonSampleData = nextSample;
                dto.IsModified = true;
                var save = AppIntergrationSettingBL.SaveAppIntergrationSettingParameterExDto(dto);
                if (!save.IsSuccessfulWithResult)
                    return ApiIntegrationConfigBL.Fail(ApiIntegrationConfigBL.ValidationMessages(save.ValidationResult) ?? "Save sample failed.");
                return ApiIntegrationConfigBL.Ok(new
                {
                    updated = true,
                    settingParameterId = Convert.ToInt32(dto.Id),
                    sampleChars = nextSample.Length,
                    next = "Optionally import_cfg_reset_from_sample if schema shape changed."
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        // ─── Lifecycle ───────────────────────────────────────────────────────

        [AgentTool("import_cfg_inspect_staging_tables",
            "Inspect physical staging tables vs mapping (exists? column types?). " +
            "Detects int-vs-bigint mismatches: Overwrite Type=bigint in the editor does NOT change an existing int column unless Drop & recreate. Read-only. " +
            "If this fails on an old/orphaned setting, CONTINUE create_from_api for a NEW setting.")]
        public string InspectStagingTables(
            AgentToolContext context = null,
            [AgentParam("SettingParameterId.", isRequired: true)] int? settingParameterId = null)
        {
            try
            {
                var refuse = ImportCreateBranchGateBL.TryRefuseLeftoverImportTool(
                    context, "import_cfg_inspect_staging_tables", settingParameterId);
                if (refuse != null) return refuse;
                var dto = LoadJsonOrApiImportOrFail(settingParameterId, out var err);
                if (dto == null) return ApiIntegrationConfigBL.FailContinueCreate(err);
                return ApiIntegrationConfigBL.Ok(ImportSettingConfigBL.InspectStagingTablesVsMapping(dto));
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.FailContinueCreate(ex.Message); }
        }

        [AgentTool("import_cfg_ensure_tables",
            "Synchronize staging tables from mapping. If tables already exist, MUST ask_user first: " +
            "Drop & recreate (existingTableAction=drop) | Modify add-columns-only (modify) | Leave unchanged (leave). " +
            "IMPORTANT: Sync without drop does NOT alter int→bigint — Overwrite Type in UI ≠ physical column type. " +
            "Preview → ask_user → confirmed=true + existingTableAction when needed.")]
        public string EnsureTables(
            AgentToolContext context = null,
            [AgentParam("Import Setting SettingParameterId.", isRequired: true)] int? settingParameterId = null,
            [AgentParam("Legacy: Drop existing staging tables before recreate. Prefer existingTableAction=drop.")] bool? forceDrop = null,
            [AgentParam("When staging tables already exist: drop | modify | leave (required after ask_user).")] string existingTableAction = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            try
            {
                var refuse = ImportCreateBranchGateBL.TryRefuseLeftoverImportTool(
                    context, "import_cfg_ensure_tables", settingParameterId);
                if (refuse != null) return refuse;
                var dto = LoadJsonOrApiImportOrFail(settingParameterId, out var err);
                if (dto == null) return ApiIntegrationConfigBL.Fail(err);

                var ensureGate = ImportMappingUiGateBL.RefuseWriteUntilOpenEditorPlanConfirmed(
                    context?.ChatSessionKey, Convert.ToInt32(dto.Id), "ensure_tables");
                if (ensureGate != null)
                    return ApiIntegrationConfigBL.Fail(ensureGate);

                var inspection = ImportSettingConfigBL.InspectStagingTablesVsMapping(dto);
                var inspJo = JObject.FromObject(inspection);
                bool hasExisting = inspJo.Value<bool?>("hasExistingTables") == true;
                bool hasMismatch = inspJo.Value<bool?>("hasTypeMismatches") == true;

                var action = (existingTableAction ?? "").Trim().ToLowerInvariant();
                if (string.IsNullOrEmpty(action) && forceDrop == true)
                    action = "drop";

                var preview = new
                {
                    action = "ensure_tables",
                    settingParameterId = Convert.ToInt32(dto.Id),
                    kind = ImportSettingConfigBL.KindOf(dto),
                    existingTableAction = string.IsNullOrEmpty(action) ? null : action,
                    forceDrop = action == "drop",
                    inspection,
                    warning = hasMismatch
                        ? "Mapping shows bigint but database still has int on some columns. Only Drop & recreate will apply the type change."
                        : (hasExisting
                            ? "Staging tables already exist. Choose Drop / Modify / Leave before Sync."
                            : null)
                };

                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                {
                    var msg = hasExisting || hasMismatch
                        ? "Staging tables already exist (and/or int≠bigint mismatches). ask_user: " +
                          "(A) Drop & recreate — applies bigint; (B) Modify — add missing columns only (will NOT change int→bigint); " +
                          "(C) Leave unchanged. Then confirmed=true with existingTableAction=drop|modify|leave."
                        : "Will create staging tables from mapping. ask_user then confirmed=true.";
                    return ApiIntegrationConfigBL.Preview(preview, msg);
                }

                if (hasExisting && string.IsNullOrEmpty(action))
                {
                    return ApiIntegrationConfigBL.Fail(
                        "Staging tables already exist. ask_user Drop / Modify / Leave, then call again with existingTableAction=drop|modify|leave.",
                        "STOP. Show inspection.typeMismatches to the user. ask_user: (A) Drop & recreate (B) Modify add-columns-only (C) Leave. " +
                        "Then import_cfg_ensure_tables(..., existingTableAction=..., confirmed=true). Do NOT Import until Sync resolves type mismatches.");
                }

                if (action == "leave")
                {
                    return ApiIntegrationConfigBL.Ok(new
                    {
                        ok = true,
                        skipped = true,
                        existingTableAction = "leave",
                        settingParameterId = Convert.ToInt32(dto.Id),
                        inspection,
                        next = hasMismatch
                            ? "Tables left unchanged but type mismatches remain — Import will likely fail with int overflow. Ask user to Drop & recreate if they need bigint."
                            : "Tables left unchanged. Optional: Execute Data Import / Preview only if schema already matches."
                    });
                }

                if (action == "modify" && hasMismatch)
                {
                    // Still allow modify, but warn strongly — physical int columns will remain.
                    // Agent must tell user Import may still overflow.
                }

                // OverwirtType must be "long" (UI) for SQL bigint. Legacy "bigint" was ignored by the generator → int columns after Drop/recreate.
                if (ImportSettingConfigBL.NormalizeOverwriteTypesForSqlGenerator(dto) > 0)
                {
                    dto.IsModified = true;
                    var normSave = AppIntergrationSettingBL.SaveAppIntergrationSettingParameterExDto(dto);
                    if (normSave.IsSuccessfulWithResult)
                        dto = normSave.Object ?? dto;
                }

                bool doDrop = action == "drop";
                if (doDrop)
                {
                    dto.OtherSettingsDto ??= new AppIntergrationParameterOtherSettingsDto();
                    dto.OtherSettingsDto.IsForceRecreateStagingTables = true;
                    dto.IsModified = true;
                    var save = AppIntergrationSettingBL.SaveAppIntergrationSettingParameterExDto(dto);
                    if (!save.IsSuccessfulWithResult)
                        return ApiIntegrationConfigBL.Fail(ApiIntegrationConfigBL.ValidationMessages(save.ValidationResult) ?? "Could not set forceDrop flag.");
                    dto = save.Object ?? dto;
                }
                else
                {
                    // Ensure flag is off for modify / first create
                    if (dto.OtherSettingsDto != null && dto.OtherSettingsDto.IsForceRecreateStagingTables)
                    {
                        dto.OtherSettingsDto.IsForceRecreateStagingTables = false;
                        dto.IsModified = true;
                        var saveOff = AppIntergrationSettingBL.SaveAppIntergrationSettingParameterExDto(dto);
                        if (saveOff.IsSuccessfulWithResult)
                            dto = saveOff.Object ?? dto;
                    }
                }

                var result = DataExchangeSettingBL.GenerateTableAndScriptsFromSchemaDataSetMappingDto(dto);
                if (!result.IsSuccessfulWithResult)
                    return ApiIntegrationConfigBL.Fail(ApiIntegrationConfigBL.ValidationMessages(result.ValidationResult) ?? "Table generation failed.");
                var saved = result.Object ?? AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(dto.Id);

                // Clear force-recreate so the next Sync does not keep dropping.
                if (doDrop && saved?.OtherSettingsDto != null && saved.OtherSettingsDto.IsForceRecreateStagingTables)
                {
                    saved.OtherSettingsDto.IsForceRecreateStagingTables = false;
                    saved.IsModified = true;
                    var clear = AppIntergrationSettingBL.SaveAppIntergrationSettingParameterExDto(saved);
                    if (clear.IsSuccessfulWithResult)
                        saved = clear.Object ?? saved;
                }

                var postInspect = ImportSettingConfigBL.InspectStagingTablesVsMapping(saved);
                var editorOpen = ImportSettingConfigBL.IsImportSettingEditorHost(
                    FormHostContextStore.Get(context?.ChatSessionKey));
                string nextAfterEnsure;
                if (action == "modify" && hasMismatch)
                {
                    nextAfterEnsure = "Tell user physical columns may still be int. Offer Drop & recreate before Import.";
                }
                else if (editorOpen)
                {
                    nextAfterEnsure =
                        "OPTIONAL ask_user: Execute Data Import? Yes → import_cfg_test_import(confirmed=true); Skip → Preview / Stop. " +
                        "Workflow branch after Import/Skip: propose_specialist_handoff(returnToCaller=true, " +
                        "seedGoal=settingParameterId=" + Convert.ToInt32(saved.Id) + " + tables + remaining trunk).";
                }
                else
                {
                    // Auto-suggest / chat-only: finish recommended path — Test Import next (tool HITL), then Return.
                    nextAfterEnsure =
                        "Auto-suggest path — do NOT ask Skip/Stop. Immediately import_cfg_test_import (preview → confirmed=true). " +
                        "On success, Workflow branch: propose_specialist_handoff(returnToCaller=true, " +
                        "seedGoal=settingParameterId=" + Convert.ToInt32(saved.Id) + " + tables + remaining trunk). " +
                        "Only ask_user if test_import fails.";
                }
                return ApiIntegrationConfigBL.Ok(new
                {
                    ok = true,
                    settingParameterId = Convert.ToInt32(saved.Id),
                    existingTableAction = string.IsNullOrEmpty(action) ? "create" : action,
                    tables = saved.SchemaDataSetMappingDto?.GeneratedTableNameList,
                    inspectionAfter = postInspect,
                    importSettingEditorOpen = editorOpen,
                    warning = action == "modify" && hasMismatch
                        ? "Modify completed but int→bigint mismatches were NOT applied. Use Drop & recreate before Import if ids exceed Int32."
                        : null,
                    next = "request_import_setting_reload. " + nextAfterEnsure
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("import_cfg_drop_staging_tables",
            "DROP staging tables for an Import Setting (GeneratedTableNameList). Destructive. Preview → ask_user → confirmed=true.")]
        public string DropStagingTables(
            AgentToolContext context = null,
            [AgentParam("SettingParameterId.", isRequired: true)] int? settingParameterId = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            try
            {
                var refuse = ImportCreateBranchGateBL.TryRefuseLeftoverImportTool(
                    context, "import_cfg_drop_staging_tables", settingParameterId);
                if (refuse != null) return refuse;
                var dto = LoadJsonOrApiImportOrFail(settingParameterId, out var err);
                if (dto == null) return ApiIntegrationConfigBL.Fail(err);
                var tables = dto.SchemaDataSetMappingDto?.GeneratedTableNameList ?? new List<string>();
                var preview = new
                {
                    action = "drop_staging_tables",
                    settingParameterId = Convert.ToInt32(dto.Id),
                    tables,
                    warning = "Irreversible DROP of staging tables."
                };
                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                    return ApiIntegrationConfigBL.Preview(preview, "Will DROP staging tables. ask_user then confirmed=true.");

                var msg = JsonSchemaBL.DropDatabaseTableFromSchema(Convert.ToInt32(dto.Id));
                if (!string.IsNullOrWhiteSpace(msg) && msg.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0)
                    return ApiIntegrationConfigBL.Fail(msg);
                return ApiIntegrationConfigBL.Ok(new
                {
                    dropped = true,
                    settingParameterId = Convert.ToInt32(dto.Id),
                    tables,
                    message = string.IsNullOrWhiteSpace(msg) ? "Drop completed." : msg
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("import_cfg_test_import",
            "Execute Data Import for JSON or API Import Setting. Requires staging tables already synchronized " +
            "(import_cfg_ensure_tables succeeded / GeneratedTableNameList present) — do NOT call if user skipped Sync. " +
            "API: queryParamsJson/pathParamsJson. JSON: omit path → saved sample; or filePath/folderPath. " +
            "Writes staging tables. Preview → ask_user → confirmed=true.")]
        public string TestImport(
            AgentToolContext context = null,
            [AgentParam("SettingParameterId.", isRequired: true)] int? settingParameterId = null,
            [AgentParam("API: JSON object of query param overrides.")] string queryParamsJson = null,
            [AgentParam("API: JSON object of path param overrides.")] string pathParamsJson = null,
            [AgentParam("JSON: single file path, http(s), or ftp URL.")] string filePath = null,
            [AgentParam("JSON: folder — imports *.json in folder.")] string folderPath = null,
            [AgentParam("Optional FTP username when filePath is ftp.")] string ftpUserName = null,
            [AgentParam("Optional FTP password.")] string ftpPassword = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            try
            {
                var refuse = ImportCreateBranchGateBL.TryRefuseLeftoverImportTool(
                    context, "import_cfg_test_import", settingParameterId);
                if (refuse != null) return refuse;
                var dto = LoadJsonOrApiImportOrFail(settingParameterId, out var err);
                if (dto == null) return ApiIntegrationConfigBL.Fail(err);
                var kind = ImportSettingConfigBL.KindOf(dto);
                var stagingTables = dto.SchemaDataSetMappingDto?.GeneratedTableNameList ?? new List<string>();
                if (stagingTables.Count == 0)
                    return ApiIntegrationConfigBL.Fail(
                        "No synchronized staging tables (GeneratedTableNameList empty). " +
                        "Run Synchronize Table Structure first: import_cfg_ensure_tables. " +
                        "Do not skip Sync and jump to Import.");

                if (!TryParseStringDict(queryParamsJson, "queryParamsJson", out var query, out var qErr))
                    return ApiIntegrationConfigBL.Fail(qErr);
                if (!TryParseStringDict(pathParamsJson, "pathParamsJson", out var path, out var pErr))
                    return ApiIntegrationConfigBL.Fail(pErr);

                var preview = new
                {
                    action = "test_import",
                    settingParameterId = Convert.ToInt32(dto.Id),
                    kind,
                    actionCode = dto.ActionCode,
                    queryParams = query,
                    pathParams = path,
                    filePath,
                    folderPath,
                    tables = stagingTables,
                    warning = "Writes real rows into staging tables."
                };
                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                    return ApiIntegrationConfigBL.Preview(preview, "Will run test import into staging tables. ask_user then confirmed=true.");

                const string importFailNext =
                    "STOP. Tell the user the import FAILED and quote the Error. Do NOT ask Open Preview Tables. " +
                    "Do NOT call apply_mapping_patch / ensure_tables in the same breath as Import — never change table structure while importing. " +
                    "If int overflow: ask_user to fix Overwrite Type=bigint (only columns with sample values > Int32) in the left editor or via apply_mapping_patch, " +
                    "THEN ensure_tables(forceDrop=true) to recreate columns, THEN retry test_import.";
                // After import/preview: return to caller so the agent plan continues (do NOT assume Form).
                const string importOkNextTrunk =
                    "Import Setting branch outcomes ready (settingParameterId + staging tables). " +
                    "REQUIRED: propose_specialist_handoff(returnToCaller=true, reason=Import Setting branch complete, " +
                    "seedGoal=settingParameterId + tables + remaining Original trunk wording). STOP for Return card. " +
                    "Caller (usually General) resumes the trunk and picks the next branch if any. " +
                    "Do NOT invent Form/Workflow/Query/API here unless you are the trunk owner — prefer returnToCaller.";
                // Preview Tables popup only works with left Import Setting editor open.
                // Auto-suggest / chat-only: skip Preview ask — go straight to Return.
                var settingId = Convert.ToInt32(dto.Id);
                var importOkNext = ResolvePostImportSuccessNext(
                    context, settingId, importOkNextTrunk);

                if (kind == ImportSettingConfigBL.KindApi)
                {
                    var result = AppIntergrationSettingBL.ExecuteDataImportOnJsonFileTableImportSetting(
                        settingId,
                        query != null && query.Count > 0 ? query : null,
                        path != null && path.Count > 0 ? path : null,
                        null);
                    if (!result.IsSuccessful)
                        return ApiIntegrationConfigBL.Fail(
                            ApiIntegrationConfigBL.ValidationMessages(result.ValidationResult) ?? "Import failed.",
                            importFailNext);
                    return ApiIntegrationConfigBL.Ok(new
                    {
                        imported = true,
                        kind,
                        settingParameterId = settingId,
                        message = "Execution Completed",
                        next = importOkNext + " Optional later: Workflow add_task 71 with restApiDbImportSettingId=" + dto.Id + "."
                    });
                }

                // JSON
                if (!string.IsNullOrWhiteSpace(folderPath))
                {
                    if (!System.IO.Directory.Exists(folderPath))
                        return ApiIntegrationConfigBL.Fail("folderPath does not exist: " + folderPath, importFailNext);
                    int okCount = 0;
                    var errors = new List<string>();
                    foreach (var file in System.IO.Directory.GetFiles(folderPath, "*.json"))
                    {
                        var one = AppIntergrationSettingBL.UpdateStagingTableDataFromJsonFilePath(Convert.ToInt32(dto.Id), file);
                        if (one.IsSuccessful) okCount++;
                        else errors.Add(file + ": " + (ApiIntegrationConfigBL.ValidationMessages(one.ValidationResult) ?? "fail"));
                        if (errors.Count >= 5) break;
                    }
                    if (okCount == 0)
                        return ApiIntegrationConfigBL.Fail(
                            errors.Count > 0 ? string.Join("; ", errors) : "Folder import failed — no files imported.",
                            importFailNext);
                    return ApiIntegrationConfigBL.Ok(new
                    {
                        imported = true,
                        kind,
                        settingParameterId = settingId,
                        filesOk = okCount,
                        errors,
                        next = errors.Count > 0
                            ? "Partial import (" + okCount + " ok, errors present). Tell user the errors. "
                              + "✗ FORBIDDEN Open Preview Tables unless Import Setting editor is open; prefer fix then retry. "
                              + importOkNextTrunk
                            : importOkNext + " Optional later: Workflow Type 66/76 with jsonImportSettingId=" + dto.Id
                    });
                }

                if (!string.IsNullOrWhiteSpace(filePath))
                {
                    var one = AppIntergrationSettingBL.UpdateStagingTableDataFromJsonFilePath(
                        settingId, filePath, ftpUserName ?? "", ftpPassword ?? "");
                    if (!one.IsSuccessful)
                        return ApiIntegrationConfigBL.Fail(
                            ApiIntegrationConfigBL.ValidationMessages(one.ValidationResult) ?? "File import failed.",
                            importFailNext);
                    return ApiIntegrationConfigBL.Ok(new
                    {
                        imported = true,
                        kind,
                        settingParameterId = settingId,
                        filePath,
                        next = importOkNext + " Optional later: Workflow Type 66 with jsonImportSettingId=" + dto.Id
                    });
                }

                var sampleImport = AppIntergrationSettingBL.ExecuteDataImportOnJsonFileTableImportSetting(settingId);
                if (!sampleImport.IsSuccessful)
                    return ApiIntegrationConfigBL.Fail(
                        ApiIntegrationConfigBL.ValidationMessages(sampleImport.ValidationResult) ?? "Sample import failed.",
                        importFailNext);
                return ApiIntegrationConfigBL.Ok(new
                {
                    imported = true,
                    kind,
                    settingParameterId = settingId,
                    message = "Imported from saved JsonSampleData",
                    next = importOkNext + " Optional later: Workflow Type 66/76 with jsonImportSettingId=" + dto.Id
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        /// <summary>
        /// Preview Tables needs the left Import Setting editor. Chat-only / Auto-suggest → skip that ask.
        /// </summary>
        static string ResolvePostImportSuccessNext(
            AgentToolContext context,
            int settingParameterId,
            string importOkNextTrunk)
        {
            var editorOpen = ImportSettingConfigBL.IsImportSettingEditorHost(
                FormHostContextStore.Get(context?.ChatSessionKey));
            var gate = ImportMappingUiGateBL.TryGet(context?.ChatSessionKey, settingParameterId);
            var chatOnly = !editorOpen
                || ImportMappingUiGateBL.IsAutoSuggest(gate);

            if (chatOnly)
            {
                return "Import succeeded (chat-only / Auto-suggest — Import Setting editor is NOT open). "
                    + "✗ FORBIDDEN: ask_user Open Preview Tables / Yes—Open Preview — Preview popup will not show without the left editor. "
                    + "Tell the user import completed, then immediately: "
                    + importOkNextTrunk;
            }

            return "Import succeeded. ONLY NOW optional ask_user: Open Preview Tables? "
                + "Yes → request_import_preview_tables(settingParameterId); Skip/No — Continue to handoff → resume below. "
                + "Never offer Preview after a failed import. "
                + "After Preview opens OR user skips Preview: "
                + importOkNextTrunk;
        }

        [AgentTool("import_cfg_open",
            "Host tool: open Import Setting EDITOR (kind=json|api|excel) and hand off the Configurator chat. " +
            "Call when user picks Open-editor in the 2-option gate (list surface). " +
            "After success (handedOff=true): STOP — do not call more tools on the list; the editor dock auto-continues with mapping plans. " +
            "If HostContext.mode=editor / alreadyOpen, do NOT call.")]
        public async Task<string> OpenImportSetting(
            AgentToolContext context = null,
            [AgentParam("SettingParameterId (JSON/API) or Excel dataSetId.")] int? settingParameterId = null,
            [AgentParam("json | api | excel")] string kind = null)
        {
            var callbacks = AgentHitlBridge.Resolve(context?.ChatSessionKey);
            if (callbacks?.OnHostTool == null)
                return ApiIntegrationConfigBL.Ok(new { opened = false, note = "No host dock; return settingParameterId to the user instead.", settingParameterId, kind });
            var evt = new FormHostToolEvent
            {
                RequestId = Guid.NewGuid().ToString("N"),
                ToolName = "import_cfg_open",
                ArgsJson = JsonConvert.SerializeObject(new { settingParameterId, kind = NormalizeKind(kind) })
            };
            try
            {
                var result = await callbacks.OnHostTool(evt).ConfigureAwait(false);
                return string.IsNullOrWhiteSpace(result) ? ApiIntegrationConfigBL.Fail("Empty host result.") : result;
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("request_import_setting_reload",
            "After durable import_cfg_* writes (especially create_from_json_file / create_from_api on the management LIST), " +
            "reload the host. On mode=list refreshes the Import Setting list immediately so the new item appears. " +
            "On mode=editor prompts to reload the open setting. Call right after successful create when HostContext.mode=list.")]
        public async Task<string> RequestImportSettingReload(AgentToolContext context = null)
        {
            var callbacks = AgentHitlBridge.Resolve(context?.ChatSessionKey);
            if (callbacks?.OnHostTool == null)
                return ApiIntegrationConfigBL.Ok(new { reloaded = false, note = "No host dock." });
            var evt = new FormHostToolEvent
            {
                RequestId = Guid.NewGuid().ToString("N"),
                ToolName = "request_import_setting_reload",
                ArgsJson = "{}"
            };
            try
            {
                var result = await callbacks.OnHostTool(evt).ConfigureAwait(false);
                return string.IsNullOrWhiteSpace(result) ? ApiIntegrationConfigBL.Fail("Empty host result.") : result;
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("request_import_preview_tables",
            "Host tool: open the Tables Data Preview popup on the Import Setting EDITOR (same as Preview Tables button). " +
            "Requires HostContext.mode=editor AND staging tables already synchronized (after ensure_tables). " +
            "Do NOT call if user chose Auto-suggest / stay in chat (no left editor) — Preview will not show. " +
            "Do NOT call if user skipped Sync. Call only after user opts in via ask_user when editor is open. " +
            "Pass settingParameterId to verify GeneratedTableNameList before opening. " +
            "After Preview: resume Original agent plan — hand off next Specialist only if trunk clearly needs it (never default to App Builder).")]
        public async Task<string> RequestImportPreviewTables(
            AgentToolContext context = null,
            [AgentParam("Import Setting SettingParameterId (recommended — verifies Sync first).")] int? settingParameterId = null)
        {
            if (!ImportSettingConfigBL.IsImportSettingEditorHost(
                    FormHostContextStore.Get(context?.ChatSessionKey)))
            {
                return ApiIntegrationConfigBL.Fail(
                    "Preview Tables requires Import Setting editor open (HostContext.mode=editor). "
                    + "User chose Auto-suggest / stay in chat — do NOT ask Open Preview. "
                    + "propose_specialist_handoff(returnToCaller=true) with settingParameterId + tables instead.");
            }

            var tableNames = new List<string>();
            int? sid = settingParameterId;
            if (settingParameterId.HasValue && settingParameterId.Value > 0)
            {
                var dto = LoadJsonOrApiImportOrFail(settingParameterId, out var err);
                if (dto == null) return ApiIntegrationConfigBL.Fail(err);
                tableNames = dto.SchemaDataSetMappingDto?.GeneratedTableNameList ?? new List<string>();
                if (tableNames.Count == 0)
                    return ApiIntegrationConfigBL.Fail(
                        "No synchronized staging tables to preview. " +
                        "Run Synchronize Table Structure first: import_cfg_ensure_tables. " +
                        "Do not skip Sync and jump to Preview.");
                sid = Convert.ToInt32(dto.Id);
            }

            var afterPreviewNext =
                "Preview opened. Import Setting branch outcomes: settingParameterId="
                + (sid.HasValue ? sid.Value.ToString() : "")
                + " tables=[" + string.Join(", ", tableNames.Take(12)) + "]. "
                + "REQUIRED: propose_specialist_handoff(returnToCaller=true, reason=Import Setting branch complete, "
                + "seedGoal=settingParameterId + tables + remaining Original trunk wording). STOP for Return card. "
                + "Caller resumes the trunk. Never invent Form/Workflow here.";

            var callbacks = AgentHitlBridge.Resolve(context?.ChatSessionKey);
            if (callbacks?.OnHostTool == null)
                return ApiIntegrationConfigBL.Ok(new
                {
                    opened = false,
                    settingParameterId = sid,
                    tables = tableNames,
                    note = "No host dock; tell the user to click Preview Tables.",
                    next = afterPreviewNext
                });
            var evt = new FormHostToolEvent
            {
                RequestId = Guid.NewGuid().ToString("N"),
                ToolName = "request_import_preview_tables",
                ArgsJson = "{}"
            };
            try
            {
                var result = await callbacks.OnHostTool(evt).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(result))
                    return ApiIntegrationConfigBL.Fail("Empty host result.");
                return ApiIntegrationConfigBL.Ok(new
                {
                    opened = true,
                    settingParameterId = sid,
                    tables = tableNames,
                    host = result,
                    next = afterPreviewNext
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        // ─── Excel Phase 2 ───────────────────────────────────────────────────

        [AgentTool("import_cfg_list_excel_settings",
            "List Excel table Import Settings (AppDataSet). Returns dataSetId, name, table count. Read-only. Phase 2.")]
        public string ListExcelSettings(
            AgentToolContext context = null,
            [AgentParam("Max rows (default 50, max 200).")] int? take = null,
            [AgentParam("When true, only flat single-table imports.")] bool? flatOnly = null)
        {
            _ = context;
            try
            {
                var n = ClampTake(take, 50, 200);
                var all = AppDatabaseTableImportBL.RetrieveAllExcelTableImportSettingDto(flatOnly == true).ToList();
                var rows = all.Take(n).Select(d =>
                {
                    var tables = d.OtherSettingsDto?.TableImportSettingDto?.Tables;
                    return new
                    {
                        dataSetId = d.Id == null ? (int?)null : Convert.ToInt32(d.Id),
                        name = d.Name,
                        saasApplicationId = d.SaasApplicationId,
                        tableCount = tables?.Count ?? 0,
                        tables = tables?.Take(20).Select(t => t.Name).ToList()
                    };
                }).ToList();
                return ApiIntegrationConfigBL.Ok(new { kind = ImportSettingConfigBL.KindExcel, count = rows.Count, total = all.Count, settings = rows });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("import_cfg_get_excel_setting",
            "Get one Excel Import Setting summary by dataSetId (tables + column counts, no full diagrams). Read-only. Phase 2.")]
        public string GetExcelSetting(
            AgentToolContext context = null,
            [AgentParam("Excel Import Setting DataSetId.", isRequired: true)] int? dataSetId = null)
        {
            _ = context;
            try
            {
                if (!dataSetId.HasValue || dataSetId.Value <= 0)
                    return ApiIntegrationConfigBL.Fail("dataSetId is required.");
                var setting = AppDatabaseTableImportBL.RetrieveOneTableImportSettingDto(dataSetId.Value);
                if (setting == null)
                    return ApiIntegrationConfigBL.Fail($"Excel Import Setting {dataSetId} not found.");
                var tables = (setting.Tables ?? new List<DatabaseTableInfoDto>()).Select(t => new
                {
                    name = t.Name,
                    dataSourceRegisterId = t.DataSourceRegisterId,
                    schemaOwner = t.SchemaOwner
                }).ToList();
                return ApiIntegrationConfigBL.Ok(new
                {
                    kind = ImportSettingConfigBL.KindExcel,
                    dataSetId = dataSetId.Value,
                    isFlatSingleTableImport = setting.IsFlatSingleTableImport,
                    tableCount = tables.Count,
                    tables,
                    next = "Workflow Type 67 / 77 with excelImportSettingId; use import_cfg_test_excel_import for a path test."
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("import_cfg_test_excel_import",
            "Test Excel Import Setting from filePath (disk/http/ftp). Runtime bulk import — large files allowed. " +
            "Do NOT use this path as an AI structure sample (Excel AI sample limit is 500 KB). Preview → ask_user → confirmed=true. Phase 2.")]
        public string TestExcelImport(
            AgentToolContext context = null,
            [AgentParam("Excel Import Setting DataSetId.", isRequired: true)] int? dataSetId = null,
            [AgentParam("Excel file path / URL.", isRequired: true)] string filePath = null,
            [AgentParam("FTP username")] string ftpUserName = null,
            [AgentParam("FTP password")] string ftpPassword = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            _ = context;
            try
            {
                if (!dataSetId.HasValue || dataSetId.Value <= 0)
                    return ApiIntegrationConfigBL.Fail("dataSetId is required.");
                if (string.IsNullOrWhiteSpace(filePath))
                    return ApiIntegrationConfigBL.Fail("filePath is required.");
                var preview = new
                {
                    action = "test_excel_import",
                    dataSetId = dataSetId.Value,
                    filePath,
                    warning = "Writes real rows into target tables."
                };
                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                    return ApiIntegrationConfigBL.Preview(preview, "Will import Excel into tables. ask_user then confirmed=true.");

                var result = string.IsNullOrWhiteSpace(ftpUserName)
                    ? AppDatabaseTableImportBL.UpdateImportedTableDataFromExcelFilePath(dataSetId.Value, filePath)
                    : AppDatabaseTableImportBL.UpdateImportedTableDataFromExcelFilePath(dataSetId.Value, filePath, ftpUserName, ftpPassword);
                if (!result.IsSuccessful)
                    return ApiIntegrationConfigBL.Fail(ApiIntegrationConfigBL.ValidationMessages(result.ValidationResult) ?? "Excel import failed.");
                return ApiIntegrationConfigBL.Ok(new
                {
                    imported = true,
                    kind = ImportSettingConfigBL.KindExcel,
                    dataSetId = dataSetId.Value,
                    next = "Workflow Type 67 with excelImportSettingId=" + dataSetId.Value
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        // ─── helpers ─────────────────────────────────────────────────────────

        static async Task<object> TryOpenImportSettingEditorAsync(
            AgentToolContext context, int settingParameterId, string kind)
        {
            var callbacks = AgentHitlBridge.Resolve(context?.ChatSessionKey);
            if (callbacks?.OnHostTool == null)
                return new { opened = false, note = "No host dock; tell the user the settingParameterId." };

            var evt = new FormHostToolEvent
            {
                RequestId = Guid.NewGuid().ToString("N"),
                ToolName = "import_cfg_open",
                ArgsJson = JsonConvert.SerializeObject(new
                {
                    settingParameterId,
                    kind = NormalizeKind(kind) ?? kind
                })
            };
            try
            {
                var raw = await callbacks.OnHostTool(evt).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(raw)) return new { opened = false };
                try { return JObject.Parse(raw); }
                catch
                {
                    try { return JsonConvert.DeserializeObject(raw); }
                    catch { return new { opened = true, raw }; }
                }
            }
            catch (Exception ex)
            {
                return new { opened = false, error = ex.Message };
            }
        }

        /// <summary>Platform HITL for Open-Editor mapping plan (tables/columns/Logical Keys).</summary>
        static async Task<string> OfferOpenEditorMappingPlanAsync(
            AgentToolContext context,
            int settingParameterId,
            object proposalObj,
            AppIntergrationSettingParameterExDto settingDto = null)
        {
            if (context == null || context.IsDeterministic) return null;
            var onAsk = AgentHitlBridge.Resolve(context.ChatSessionKey)?.OnAskUser;
            if (onAsk == null) return null;

            string summary = null;
            try
            {
                var jo = proposalObj as JObject ?? (proposalObj == null ? null : JObject.FromObject(proposalObj));
                summary = jo?["summary"]?.ToString()
                          ?? jo?["plans"]?.ToString()
                          ?? jo?["askUserHint"]?.ToString();
                if (!string.IsNullOrWhiteSpace(summary) && summary.Length > 600)
                    summary = summary.Substring(0, 600) + "…";
            }
            catch { /* ignore */ }

            var identity = ImportMappingUiGateBL.FormatSettingIdentity(
                settingParameterId, settingDto, "API Import Setting");
            var prompt = "Confirm mapping for this Import Setting (tables / columns / Logical Keys):\n• "
                + identity
                + (string.IsNullOrWhiteSpace(summary) ? "" : "\n\n" + summary)
                + "\nPick a plan for THIS setting only, or configure yourself in the left editor.";
            try
            {
                var shortName = !string.IsNullOrWhiteSpace(settingDto?.ActionCode)
                    ? settingDto.ActionCode.Trim()
                    : ("Setting #" + settingParameterId);
                if (shortName.Length > 40) shortName = shortName.Substring(0, 37) + "…";
                var response = await onAsk(new AgentAskUserEvent
                {
                    Prompt = prompt,
                    Mode = "single_choice",
                    Ui = "button_group",
                    Layout = "vertical",
                    ContextKey = "import_mapping_plan:" + settingParameterId,
                    Options = new List<LookupItemDto>
                    {
                        new LookupItemDto
                        {
                            Id = "plan_full",
                            Display = "Apply recommended mapping for " + shortName
                        },
                        new LookupItemDto
                        {
                            Id = "plan_core",
                            Display = "Apply lean mapping for " + shortName
                        },
                        new LookupItemDto
                        {
                            Id = "configure_myself",
                            Display = "I will adjust " + shortName + " in the left editor — wait for me"
                        }
                    }
                }).ConfigureAwait(false);

                if (response?.SelectedIds != null)
                {
                    foreach (var id in response.SelectedIds)
                    {
                        if (string.IsNullOrWhiteSpace(id)) continue;
                        var t = id.Trim();
                        if (t.Equals("plan_full", StringComparison.OrdinalIgnoreCase)
                            || t.Equals("plan_core", StringComparison.OrdinalIgnoreCase)
                            || t.Equals("configure_myself", StringComparison.OrdinalIgnoreCase))
                            return t;
                        if (t.IndexOf("lean", StringComparison.OrdinalIgnoreCase) >= 0
                            || t.IndexOf("core", StringComparison.OrdinalIgnoreCase) >= 0)
                            return "plan_core";
                        if (t.IndexOf("editor", StringComparison.OrdinalIgnoreCase) >= 0
                            || t.IndexOf("myself", StringComparison.OrdinalIgnoreCase) >= 0)
                            return "configure_myself";
                        if (t.IndexOf("full", StringComparison.OrdinalIgnoreCase) >= 0
                            || t.IndexOf("recommended", StringComparison.OrdinalIgnoreCase) >= 0)
                            return "plan_full";
                    }
                }
                return null;
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                return null;
            }
        }

        static string NormalizeKind(string kind)
        {
            if (string.IsNullOrWhiteSpace(kind)) return null;
            var k = kind.Trim().ToLowerInvariant();
            if (k == "json" || k == "jsonfile") return ImportSettingConfigBL.KindJson;
            if (k == "api" || k == "rest") return ImportSettingConfigBL.KindApi;
            if (k == "excel") return ImportSettingConfigBL.KindExcel;
            return k;
        }

        static int ClampTake(int? take, int def, int max)
        {
            var n = take.GetValueOrDefault(def);
            if (n < 1) n = def;
            if (n > max) n = max;
            return n;
        }

        /// <summary>Reject AppFile used as JSON Import Setting AI sample when over 500 KB.</summary>
        static string RejectOversizedJsonAppFile(int fileId)
        {
            var fileExDto = AppFileBL.RetrieveOneLatestAppFileExDto(fileId);
            if (fileExDto == null || string.IsNullOrEmpty(fileExDto.OriginalFilePath))
                return ApiIntegrationConfigBL.Fail("File not found or has no path.");
            var full = AppCompanyBL.GetMyCompanyImagePath() + fileExDto.OriginalFilePath;
            if (!System.IO.File.Exists(full))
                return ApiIntegrationConfigBL.Fail("AppFile path not found on server: " + full);
            var len = new System.IO.FileInfo(full).Length;
            if (ImportSettingConfigBL.IsOversizedJsonFileSample(len))
                return ApiIntegrationConfigBL.Fail(
                    ImportSettingConfigBL.OversizedJsonFileSampleError(len, fileExDto.FileCode));
            return null;
        }

        static AppIntergrationSettingParameterExDto LoadJsonOrApiImportOrFail(int? id, out string error)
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
            if (!ImportSettingConfigBL.IsJsonOrApiImport(dto))
            {
                error = $"SettingParameterId {id} is MappingInternalCode='{dto.MappingInternalCode}', not JsonFileTableImportSetting or ApiTableImportSetting.";
                return null;
            }
            return dto;
        }

        static object SummarizeListRow(AppIntergrationSettingParameterExDto dto)
        {
            var parentId = dto?.OtherSettingsDto?.ParentOperationId;
            var parentName = dto?.ParentOperationName;
            var orphanParent = parentId.HasValue && parentId.Value > 0
                && (string.IsNullOrWhiteSpace(parentName)
                    || parentName.StartsWith("(missing", StringComparison.OrdinalIgnoreCase));
            return new
            {
                settingParameterId = dto?.Id == null ? (int?)null : Convert.ToInt32(dto.Id),
                kind = ImportSettingConfigBL.KindOf(dto),
                actionCode = dto?.ActionCode,
                tablePrefix = dto?.TablePrefix,
                dataSourceId = dto?.DataSourceId,
                parentOperationId = parentId,
                parentOperationName = orphanParent
                    ? "(missing ApiOperation #" + parentId.Value + ")"
                    : parentName,
                providerName = dto?.ProviderName,
                tables = dto?.SchemaDataSetMappingDto?.GeneratedTableNameList,
                orphanedParentApi = orphanParent ? true : (bool?)null,
                note = orphanParent
                    ? "Parent ApiOperation missing — prefer create_from_api on a live ApiOperation; do not require fixing this row."
                    : null
            };
        }

        static object SummarizeDetail(AppIntergrationSettingParameterExDto dto)
        {
            var mapping = dto.SchemaDataSetMappingDto;
            var nodes = mapping?.NodeSettingDtoList?
                .Take(80)
                .Select(n => new
                {
                    node = n.NodeName,
                    table = n.MappingToTableName,
                    processMode = n.ProcessMode,
                    processModeName = ImportSettingConfigBL.ProcessModeName(n.ProcessMode),
                    rollUpToParent = n.RollUpToParentNodeName,
                    propertyCount = n.Properties?.Count ?? 0,
                    createColumnCount = n.Properties?.Count(p => p.IsCreateColumn) ?? 0
                })
                .ToList();
            return new
            {
                settingParameterId = Convert.ToInt32(dto.Id),
                kind = ImportSettingConfigBL.KindOf(dto),
                actionCode = dto.ActionCode,
                mappingInternalCode = dto.MappingInternalCode,
                parentOperationId = dto.OtherSettingsDto?.ParentOperationId,
                parentOperationName = dto.ParentOperationName,
                providerName = dto.ProviderName,
                tablePrefix = dto.TablePrefix,
                dataSourceId = dto.DataSourceId,
                httpMethod = dto.HttpMethd,
                tables = mapping?.GeneratedTableNameList,
                rootNodeName = mapping?.RootNodeName,
                nodeCount = mapping?.NodeSettingDtoList?.Count ?? 0,
                nodes,
                hasSample = !string.IsNullOrWhiteSpace(dto.JsonSampleData),
                sampleChars = dto.JsonSampleData?.Length ?? 0,
                note = "Full SchemaDataSetMapping omitted. Use import_cfg_get_mapping_summary with node= for columns.",
                workflowHint = ImportSettingConfigBL.KindOf(dto) == ImportSettingConfigBL.KindApi
                    ? "Type 71: restApiDbImportSettingId=" + dto.Id
                    : "Type 66/76: jsonImportSettingId=" + dto.Id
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
