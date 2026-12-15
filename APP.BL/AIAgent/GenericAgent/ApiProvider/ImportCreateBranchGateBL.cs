using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using APP.Components.Dto;
using APP.Components.EntityDto;
using APP.Framework.Plugin;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent.ApiProvider
{
    /// <summary>
    /// IMPORT_BRANCH_MODE=create: block leftover Import Setting tooling; resolve by URL;
    /// auto live-capture sample; ask create-new vs open-API when fix fails.
    /// </summary>
    public static class ImportCreateBranchGateBL
    {
        static readonly Regex ModeCreate = new Regex(
            @"IMPORT_BRANCH_MODE\s*=\s*create\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex ModeModify = new Regex(
            @"IMPORT_BRANCH_MODE\s*=\s*modify\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex UrlHint = new Regex(
            @"API_URL_HINT\s*=\s*(\S+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Tools forbidden on CREATE until a NEW Import Setting is trusted in this chat.</summary>
        public static bool IsLeftoverImportTool(string toolName)
        {
            var n = (toolName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(n)) return false;
            return n.Equals("import_cfg_list_settings", StringComparison.OrdinalIgnoreCase)
                   || n.Equals("import_cfg_list_api_table_settings", StringComparison.OrdinalIgnoreCase)
                   || n.Equals("import_cfg_get_setting", StringComparison.OrdinalIgnoreCase)
                   || n.Equals("import_cfg_get_api_table_setting", StringComparison.OrdinalIgnoreCase)
                   || n.Equals("import_cfg_inspect_staging_tables", StringComparison.OrdinalIgnoreCase)
                   || n.Equals("import_cfg_list_staging_tables", StringComparison.OrdinalIgnoreCase)
                   || n.Equals("import_cfg_get_mapping_summary", StringComparison.OrdinalIgnoreCase)
                   || n.Equals("import_cfg_ensure_tables", StringComparison.OrdinalIgnoreCase)
                   || n.Equals("import_cfg_apply_mapping_patch", StringComparison.OrdinalIgnoreCase)
                   || n.Equals("import_cfg_test_import", StringComparison.OrdinalIgnoreCase)
                   || n.Equals("import_cfg_drop_staging_tables", StringComparison.OrdinalIgnoreCase)
                   || n.Equals("import_cfg_reset_from_sample", StringComparison.OrdinalIgnoreCase)
                   || n.Equals("import_cfg_update_sample", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsImportCreateMode(AgentToolContext context)
        {
            if (context == null) return false;
            var skill = (context.SkillKey ?? "").Trim();
            if (!string.Equals(skill, AgentPlanBL.ImportSkillKey, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(skill, ImportConfigConstants.SkillKey, StringComparison.OrdinalIgnoreCase))
                return false;

            var text = LoadEarlyHandoffText(context);
            if (string.IsNullOrWhiteSpace(text)) return false;
            if (ModeModify.IsMatch(text) && !ModeCreate.IsMatch(text)) return false;
            return ModeCreate.IsMatch(text)
                   || text.IndexOf("mode=create", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static List<string> GetApiUrlHints(AgentToolContext context)
        {
            var list = new List<string>();
            var text = LoadEarlyHandoffText(context);
            if (string.IsNullOrWhiteSpace(text)) return list;
            foreach (Match m in UrlHint.Matches(text))
            {
                if (!m.Success || m.Groups.Count < 2) continue;
                var u = m.Groups[1].Value.Trim().TrimEnd(')', ']', ',', ';', '.', '"', '\'');
                if (u.Length < 8) continue;
                if (list.Any(x => string.Equals(x, u, StringComparison.OrdinalIgnoreCase))) continue;
                list.Add(u);
                if (list.Count >= 4) break;
            }
            if (list.Count == 0)
            {
                foreach (Match m in Regex.Matches(text, @"https?://[^\s""'<>]+", RegexOptions.IgnoreCase))
                {
                    if (!m.Success) continue;
                    var u = m.Value.Trim().TrimEnd(')', ']', ',', ';', '.', '"', '\'');
                    if (u.Length < 12) continue;
                    if (list.Any(x => string.Equals(x, u, StringComparison.OrdinalIgnoreCase))) continue;
                    list.Add(u);
                    if (list.Count >= 4) break;
                }
            }
            return list;
        }

        /// <summary>
        /// Null = allow. Otherwise refuse JSON for leftover Import Setting tools on CREATE.
        /// After create, only the trusted NEW settingParameterId may use get/ensure/mapping tools.
        /// </summary>
        public static string TryRefuseLeftoverImportTool(
            AgentToolContext context,
            string toolName,
            int? settingParameterId = null)
        {
            if (!IsImportCreateMode(context)) return null;
            if (!IsLeftoverImportTool(toolName)) return null;

            // list_* always blocked on CREATE (forces URL resolve path).
            if (toolName.IndexOf("list_", StringComparison.OrdinalIgnoreCase) >= 0)
                return RefuseLeftover(context, toolName);

            var sid = settingParameterId ?? 0;
            if (sid > 0 && WorkflowFillReuseGateBL.IsTrustedImportSetting(context, sid))
                return null;

            return RefuseLeftover(context, toolName);
        }

        static string RefuseLeftover(AgentToolContext context, string toolName)
        {
            var hints = GetApiUrlHints(context);
            var hint = hints.Count > 0 ? hints[0] : "<API_URL_HINT from handoff / user URL>";
            return ApiIntegrationConfigBL.FailCreateFromApiContinue(
                "REFUSED on IMPORT_BRANCH_MODE=create: " + toolName + " against leftover Import Settings is blocked.",
                "REQUIRED NOW: import_cfg_resolve_api_for_create(apiUrl=" + hint + ") "
                + "→ (auto) live capture sample if needed → import_cfg_create_from_api. "
                + "✗ FORBIDDEN: list/get/ensure old Import Settings.");
        }

        static bool WasAnyImportCreatedInSession(AgentToolContext context)
        {
            if (context == null || string.IsNullOrWhiteSpace(context.ChatSessionKey)) return false;
            var userId = context.UserId;
            var dsId = context.DataSourceId;
            var skill = (context.SkillKey ?? "").Trim();
            if (userId <= 0 || string.IsNullOrWhiteSpace(skill)) return false;
            try
            {
                var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                    context.ChatSessionKey.Trim(), skill, userId, dsId);
                var messages = detail?.Messages;
                if (messages == null) return false;
                for (var i = messages.Count - 1; i >= 0; i--)
                {
                    var steps = messages[i]?["toolSteps"] as JArray ?? messages[i]?["ToolSteps"] as JArray;
                    if (steps == null) continue;
                    foreach (var s in steps.OfType<JObject>().Reverse())
                    {
                        var tool = (s.Value<string>("toolName") ?? s.Value<string>("ToolName") ?? "").Trim();
                        if (!tool.Equals("import_cfg_create_from_api", StringComparison.OrdinalIgnoreCase)
                            && !tool.Equals("import_cfg_create_from_json_file", StringComparison.OrdinalIgnoreCase))
                            continue;
                        var successTok = s["isSuccess"] ?? s["IsSuccess"];
                        if (successTok != null && successTok.Type == JTokenType.Boolean && !successTok.Value<bool>())
                            continue;
                        var raw = (s.Value<string>("result") ?? s.Value<string>("Result") ?? "").Trim();
                        if (string.IsNullOrWhiteSpace(raw)) continue;
                        try
                        {
                            var jo = JObject.Parse(raw);
                            if (jo.Value<bool?>("ok") == false) continue;
                            if ((jo.Value<int?>("settingParameterId") ?? 0) > 0) return true;
                        }
                        catch { /* ignore */ }
                    }
                }
            }
            catch { /* ignore */ }
            return false;
        }

        static string LoadEarlyHandoffText(AgentToolContext context)
        {
            if (context == null || string.IsNullOrWhiteSpace(context.ChatSessionKey)) return "";
            var userId = context.UserId;
            var dsId = context.DataSourceId;
            var skill = (context.SkillKey ?? "").Trim();
            if (userId <= 0 || string.IsNullOrWhiteSpace(skill)) return "";
            try
            {
                var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                    context.ChatSessionKey.Trim(), skill, userId, dsId);
                var messages = detail?.Messages;
                if (messages == null || messages.Count == 0) return "";
                var sb = new System.Text.StringBuilder();
                var n = Math.Min(messages.Count, 6);
                for (var i = 0; i < n; i++)
                {
                    var m = messages[i];
                    if (m == null) continue;
                    var role = (m.Value<string>("role") ?? "").Trim();
                    if (!string.Equals(role, "user", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(role, "assistant", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var c = (m.Value<string>("content") ?? "").Trim();
                    if (c.Length == 0) continue;
                    sb.AppendLine(c.Length > 4000 ? c.Substring(0, 4000) : c);
                }
                return sb.ToString();
            }
            catch
            {
                return "";
            }
        }

        /// <summary>
        /// When URL resolve / live capture cannot produce a usable ApiOperation — ask user.
        /// </summary>
        public static async Task<string> OfferCreateNewOrOpenApiAsync(
            AgentToolContext context,
            string apiUrl,
            int? brokenApiOperationId,
            string failureReason)
        {
            var onAsk = AgentHitlBridge.Resolve(context?.ChatSessionKey)?.OnAskUser;
            var url = (apiUrl ?? "").Trim();
            var brokenId = brokenApiOperationId ?? 0;

            if (onAsk == null)
            {
                return ApiIntegrationConfigBL.FailCreateFromApiContinue(
                    failureReason ?? "Could not prepare ApiOperation sample.",
                    "REQUIRED: ask_user Create new API vs Open existing API (host ask_user unavailable). "
                    + "Or api_cfg_upsert_api(apiUrl=" + url + ") then capture_sample → create_from_api.");
            }

            var options = new List<LookupItemDto>
            {
                new LookupItemDto
                {
                    Id = "create_new_api",
                    Display = "Create a new API for this URL"
                }
            };
            if (brokenId > 0)
            {
                options.Add(new LookupItemDto
                {
                    Id = "open_existing_api",
                    Display = "Open existing API #" + brokenId + " so I can fix it"
                });
            }
            options.Add(new LookupItemDto
            {
                Id = "cancel",
                Display = "Cancel — stay here"
            });

            AgentAskUserResponse resp;
            try
            {
                resp = await onAsk(new AgentAskUserEvent
                {
                    Prompt =
                        "Could not get a working API sample for Import Setting CREATE.\n\n"
                        + (string.IsNullOrWhiteSpace(url) ? "" : "URL: " + url + "\n")
                        + (brokenId > 0 ? "Tried API #" + brokenId + ".\n" : "")
                        + (string.IsNullOrWhiteSpace(failureReason) ? "" : "Reason: " + failureReason + "\n\n")
                        + "Create a new API for this URL, or open the existing API so you can fix it?",
                    Mode = "single_choice",
                    Ui = "button_group",
                    ContextKey = "import_create_api_fix_or_new",
                    Options = options
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return ApiIntegrationConfigBL.Fail(
                    "ask_user for Create new API vs Open existing failed: " + ex.Message);
            }

            var pick = "";
            if (resp?.SelectedIds != null && resp.SelectedIds.Count > 0)
                pick = (resp.SelectedIds[0] ?? "").Trim();
            else if (resp?.Answers != null && resp.Answers.Count > 0)
                pick = (resp.Answers.Values.FirstOrDefault() ?? "").Trim();

            if (string.Equals(pick, "create_new_api", StringComparison.OrdinalIgnoreCase)
                || string.Equals(pick, "create", StringComparison.OrdinalIgnoreCase))
            {
                return ApiIntegrationConfigBL.Ok(new
                {
                    ok = true,
                    userChose = "create_new_api",
                    apiUrl = url,
                    next = "REQUIRED NOW: api_cfg_upsert_api with apiConfig.apiUrl="
                           + (string.IsNullOrWhiteSpace(url) ? "<handoff URL>" : url)
                           + " (and headers/method from handoff). Then api_cfg_capture_sample(confirmed=true) "
                           + "→ import_cfg_create_from_api(confirmed=true)."
                });
            }

            if (string.Equals(pick, "open_existing_api", StringComparison.OrdinalIgnoreCase)
                || string.Equals(pick, "open", StringComparison.OrdinalIgnoreCase))
            {
                if (brokenId <= 0)
                {
                    return ApiIntegrationConfigBL.Ok(new
                    {
                        ok = true,
                        userChose = "open_existing_api",
                        next = "No API id to open. Use create_new_api path: api_cfg_upsert_api for the URL."
                    });
                }

                // Open Third-Party API editor for the user immediately (do not wait for another tool call).
                var callbacks = AgentHitlBridge.Resolve(context?.ChatSessionKey);
                if (callbacks?.OnHostTool != null)
                {
                    try
                    {
                        var hostRaw = await callbacks.OnHostTool(new FormHostToolEvent
                        {
                            RequestId = Guid.NewGuid().ToString("N"),
                            ToolName = "api_cfg_open",
                            ArgsJson = JsonConvert.SerializeObject(new { settingParameterId = brokenId })
                        }).ConfigureAwait(false);
                        AgentHitlBridge.RequestEndTurn(context?.ChatSessionKey);
                        return ApiIntegrationConfigBL.Ok(new
                        {
                            ok = true,
                            userChose = "open_existing_api",
                            opened = true,
                            apiOperationId = brokenId,
                            hostResult = hostRaw,
                            next = "API editor opened for #" + brokenId
                                   + ". STOP this turn — wait for the user to fix & Save, then "
                                   + "api_cfg_capture_sample(confirmed=true) → import_cfg_create_from_api."
                        });
                    }
                    catch (Exception ex)
                    {
                        return ApiIntegrationConfigBL.Ok(new
                        {
                            ok = true,
                            userChose = "open_existing_api",
                            opened = false,
                            apiOperationId = brokenId,
                            next = "Host open failed (" + ex.Message + "). REQUIRED NOW: api_cfg_open(settingParameterId="
                                   + brokenId + ")."
                        });
                    }
                }

                return ApiIntegrationConfigBL.Ok(new
                {
                    ok = true,
                    userChose = "open_existing_api",
                    apiOperationId = brokenId,
                    next = "REQUIRED NOW: api_cfg_open(settingParameterId=" + brokenId
                           + ") to open the API editor. STOP until user fixes & Saves; "
                           + "then api_cfg_capture_sample(confirmed=true) → import_cfg_create_from_api."
                });
            }

            return ApiIntegrationConfigBL.Ok(new
            {
                ok = true,
                userChose = "cancel",
                next = "User cancelled. Wait for their next instruction."
            });
        }
    }
}
