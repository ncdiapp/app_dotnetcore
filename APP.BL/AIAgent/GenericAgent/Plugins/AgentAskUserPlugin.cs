using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using App.BL.AIAgent.GenericAgent.ApiProvider;
using App.BL.AIAgent.GenericAgent.Documents;
using APP.Components.Dto;
using APP.Components.EntityDto;
using APP.Framework.Plugin;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent.Plugins
{
    /// <summary>
    /// ask_user — structured HITL question gate for Interactive GenericAgent runs.
    ///
    /// Reads <see cref="GenericAgentCallbacks.OnAskUser"/> via <see cref="AgentHitlBridge"/>
    /// (set by SharedAgentEngine). Waits until the UI POSTs ConfirmAskUser.
    /// Deterministic mode returns an error JSON (no blocking).
    /// </summary>
    public class AgentAskUserPlugin
    {
        // Managed Agent: description/params also in AppAgentLibraryTool; attribute documents the BuiltIn contract.
        [AgentTool("ask_user",
            "Ask the user a question and wait. mode=text|single_choice|multi_choice. "
            + "Choices require optionsJson [{id,display}] and optional ui=button_group|radio|dropdown. Do not list choices only in prompt text.")]
        public async Task<string> AskUser(
            [AgentParam("Question shown to the user", isRequired: true)] string prompt,
            AgentToolContext context,
            [AgentParam("text | single_choice | multi_choice")] string mode = "text",
            [AgentParam("JSON array of {name,label,required?,type?,options?} — type=text|select|radio.")] string fieldsJson = null,
            [AgentParam("REQUIRED for single_choice/multi_choice: JSON array [{id,display}].")] string optionsJson = null,
            [AgentParam("Optional shared-context key to merge answers into.")] string contextKey = null,
            [AgentParam("single_choice UI: button_group | radio | dropdown.")] string ui = "radio",
            [AgentParam("button_group layout: vertical (default) | horizontal")] string layout = "vertical")
        {
            if (context != null && context.IsDeterministic)
            {
                return JsonConvert.SerializeObject(new
                {
                    ok = false,
                    error = "ask_user is not available in Deterministic mode. Collect required inputs before calling the agent, or use Interactive ExecutionMode."
                });
            }

            if (string.IsNullOrWhiteSpace(prompt))
            {
                return JsonConvert.SerializeObject(new { ok = false, error = "prompt is required." });
            }

            var promptError = ValidateAskUserPrompt(prompt, context?.SkillKey, optionsJson, contextKey, context);
            if (promptError != null)
            {
                return JsonConvert.SerializeObject(new { ok = false, error = promptError });
            }

            // A plain choice only returns text to the model; it cannot open a specialist.
            // Emit the existing actionable card, whose Hand off button creates the target
            // session and navigates to it. All normal specialist/shell gates still apply.
            var handoff = await SpecialistHandoffChoiceBL.TryRouteAsync(prompt, mode, optionsJson, fieldsJson,
                contextKey, context, (target, reason, goal, caller) =>
                    SpecialistHandoffPlugin.ProposeSpecialistHandoff(target, reason, seedGoal: goal, context: caller))
                .ConfigureAwait(false);
            if (handoff != null) return handoff;

            if (context?.UserId > 0 && !string.IsNullOrWhiteSpace(context.ChatSessionKey)
                && (string.Equals(context.SkillKey, AgentPlanBL.WorkflowSkillKey, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(context.SkillKey, AgentPlanBL.ImportSkillKey, StringComparison.OrdinalIgnoreCase)
                    || ApiProviderConfigConstants.IsApiProviderConfigKey(context.SkillKey)))
            {
                var saved = AppGenericAgentSessionBL.LoadBySessionKey(context.ChatSessionKey, context.SkillKey,
                    context.UserId, context.DataSourceId);
                var suppliedInputError = AgentConversationContextBL.RefuseRepeatedApiInputs(saved?.Messages, fieldsJson, optionsJson);
                if (suppliedInputError != null)
                    return JsonConvert.SerializeObject(new { ok = false, error = suppliedInputError });
            }

            var normalizedMode = string.IsNullOrWhiteSpace(mode) ? "text" : mode.Trim().ToLowerInvariant();
            if (normalizedMode != "text" && normalizedMode != "single_choice" && normalizedMode != "multi_choice")
                normalizedMode = "text";

            var options = ParseOptions(optionsJson);
            if (options.Count == 0)
                options = TryParseOptionsFromPrompt(prompt);

            // ask_user Prompt is often cleaned to "Please select…" — also read Skill SystemPrompt
            // for phrases like: let user choose from ddl / radio buttons / button group.
            var skillUiHint = InferChoiceUiFromSkillPrompt(TryLoadSkillSystemPrompt(context));
            var promptUiHint = InferChoiceUiFromPrompt(prompt);
            var inferredUi = promptUiHint ?? skillUiHint;

            // Model often uses mode=text + free text when SystemPrompt says "choose from ddl …".
            // Coerce to single_choice + dropdown when prompt lists choices.
            if (options.Count >= 2
                && normalizedMode == "text"
                && (inferredUi != null || PromptLooksLikeChoiceList(prompt)))
            {
                normalizedMode = "single_choice";
                if (string.IsNullOrWhiteSpace(ui))
                    ui = inferredUi ?? "dropdown";
            }

            var normalizedUi = ResolveChoiceUi(prompt, ui, normalizedMode, skillUiHint);

            var normalizedLayout = string.IsNullOrWhiteSpace(layout) ? "vertical" : layout.Trim().ToLowerInvariant();
            if (normalizedLayout != "vertical" && normalizedLayout != "horizontal")
                normalizedLayout = "vertical";

            // Choice UIs only apply to single_choice / multi_choice.
            if (normalizedMode == "text")
                normalizedUi = "radio";
            else if (normalizedMode == "multi_choice" && normalizedUi == "button_group")
                normalizedUi = "radio";
            else if (normalizedMode == "multi_choice" && normalizedUi == "dropdown")
                normalizedUi = "radio";

            if ((normalizedMode == "single_choice" || normalizedMode == "multi_choice") && options.Count == 0)
            {
                return JsonConvert.SerializeObject(new
                {
                    ok = false,
                    error = "mode=" + normalizedMode
                        + " requires non-empty optionsJson as [{id,display}]. "
                        + "Do not put numbered choices in prompt text — retry ask_user with optionsJson "
                        + "(ui=button_group | radio | dropdown)."
                });
            }

            var askEvent = new AgentAskUserEvent
            {
                Prompt = SanitizeAskUserPrompt(prompt),
                Mode = normalizedMode,
                Ui = normalizedUi,
                Layout = normalizedLayout,
                Fields = ParseFields(fieldsJson),
                Options = options,
                ContextKey = string.IsNullOrWhiteSpace(contextKey) ? null : contextKey.Trim()
            };

            var onAsk = AgentHitlBridge.Resolve(context?.ChatSessionKey)?.OnAskUser;
            if (onAsk == null)
            {
                return JsonConvert.SerializeObject(new
                {
                    ok = false,
                    error = "ask_user callback is not wired. Use GenericAgent Interactive chat (SSE) so the UI can answer."
                });
            }

            AgentAskUserResponse response;
            try
            {
                response = await onAsk(askEvent).ConfigureAwait(false)
                    ?? new AgentAskUserResponse { Cancelled = true };
            }
            catch (Exception ex)
            {
                return JsonConvert.SerializeObject(new
                {
                    ok = false,
                    cancelled = true,
                    error = "ask_user callback error: " + ex.Message
                });
            }

            if (!response.Cancelled
                && !string.IsNullOrWhiteSpace(askEvent.ContextKey)
                && context != null
                && HasAnswers(response))
            {
                try
                {
                    MergeAnswersToSharedContext(context, askEvent.ContextKey, response);
                }
                catch (Exception ex)
                {
                    NLog.LogManager.GetCurrentClassLogger().Warn(ex,
                        "ask_user contextKey merge failed for key={0}", askEvent.ContextKey);
                }
            }

            var kpiDashConfirmed = false;
            var fetchDisplayOnly = false;
            if (!response.Cancelled
                && context != null
                && IsKpiDashboardConfirmKey(askEvent.ContextKey))
            {
                if (AgentUiPathConfirmBL.LooksLikeKpiDashboardChoice(response.SelectedIds, response.FreeText))
                {
                    AgentUiPathConfirmBL.MarkKpiDashboard(context.ChatSessionKey);
                    kpiDashConfirmed = true;
                }
                else if (AgentUiPathConfirmBL.LooksLikeFetchDisplayChoice(response.SelectedIds, response.FreeText))
                {
                    AgentUiPathConfirmBL.MarkFetchDisplay(context.ChatSessionKey);
                    fetchDisplayOnly = true;
                }
            }

            var rowLimitConfirmed = false;
            string rowLimitChoice = null;
            if (!response.Cancelled
                && context != null
                && AgentRowLimitConfirmBL.IsRowLimitConfirmKey(askEvent.ContextKey)
                && AgentRowLimitConfirmBL.LooksLikeChoice(response.SelectedIds, response.FreeText, out var rowOpt))
            {
                AgentRowLimitConfirmBL.Mark(context.ChatSessionKey, rowOpt);
                rowLimitConfirmed = true;
                rowLimitChoice = rowOpt;
            }

            return JsonConvert.SerializeObject(new
            {
                ok = !response.Cancelled,
                cancelled = response.Cancelled,
                answers = response.Answers ?? new Dictionary<string, string>(),
                selectedIds = response.SelectedIds ?? new List<string>(),
                freeText = response.FreeText ?? "",
                kpi_dashboard_confirmed = kpiDashConfirmed,
                fetch_display_only = fetchDisplayOnly,
                row_limit_confirmed = rowLimitConfirmed,
                row_limit_choice = rowLimitChoice
            });
        }

        private static bool IsKpiDashboardConfirmKey(string contextKey)
        {
            if (string.IsNullOrWhiteSpace(contextKey)) return false;
            var k = contextKey.Trim();
            return k.Equals(AgentUiPathConfirmBL.ContextKey, StringComparison.OrdinalIgnoreCase)
                   || k.IndexOf("kpi_dashboard", StringComparison.OrdinalIgnoreCase) >= 0
                   || k.IndexOf("confirm_kpi", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// ROOT sometimes titles a successful Phase A as "Cancelled" and pastes child JSON.
        /// Reject that so the model retries the real checklist (A/B1/B2/C).
        /// Also refuses a second "Approve plan" ask_user after platform Steps UI already approved.
        /// </summary>
        private static string ValidateAskUserPrompt(
            string prompt,
            string skillKey = null,
            string optionsJson = null,
            string contextKey = null,
            AgentToolContext context = null)
        {
            var trimmed = SanitizeAskUserPrompt(prompt);
            if (string.IsNullOrWhiteSpace(trimmed))
                return null;

            var chatSessionKey = context?.ChatSessionKey;
            var nl = trimmed.IndexOfAny(new[] { '\r', '\n' });
            var firstLine = nl < 0 ? trimmed : trimmed.Substring(0, nl);

            // Platform Steps UI already approved → refuse duplicate plan / Style 1|2 / Path A|B route cards.
            if (AgentPlanBL.SessionHasApprovedWorkflowAgentPlan(
                    chatSessionKey, context?.SkillKey, context?.UserId ?? 0, context?.DataSourceId ?? 0)
                && (LooksLikeAgentPlanReapproveAsk(trimmed, optionsJson, contextKey)
                    || LooksLikePostApproveImportArchitectureAsk(trimmed, optionsJson)))
            {
                return "PLAN_ALREADY_APPROVED: the user already approved the platform Agent Plan Steps UI "
                    + "(list→loop→detail / live import). "
                    + "✗ FORBIDDEN ask_user again: Style 1 vs Style 2, Path A vs Path B, Bulk Table vs Call-API-on-Form, "
                    + "or Approve Plan / Proposed Path B checklists. "
                    + "IMMEDIATELY continue Current Step with tools: "
                    + "api_cfg_upsert_* → api_cfg_capture_sample (REQUIRED live GET) → import_cfg_create_from_api "
                    + "→ workflow_plan_configuration (list Type 71 → Iteration → detail Type 71 with param→-1) → apply. "
                    + "Do not re-ask architecture — the Steps plan already chose the route.";
            }

            if (firstLine.IndexOf("Phase A Cancelled", StringComparison.OrdinalIgnoreCase) >= 0
                || firstLine.IndexOf("Phase A Canceled", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "Invalid ask_user title. A child Phase A JSON with ok=true is success — empty files/executionPlan is correct. "
                    + "Retry ask_user with first line [massupdate] Phase A checklist (or [search] / [import-dw] Phase A checklist). "
                    + "MassUpdate fieldsJson: recommendedOption select A|B1|B2|C plus proceed approve|revise|cancel. "
                    + "Do not paste child JSON into Prompt. If the user actually cancelled, use [Menu] Repeatable imports.";
            }

            // MassUpdate / import-dw ROOT false "Cancelled" phrasing — not Import Setting mapping gates.
            if (!IsImportConfiguratorSkill(skillKey)
                && !LooksLikeImportMappingGateOptions(optionsJson)
                && (trimmed.IndexOf("How would you like to proceed", StringComparison.OrdinalIgnoreCase) >= 0
                    || trimmed.IndexOf("setup was cancelled", StringComparison.OrdinalIgnoreCase) >= 0
                    || trimmed.IndexOf("setup was canceled", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return "Invalid ask_user Prompt. Do not write 'setup was cancelled' or 'How would you like to proceed'. "
                    + "After Phase A ok=true use [massupdate] Phase A checklist with recommendedOption A|B1|B2|C. "
                    + "If the user cancelled, use [Menu] Repeatable imports with optionsJson buttons.";
            }

            // Import Setting Configurator: never collect sample JSON / file path via ask_user — open the picker.
            if (IsImportConfiguratorSkill(skillKey)
                && LooksLikeImportSampleOrPathAsk(trimmed, optionsJson))
            {
                return "Do not ask_user for JSON sample text, paste, or a file path. "
                    + "Call import_cfg_pick_json_sample() with no suggestedPath to open the File Management picker now "
                    + "(Upload or Select from File MGT), then import_cfg_create_from_json_file(fileId). "
                    + "Stay on Import Setting Agent — do NOT hand off to App Builder for JSON→table import. "
                    + "Do not list existing Import Settings as ask_user options.";
            }

            // Import CREATE: use discovered ApiOperation — do not ask rebuild vs use.
            if (IsImportConfiguratorSkill(skillKey)
                && LooksLikeImportRebuildVsUseApiAsk(trimmed, optionsJson))
            {
                return "Do not ask_user rebuild/recreate API vs use the discovered ApiOperation. "
                    + "USE the live ApiOperation you found. "
                    + "If create_from_api needs a sample: api_cfg_capture_sample(confirmed=true) then "
                    + "import_cfg_create_from_api(confirmed=true). "
                    + "Reuse-vs-Create API is Workflow/API Provider work when upserting — not this Import leaf.";
            }

            // Auto-suggest / chat-only: after GATE, mapping auto-applies — refuse plan / Open-UI second ask.
            if (IsImportConfiguratorSkill(skillKey)
                && !ImportSettingConfigBL.IsImportSettingEditorHost(FormHostContextStore.Get(chatSessionKey))
                && LooksLikeRedundantAutoSuggestPlanAsk(optionsJson, trimmed))
            {
                return "Do not ask_user again after Auto-suggest. "
                    + "Call import_cfg_propose_mapping(settingParameterId) — platform AUTO-APPLIES the recommended mapping. "
                    + "Then ensure_tables → test_import. No plan_full / Open Editor / configure-myself ask.";
            }

            // Preview Tables popup only works with left Import Setting editor — refuse in chat-only.
            if (IsImportConfiguratorSkill(skillKey)
                && !ImportSettingConfigBL.IsImportSettingEditorHost(FormHostContextStore.Get(chatSessionKey))
                && LooksLikeOpenPreviewTablesAsk(trimmed, optionsJson))
            {
                return "Do not ask_user Open Preview Tables — Import Setting editor is not open "
                    + "(user chose Auto-suggest / stay in chat). Preview will not show. "
                    + "Tell the user import succeeded, then propose_specialist_handoff(returnToCaller=true) "
                    + "with settingParameterId + staging tables.";
            }

            // Open Editor vs Auto-suggest GATE is REQUIRED after create_from_json_file — allowed here
            // (excluded from Phase A "How would you like to proceed" ban via LooksLikeImportMappingGateOptions).

            return null;
        }

        /// <summary>Open Preview Tables ask — useless without Import Setting editor host.</summary>
        internal static bool LooksLikeOpenPreviewTablesAsk(string prompt, string optionsJson)
        {
            var hay = ((optionsJson ?? "") + "\n" + (prompt ?? "")).ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(hay)) return false;
            return ContainsAny(hay,
                "preview tables",
                "open preview",
                "open_preview",
                "yes — open preview",
                "yes - open preview",
                "request_import_preview_tables");
        }

        /// <summary>
        /// Style 1 vs 2 / Path A vs B architecture re-ask after Steps Approve (WORKFLOW7 failure mode).
        /// </summary>
        internal static bool LooksLikePostApproveImportArchitectureAsk(string prompt, string optionsJson)
        {
            var hay = ((optionsJson ?? "") + "\n" + (prompt ?? "")).ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(hay)) return false;
            if (ContainsAny(hay,
                    "import_filepath", "filepath", "file path", "ftp",
                    "preview tables", "existingtableaction", "drop & recreate",
                    "open_editor", "auto_suggest", "visual mapping"))
                return false;

            var styleOrPath = ContainsAny(hay,
                "style 1", "style 2", "style1", "style2",
                "path a", "path b", "path c",
                "bulk table import", "call api on", "business forms",
                "recommended architecture", "import approach",
                "stage list", "staging import", "form-based",
                "which style", "which path", "choose style", "choose path");
            if (!styleOrPath) return false;
            // Single-API dump vs list-loop is also an architecture fork after Steps already chose list→loop.
            return ContainsAny(hay,
                "style", "path a", "path b", "bulk", "form", "architecture",
                "option 1", "option 2", "1)", "2)", "recommended");
        }

        /// <summary>
        /// Detects a second "approve the import/workflow plan" ask_user after Steps UI consent.
        /// Must not match FilePath / Preview Tables / Drop|Modify|Leave / style-first gates.
        /// </summary>
        internal static bool LooksLikeAgentPlanReapproveAsk(string prompt, string optionsJson, string contextKey)
        {
            if (!string.IsNullOrWhiteSpace(contextKey))
            {
                var ck = contextKey.Trim();
                if (ck.Equals(AgentPlanBL.PlanContextKey, StringComparison.OrdinalIgnoreCase)
                    || ck.IndexOf("approve_agent_plan", StringComparison.OrdinalIgnoreCase) >= 0
                    || ck.IndexOf("confirm_agent_plan", StringComparison.OrdinalIgnoreCase) >= 0
                    || ck.Equals("approve_plan", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            var hay = ((optionsJson ?? "") + "\n" + (prompt ?? "")).ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(hay)) return false;

            // FilePath / preview / table sync — never treat as plan re-approve.
            if (ContainsAny(hay,
                    "import_filepath", "filepath", "file path", "ftp", "app file management",
                    "preview tables", "open preview", "existingtableaction", "drop & recreate",
                    "modify tables", "leave existing"))
                return false;

            var approveOpt = ContainsAny(hay,
                "\"id\":\"approve_plan\"",
                "\"id\": \"approve_plan\"",
                "approve_plan",
                "approve plan & start",
                "approve plan and start",
                "approve plan — start",
                "approve plan - start",
                "approve this plan",
                "approve_agent_plan");
            var planWording = ContainsAny(hay,
                "proposed", "automated import plan", "import approach", "path b",
                "style 2", "iteration loop", "list → loop", "list->loop",
                "would you like to approve this plan", "proceed with building");
            if (approveOpt && planWording) return true;
            if (approveOpt && ContainsAny(hay, "workflow", "import plan", "staging import")) return true;
            if (planWording && ContainsAny(hay, "approve this plan", "approve plan")) return true;
            return false;
        }

        /// <summary>
        /// Second ask after Auto-suggest GATE: plan_full vs configure-in-editor / Open UI — refuse in chat-only.
        /// First GATE (open_editor + auto_suggest only) remains allowed.
        /// </summary>
        private static bool LooksLikeRedundantAutoSuggestPlanAsk(string optionsJson, string prompt)
        {
            if (LooksLikeImportMappingGateOptions(optionsJson))
                return false; // first GATE still OK

            var hay = (optionsJson ?? "") + "\n" + (prompt ?? "");
            var hasPlan = ContainsAny(hay, "plan_full", "plan_core", "Plan 1", "Plan 2", "Full Normalized", "Core Entities");
            var hasUiFork = ContainsAny(hay,
                "configure myself in the editor",
                "Open Import Setting Editor",
                "open_editor",
                "visual mapping",
                "review/adjust",
                "开UI",
                "打开编辑");
            if (hasPlan && hasUiFork) return true;
            if (hasPlan && ContainsAny(hay, "manual", "I will configure")) return true;
            if (ContainsAny(hay, "follow suggestion", "按建议") && hasUiFork) return true;
            return false;
        }

        /// <summary>
        /// Open Import Setting Editor vs Auto-suggest mapping gate — must not hit the Phase A phrase ban.
        /// </summary>
        private static bool LooksLikeImportMappingGateOptions(string optionsJson)
        {
            if (string.IsNullOrWhiteSpace(optionsJson)) return false;
            var hay = optionsJson;
            var hasOpen = ContainsAny(hay, "open_editor", "Open Import Setting Editor", "visual mapping");
            var hasAuto = ContainsAny(hay, "auto_suggest", "Auto-suggest mapping", "stay in chat");
            return hasOpen && hasAuto;
        }

        private static bool IsImportConfiguratorSkill(string skillKey) =>
            !string.IsNullOrWhiteSpace(skillKey)
            && skillKey.Trim().Equals("app-import-configurator", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Detect ask_user prompts/options that try to collect a JSON sample or absolute path
        /// instead of calling import_cfg_pick_json_sample.
        /// </summary>
        private static bool LooksLikeImportSampleOrPathAsk(string prompt, string optionsJson)
        {
            if (ContainsAny(prompt,
                "JSON sample data",
                "provide the JSON sample",
                "provide the JSON",
                "paste the JSON",
                "paste JSON",
                "absolute local file path",
                "absolute file path",
                "local file path",
                "sample.json",
                "C:\\data\\",
                "e.g., C:\\",
                "e.g. C:\\"))
                return true;

            if (!string.IsNullOrWhiteSpace(optionsJson)
                && ContainsAny(optionsJson,
                    "absolute file path",
                    "absolute local file path",
                    "Use existing Import Setting",
                    "sample JSON file",
                    "Provide absolute"))
                return true;

            return false;
        }

        /// <summary>
        /// Import leaf asking rebuild/recreate API vs use discovered — wrong owner for that gate.
        /// </summary>
        private static bool LooksLikeImportRebuildVsUseApiAsk(string prompt, string optionsJson)
        {
            var hay = ((prompt ?? "") + "\n" + (optionsJson ?? "")).ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(hay)) return false;

            // Allowed: confirm create Import Setting from API (not rebuild API).
            if (ContainsAny(hay,
                    "create import setting",
                    "create apitableimportsetting",
                    "create api table import",
                    "open import setting editor",
                    "auto-suggest mapping",
                    "auto_suggest"))
                return false;

            var asksApiChoice = ContainsAny(hay,
                "recreate api", "rebuild api", "re-create api", "create new api",
                "reuse api", "use existing api", "use the api", "use discovered",
                "use the one i found", "existing apioperation", "existing api operation",
                "upsert api", "new api operation");
            if (!asksApiChoice) return false;

            return ContainsAny(hay, "api", "apioperation", "api operation", "provider");
        }

        /// <summary>
        /// Map ui aliases + infer from ask_user prompt text (ddl / dropdown / radio / button).
        /// </summary>
        private static bool PromptLooksLikeChoiceList(string prompt)
        {
            if (string.IsNullOrWhiteSpace(prompt)) return false;
            // At least two quoted tokens → treat as an option list.
            return System.Text.RegularExpressions.Regex.Matches(prompt, "\"([^\"]+)\"").Count >= 2;
        }

        /// <summary>
        /// Recover options when the model lists them in prompt text instead of optionsJson
        /// (e.g. choose from ddl "A1", "B2", "C3").
        /// </summary>
        private static List<LookupItemDto> TryParseOptionsFromPrompt(string prompt)
        {
            var list = new List<LookupItemDto>();
            if (string.IsNullOrWhiteSpace(prompt)) return list;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (System.Text.RegularExpressions.Match m in
                     System.Text.RegularExpressions.Regex.Matches(prompt, "\"([^\"]+)\""))
            {
                var raw = (m.Groups[1].Value ?? "").Trim().TrimEnd(',').Trim();
                if (string.IsNullOrWhiteSpace(raw)) continue;
                // Skip long narrative quotes
                if (raw.Length > 80) continue;
                if (!seen.Add(raw)) continue;

                // Prefer first token / letter as id when display is like "A1" or "A — Apple"
                var id = raw;
                var dash = raw.IndexOfAny(new[] { '—', '-' });
                if (dash > 0 && dash <= 8)
                    id = raw.Substring(0, dash).Trim();
                else if (raw.Length >= 2 && char.IsLetter(raw[0]) && char.IsDigit(raw[1]))
                    id = raw.Substring(0, 1); // A1 → A (matches user's "If user selects A")

                list.Add(new LookupItemDto { Id = id, Display = raw });
            }

            // Fallback: after ddl/dropdown keyword, split remaining tokens by comma
            if (list.Count < 2)
            {
                list.Clear();
                seen.Clear();
                var m = System.Text.RegularExpressions.Regex.Match(
                    prompt,
                    @"(?:ddl|drop[\s-]*down|dropdown|combobox|combo\s*box|option\s*lists?|radio\s*buttons?|button\s*groups?)\s*(.+)$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    foreach (var part in m.Groups[1].Value.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        var raw = part.Trim().Trim('"', '\'', '.', ' ');
                        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 80) continue;
                        if (!seen.Add(raw)) continue;
                        var id = raw.Length >= 1 && char.IsLetter(raw[0]) ? raw.Substring(0, 1) : raw;
                        list.Add(new LookupItemDto { Id = id, Display = raw });
                    }
                }
            }

            return list;
        }

        private static string ResolveChoiceUi(string prompt, string requestedUi, string normalizedMode, string skillUiHint = null)
        {
            var fromAlias = NormalizeUiAlias(requestedUi);
            var inferred = InferChoiceUiFromPrompt(prompt) ?? skillUiHint;

            // Skill/SystemPrompt "choose from ddl" (and ask_user prompt keywords) win over
            // omitted ui or model default button_group/radio.
            string chosen;
            if (inferred == "dropdown"
                && (string.IsNullOrWhiteSpace(fromAlias) || fromAlias == "radio" || fromAlias == "button_group"))
                chosen = "dropdown";
            else if (inferred == "radio"
                && (string.IsNullOrWhiteSpace(fromAlias) || fromAlias == "button_group"))
                chosen = "radio";
            else if (!string.IsNullOrWhiteSpace(fromAlias))
                chosen = fromAlias;
            else if (!string.IsNullOrWhiteSpace(inferred))
                chosen = inferred;
            else
                chosen = normalizedMode == "single_choice" ? "button_group" : "radio";

            if (chosen != "radio" && chosen != "button_group" && chosen != "dropdown")
                chosen = normalizedMode == "single_choice" ? "button_group" : "radio";
            return chosen;
        }

        /// <summary>
        /// Detect explicit "choose from ddl/radio/buttons" instructions in the agent SystemPrompt.
        /// Avoids scanning the whole PLM prompt for the word "dropdown" (too noisy).
        /// </summary>
        private static string InferChoiceUiFromSkillPrompt(string systemPrompt)
        {
            if (string.IsNullOrWhiteSpace(systemPrompt)) return null;
            if (System.Text.RegularExpressions.Regex.IsMatch(
                    systemPrompt,
                    @"choose\s+from\s+(ddl|drop[\s-]*downs?|dropdowns?|combobox|combo\s*box|option\s*lists?|select\s*lists?)",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                return "dropdown";
            if (System.Text.RegularExpressions.Regex.IsMatch(
                    systemPrompt,
                    @"choose\s+from\s+radio(\s*buttons?)?",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                return "radio";
            if (System.Text.RegularExpressions.Regex.IsMatch(
                    systemPrompt,
                    @"choose\s+from\s+(buttons?|button\s*groups?)",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                return "button_group";
            return null;
        }

        private static string TryLoadSkillSystemPrompt(AgentToolContext context)
        {
            try
            {
                if (context == null || string.IsNullOrWhiteSpace(context.SkillKey))
                    return null;
                var dto = context.DataSourceId > 0
                    ? App.BL.AIAgent.AiSkill.AppAgentSkillSetBL.GetByKey(context.SkillKey, context.DataSourceId)
                    : App.BL.AIAgent.AiSkill.AppAgentSkillSetBL.GetByKey(context.SkillKey);
                return dto?.SystemPrompt;
            }
            catch
            {
                return null;
            }
        }

        private static string NormalizeUiAlias(string ui)
        {
            if (string.IsNullOrWhiteSpace(ui)) return null;
            var u = ui.Trim().ToLowerInvariant().Replace('_', ' ').Replace('-', ' ');
            while (u.Contains("  ")) u = u.Replace("  ", " ");

            if (u == "radio" || u == "radios" || u == "radio button" || u == "radio buttons")
                return "radio";
            if (u == "button group" || u == "buttongroup" || u == "buttons" || u == "button")
                return "button_group";
            if (u == "dropdown" || u == "drop down" || u == "ddl" || u == "combobox" || u == "combo box"
                || u == "select" || u == "option list" || u == "options list" || u == "list box" || u == "listbox")
                return "dropdown";
            if (u == "button_group")
                return "button_group";
            return null;
        }

        private static string InferChoiceUiFromPrompt(string prompt)
        {
            if (string.IsNullOrWhiteSpace(prompt)) return null;
            var p = prompt.ToLowerInvariant();

            // Prefer more specific phrases first.
            if (ContainsAny(p,
                    "dropdown", "drop down", "drop-down", "ddl", "combobox", "combo box",
                    "option list", "options list", "select list", "listbox", "list box"))
                return "dropdown";

            if (ContainsAny(p, "radio button", "radio buttons", "radiobutton", " as radio", "from radio"))
                return "radio";

            if (ContainsAny(p, "button group", "buttongroup", "from buttons", "as buttons"))
                return "button_group";

            return null;
        }

        private static bool ContainsAny(string haystack, params string[] needles)
        {
            foreach (var n in needles)
            {
                if (!string.IsNullOrEmpty(n) && haystack.IndexOf(n, StringComparison.Ordinal) >= 0)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Drop leading model garbage before the first <c>[StepTitle]</c> (e.g. "巧妙 eyes0123…###[Linear] …").
        /// Does not strip content that has newlines before a later <c>[x]</c> checklist marker.
        /// </summary>
        private static string SanitizeAskUserPrompt(string prompt)
        {
            if (string.IsNullOrWhiteSpace(prompt)) return prompt?.Trim() ?? "";
            var trimmed = prompt.Trim();
            // ###[Title] → [Title]
            while (trimmed.StartsWith("#", StringComparison.Ordinal))
                trimmed = trimmed.TrimStart('#').TrimStart();

            var nl = trimmed.IndexOfAny(new[] { '\r', '\n' });
            var line = nl < 0 ? trimmed : trimmed.Substring(0, nl);
            var rest = nl < 0 ? "" : trimmed.Substring(nl);

            var idx = line.IndexOf('[');
            if (idx > 0)
            {
                var after = line.Substring(idx);
                var close = after.IndexOf(']');
                if (close > 1 && close < 120)
                    return (after + rest).Trim();
            }
            return trimmed;
        }

        private static bool HasAnswers(AgentAskUserResponse response)
        {
            if (response?.Answers != null && response.Answers.Count > 0) return true;
            if (response?.SelectedIds != null && response.SelectedIds.Count > 0) return true;
            if (!string.IsNullOrWhiteSpace(response?.FreeText)) return true;
            return false;
        }

        private static void MergeAnswersToSharedContext(
            AgentToolContext context, string contextKey, AgentAskUserResponse response)
        {
            JObject merged;
            var existing = AppAgentSharedContextBL.ReadContext(
                context.WorkflowId, contextKey, context.DataSourceId);
            if (!string.IsNullOrWhiteSpace(existing))
            {
                try { merged = JObject.Parse(existing); }
                catch (Exception swallowed) { SwallowLog.Write(swallowed); merged = new JObject(); }
            }
            else
            {
                merged = new JObject();
            }

            if (response.Answers != null)
            {
                foreach (var kv in response.Answers)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                    merged[kv.Key] = kv.Value ?? "";
                }
            }

            if (response.SelectedIds != null && response.SelectedIds.Count > 0)
                merged["selectedIds"] = new JArray(response.SelectedIds);

            if (!string.IsNullOrWhiteSpace(response.FreeText))
                merged["freeText"] = response.FreeText;

            AppAgentSharedContextBL.WriteContext(
                context.WorkflowId, contextKey, merged.ToString(Formatting.None), context.DataSourceId);
        }

        private static List<AgentAskUserField> ParseFields(string fieldsJson)
        {
            var list = new List<AgentAskUserField>();
            if (string.IsNullOrWhiteSpace(fieldsJson)) return list;
            try
            {
                var arr = JArray.Parse(fieldsJson);
                foreach (var token in arr)
                {
                    if (token is not JObject o) continue;
                    var name = o.Value<string>("name") ?? o.Value<string>("Name");
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var type = (o.Value<string>("type") ?? o.Value<string>("Type") ?? "text").Trim().ToLowerInvariant();
                    if (type == "ddl" || type == "dropdown" || type == "combobox")
                        type = "select";
                    else if (type == "radiobutton" || type == "radio_button" || type == "radio-buttons" || type == "radios")
                        type = "radio";
                    if (type != "select" && type != "text" && type != "radio")
                        type = "text";
                    var field = new AgentAskUserField
                    {
                        Name = name.Trim(),
                        Label = (o.Value<string>("label") ?? o.Value<string>("Label") ?? name).Trim(),
                        Required = o.Value<bool?>("required") ?? o.Value<bool?>("Required") ?? false,
                        Type = type,
                        Options = new List<LookupItemDto>()
                    };
                    var optsToken = o["options"] ?? o["Options"];
                    if (optsToken is JArray optsArr)
                    {
                        foreach (var optTok in optsArr)
                        {
                            var item = ParseLookupItem(optTok);
                            if (item != null)
                                field.Options.Add(item);
                        }
                    }
                    // Options without an explicit choice type → dropdown. Keep type=radio as radio.
                    if (field.Options.Count > 0
                        && !string.Equals(field.Type, "select", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(field.Type, "radio", StringComparison.OrdinalIgnoreCase))
                        field.Type = "select";
                    EnsureDefaultSelectOptions(field);
                    list.Add(field);
                }
            }
            catch (Exception swallowed) { SwallowLog.Write(swallowed, "ignore bad JSON — LLM gets empty fields"); }
            return list;
        }

        private static List<LookupItemDto> ParseOptions(string optionsJson)
        {
            var list = new List<LookupItemDto>();
            if (string.IsNullOrWhiteSpace(optionsJson)) return list;
            try
            {
                var arr = JArray.Parse(optionsJson);
                foreach (var token in arr)
                {
                    var item = ParseLookupItem(token);
                    if (item != null)
                        list.Add(item);
                }
            }
            catch (Exception swallowed) { SwallowLog.Write(swallowed, "ignore bad JSON"); }
            return list;
        }

        /// <summary>
        /// Phase A *Ok / proceed / importMode often arrive as type=text with no options.
        /// Empty options render as a text box — fill the standard dropdowns.
        /// </summary>
        private static void EnsureDefaultSelectOptions(AgentAskUserField field)
        {
            if (field == null || string.IsNullOrWhiteSpace(field.Name))
                return;
            field.Options ??= new List<LookupItemDto>();
            if (field.Options.Count > 0)
                return;
            string name = field.Name.Trim();
            if (name.EndsWith("Ok", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith("_ok", StringComparison.OrdinalIgnoreCase))
            {
                field.Type = "select";
                field.Options.Add(new LookupItemDto { Id = "ok", Display = "OK" });
                field.Options.Add(new LookupItemDto { Id = "revise", Display = "Revise" });
                return;
            }
            if (name.Equals("proceed", StringComparison.OrdinalIgnoreCase)
                || name.Equals("action", StringComparison.OrdinalIgnoreCase))
            {
                field.Type = "select";
                field.Options.Add(new LookupItemDto { Id = "approve", Display = "Approve — proceed to Phase B" });
                field.Options.Add(new LookupItemDto { Id = "revise", Display = "Revise" });
                field.Options.Add(new LookupItemDto { Id = "cancel", Display = "Cancel" });
                return;
            }
            if (name.Equals("importMode", StringComparison.OrdinalIgnoreCase)
                || name.Equals("import_mode", StringComparison.OrdinalIgnoreCase))
            {
                field.Type = "select";
                field.Options.Add(new LookupItemDto { Id = "APPEND", Display = "APPEND" });
                field.Options.Add(new LookupItemDto { Id = "REPLACE", Display = "REPLACE" });
                return;
            }
            if (name.Equals("recommendedOption", StringComparison.OrdinalIgnoreCase)
                || name.Equals("attachOption", StringComparison.OrdinalIgnoreCase)
                || name.Equals("muOption", StringComparison.OrdinalIgnoreCase)
                || name.Equals("massUpdateOption", StringComparison.OrdinalIgnoreCase))
            {
                field.Type = "select";
                field.Options.Add(new LookupItemDto { Id = "A", Display = "A — Single table update" });
                field.Options.Add(new LookupItemDto { Id = "B1", Display = "B1 — Hierarchical, use existing ListEdit" });
                field.Options.Add(new LookupItemDto { Id = "B2", Display = "B2 — Hierarchical, create new ListEdit" });
                field.Options.Add(new LookupItemDto { Id = "C", Display = "C — Do not attach this Mass Update View" });
            }
        }

        /// <summary>
        /// Accepts LookupItemDto shape {id,display} and legacy ask_user {id,label}.
        /// </summary>
        private static LookupItemDto ParseLookupItem(JToken token)
        {
            if (token is not JObject o) return null;
            var idTok = o["id"] ?? o["Id"];
            if (idTok == null || idTok.Type == JTokenType.Null) return null;
            var id = idTok.Type == JTokenType.String ? (object)idTok.Value<string>()?.Trim() : idTok.ToObject<object>();
            if (id == null || (id is string s && string.IsNullOrWhiteSpace(s))) return null;
            var display = o.Value<string>("display") ?? o.Value<string>("Display")
                ?? o.Value<string>("label") ?? o.Value<string>("Label")
                ?? id.ToString();
            return new LookupItemDto { Id = id, Display = display?.Trim() ?? id.ToString() };
        }
    }
}
