using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using App.BL;
using App.BL.AIAgent.GenericAgent.ApiProvider;
using APP.Components.Dto;
using APP.Components.EntityDto;
using APP.Framework.Plugin;
using ExchangeBL;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent.Plugins
{
    /// <summary>
    /// BuiltIn tools for API Management configuration (App + 3rd-party + OpenAPI docs).
    /// LibraryKey: platform-api-integration-config
    /// </summary>
    public class ApiIntegrationConfigPlugin
    {
        // ── Providers ──────────────────────────────────────────────────────────

        [AgentTool("api_cfg_list_providers",
            "List App API Provider (id=1) and all 3rd-party providers. Secrets redacted. Optional includeApis.")]
        public string ListProviders(
            AgentToolContext context = null,
            [AgentParam("Include nested API summaries (default false).")] bool includeApis = false,
            [AgentParam("Include App built-in provider id=1 (default true).")] bool includeAppBuiltIn = true)
        {
            _ = context;
            try
            {
                AppIntergrationSettingBL.EnsureAppBuiltInProviderExists();
                var list = AppIntergrationSettingBL.RetrieveAllAppIntergrationSettingDto(includeAppBuiltIn)
                    ?? new List<AppIntergrationSettingExDto>();
                var items = list
                    .Where(p => p != null)
                    .Select(p => ApiIntegrationConfigBL.SummarizeProvider(p, includeApis))
                    .ToList();
                return ApiIntegrationConfigBL.Ok(new { count = items.Count, providers = items });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("api_cfg_get_provider",
            "Get one provider by providerId (1 = App API Provider). Includes API list summaries. Secrets redacted.")]
        public string GetProvider(
            AgentToolContext context = null,
            [AgentParam("Provider id", isRequired: true)] int? providerId = null)
        {
            _ = context;
            try
            {
                if (!TryResolveProviderId(context, providerId, out var id, out var err))
                    return ApiIntegrationConfigBL.Fail(err);
                if (id == AppIntergrationSettingBL.AppBuiltInProviderId)
                    AppIntergrationSettingBL.EnsureAppBuiltInProviderExists();
                var p = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingExDto(id);
                if (p == null) return ApiIntegrationConfigBL.Fail($"Provider {id} not found.");
                return ApiIntegrationConfigBL.Ok(ApiIntegrationConfigBL.SummarizeProvider(p, includeApis: true));
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("api_cfg_upsert_provider",
            "Create or update a 3rd-party API provider. dtoJson: name, internalCode (stable key — required for idempotent create), " +
            "description, restApiUrl, environmentVariables, otherSettings/apicredentialConfig object " +
            "(databaseTablePrefix, dictEnvironmentVariable, dictCookieSetting), dataSourceRegisterId. " +
            "Omit providerId to resolve by internalCode then name (update if one match; Fail if many). " +
            "Returns providerId — pass it to every api_cfg_upsert_api. Preview → ask_user → confirmed=true.")]
        public string UpsertProvider(
            AgentToolContext context = null,
            [AgentParam("Existing provider id for update; omit/0 to resolve by internalCode/name or create.")] int? providerId = null,
            [AgentParam("JSON object of provider fields", isRequired: true)] string dtoJson = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(dtoJson))
                    return ApiIntegrationConfigBL.Fail("dtoJson is required.");
                JObject patch;
                try { patch = JObject.Parse(dtoJson); }
                catch (Exception ex) { return ApiIntegrationConfigBL.Fail("Invalid dtoJson: " + ex.Message); }

                var id = providerId ?? 0;
                if (id <= 0)
                    TryResolveProviderId(context, null, out id, out _);

                // Idempotent resolve: no explicit id → match by internalCode (then name)
                if (id <= 0)
                {
                    // Reserve id=1 before the first third-party provider is inserted in an empty tenant.
                    AppIntergrationSettingBL.EnsureAppBuiltInProviderExists();
                    var code = (patch["internalCode"] ?? patch["InternalCode"])?.ToString();
                    var name = (patch["name"] ?? patch["Name"])?.ToString();
                    var matches = ApiIntegrationConfigBL.FindThirdPartyProviders(code, name);
                    if (matches.Count == 1)
                        id = Convert.ToInt32(matches[0].Id);
                    else if (matches.Count > 1)
                    {
                        var ids = string.Join(", ", matches.Select(m => Convert.ToInt32(m.Id)));
                        return ApiIntegrationConfigBL.Fail(
                            $"Multiple providers match internalCode/name. Pass providerId explicitly. Candidates: {ids}");
                    }
                    // else 0 → create
                }

                if (id == AppIntergrationSettingBL.AppBuiltInProviderId)
                {
                    // Allow limited metadata-only updates on built-in; block delete path elsewhere.
                }

                AppIntergrationSettingExDto target;
                if (id > 0)
                {
                    target = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingExDto(id);
                    if (target == null) return ApiIntegrationConfigBL.Fail($"Provider {id} not found.");
                }
                else
                {
                    target = new AppIntergrationSettingExDto();
                    var code = (patch["internalCode"] ?? patch["InternalCode"])?.ToString();
                    if (string.IsNullOrWhiteSpace(code))
                        return ApiIntegrationConfigBL.Fail(
                            "internalCode is required when creating a provider (stable key for later upserts).");
                }

                ApiIntegrationConfigBL.ApplyProviderPatch(target, patch);

                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                {
                    return ApiIntegrationConfigBL.Preview(new
                    {
                        providerId = id > 0 ? (int?)id : null,
                        isCreate = id <= 0,
                        name = target.Name,
                        internalCode = target.InternalCode,
                        restApiUrl = target.RestApiurl,
                        hasEnvironmentVariables =
                            target.OtherSettingsDto?.DictEnvironmentVariable != null
                            && target.OtherSettingsDto.DictEnvironmentVariable.Count > 0
                    });
                }

                var result = AppIntergrationSettingBL.SaveAppIntergrationSettingExDto(target);
                if (result?.ValidationResult?.HasErrors == true)
                    return ApiIntegrationConfigBL.Fail(ApiIntegrationConfigBL.ValidationMessages(result.ValidationResult));

                var saved = result?.Object ?? AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingExDto(target.Id);
                var savedId = saved != null ? Convert.ToInt32(saved.Id) : Convert.ToInt32(target.Id);
                return ApiIntegrationConfigBL.Ok(new
                {
                    saved = true,
                    providerId = savedId,
                    provider = ApiIntegrationConfigBL.SummarizeProvider(saved, includeApis: false),
                    nextStep = "Pass providerId=" + savedId + " in every api_cfg_upsert_api dtoJson for this provider's HTTP APIs."
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("api_cfg_delete_provider",
            "Delete a 3rd-party provider. Forbidden for App built-in provider id=1. Preview → ask_user → confirmed=true.")]
        public string DeleteProvider(
            AgentToolContext context = null,
            [AgentParam("Provider id", isRequired: true)] int? providerId = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            try
            {
                if (!TryResolveProviderId(context, providerId, out var id, out var err))
                    return ApiIntegrationConfigBL.Fail(err);
                if (id == AppIntergrationSettingBL.AppBuiltInProviderId)
                    return ApiIntegrationConfigBL.Fail("Cannot delete App API Provider (id=1). Delete individual APIs instead.");

                var p = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingExDto(id);
                if (p == null) return ApiIntegrationConfigBL.Fail($"Provider {id} not found.");

                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                {
                    return ApiIntegrationConfigBL.Preview(new
                    {
                        providerId = id,
                        name = p.Name,
                        apiCount = p.AppIntergrationSettingParameterList?.Count ?? 0
                    }, "Will delete provider and its APIs. ask_user then confirmed=true.");
                }

                var result = AppIntergrationSettingBL.DeleteOneAppIntergrationSetting(id);
                if (result?.ValidationResult?.HasErrors == true)
                    return ApiIntegrationConfigBL.Fail(ApiIntegrationConfigBL.ValidationMessages(result.ValidationResult));
                return ApiIntegrationConfigBL.Ok(new { deleted = true, providerId = id });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        // ── APIs / operations ──────────────────────────────────────────────────

        [AgentTool("api_cfg_list_apis",
            "List API operations. Filter by providerId, apiType keyword, free-text query on ActionCode/description, " +
            "or urlContains (match Rest API URL — preferred for Import CREATE from user/handoff URL).")]
        public string ListApis(
            AgentToolContext context = null,
            [AgentParam("Provider id; omit = all providers (loads each). Prefer a providerId.")] int? providerId = null,
            [AgentParam("Substring match on APIType / ActionCode / description.")] string query = null,
            [AgentParam("Substring or full URL match on ApiOperation Rest URL (Import CREATE: pass user/handoff API URL).")] string urlContains = null,
            [AgentParam("Max rows (default 80, max 200).")] int take = 80)
        {
            try
            {
                take = Math.Clamp(take <= 0 ? 80 : take, 1, 200);
                var hostPid = ReadHostInt(context, "providerId", "ProviderId");
                var pid = providerId ?? hostPid;
                var urlHint = (urlContains ?? "").Trim();

                if (!string.IsNullOrWhiteSpace(urlHint) && !(pid.HasValue && pid.Value > 0))
                {
                    var byUrl = ApiIntegrationConfigBL.FindApiOperationsByUrlContains(urlHint, take);
                    var urlRows = byUrl.Select(a => ApiIntegrationConfigBL.SummarizeApiBrief(a)).ToList();
                    return ApiIntegrationConfigBL.Ok(new
                    {
                        count = urlRows.Count,
                        take,
                        urlContains = urlHint,
                        apis = urlRows,
                        next = urlRows.Count == 0
                            ? "No ApiOperation matched this URL. api_cfg_upsert_api with this apiUrl (Reuse vs Create if asked), "
                              + "api_cfg_capture_sample, then import_cfg_create_from_api."
                            : "Pick a live ApiOperation (hasSample preferred). api_cfg_capture_sample if needed, then import_cfg_create_from_api(apiOperationId). "
                              + "✗ FORBIDDEN: use ParentOperationId from an old Import Setting."
                    });
                }

                var rows = new List<object>();
                if (pid.HasValue && pid.Value > 0)
                {
                    if (pid.Value == AppIntergrationSettingBL.AppBuiltInProviderId)
                        AppIntergrationSettingBL.EnsureAppBuiltInProviderExists();
                    var p = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingExDto(pid.Value);
                    if (p == null) return ApiIntegrationConfigBL.Fail($"Provider {pid} not found.");
                    rows.AddRange(FilterApis(p, query, urlHint).Take(take));
                }
                else
                {
                    AppIntergrationSettingBL.EnsureAppBuiltInProviderExists();
                    foreach (var p in AppIntergrationSettingBL.RetrieveAllAppIntergrationSettingDto(true) ?? Enumerable.Empty<AppIntergrationSettingExDto>())
                    {
                        rows.AddRange(FilterApis(p, query, urlHint));
                        if (rows.Count >= take) break;
                    }
                    rows = rows.Take(take).ToList();
                }

                return ApiIntegrationConfigBL.Ok(new { count = rows.Count, take, providerId = pid, urlContains = string.IsNullOrWhiteSpace(urlHint) ? null : urlHint, apis = rows });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("api_cfg_get_api",
            "Get one API by settingParameterId or actionCode. Config sanitized (no credentials).")]
        public string GetApi(
            AgentToolContext context = null,
            [AgentParam("Setting parameter id")] int? settingParameterId = null,
            [AgentParam("ActionCode under DataIntegration")] string actionCode = null)
        {
            try
            {
                if (!TryResolveApiIds(context, settingParameterId, actionCode, out var sid, out var code, out var err))
                    return ApiIntegrationConfigBL.Fail(err);
                var dto = ApiIntegrationConfigBL.ResolveApi(sid, code, out err);
                if (dto == null) return ApiIntegrationConfigBL.Fail(err);
                return ApiIntegrationConfigBL.Ok(ApiIntegrationConfigBL.SummarizeApiDetail(dto));
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("api_cfg_upsert_api",
            "Create or update one API operation. dtoJson: actionCode, description|actionDescription (UI Description column), httpMethod (Get|Post|Put|Delete), providerId, " +
            "apiConfig{apiUrl|baseUrl+url, method, headers:{\"Key\":\"Val\"}, queryParams:{\"k\":\"v\"}, pathParams:{\"k\":\"v\"}}, jsonSampleData. " +
            "URL placeholders (REQUIRED exact prefixes — same as UI Insert Path Parameter / Insert Environment Variable): " +
            "{{PathParams.key}} for path params, {{QueryParams.key}} for query values embedded in the URL, {{Env.VarName}} for provider env vars. " +
            "WRONG: {{entityid}} or {entityid}. RIGHT when pathParams has entityid: .../Entity/{{PathParams.entityid}}. " +
            "Provider GET automatically sends a live request and saves the actual response/schema before setup succeeds. " +
            "Supply concrete sample values from the user's example in apiConfig.pathParams/queryParams; missing inputs or capture failure block completion and mapping. " +
            "Never supply invented response JSON. Also list each path key under apiConfig.pathParams. " +
            "3rd-party HTTP REQUIRES providerId (>1) AND absolute apiUrl (or baseUrl+url) AND httpMethod — " +
            "empty shells are rejected. Prefer typed create_* for Data Model/Search/SP/Excel. " +
            "On CREATE: if an API with the same URL or ActionCode already exists, PLATFORM asks Reuse vs Create new (do not invent duplicates). " +
            "Preview → ask_user → confirmed=true.")]
        public async Task<string> UpsertApi(
            AgentToolContext context = null,
            [AgentParam("Existing settingParameterId for update; omit to create.")] int? settingParameterId = null,
            [AgentParam("JSON patch / create fields", isRequired: true)] string dtoJson = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null,
            [AgentParam("After duplicate gate: reuse | create_new (normally set by platform ask_user).")] string duplicateDecision = null,
            [AgentParam("When reusing an existing API: its settingParameterId.")] int? reuseSettingParameterId = null)
        {
            try
            {
                // Shell-first: never open Reuse vs Create API while Workflow Scaffold is still Current.
                if (context != null
                    && AgentPlanBL.SessionCurrentIsScaffold(
                        context.ChatSessionKey, context.SkillKey, context.UserId, context.DataSourceId))
                {
                    return ApiIntegrationConfigBL.Fail(
                        AgentPlanBL.ScaffoldPhaseToolRefuseMessage("api_cfg_upsert_api"));
                }

                if (string.IsNullOrWhiteSpace(dtoJson))
                    return ApiIntegrationConfigBL.Fail("dtoJson is required.");
                JObject patch;
                try { patch = JObject.Parse(dtoJson); }
                catch (Exception ex) { return ApiIntegrationConfigBL.Fail("Invalid dtoJson: " + ex.Message); }

                AppIntergrationSettingParameterExDto target;
                var isCreate = !(settingParameterId.HasValue && settingParameterId.Value > 0);
                if (!isCreate)
                {
                    target = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(
                        settingParameterId.Value, true);
                    if (target == null)
                        return ApiIntegrationConfigBL.Fail($"API {settingParameterId} not found.");
                }
                else
                {
                    // Do not default HttpMethd=Post — App typed tools set their own; 3rd-party must pass method.
                    target = new AppIntergrationSettingParameterExDto
                    {
                        MappingInternalCode = EmAppIntergrationSettingParameterUsageType.ApiOperation.ToString()
                    };
                    if (ApiIntegrationConfigBL.TryGetInt(patch, out var patchPid,
                            "providerId", "intergrationSettingId", "IntergrationSettingId")
                        && patchPid > 0)
                    {
                        target.IntergrationSettingId = patchPid;
                    }
                    else
                    {
                        var hostPid = ReadHostInt(context, "providerId", "ProviderId");
                        if (hostPid.HasValue && hostPid.Value > 0)
                            target.IntergrationSettingId = hostPid.Value;
                    }
                }

                // 3rd-party HTTP: never accept invented JsonSampleData from the model — live capture only.
                var strippedInventedSample = false;
                if (ApiIntegrationConfigBL.LooksLikeThirdPartyHttpOp(patch)
                    || ((target.IntergrationSettingId ?? 0) > 0
                        && target.IntergrationSettingId != AppIntergrationSettingBL.AppBuiltInProviderId))
                {
                    foreach (var sampleProp in new[]
                             {
                                 "jsonSampleData", "JsonSampleData", "sampleJson", "SampleJson",
                                 "responseSample", "ResponseSample"
                             })
                    {
                        if (patch[sampleProp] != null)
                        {
                            patch.Remove(sampleProp);
                            strippedInventedSample = true;
                        }
                    }
                }

                ApiIntegrationConfigBL.ApplyApiPatch(target, patch);

                if (isCreate)
                {
                    var bindErr = ResolveCreateProviderBinding(target, patch, context);
                    if (bindErr != null) return ApiIntegrationConfigBL.Fail(bindErr);
                }

                // Validate both creates and provider changes before preview or persistence.
                var providerErr = ValidateApiProvider(target.IntergrationSettingId);
                if (providerErr != null) return ApiIntegrationConfigBL.Fail(providerErr);

                if (string.IsNullOrWhiteSpace(target.MappingInternalCode))
                    target.MappingInternalCode = EmAppIntergrationSettingParameterUsageType.ApiOperation.ToString();

                // App Standard create without method → Post (legacy App default); 3rd-party validated below.
                if (isCreate
                    && string.IsNullOrWhiteSpace(target.HttpMethd)
                    && (target.IntergrationSettingId ?? 0) == AppIntergrationSettingBL.AppBuiltInProviderId
                    && !ApiIntegrationConfigBL.LooksLikeThirdPartyHttpOp(patch))
                {
                    target.HttpMethd = "Post";
                }

                ApiIntegrationConfigBL.FinalizeHttpApiConfig(target);

                var cfgErr = ApiIntegrationConfigBL.ValidateThirdPartyHttpConfig(target);
                if (cfgErr != null) return ApiIntegrationConfigBL.Fail(cfgErr);

                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                {
                    var cfg = target.APIConfigParameters;
                    return ApiIntegrationConfigBL.Preview(new
                    {
                        isCreate,
                        settingParameterId,
                        actionCode = target.ActionCode,
                        providerId = target.IntergrationSettingId,
                        httpMethod = target.HttpMethd,
                        apiUrl = ApiIntegrationConfigBL.JoinApiUrl(cfg?.BaseUrl, cfg?.Url),
                        queryParamKeys = cfg?.QueryParams?.Keys?.ToList(),
                        headerKeys = cfg?.Headers?.Keys?.Where(k => k != "CurrentUserSessionId").ToList(),
                        apiType = ApiIntegrationConfigBL.ResolveApiType(target)
                    });
                }

                if (string.IsNullOrWhiteSpace(target.ActionCode))
                    return ApiIntegrationConfigBL.Fail("actionCode is required.");
                if (!target.IntergrationSettingId.HasValue || target.IntergrationSettingId.Value <= 0)
                    return ApiIntegrationConfigBL.Fail("providerId (IntergrationSettingId) is required.");

                // CREATE: same URL / ActionCode already exists → ask Reuse vs Create new (platform HITL).
                if (isCreate)
                {
                    var createUrl = ApiIntegrationConfigBL.JoinApiUrl(
                        target.APIConfigParameters?.BaseUrl, target.APIConfigParameters?.Url);
                    var existing = ApiIntegrationConfigBL.FindExistingApiOperations(
                        target.IntergrationSettingId.Value, createUrl, target.ActionCode, target.HttpMethd);

                    var decision = (duplicateDecision ?? "").Trim();
                    if (reuseSettingParameterId > 0
                        || decision.StartsWith("reuse", StringComparison.OrdinalIgnoreCase))
                    {
                        var reuseId = reuseSettingParameterId > 0
                            ? reuseSettingParameterId.Value
                            : TryParseReuseId(decision);
                        if (reuseId <= 0 && existing.Count == 1)
                            reuseId = Convert.ToInt32(existing[0].Id);
                        if (reuseId <= 0)
                            return ApiIntegrationConfigBL.Fail(
                                "duplicateDecision=reuse requires reuseSettingParameterId (or a single match).");
                        var reused = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(
                            reuseId, true);
                        if (reused == null)
                            return ApiIntegrationConfigBL.Fail("reuseSettingParameterId " + reuseId + " not found.");
                        return CompleteApiSetup(context, reused, saved: false, reused: true);
                    }

                    if (existing.Count > 0
                        && !decision.Equals("create_new", StringComparison.OrdinalIgnoreCase)
                        && !decision.Equals("create", StringComparison.OrdinalIgnoreCase))
                    {
                        var pick = await OfferReuseOrCreateApiAsync(context, existing, createUrl, target.ActionCode)
                            .ConfigureAwait(false);
                        if (pick != null
                            && pick.StartsWith("reuse_", StringComparison.OrdinalIgnoreCase)
                            && int.TryParse(pick.Substring("reuse_".Length), out var pickedId)
                            && pickedId > 0)
                        {
                            var reused = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(
                                pickedId, true);
                            if (reused != null)
                            {
                                return CompleteApiSetup(context, reused, saved: false, reused: true);
                            }
                        }
                        if (pick == null
                            || (!pick.Equals("create_new", StringComparison.OrdinalIgnoreCase)
                                && !pick.Equals("create", StringComparison.OrdinalIgnoreCase)))
                        {
                            return ApiIntegrationConfigBL.Fail(
                                "DUPLICATE_API_EXISTS: " + existing.Count
                                + " API(s) already match this URL/ActionCode. "
                                + "Ask the user Reuse vs Create new, then retry api_cfg_upsert_api with "
                                + "duplicateDecision=reuse + reuseSettingParameterId=<id>, or duplicateDecision=create_new. "
                                + "Matches: "
                                + string.Join("; ", existing.Take(5).Select(a =>
                                    "#" + a.Id + " " + (a.ActionCode ?? "") + " "
                                    + ApiIntegrationConfigBL.ApiUrlOf(a))));
                        }
                        // create_new chosen — fall through to insert
                    }
                }

                var sampleInputError = ApiLiveSampleGateBL.PrepareForSave(target);
                if (sampleInputError != null) return ApiIntegrationConfigBL.Fail(sampleInputError);

                var result = AppIntergrationSettingBL.SaveAppIntergrationSettingParameterExDto(target);
                if (result?.ValidationResult?.HasErrors == true)
                    return ApiIntegrationConfigBL.Fail(ApiIntegrationConfigBL.ValidationMessages(result.ValidationResult));

                var saved = result?.Object
                    ?? AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(target.Id, true);
                var savedId = saved?.Id == null ? 0 : Convert.ToInt32(saved.Id);
                if (savedId <= 0) return ApiIntegrationConfigBL.Fail("API save did not return a settingParameterId.");
                return CompleteApiSetup(context, saved, saved: true, strippedInventedSample: strippedInventedSample);
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        static string CompleteApiSetup(AgentToolContext context, AppIntergrationSettingParameterExDto api,
            bool saved, bool reused = false, bool strippedInventedSample = false)
        {
            var savedId = Convert.ToInt32(api.Id);
            var isThirdParty = (api.IntergrationSettingId ?? 0) > 0
                && api.IntergrationSettingId != AppIntergrationSettingBL.AppBuiltInProviderId;
            if (isThirdParty && savedId > 0)
                ApiLiveSampleGateBL.MarkUpsertNeedsCapture(context?.ChatSessionKey, savedId);

            JObject capture = null;
            if (ApiLiveSampleGateBL.IsProviderGet(api))
            {
                try { capture = JObject.FromObject(CaptureOneApiSample(savedId, null, null, null)); }
                catch (Exception ex) { capture = JObject.FromObject(new { ok = false, error = ex.Message }); }
                if (capture.Value<bool?>("ok") == true)
                    ApiLiveSampleGateBL.MarkCaptured(context?.ChatSessionKey, savedId);
                api = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(savedId) ?? api;
            }

            var response = JObject.Parse(ApiIntegrationConfigBL.Ok(new
            {
                saved,
                reused,
                settingParameterId = savedId,
                providerId = api.IntergrationSettingId,
                api = ApiIntegrationConfigBL.SummarizeApiDetail(api),
                strippedInventedJsonSampleData = strippedInventedSample ? true : (bool?)null,
                next = isThirdParty
                    ? "REQUIRED NEXT: api_cfg_capture_sample(settingParameterId=" + savedId
                        + ", confirmed=true) using real request inputs. samplePayloadJson is POST/PUT body only. "
                        + "Never invent response JSON or map from a failed capture. Keep Workflow runtime inputs dynamic."
                    : null
            }));
            return capture == null ? response.ToString() : FormatGetSetupResult(response, capture);
        }

        internal static string FormatGetSetupResult(JObject response, JObject capture)
        {
            var ready = capture.Value<bool?>("ok") == true && capture.Value<bool?>("captured") == true
                && capture.Value<bool?>("hasJsonSampleData") == true && capture.Value<bool?>("hasJsonSchema") == true;
            response["sampleCapture"] = capture;
            response["readyForMapping"] = ready;
            response["configurationComplete"] = ready;
            response["ok"] = ready;
            response["IsSuccess"] = ready;
            response["next"] = ready
                ? "GET API setup complete: real response sample and schema saved. Continue mapping from the captured response; keep Workflow runtime input fields dynamic."
                : "GET API setup is INCOMPLETE. Fix sample inputs/request and retry api_cfg_capture_sample for this settingParameterId; do not create a duplicate, map responses or claim completion.";
            if (!ready) response["error"] = capture.Value<string>("error") ?? capture.Value<string>("schemaWarning")
                ?? "Live GET response sample and schema are required.";
            return response.ToString();
        }

        internal static string ValidateApiProvider(int? providerId)
        {
            if (!providerId.HasValue || providerId.Value <= 0)
                return "providerId (IntergrationSettingId) must be a positive existing provider ID. "
                       + "Call api_cfg_list_providers or api_cfg_upsert_provider and use the returned providerId. Do not guess IDs.";

            if (providerId.Value == AppIntergrationSettingBL.AppBuiltInProviderId)
                AppIntergrationSettingBL.EnsureAppBuiltInProviderExists();

            // Check the persisted entity; the built-in UI DTO may be an unsaved fallback.
            if (AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingEntity(providerId.Value) == null)
                return $"Provider {providerId.Value} not found. "
                       + "Call api_cfg_list_providers or create the third-party provider with api_cfg_upsert_provider, "
                       + "then use its returned providerId. Do not guess IDs.";

            return null;
        }

        /// <summary>
        /// Bind create to the correct provider. Never silently park 3rd-party HTTP under App Provider (id=1).
        /// </summary>
        static string ResolveCreateProviderBinding(
            AppIntergrationSettingParameterExDto target,
            JObject patch,
            AgentToolContext context)
        {
            var pid = target.IntergrationSettingId ?? 0;
            var hostPid = ReadHostInt(context, "providerId", "ProviderId");
            var looks3p = ApiIntegrationConfigBL.LooksLikeThirdPartyHttpOp(patch);
            var looksApp = ApiIntegrationConfigBL.LooksLikeAppProviderOp(patch);

            if (pid <= 0)
            {
                if (looksApp)
                {
                    target.IntergrationSettingId = AppIntergrationSettingBL.AppBuiltInProviderId;
                    return null;
                }
                return "providerId is required in dtoJson when creating an API. " +
                       "For 3rd-party HTTP: call api_cfg_upsert_provider first, then pass the returned providerId. " +
                       "For App APIs prefer typed create_* tools (they bind to provider id=1).";
            }

            if (pid == AppIntergrationSettingBL.AppBuiltInProviderId && looks3p && !looksApp)
            {
                // HostContext on App API page often injects id=1 — refuse mis-filing external HTTP ops
                if (!hostPid.HasValue || hostPid.Value == AppIntergrationSettingBL.AppBuiltInProviderId)
                {
                    return "This looks like a 3rd-party HTTP API (apiConfig url/baseUrl) but providerId is 1 (App API Provider). " +
                           "Pass the 3rd-party providerId from api_cfg_upsert_provider. Do not attach external REST ops to App Provider.";
                }
            }

            return null;
        }

        [AgentTool("api_cfg_delete_api",
            "Delete one API by settingParameterId. Preview → ask_user → confirmed=true.")]
        public string DeleteApi(
            AgentToolContext context = null,
            [AgentParam("Setting parameter id", isRequired: true)] int? settingParameterId = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            try
            {
                if (!settingParameterId.HasValue || settingParameterId.Value <= 0)
                    return ApiIntegrationConfigBL.Fail("settingParameterId is required.");
                var dto = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(
                    settingParameterId.Value, false);
                if (dto == null) return ApiIntegrationConfigBL.Fail($"API {settingParameterId} not found.");

                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                {
                    return ApiIntegrationConfigBL.Preview(new
                    {
                        settingParameterId,
                        actionCode = dto.ActionCode,
                        description = dto.ActionDescription
                    });
                }

                var result = AppIntergrationSettingBL.DeleteOneAppIntergrationSettingParameter(settingParameterId.Value);
                if (result?.ValidationResult?.HasErrors == true)
                    return ApiIntegrationConfigBL.Fail(ApiIntegrationConfigBL.ValidationMessages(result.ValidationResult));
                return ApiIntegrationConfigBL.Ok(new { deleted = true, settingParameterId });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("api_cfg_batch_delete_apis",
            "Batch delete APIs by idsJson array of settingParameterIds. Preview → ask_user → confirmed=true.")]
        public string BatchDeleteApis(
            AgentToolContext context = null,
            [AgentParam("JSON array of ints, e.g. [1,2,3]", isRequired: true)] string idsJson = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            _ = context;
            try
            {
                if (string.IsNullOrWhiteSpace(idsJson))
                    return ApiIntegrationConfigBL.Fail("idsJson is required.");
                List<int> ids;
                try
                {
                    ids = JArray.Parse(idsJson).Select(t => t.Value<int>()).Where(i => i > 0).Distinct().ToList();
                }
                catch (Exception ex) { return ApiIntegrationConfigBL.Fail("Invalid idsJson: " + ex.Message); }
                if (ids.Count == 0) return ApiIntegrationConfigBL.Fail("idsJson has no valid ids.");

                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                    return ApiIntegrationConfigBL.Preview(new { ids, count = ids.Count });

                var req = new AppStoredProcedureApiBL.SpApiBatchDeleteRequest { Ids = ids };
                var result = AppStoredProcedureApiBL.BatchDelete(req);
                if (result?.ValidationResult?.HasErrors == true)
                    return ApiIntegrationConfigBL.Fail(ApiIntegrationConfigBL.ValidationMessages(result.ValidationResult));
                return ApiIntegrationConfigBL.Ok(new { deleted = true, ids, result = result?.Object });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("api_cfg_create_from_datamodel",
            "Idempotent: ensure one GET + one POST Data Model API for transactionId on App API Provider. " +
            "If APIs already exist for that transaction, returns them — does not insert duplicates. " +
            "Call once after confirm (do not parallel double-call). For recreate: delete old APIs first, then call once. " +
            "Preview → ask_user → confirmed=true.")]
        public string CreateFromDataModel(
            AgentToolContext context = null,
            [AgentParam("Transaction id", isRequired: true)] int? transactionId = null,
            [AgentParam("Optional app base URL for generated links")] string appBaseUrl = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            _ = context;
            try
            {
                if (!transactionId.HasValue || transactionId.Value <= 0)
                    return ApiIntegrationConfigBL.Fail("transactionId is required.");
                var tx = AppTransactionBL.RetrieveOneAppTransactionExDto(transactionId.Value);
                if (tx == null) return ApiIntegrationConfigBL.Fail($"Transaction {transactionId} not found.");

                var existing = ApiIntegrationConfigBL.FindExistingDataModelApis(transactionId.Value);
                var existingGet = existing.FirstOrDefault(a =>
                    string.Equals(a.HttpMethd, "Get", StringComparison.OrdinalIgnoreCase));
                var existingPost = existing.FirstOrDefault(a =>
                    string.Equals(a.HttpMethd, "Post", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(a.HttpMethd, "Put", StringComparison.OrdinalIgnoreCase));

                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                {
                    return ApiIntegrationConfigBL.Preview(new
                    {
                        transactionId,
                        transactionName = tx.TransactionName,
                        alreadyExists = existing.Count > 0,
                        existingApis = existing.Select(ApiIntegrationConfigBL.SummarizeApiBrief).ToList(),
                        note = existingGet != null && existingPost != null
                            ? "GET and POST already exist — confirmed call will return them (no new rows)."
                            : "Will ensure GET and POST Data Model APIs. Call this tool only once after confirm."
                    });
                }

                lock (ApiIntegrationConfigBL.EnterEnsureGate("datamodel:" + transactionId.Value))
                {
                    existing = ApiIntegrationConfigBL.FindExistingDataModelApis(transactionId.Value);
                    existingGet = existing.FirstOrDefault(a =>
                        string.Equals(a.HttpMethd, "Get", StringComparison.OrdinalIgnoreCase));
                    existingPost = existing.FirstOrDefault(a =>
                        string.Equals(a.HttpMethd, "Post", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(a.HttpMethd, "Put", StringComparison.OrdinalIgnoreCase));

                    if (existingGet != null && existingPost != null)
                    {
                        return ApiIntegrationConfigBL.Ok(new
                        {
                            created = false,
                            alreadyExisted = true,
                            transactionId,
                            message = "Data Model APIs already exist for this transaction; no new rows inserted.",
                            apis = existing.Select(ApiIntegrationConfigBL.SummarizeApiDetail).ToList()
                        });
                    }

                    // Any rows already present → do not call BL generate (it keys off TransactionApiSettings
                    // and can insert Get…1 / Post duplicates). Return what exists + missing methods.
                    if (existing.Count > 0)
                    {
                        var missing = new List<string>();
                        if (existingGet == null) missing.Add("Get");
                        if (existingPost == null) missing.Add("Post");
                        return ApiIntegrationConfigBL.Ok(new
                        {
                            created = false,
                            alreadyExisted = true,
                            partial = true,
                            missingHttpMethods = missing,
                            transactionId,
                            message = "Partial Data Model APIs already exist; skipped insert to avoid duplicates. "
                                + "Delete extras then call once, or upsert_api for missing method only.",
                            apis = existing.Select(ApiIntegrationConfigBL.SummarizeApiDetail).ToList()
                        });
                    }

                    string resolvedBase = ResolveCreateAppBaseUrl(context, appBaseUrl);
                    List<AppIntergrationSettingParameterExDto> created;
                    try
                    {
                        created = AppIntergrationSettingBL.GetAppTransactionDefaultProviderApi(
                            transactionId.Value, true, resolvedBase);
                    }
                    catch (Exception enrichEx)
                    {
                        // Sample GET URI/network failures must not fail the tool if rows were saved.
                        var partial = ApiIntegrationConfigBL.FindExistingDataModelApis(transactionId.Value);
                        if (partial.Count > 0)
                        {
                            return ApiIntegrationConfigBL.Ok(new
                            {
                                created = true,
                                alreadyExisted = false,
                                transactionId,
                                appBaseUrlUsed = resolvedBase,
                                sampleWarning = enrichEx.Message,
                                apis = partial.Select(ApiIntegrationConfigBL.SummarizeApiDetail).ToList()
                            });
                        }
                        throw;
                    }
                    var after = ApiIntegrationConfigBL.FindExistingDataModelApis(transactionId.Value);
                    if (after.Count == 0 && created != null)
                        after = created.Where(a => a != null).ToList();

                    return ApiIntegrationConfigBL.Ok(new
                    {
                        created = true,
                        alreadyExisted = false,
                        transactionId,
                        appBaseUrlUsed = resolvedBase,
                        apis = after.Select(ApiIntegrationConfigBL.SummarizeApiDetail).ToList()
                    });
                }
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("api_cfg_create_from_search",
            "Idempotent: ensure one Search/Presentation API for searchId on App API Provider. " +
            "If an API already exists for that search, returns it — no duplicate insert. " +
            "Call once after confirm. For recreate: delete old API first, then call once. " +
            "Preview → ask_user → confirmed=true.")]
        public string CreateFromSearch(
            AgentToolContext context = null,
            [AgentParam("Search id", isRequired: true)] int? searchId = null,
            [AgentParam("Optional app base URL")] string appBaseUrl = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            _ = context;
            try
            {
                if (!searchId.HasValue || searchId.Value <= 0)
                    return ApiIntegrationConfigBL.Fail("searchId is required.");
                var search = AppSearchConfigBL.RetrieveOneAppSearchExDto(searchId.Value);
                if (search == null) return ApiIntegrationConfigBL.Fail($"Search {searchId} not found.");

                var existing = ApiIntegrationConfigBL.FindExistingSearchApi(searchId.Value);

                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                {
                    return ApiIntegrationConfigBL.Preview(new
                    {
                        searchId,
                        searchName = search.Name,
                        alreadyExists = existing != null,
                        existingApi = existing == null ? null : ApiIntegrationConfigBL.SummarizeApiBrief(existing),
                        note = existing != null
                            ? "Search API already exists — confirmed call will return it (no new row)."
                            : "Will ensure App Data Presentation API. Call this tool only once after confirm."
                    });
                }

                lock (ApiIntegrationConfigBL.EnterEnsureGate("search:" + searchId.Value))
                {
                    existing = ApiIntegrationConfigBL.FindExistingSearchApi(searchId.Value);
                    if (existing != null)
                    {
                        return ApiIntegrationConfigBL.Ok(new
                        {
                            created = false,
                            alreadyExisted = true,
                            searchId,
                            message = "Search API already exists for this searchId; no new row inserted.",
                            api = ApiIntegrationConfigBL.SummarizeApiDetail(existing)
                        });
                    }

                    string resolvedBase = ResolveCreateAppBaseUrl(context, appBaseUrl);
                    AppIntergrationSettingParameterExDto created;
                    try
                    {
                        created = AppIntergrationSettingBL.GetAppSearchDefaultProviderApi(
                            searchId.Value, true, resolvedBase);
                    }
                    catch (Exception enrichEx)
                    {
                        var partial = ApiIntegrationConfigBL.FindExistingSearchApi(searchId.Value);
                        if (partial != null)
                        {
                            return ApiIntegrationConfigBL.Ok(new
                            {
                                created = true,
                                alreadyExisted = false,
                                searchId,
                                appBaseUrlUsed = resolvedBase,
                                sampleWarning = enrichEx.Message,
                                api = ApiIntegrationConfigBL.SummarizeApiDetail(partial)
                            });
                        }
                        throw;
                    }
                    if (created == null)
                        return ApiIntegrationConfigBL.Fail("Failed to create/retrieve Search API.");

                    // Prefer re-read in case parallel call already inserted
                    var after = ApiIntegrationConfigBL.FindExistingSearchApi(searchId.Value) ?? created;
                    return ApiIntegrationConfigBL.Ok(new
                    {
                        created = true,
                        alreadyExisted = false,
                        searchId,
                        appBaseUrlUsed = resolvedBase,
                        api = ApiIntegrationConfigBL.SummarizeApiDetail(after)
                    });
                }
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("api_cfg_create_sql_query",
            "Create or update a SQL JSON Query API (IsSimpleQuery) on App API Provider. " +
            "dtoJson: actionCode, actionDescription, jsonQuery, dataSourceId, whereClauseFormat, httpMethod. " +
            "Optional settingParameterId to update. Preview → ask_user → confirmed=true.")]
        public async Task<string> CreateSqlQuery(
            AgentToolContext context = null,
            [AgentParam("JSON fields", isRequired: true)] string dtoJson = null,
            [AgentParam("Update existing id")] int? settingParameterId = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(dtoJson))
                    return ApiIntegrationConfigBL.Fail("dtoJson is required.");
                JObject patch;
                try { patch = JObject.Parse(dtoJson); }
                catch (Exception ex) { return ApiIntegrationConfigBL.Fail("Invalid dtoJson: " + ex.Message); }

                patch["isSimpleQuery"] = true;
                if (patch["providerId"] == null && patch["IntergrationSettingId"] == null)
                    patch["providerId"] = AppIntergrationSettingBL.AppBuiltInProviderId;

                return await UpsertApi(context, settingParameterId, patch.ToString(Formatting.None), confirmed, dryRun)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("api_cfg_create_tx_simple_query",
            "Generate Transaction Provide Simple Query API for transactionId. Preview → ask_user → confirmed=true.")]
        public string CreateTxSimpleQuery(
            AgentToolContext context = null,
            [AgentParam("Transaction id", isRequired: true)] int? transactionId = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            _ = context;
            try
            {
                if (!transactionId.HasValue || transactionId.Value <= 0)
                    return ApiIntegrationConfigBL.Fail("transactionId is required.");
                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                    return ApiIntegrationConfigBL.Preview(new { transactionId });

                var result = AppIntergrationSettingBL.GenerateTransactionProvideSimpleQueryAPI(transactionId);
                if (result?.ValidationResult?.HasErrors == true)
                    return ApiIntegrationConfigBL.Fail(ApiIntegrationConfigBL.ValidationMessages(result.ValidationResult));
                return ApiIntegrationConfigBL.Ok(new
                {
                    created = true,
                    api = ApiIntegrationConfigBL.SummarizeApiDetail(result?.Object)
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("api_cfg_list_sp_catalog",
            "List stored procedures available for SP API builder on a data source.")]
        public string ListSpCatalog(
            AgentToolContext context = null,
            [AgentParam("DataSourceRegister / fixture id", isRequired: true)] int? dataSourceId = null,
            [AgentParam("Optional schema filter")] string schema = null,
            [AgentParam("Max rows (default 100, max 500).")] int take = 100)
        {
            _ = context;
            try
            {
                if (!dataSourceId.HasValue || dataSourceId.Value <= 0)
                    return ApiIntegrationConfigBL.Fail("dataSourceId is required.");
                take = Math.Clamp(take <= 0 ? 100 : take, 1, 500);
                var list = AppStoredProcedureApiBL.ListProceduresForApiBuilder(dataSourceId.Value, schema, take);
                var items = list.Select(p => new
                {
                    p.Schema,
                    p.Name,
                    p.FullName,
                    p.SuggestedActionCode,
                    p.DbComment,
                    parameterCount = p.Parameters?.Count ?? 0
                }).ToList();
                return ApiIntegrationConfigBL.Ok(new { count = items.Count, dataSourceId, procedures = items });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("api_cfg_create_from_sp_batch",
            "Batch-create Stored Procedure APIs. requestJson matches SpApiCreateRequest: " +
            "{ dataSourceId, generateAiDescription?, captureSampleOnGenerate?, items:[{ schema, spName, actionCode?, actionDescription?, parameters? }] }. " +
            "Preview → ask_user → confirmed=true.")]
        public string CreateFromSpBatch(
            AgentToolContext context = null,
            [AgentParam("SpApiCreateRequest JSON", isRequired: true)] string requestJson = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            _ = context;
            try
            {
                if (string.IsNullOrWhiteSpace(requestJson))
                    return ApiIntegrationConfigBL.Fail("requestJson is required.");
                AppStoredProcedureApiBL.SpApiCreateRequest request;
                try
                {
                    request = JsonConvert.DeserializeObject<AppStoredProcedureApiBL.SpApiCreateRequest>(requestJson);
                }
                catch (Exception ex) { return ApiIntegrationConfigBL.Fail("Invalid requestJson: " + ex.Message); }

                if (request == null || request.DataSourceId <= 0 || request.Items == null || request.Items.Count == 0)
                    return ApiIntegrationConfigBL.Fail("requestJson needs dataSourceId and items[].");

                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                {
                    return ApiIntegrationConfigBL.Preview(new
                    {
                        dataSourceId = request.DataSourceId,
                        itemCount = request.Items.Count,
                        items = request.Items.Select(i => new
                        {
                            i.Schema,
                            i.SpName,
                            i.ActionCode,
                            i.Description
                        }).Take(40).ToList()
                    });
                }

                var result = AppStoredProcedureApiBL.BatchCreate(request);
                if (result?.ValidationResult?.HasErrors == true)
                    return ApiIntegrationConfigBL.Fail(ApiIntegrationConfigBL.ValidationMessages(result.ValidationResult));
                return ApiIntegrationConfigBL.Ok(new { created = true, result = result?.Object });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("api_cfg_create_excel_import",
            "Create or update Excel Import Update Data API. dtoJson must include actionCode and " +
            "apiConfig.excelDataImportDataSetId (plus optional mapping fields). Preview → ask_user → confirmed=true.")]
        public async Task<string> CreateExcelImport(
            AgentToolContext context = null,
            [AgentParam("JSON fields", isRequired: true)] string dtoJson = null,
            [AgentParam("Update existing id")] int? settingParameterId = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(dtoJson))
                    return ApiIntegrationConfigBL.Fail("dtoJson is required.");
                JObject patch;
                try { patch = JObject.Parse(dtoJson); }
                catch (Exception ex) { return ApiIntegrationConfigBL.Fail("Invalid dtoJson: " + ex.Message); }

                if (patch["providerId"] == null && patch["IntergrationSettingId"] == null)
                    patch["providerId"] = AppIntergrationSettingBL.AppBuiltInProviderId;

                var cfg = patch["apiConfig"] as JObject ?? patch["APIConfigParameters"] as JObject;
                if (cfg == null)
                {
                    cfg = new JObject();
                    patch["apiConfig"] = cfg;
                }
                if (cfg["excelDataImportDataSetId"] == null && cfg["ExcelDataImportDataSetId"] == null)
                    return ApiIntegrationConfigBL.Fail("apiConfig.excelDataImportDataSetId is required.");

                return await UpsertApi(context, settingParameterId, patch.ToString(Formatting.None), confirmed, dryRun)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("api_cfg_capture_sample",
            "UI Send Request for 3rd-party (and REST) APIs: live HTTP with saved config, persist response sample + schema. " +
            "GET → JsonSampleData + JsonSchema. POST/PUT → body from samplePayloadJson or existing JsonSampleData; response → PostResponseDto. " +
            "Provider GET upsert already captures automatically: do not repeat capture when readyForMapping=true. " +
            "For a failed/incomplete GET setup, fix inputs and retry capture. For other live calls: ask_user which to run, then confirmed=true (settingParameterId or idsJson). " +
            "GET: pass concrete sample URL values in samplePathParamsJson/sampleQueryParamsJson, NEVER samplePayloadJson. " +
            "These values are saved for Send Request; Workflow runtime input mappings remain separate. " +
            "Do not use api_cfg_test_api for Response/Payload structure — that tool is a different pipeline.")]
        public string CaptureSample(
            AgentToolContext context = null,
            [AgentParam("API settingParameterId")] int? settingParameterId = null,
            [AgentParam("Or ActionCode")] string actionCode = null,
            [AgentParam("JSON array of settingParameterIds for batch capture after multi_choice")] string idsJson = null,
            [AgentParam("Optional POST/PUT request body JSON (sets JsonSampleData before call)")] string samplePayloadJson = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null,
            [AgentParam("Single API: JSON object of concrete URL path sample values from the user's example, e.g. {\"entityId\":\"4\"}. Not response JSON.")] string samplePathParamsJson = null,
            [AgentParam("Single API: JSON object of concrete query sample values. Not a request body or response JSON.")] string sampleQueryParamsJson = null)
        {
            try
            {
                var ids = new List<int>();
                if (!string.IsNullOrWhiteSpace(idsJson))
                {
                    try
                    {
                        var arr = JArray.Parse(idsJson);
                        foreach (var t in arr)
                        {
                            if (t == null || t.Type == JTokenType.Null) continue;
                            if (int.TryParse(t.ToString(), out var id) && id > 0)
                                ids.Add(id);
                        }
                    }
                    catch (Exception ex)
                    {
                        return ApiIntegrationConfigBL.Fail("Invalid idsJson: " + ex.Message);
                    }
                }
                else
                {
                    if (!TryResolveApiIds(context, settingParameterId, actionCode, out var sid, out var code, out var err))
                        return ApiIntegrationConfigBL.Fail(err);
                    var one = ApiIntegrationConfigBL.ResolveApi(sid, code, out err);
                    if (one == null) return ApiIntegrationConfigBL.Fail(err);
                    ids.Add(Convert.ToInt32(one.Id));
                }

                if (ids.Count == 0)
                    return ApiIntegrationConfigBL.Fail("Provide settingParameterId, actionCode, or idsJson.");

                if (ids.Distinct().Count() > 1 && (!string.IsNullOrWhiteSpace(samplePayloadJson)
                    || !string.IsNullOrWhiteSpace(samplePathParamsJson) || !string.IsNullOrWhiteSpace(sampleQueryParamsJson)))
                    return ApiIntegrationConfigBL.Fail("Sample request inputs apply to a single API only; call once per API or omit them for batch capture.");

                var previews = new List<object>();
                foreach (var id in ids.Distinct())
                {
                    var dto = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(id);
                    if (dto == null)
                        return ApiIntegrationConfigBL.Fail($"API id {id} not found.");
                    var inputError = ApiLiveSampleRequestBL.Prepare(dto, samplePayloadJson, samplePathParamsJson, sampleQueryParamsJson);
                    if (inputError != null) return ApiIntegrationConfigBL.Fail(inputError);
                    var method = (dto.HttpMethd ?? "").Trim();
                    bool isWrite = method.Equals("Post", StringComparison.OrdinalIgnoreCase)
                        || method.Equals("Put", StringComparison.OrdinalIgnoreCase);
                    bool hasPayload = !string.IsNullOrWhiteSpace(samplePayloadJson)
                        || !string.IsNullOrWhiteSpace(dto.JsonSampleData);
                    previews.Add(new
                    {
                        settingParameterId = id,
                        actionCode = dto.ActionCode,
                        httpMethod = dto.HttpMethd,
                        providerId = dto.IntergrationSettingId,
                        needsRequestPayload = isWrite,
                        hasRequestPayload = !isWrite || hasPayload,
                        hasResponseSample = !string.IsNullOrWhiteSpace(dto.JsonSampleData)
                            || !string.IsNullOrWhiteSpace(dto.PostResponseDto?.ResponseJsonData),
                        hasJsonSchema = !string.IsNullOrWhiteSpace(dto.JsonSchema)
                            || !string.IsNullOrWhiteSpace(dto.PostResponseDto?.ResponseJsonSchema)
                    });
                }

                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                {
                    return ApiIntegrationConfigBL.Preview(new
                    {
                        count = previews.Count,
                        apis = previews,
                        note = "Will call each API live (UI Send Request), saving concrete sample path/query inputs. POST/PUT need a request body. ask_user then confirmed=true."
                    });
                }

                var results = new List<object>();
                foreach (var id in ids.Distinct())
                {
                    var one = CaptureOneApiSample(id, samplePayloadJson, samplePathParamsJson, sampleQueryParamsJson);
                    results.Add(one);
                    if (JObject.FromObject(one).Value<bool?>("ok") == true)
                    {
                        ApiLiveSampleGateBL.MarkCaptured(context?.ChatSessionKey, id);
                    }
                }

                return FormatCaptureResults(results);
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        internal static string FormatCaptureResults(IReadOnlyList<object> results)
        {
            var rows = new JArray(results.Select(JObject.FromObject));
            var count = rows.Count(r => r.Value<bool?>("ok") == true);
            var failed = rows.Count - count;
            var result = JObject.Parse(ApiIntegrationConfigBL.Ok(new { capturedCount = count, failedCount = failed, results = rows }));
            if (failed > 0)
            {
                result["ok"] = false;
                result["IsSuccess"] = false;
                result["error"] = "API sample capture failed for " + failed + " request(s). Check results[].error; capture is incomplete.";
                result["next"] = "Correct the request and retry with concrete samplePathParamsJson/sampleQueryParamsJson from the user's example. samplePayloadJson is POST/PUT body only. Require a successful live response; never invent sample JSON or claim the API/Workflow is complete after failed capture. Keep Workflow runtime input mappings separate from sample values.";
            }
            return result.ToString();
        }

        static object CaptureOneApiSample(int settingParameterId, string samplePayloadJson, string samplePathParamsJson, string sampleQueryParamsJson)
        {
            var dto = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(settingParameterId);
            if (dto == null)
                return new { settingParameterId, ok = false, error = "Not found." };

            string method = (dto.HttpMethd ?? "").Trim();
            bool isWrite = method.Equals("Post", StringComparison.OrdinalIgnoreCase)
                || method.Equals("Put", StringComparison.OrdinalIgnoreCase);

            var inputError = ApiLiveSampleRequestBL.Prepare(dto, samplePayloadJson, samplePathParamsJson, sampleQueryParamsJson);
            if (inputError != null)
            {
                return new
                {
                    settingParameterId,
                    actionCode = dto.ActionCode,
                    httpMethod = dto.HttpMethd,
                    ok = false,
                    error = inputError
                };
            }

            var callResult = DataExchangeSettingBL.GenerateSampleJsonDataFromApiConfig(dto);
            if (callResult?.ValidationResult?.HasErrors == true)
            {
                return new
                {
                    settingParameterId,
                    actionCode = dto.ActionCode,
                    httpMethod = dto.HttpMethd,
                    ok = false,
                    error = ApiIntegrationConfigBL.ValidationMessages(callResult.ValidationResult),
                    requestInfo = callResult.Object?.APIConfigParameters?.RequestInfo
                };
            }

            // GET: ensure JsonSchema + mapping exist (downstream Response Structure).
            string schemaWarning = null;
            if (!isWrite)
            {
                try
                {
                    var refreshed = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(settingParameterId);
                    if (refreshed != null && !string.IsNullOrWhiteSpace(refreshed.JsonSampleData)
                        && string.IsNullOrWhiteSpace(refreshed.JsonSchema))
                    {
                        var schemaResult = DataExchangeSettingBL.GenerateDefaultSchemaAndDataSetMappingFromSampleJson(refreshed);
                        if (schemaResult?.ValidationResult?.HasErrors == true)
                            schemaWarning = ApiIntegrationConfigBL.ValidationMessages(schemaResult.ValidationResult);
                    }
                    else if (refreshed != null && !string.IsNullOrWhiteSpace(refreshed.JsonSampleData))
                    {
                        try { JsonSchemaBL.GenerateSchemaFromSampleAsync(settingParameterId); }
                        catch (Exception ex) { schemaWarning = ex.Message; }
                    }
                }
                catch (Exception ex)
                {
                    schemaWarning = ex.Message;
                }
            }

            var after = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(settingParameterId);
            var getSampleReady = !string.IsNullOrWhiteSpace(after?.JsonSampleData) && !string.IsNullOrWhiteSpace(after?.JsonSchema);
            return new
            {
                settingParameterId,
                actionCode = after?.ActionCode ?? dto.ActionCode,
                httpMethod = after?.HttpMethd ?? dto.HttpMethd,
                ok = isWrite || getSampleReady,
                captured = true,
                error = isWrite || getSampleReady ? null : schemaWarning ?? "Live GET response sample/schema was not saved; API setup is incomplete.",
                schemaWarning,
                hasJsonSampleData = !string.IsNullOrWhiteSpace(after?.JsonSampleData),
                hasJsonSchema = !string.IsNullOrWhiteSpace(after?.JsonSchema),
                hasPostResponse = !string.IsNullOrWhiteSpace(after?.PostResponseDto?.ResponseJsonData),
                hasPostResponseSchema = !string.IsNullOrWhiteSpace(after?.PostResponseDto?.ResponseJsonSchema),
                samplePreview = TruncateSample(
                    isWrite
                        ? after?.PostResponseDto?.ResponseJsonData
                        : after?.JsonSampleData,
                    800)
            };
        }

        static string TruncateSample(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return s;
            return s.Length <= max ? s : s.Substring(0, max) + "…";
        }

        [AgentTool("api_cfg_test_api",
            "Legacy/staging test path (ExecuteOneOperationWithTestParameters). " +
            "For 3rd-party Response/Payload structure use api_cfg_capture_sample (UI Send Request). " +
            "isSimulate=true for dry simulate when supported. Mutating: ask_user then confirmed=true.")]
        public string TestApi(
            AgentToolContext context = null,
            [AgentParam("Setting parameter id")] int? settingParameterId = null,
            [AgentParam("Or ActionCode")] string actionCode = null,
            [AgentParam("Simulate only")] bool isSimulate = false,
            [AgentParam("true after ask_user for non-simulate")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            try
            {
                if (!TryResolveApiIds(context, settingParameterId, actionCode, out var sid, out var code, out var err))
                    return ApiIntegrationConfigBL.Fail(err);
                var dto = ApiIntegrationConfigBL.ResolveApi(sid, code, out err);
                if (dto == null) return ApiIntegrationConfigBL.Fail(err);
                var id = Convert.ToInt32(dto.Id);

                if (!isSimulate && ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                {
                    return ApiIntegrationConfigBL.Preview(new
                    {
                        settingParameterId = id,
                        actionCode = dto.ActionCode,
                        httpMethod = dto.HttpMethd,
                        note = "Will execute with saved test parameters. Pass isSimulate=true to skip confirm when only simulating."
                    });
                }

                var result = AppIntergrationSettingBL.ExecuteOneOperationWithTestParameters(id, isSimulate);
                if (result?.ValidationResult?.HasErrors == true)
                    return ApiIntegrationConfigBL.Fail(ApiIntegrationConfigBL.ValidationMessages(result.ValidationResult));
                return ApiIntegrationConfigBL.Ok(new
                {
                    executed = true,
                    isSimulate,
                    settingParameterId = id,
                    actionCode = dto.ActionCode,
                    success = result?.Object
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("api_cfg_api_where_used",
            "Find Transactions and Searches that reference an API (by settingParameterId).")]
        public string ApiWhereUsed(
            AgentToolContext context = null,
            [AgentParam("API settingParameterId", isRequired: true)] int? settingParameterId = null)
        {
            _ = context;
            try
            {
                if (!settingParameterId.HasValue || settingParameterId.Value <= 0)
                    return ApiIntegrationConfigBL.Fail("settingParameterId is required.");
                var txs = AppIntergrationSettingBL.RetrieveApiWhereUsedOnTransactions(settingParameterId)
                    ?? new List<AppTransactionDto>();
                var searches = AppIntergrationSettingBL.RetrieveApiWhereUsedOnSearches(settingParameterId)
                    ?? new List<AppSearchDto>();
                return ApiIntegrationConfigBL.Ok(new
                {
                    settingParameterId,
                    transactions = txs.Select(t => new { id = t.Id, name = t.TransactionName }).ToList(),
                    searches = searches.Select(s => new { id = s.Id, name = s.Name }).ToList()
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        // ── OpenAPI documents ──────────────────────────────────────────────────

        [AgentTool("openapi_list", "List OpenAPI (Swagger) documents (no JSON body).")]
        public string OpenApiList(AgentToolContext context = null)
        {
            _ = context;
            try
            {
                var list = AppOpenApiDocumentBL.List() ?? new List<AppOpenApiDocumentBL.DocumentDto>();
                var items = list.Select(d => new
                {
                    d.Id,
                    d.Name,
                    d.Code,
                    d.Version,
                    d.Status,
                    d.ApiCount,
                    d.LastGenerated,
                    d.IsUsedByMcp,
                    description = ApiIntegrationConfigBL.Truncate(d.Description, 240)
                }).ToList();
                return ApiIntegrationConfigBL.Ok(new { count = items.Count, documents = items });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("openapi_get",
            "Get one OpenAPI document by id (or HostContext openApiDocId). includeJson=true returns truncated OpenApiJson.")]
        public string OpenApiGet(
            AgentToolContext context = null,
            [AgentParam("Document id")] int? documentId = null,
            [AgentParam("Include OpenApiJson (truncated)")] bool includeJson = false)
        {
            try
            {
                if (!TryResolveDocId(context, documentId, out var id, out var err))
                    return ApiIntegrationConfigBL.Fail(err);
                var doc = AppOpenApiDocumentBL.Get(id);
                if (doc == null) return ApiIntegrationConfigBL.Fail($"OpenAPI document {id} not found.");
                return ApiIntegrationConfigBL.Ok(new
                {
                    doc.Id,
                    doc.Name,
                    doc.Code,
                    doc.Version,
                    doc.Description,
                    doc.Status,
                    doc.ApiCount,
                    doc.LastGenerated,
                    doc.IsUsedByMcp,
                    members = doc.Members,
                    openApiJson = includeJson ? ApiIntegrationConfigBL.Truncate(doc.OpenApiJson, 8000) : null
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("openapi_list_selectable",
            "List ActionCodes selectable for an OpenAPI document. mcpOnly=true filters MCP-marked APIs.")]
        public string OpenApiListSelectable(
            AgentToolContext context = null,
            [AgentParam("Filter to IsUsedByMcp APIs")] bool mcpOnly = false)
        {
            _ = context;
            try
            {
                var list = AppOpenApiDocumentBL.ListSelectableApis(mcpOnly)
                    ?? new List<AppOpenApiDocumentBL.SelectableApiDto>();
                return ApiIntegrationConfigBL.Ok(new
                {
                    count = list.Count,
                    mcpOnly,
                    apis = list.Select(a => new
                    {
                        a.Id,
                        a.ActionCode,
                        a.Description,
                        a.ApiType,
                        a.HttpMethod,
                        a.ProviderName,
                        a.ProviderKind,
                        a.IsUsedByMcp,
                        a.Application,
                        a.DataModelName
                    }).ToList()
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("openapi_upsert",
            "Create/update OpenAPI document. dtoJson: id?, name, code, version, description, isUsedByMcp, actionCodes[]. " +
            "Preview → ask_user → confirmed=true.")]
        public string OpenApiUpsert(
            AgentToolContext context = null,
            [AgentParam("SaveRequest JSON", isRequired: true)] string dtoJson = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            _ = context;
            try
            {
                if (string.IsNullOrWhiteSpace(dtoJson))
                    return ApiIntegrationConfigBL.Fail("dtoJson is required.");
                AppOpenApiDocumentBL.SaveRequest request;
                try
                {
                    request = JsonConvert.DeserializeObject<AppOpenApiDocumentBL.SaveRequest>(dtoJson);
                }
                catch (Exception ex) { return ApiIntegrationConfigBL.Fail("Invalid dtoJson: " + ex.Message); }
                if (request == null || string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Code))
                    return ApiIntegrationConfigBL.Fail("dtoJson needs name and code.");

                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                {
                    return ApiIntegrationConfigBL.Preview(new
                    {
                        request.Id,
                        request.Name,
                        request.Code,
                        request.Version,
                        memberCount = request.ActionCodes?.Count ?? 0,
                        actionCodes = request.ActionCodes?.Take(40)
                    });
                }

                var saved = AppOpenApiDocumentBL.Save(request);
                return ApiIntegrationConfigBL.Ok(new
                {
                    saved = true,
                    document = new
                    {
                        saved.Id,
                        saved.Name,
                        saved.Code,
                        saved.Version,
                        saved.Status,
                        saved.ApiCount,
                        saved.RemovedActionCodes,
                        members = saved.Members
                    }
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("openapi_delete",
            "Delete an OpenAPI document. Preview → ask_user → confirmed=true.")]
        public string OpenApiDelete(
            AgentToolContext context = null,
            [AgentParam("Document id", isRequired: true)] int? documentId = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            try
            {
                if (!TryResolveDocId(context, documentId, out var id, out var err))
                    return ApiIntegrationConfigBL.Fail(err);
                var doc = AppOpenApiDocumentBL.Get(id);
                if (doc == null) return ApiIntegrationConfigBL.Fail($"OpenAPI document {id} not found.");

                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                    return ApiIntegrationConfigBL.Preview(new { documentId = id, doc.Name, doc.Code });

                AppOpenApiDocumentBL.Delete(id);
                return ApiIntegrationConfigBL.Ok(new { deleted = true, documentId = id });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("openapi_set_published",
            "Publish or unpublish an OpenAPI document. Preview → ask_user → confirmed=true.")]
        public string OpenApiSetPublished(
            AgentToolContext context = null,
            [AgentParam("Document id", isRequired: true)] int? documentId = null,
            [AgentParam("true = Published, false = Draft", isRequired: true)] bool? published = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            try
            {
                if (!TryResolveDocId(context, documentId, out var id, out var err))
                    return ApiIntegrationConfigBL.Fail(err);
                if (!published.HasValue)
                    return ApiIntegrationConfigBL.Fail("published is required.");

                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                    return ApiIntegrationConfigBL.Preview(new { documentId = id, published });

                var doc = AppOpenApiDocumentBL.SetPublished(id, published.Value);
                return ApiIntegrationConfigBL.Ok(new
                {
                    saved = true,
                    documentId = doc.Id,
                    doc.Status,
                    doc.Code
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("openapi_regenerate",
            "Regenerate OpenAPI JSON from current members. Preview → ask_user → confirmed=true.")]
        public string OpenApiRegenerate(
            AgentToolContext context = null,
            [AgentParam("Document id", isRequired: true)] int? documentId = null,
            [AgentParam("true after ask_user")] bool? confirmed = null,
            [AgentParam("true = preview only")] bool? dryRun = null)
        {
            try
            {
                if (!TryResolveDocId(context, documentId, out var id, out var err))
                    return ApiIntegrationConfigBL.Fail(err);

                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                    return ApiIntegrationConfigBL.Preview(new { documentId = id, note = "Rebuilds OpenApiJson from members." });

                var result = AppOpenApiDocumentBL.Regenerate(id);
                return ApiIntegrationConfigBL.Ok(new
                {
                    regenerated = true,
                    documentId = result?.Document?.Id,
                    status = result?.Document?.Status,
                    apiCount = result?.Document?.ApiCount,
                    skipped = result?.Skipped,
                    NextStep = "Call request_api_mgmt_reload when hosted in API MANAGEMENT."
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("api_cfg_open",
            "Host tool: open Third-Party API editor (third-party-api-editor) for settingParameterId. " +
            "Use when Import CREATE cannot live-capture sample and the user chose to manually fix the existing API. " +
            "After opened=true: STOP this turn until the user Saves; then api_cfg_capture_sample → import_cfg_create_from_api.")]
        public async Task<string> OpenApiEditor(
            AgentToolContext context = null,
            [AgentParam("API Operation SettingParameterId.", isRequired: true)] int? settingParameterId = null)
        {
            var id = settingParameterId ?? 0;
            if (id <= 0)
                return ApiIntegrationConfigBL.Fail("settingParameterId is required.");

            var callbacks = AgentHitlBridge.Resolve(context?.ChatSessionKey);
            if (callbacks?.OnHostTool == null)
            {
                return ApiIntegrationConfigBL.Ok(new
                {
                    opened = false,
                    settingParameterId = id,
                    note = "No host chat — tell the user to open Third-Party API editor for id=" + id + "."
                });
            }

            try
            {
                var result = await callbacks.OnHostTool(new FormHostToolEvent
                {
                    RequestId = Guid.NewGuid().ToString("N"),
                    ToolName = "api_cfg_open",
                    ArgsJson = JsonConvert.SerializeObject(new { settingParameterId = id })
                }).ConfigureAwait(false);
                AgentHitlBridge.RequestEndTurn(context?.ChatSessionKey);
                return string.IsNullOrWhiteSpace(result)
                    ? ApiIntegrationConfigBL.Ok(new { opened = true, settingParameterId = id })
                    : result;
            }
            catch (Exception ex)
            {
                return ApiIntegrationConfigBL.Fail(ex.Message);
            }
        }

        [AgentTool("request_api_mgmt_reload",
            "ONLY when HostContext.surface=api-management (API MANAGEMENT Configurator dock). " +
            "After durable API writes, signal the host Reload prompt. " +
            "If not in that dock (New Chat / no surface), do NOT call — or call is a soft no-op success.")]
        public async Task<string> RequestApiMgmtReload(AgentToolContext context = null)
        {
            // Soft no-op outside API MANAGEMENT dock (New Chat has no OnHostTool / wrong host).
            string surface = ReadHostString(context, "surface", "Surface");
            bool looksLikeApiDock = string.Equals(surface, "api-management", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ReadHostString(context, "mode", "Mode"), "api-configurator", StringComparison.OrdinalIgnoreCase);

            var callbacks = AgentHitlBridge.Resolve(context?.ChatSessionKey);
            if (callbacks?.OnHostTool == null || !looksLikeApiDock)
            {
                return ApiIntegrationConfigBL.Ok(new
                {
                    skipped = true,
                    reloadRequested = false,
                    message = "Reload skipped — open the API MANAGEMENT Configurator dock (HostContext.surface=api-management) if the list must refresh."
                });
            }

            var result = await AskHost(context, "request_api_mgmt_reload", new { }).ConfigureAwait(false);
            // Host stub may return "open transaction form" when dock handler missing — treat as soft skip.
            if (!string.IsNullOrWhiteSpace(result)
                && result.IndexOf("only runs inside", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return ApiIntegrationConfigBL.Ok(new
                {
                    skipped = true,
                    reloadRequested = false,
                    message = "Reload skipped — API MANAGEMENT dock host tool not wired for this chat."
                });
            }
            return result;
        }

        // ── helpers ────────────────────────────────────────────────────────────

        /// <summary>
        /// Tool arg → HostContext.serverRoot → AgentToolContext.AppBaseUrl (captured on request thread).
        /// Replaces bare http://localhost (no port) when a better root is available.
        /// </summary>
        static string ResolveCreateAppBaseUrl(AgentToolContext context, string appBaseUrlFromTool)
        {
            string fromHost = ReadHostString(context, "serverRoot", "ServerRoot", "appBaseUrl", "AppBaseUrl");
            string preferred = !string.IsNullOrWhiteSpace(fromHost)
                ? fromHost
                : (context?.AppBaseUrl ?? "");
            return AppIntergrationSettingBL.ResolveAppBaseUrl(appBaseUrlFromTool, preferred);
        }

        static async Task<string> AskHost(AgentToolContext context, string toolName, object args)
        {
            var callbacks = AgentHitlBridge.Resolve(context?.ChatSessionKey);
            if (callbacks?.OnHostTool == null)
                return ApiIntegrationConfigBL.Fail("This tool only runs inside an open API MANAGEMENT Configurator dock.");

            var evt = new FormHostToolEvent
            {
                RequestId = Guid.NewGuid().ToString("N"),
                ToolName = toolName,
                ArgsJson = JsonConvert.SerializeObject(args)
            };
            try
            {
                var result = await callbacks.OnHostTool(evt).ConfigureAwait(false);
                return string.IsNullOrWhiteSpace(result)
                    ? ApiIntegrationConfigBL.Fail("Empty host result.")
                    : result;
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        static IEnumerable<object> FilterApis(AppIntergrationSettingExDto p, string query, string urlContains = null)
        {
            if (p?.AppIntergrationSettingParameterList == null)
                yield break;
            var urlHint = (urlContains ?? "").Trim();
            foreach (var a in p.AppIntergrationSettingParameterList)
            {
                if (a == null) continue;
                if (!string.IsNullOrWhiteSpace(query))
                {
                    var q = query.Trim();
                    var blob = $"{a.ActionCode} {a.ActionDescription} {a.APIType} {a.HttpMethd}";
                    if (blob.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                }
                if (!string.IsNullOrWhiteSpace(urlHint))
                {
                    var url = ApiIntegrationConfigBL.ApiUrlOf(a) ?? "";
                    if (url.IndexOf(urlHint, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                }
                yield return ApiIntegrationConfigBL.SummarizeApiBrief(a);
            }
        }

        static int TryParseReuseId(string decision)
        {
            if (string.IsNullOrWhiteSpace(decision)) return 0;
            var t = decision.Trim();
            if (t.StartsWith("reuse_", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(t.Substring("reuse_".Length), out var id))
                return id;
            if (int.TryParse(t, out var bare)) return bare;
            return 0;
        }

        /// <summary>Platform ask: reuse existing API(s) vs create another with the same URL/ActionCode.</summary>
        static async Task<string> OfferReuseOrCreateApiAsync(
            AgentToolContext context,
            List<AppIntergrationSettingParameterExDto> existing,
            string apiUrl,
            string actionCode)
        {
            if (context == null || context.IsDeterministic || existing == null || existing.Count == 0)
                return null;
            var onAsk = AgentHitlBridge.Resolve(context.ChatSessionKey)?.OnAskUser;
            if (onAsk == null) return null;

            var lines = existing.Take(5).Select(a =>
                "• #" + a.Id + " " + (a.ActionCode ?? "")
                + " [" + (a.HttpMethd ?? "") + "] "
                + ApiIntegrationConfigBL.ApiUrlOf(a)).ToList();
            var prompt =
                "An API with this URL or ActionCode already exists.\n"
                + "URL: " + (apiUrl ?? "") + "\n"
                + "ActionCode: " + (actionCode ?? "") + "\n\n"
                + "Existing:\n" + string.Join("\n", lines)
                + "\n\nReuse an existing API, or create a new duplicate?";

            var options = new List<LookupItemDto>();
            foreach (var a in existing.Take(5))
            {
                var id = Convert.ToInt32(a.Id);
                var label = (a.ActionCode ?? ("API #" + id)).Trim();
                if (label.Length > 42) label = label.Substring(0, 39) + "…";
                options.Add(new LookupItemDto
                {
                    Id = "reuse_" + id,
                    Display = "Reuse existing #" + id + " — " + label
                });
            }
            options.Add(new LookupItemDto
            {
                Id = "create_new",
                Display = "Create new API anyway (duplicate URL/name)"
            });

            try
            {
                var response = await onAsk(new AgentAskUserEvent
                {
                    Prompt = prompt,
                    Mode = "single_choice",
                    Ui = "button_group",
                    Layout = "vertical",
                    ContextKey = "api_reuse_or_create",
                    Options = options
                }).ConfigureAwait(false);

                if (response?.SelectedIds != null)
                {
                    foreach (var sid in response.SelectedIds)
                    {
                        if (string.IsNullOrWhiteSpace(sid)) continue;
                        var t = sid.Trim();
                        if (t.Equals("create_new", StringComparison.OrdinalIgnoreCase)
                            || t.Equals("create", StringComparison.OrdinalIgnoreCase))
                            return "create_new";
                        if (t.StartsWith("reuse_", StringComparison.OrdinalIgnoreCase))
                            return t;
                        if (t.IndexOf("reuse", StringComparison.OrdinalIgnoreCase) >= 0
                            && existing.Count == 1)
                            return "reuse_" + Convert.ToInt32(existing[0].Id);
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

        static bool TryResolveProviderId(AgentToolContext context, int? clientId, out int id, out string error)
        {
            id = 0;
            error = null;
            var hostId = ReadHostInt(context, "providerId", "ProviderId");
            if (hostId.HasValue && hostId.Value > 0)
            {
                if (clientId.HasValue && clientId.Value > 0 && clientId.Value != hostId.Value)
                {
                    error = $"providerId {clientId} does not match HostContext providerId {hostId}.";
                    return false;
                }
                id = hostId.Value;
                return true;
            }
            if (clientId.HasValue && clientId.Value > 0)
            {
                id = clientId.Value;
                return true;
            }
            error = "providerId is required (or open a provider-scoped host).";
            return false;
        }

        static bool TryResolveDocId(AgentToolContext context, int? clientId, out int id, out string error)
        {
            id = 0;
            error = null;
            var hostId = ReadHostInt(context, "openApiDocId", "OpenApiDocId", "documentId", "DocumentId");
            if (hostId.HasValue && hostId.Value > 0)
            {
                if (clientId.HasValue && clientId.Value > 0 && clientId.Value != hostId.Value)
                {
                    error = $"documentId {clientId} does not match HostContext openApiDocId {hostId}.";
                    return false;
                }
                id = hostId.Value;
                return true;
            }
            if (clientId.HasValue && clientId.Value > 0)
            {
                id = clientId.Value;
                return true;
            }
            error = "documentId is required.";
            return false;
        }

        static bool TryResolveApiIds(
            AgentToolContext context,
            int? settingParameterId,
            string actionCode,
            out int? sid,
            out string code,
            out string error)
        {
            sid = settingParameterId;
            code = actionCode;
            error = null;

            var hostSid = ReadHostInt(context, "settingParameterId", "SettingParameterId");
            var hostCode = ReadHostString(context, "actionCode", "ActionCode");

            if (hostSid.HasValue && hostSid.Value > 0)
            {
                if (settingParameterId.HasValue && settingParameterId.Value > 0
                    && settingParameterId.Value != hostSid.Value)
                {
                    error = "settingParameterId does not match HostContext.";
                    return false;
                }
                sid = hostSid;
            }
            if (!string.IsNullOrWhiteSpace(hostCode))
            {
                if (!string.IsNullOrWhiteSpace(actionCode)
                    && !string.Equals(actionCode.Trim(), hostCode.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    error = "actionCode does not match HostContext.";
                    return false;
                }
                code = hostCode;
            }

            if ((!sid.HasValue || sid.Value <= 0) && string.IsNullOrWhiteSpace(code))
            {
                error = "Provide settingParameterId or actionCode.";
                return false;
            }
            return true;
        }

        static int? ReadHostInt(AgentToolContext context, params string[] keys)
        {
            var root = ReadHostRoot(context);
            if (root == null) return null;
            foreach (var k in keys)
            {
                var t = root[k];
                if (t == null || t.Type == JTokenType.Null) continue;
                if (t.Type == JTokenType.Integer) return t.Value<int>();
                if (int.TryParse(t.ToString(), out var v) && v > 0) return v;
            }
            return null;
        }

        static string ReadHostString(AgentToolContext context, params string[] keys)
        {
            var root = ReadHostRoot(context);
            if (root == null) return null;
            foreach (var k in keys)
            {
                var t = root[k];
                if (t == null || t.Type == JTokenType.Null) continue;
                var s = t.ToString();
                if (!string.IsNullOrWhiteSpace(s)) return s.Trim();
            }
            return null;
        }

        static JObject ReadHostRoot(AgentToolContext context)
        {
            var hostJson = FormHostContextStore.Get(context?.ChatSessionKey);
            if (string.IsNullOrWhiteSpace(hostJson)) return null;
            try { return JObject.Parse(hostJson); }
            catch { return null; }
        }
    }
}
