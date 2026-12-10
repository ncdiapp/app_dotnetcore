using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using APP.Components.Dto;
using APP.Components.EntityDto;
using APP.Framework.Plugin;

namespace App.BL.AIAgent.GenericAgent.ApiProvider
{
    /// <summary>
    /// Platform HITL after Import Setting create: Open Editor (visual mapping) vs Auto-suggest (chat).
    /// Same gate for JSON and API — must not be skippable by the model before propose_mapping auto-apply.
    /// </summary>
    public static class ImportMappingUiGateBL
    {
        public const string OpenEditorId = "open_editor";
        public const string AutoSuggestId = "auto_suggest";
        public const string ContextKeyPrefix = "import_mapping_ui_gate:";

        public const string PromptText =
            "Choose how to configure schema mapping for tables and columns:";

        /// <summary>
        /// Human-readable identity so multi-API Import Settings are not just "#3".
        /// Example: "API Import Setting #3 — PLM_Material_GetAllR_ImportSetting (API: PLM_Material_GetAllR)".
        /// </summary>
        public static string FormatSettingIdentity(
            int settingParameterId,
            AppIntergrationSettingParameterExDto dto = null,
            string kindLabel = null)
        {
            try
            {
                dto ??= App.BL.AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(
                    settingParameterId);
            }
            catch { /* identity best-effort */ }

            var kind = string.IsNullOrWhiteSpace(kindLabel)
                ? (ImportSettingConfigBL.KindOf(dto) == ImportSettingConfigBL.KindApi
                    ? "API Import Setting"
                    : ImportSettingConfigBL.KindOf(dto) == ImportSettingConfigBL.KindJson
                        ? "JSON Import Setting"
                        : "Import Setting")
                : kindLabel.Trim();

            var action = (dto?.ActionCode ?? "").Trim();
            var parentApi = (dto?.ParentOperationName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(parentApi)
                && dto?.OtherSettingsDto?.ParentOperationId > 0)
            {
                try
                {
                    var parent = App.BL.AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(
                        dto.OtherSettingsDto.ParentOperationId.Value);
                    parentApi = (parent?.ActionCode ?? "").Trim();
                }
                catch { /* ignore */ }
            }

            var tables = dto?.SchemaDataSetMappingDto?.GeneratedTableNameList;
            var tableBit = tables != null && tables.Count > 0
                ? "tables: " + string.Join(", ", tables.Where(t => !string.IsNullOrWhiteSpace(t)).Take(4))
                  + (tables.Count > 4 ? "…" : "")
                : null;

            var title = kind + " #" + settingParameterId;
            if (!string.IsNullOrWhiteSpace(action))
                title += " — " + action;
            if (!string.IsNullOrWhiteSpace(parentApi))
                title += " (API: " + parentApi + ")";
            if (!string.IsNullOrWhiteSpace(tableBit))
                title += " [" + tableBit + "]";
            return title;
        }

        public static string BuildGatePrompt(
            int settingParameterId,
            AppIntergrationSettingParameterExDto dto = null,
            string kindLabel = null)
        {
            var idLine = FormatSettingIdentity(settingParameterId, dto, kindLabel);
            return PromptText
                + "\n\nWhich Import Setting this is:\n• " + idLine
                + "\n\nWhen you have several APIs (list + detail, etc.), confirm the name above before choosing.";
        }

        static readonly ConcurrentDictionary<string, string> Choices =
            new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static string StoreKey(string chatSessionKey, int settingParameterId) =>
            (chatSessionKey ?? "").Trim() + "|" + settingParameterId;

        static readonly ConcurrentDictionary<string, byte> MappingPlanConfirmed =
            new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

        public static void Remember(string chatSessionKey, int settingParameterId, string choiceId)
        {
            if (string.IsNullOrWhiteSpace(chatSessionKey) || settingParameterId <= 0) return;
            if (string.IsNullOrWhiteSpace(choiceId)) return;
            Choices[StoreKey(chatSessionKey, settingParameterId)] = choiceId.Trim();
            // New gate answer clears prior mapping-plan confirm.
            MappingPlanConfirmed.TryRemove(StoreKey(chatSessionKey, settingParameterId), out _);
        }

        public static string TryGet(string chatSessionKey, int settingParameterId)
        {
            if (string.IsNullOrWhiteSpace(chatSessionKey) || settingParameterId <= 0) return null;
            return Choices.TryGetValue(StoreKey(chatSessionKey, settingParameterId), out var v) ? v : null;
        }

        public static void MarkMappingPlanConfirmed(string chatSessionKey, int settingParameterId)
        {
            if (string.IsNullOrWhiteSpace(chatSessionKey) || settingParameterId <= 0) return;
            MappingPlanConfirmed[StoreKey(chatSessionKey, settingParameterId)] = 1;
        }

        public static bool IsMappingPlanConfirmed(string chatSessionKey, int settingParameterId)
        {
            if (string.IsNullOrWhiteSpace(chatSessionKey) || settingParameterId <= 0) return false;
            return MappingPlanConfirmed.ContainsKey(StoreKey(chatSessionKey, settingParameterId));
        }

        /// <summary>
        /// Open-editor path must not silent-apply / sync until the user picked a mapping plan
        /// (or confirmed in the left editor). Auto-suggest skips this.
        /// </summary>
        public static string RefuseWriteUntilOpenEditorPlanConfirmed(
            string chatSessionKey,
            int settingParameterId,
            string actionLabel = null)
        {
            var gate = TryGet(chatSessionKey, settingParameterId);
            if (!IsOpenEditor(gate)) return null;
            if (IsMappingPlanConfirmed(chatSessionKey, settingParameterId)) return null;
            if (ImportSettingConfigBL.IsImportSettingEditorHost(FormHostContextStore.Get(chatSessionKey))
                && IsMappingPlanConfirmed(chatSessionKey, settingParameterId))
                return null;

            var action = string.IsNullOrWhiteSpace(actionLabel) ? "this write" : actionLabel.Trim();
            return "OPEN_EDITOR_MAPPING_PENDING: user chose Open Import Setting Editor for setting #"
                + settingParameterId + ". ✗ FORBIDDEN: " + action
                + " until they confirm tables/columns/Logical Keys. "
                + "REQUIRED: import_cfg_open if editor not visible, then import_cfg_propose_mapping "
                + "(platform asks mapping plan) and wait — or let the user adjust in the left UI then "
                + "call propose_mapping again after they pick a plan.";
        }

        public static bool IsOpenEditor(string choice) =>
            string.Equals(choice, OpenEditorId, StringComparison.OrdinalIgnoreCase);

        public static bool IsAutoSuggest(string choice) =>
            string.Equals(choice, AutoSuggestId, StringComparison.OrdinalIgnoreCase);

        public static bool LooksLikeChoiceId(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;
            var t = id.Trim();
            return IsOpenEditor(t) || IsAutoSuggest(t)
                   || t.IndexOf("open_editor", StringComparison.OrdinalIgnoreCase) >= 0
                   || t.IndexOf("auto_suggest", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static string NormalizeChoice(AgentAskUserResponse response)
        {
            if (response == null) return null;
            if (response.SelectedIds != null)
            {
                foreach (var id in response.SelectedIds)
                {
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    var t = id.Trim();
                    if (IsOpenEditor(t) || t.IndexOf("open_editor", StringComparison.OrdinalIgnoreCase) >= 0
                        || t.IndexOf("visual mapping", StringComparison.OrdinalIgnoreCase) >= 0)
                        return OpenEditorId;
                    if (IsAutoSuggest(t) || t.IndexOf("auto_suggest", StringComparison.OrdinalIgnoreCase) >= 0
                        || t.IndexOf("stay in chat", StringComparison.OrdinalIgnoreCase) >= 0)
                        return AutoSuggestId;
                }
            }
            var text = (response.FreeText ?? "").Trim();
            if (text.Length == 0) return null;
            if (text.IndexOf("open", StringComparison.OrdinalIgnoreCase) >= 0
                && text.IndexOf("editor", StringComparison.OrdinalIgnoreCase) >= 0)
                return OpenEditorId;
            if (text.IndexOf("auto", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("suggest", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("chat", StringComparison.OrdinalIgnoreCase) >= 0)
                return AutoSuggestId;
            return null;
        }

        /// <summary>
        /// Ask Open Editor vs Auto-suggest. Returns normalized choice id, or null if unavailable / cancelled.
        /// </summary>
        public static async Task<string> OfferAsync(
            AgentToolContext context,
            int settingParameterId,
            string kindLabel = null,
            AppIntergrationSettingParameterExDto settingDto = null)
        {
            if (context == null || settingParameterId <= 0) return null;

            // Already in the visual editor — treat as Open Editor (mapping plan ask stays).
            if (ImportSettingConfigBL.IsImportSettingEditorHost(
                    FormHostContextStore.Get(context.ChatSessionKey)))
            {
                Remember(context.ChatSessionKey, settingParameterId, OpenEditorId);
                return OpenEditorId;
            }

            var existing = TryGet(context.ChatSessionKey, settingParameterId);
            if (IsOpenEditor(existing) || IsAutoSuggest(existing))
                return existing;

            if (context.IsDeterministic)
                return null;

            var onAsk = AgentHitlBridge.Resolve(context.ChatSessionKey)?.OnAskUser;
            if (onAsk == null) return null;

            var identity = FormatSettingIdentity(settingParameterId, settingDto, kindLabel);
            var shortName = ShortSettingName(settingDto, settingParameterId);
            try
            {
                var response = await onAsk(new AgentAskUserEvent
                {
                    Prompt = BuildGatePrompt(settingParameterId, settingDto, kindLabel),
                    Mode = "single_choice",
                    Ui = "button_group",
                    Layout = "vertical",
                    ContextKey = ContextKeyPrefix + settingParameterId,
                    Options = new List<LookupItemDto>
                    {
                        new LookupItemDto
                        {
                            Id = OpenEditorId,
                            Display = "Open Editor for " + shortName + " — visual mapping UI (tables / columns)"
                        },
                        new LookupItemDto
                        {
                            Id = AutoSuggestId,
                            Display = "Auto-suggest mapping for " + shortName + " — stay in chat"
                        }
                    }
                }).ConfigureAwait(false);

                var choice = NormalizeChoice(response);
                if (choice != null)
                    Remember(context.ChatSessionKey, settingParameterId, choice);
                return choice;
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Before chat-only auto-apply: require GATE. Returns choice or null when user must stop.
        /// </summary>
        public static async Task<string> EnsureBeforeChatAutoApplyAsync(
            AgentToolContext context,
            int settingParameterId,
            string kindLabel = null,
            AppIntergrationSettingParameterExDto settingDto = null)
        {
            if (ImportSettingConfigBL.IsImportSettingEditorHost(
                    FormHostContextStore.Get(context?.ChatSessionKey)))
            {
                Remember(context?.ChatSessionKey, settingParameterId, OpenEditorId);
                return OpenEditorId;
            }

            var choice = TryGet(context?.ChatSessionKey, settingParameterId);
            if (IsOpenEditor(choice) || IsAutoSuggest(choice))
                return choice;

            return await OfferAsync(context, settingParameterId, kindLabel, settingDto).ConfigureAwait(false);
        }

        static string ShortSettingName(AppIntergrationSettingParameterExDto dto, int settingParameterId)
        {
            var action = (dto?.ActionCode ?? "").Trim();
            if (!string.IsNullOrWhiteSpace(action))
                return action.Length > 48 ? action.Substring(0, 45) + "…" : action;
            var parent = (dto?.ParentOperationName ?? "").Trim();
            if (!string.IsNullOrWhiteSpace(parent))
                return parent + " Import";
            return "Setting #" + settingParameterId;
        }
    }
}
