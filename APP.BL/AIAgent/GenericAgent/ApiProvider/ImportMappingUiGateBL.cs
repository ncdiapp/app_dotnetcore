using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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
            string kindLabel = null)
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

            var kind = string.IsNullOrWhiteSpace(kindLabel) ? "Import Setting" : kindLabel.Trim();
            try
            {
                var response = await onAsk(new AgentAskUserEvent
                {
                    Prompt = PromptText + " (" + kind + " #" + settingParameterId + ")",
                    Mode = "single_choice",
                    Ui = "button_group",
                    Layout = "vertical",
                    ContextKey = ContextKeyPrefix + settingParameterId,
                    Options = new List<LookupItemDto>
                    {
                        new LookupItemDto
                        {
                            Id = OpenEditorId,
                            Display = "Open Import Setting Editor — visual mapping UI (tables / columns)"
                        },
                        new LookupItemDto
                        {
                            Id = AutoSuggestId,
                            Display = "Auto-suggest mapping here — stay in chat, apply agent recommendations"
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
            string kindLabel = null)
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

            return await OfferAsync(context, settingParameterId, kindLabel).ConfigureAwait(false);
        }
    }
}
