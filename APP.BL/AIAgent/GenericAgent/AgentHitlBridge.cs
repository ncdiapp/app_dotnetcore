using System;
using System.Collections.Concurrent;
using System.Threading;

namespace App.BL.AIAgent.GenericAgent
{
    /// <summary>
    /// Bridge so BuiltIn ask_user / data_render (and other HITL/UI tools) can reach the
    /// run's <see cref="GenericAgentCallbacks"/> without putting DTO-typed Funcs on
    /// <c>AgentToolContext</c> in APP.Framework.
    /// Prefer <see cref="Current"/> (AsyncLocal). Also keep a session-keyed fallback because
    /// some tool dispatch paths lose AsyncLocal across threads — otherwise row-limit ask never fires.
    /// </summary>
    public static class AgentHitlBridge
    {
        private static readonly AsyncLocal<GenericAgentCallbacks> CurrentLocal = new();
        private static readonly ConcurrentDictionary<string, GenericAgentCallbacks> BySession =
            new ConcurrentDictionary<string, GenericAgentCallbacks>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// When set, the auto-function filter ends the SK tool loop after the current tool
        /// (Hand-off / Return card shown — do not keep Reasoning forever waiting on the LLM).
        /// </summary>
        private static readonly AsyncLocal<bool> EndTurnLocal = new();
        private static readonly ConcurrentDictionary<string, byte> EndTurnBySession =
            new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

        public static GenericAgentCallbacks Current
        {
            get => CurrentLocal.Value;
            set => CurrentLocal.Value = value;
        }

        public static void BindSession(string chatSessionKey, GenericAgentCallbacks callbacks)
        {
            if (string.IsNullOrWhiteSpace(chatSessionKey) || callbacks == null) return;
            BySession[chatSessionKey.Trim()] = callbacks;
        }

        public static void UnbindSession(string chatSessionKey)
        {
            if (string.IsNullOrWhiteSpace(chatSessionKey)) return;
            var key = chatSessionKey.Trim();
            BySession.TryRemove(key, out _);
            EndTurnBySession.TryRemove(key, out _);
        }

        /// <summary>AsyncLocal first, then session fallback.</summary>
        public static GenericAgentCallbacks Resolve(string chatSessionKey = null)
        {
            if (CurrentLocal.Value != null) return CurrentLocal.Value;
            if (!string.IsNullOrWhiteSpace(chatSessionKey)
                && BySession.TryGetValue(chatSessionKey.Trim(), out var cb)
                && cb != null)
                return cb;
            return null;
        }

        /// <summary>Request that the current SK auto-function loop stop after this tool returns.</summary>
        public static void RequestEndTurn(string chatSessionKey = null)
        {
            EndTurnLocal.Value = true;
            if (!string.IsNullOrWhiteSpace(chatSessionKey))
                EndTurnBySession[chatSessionKey.Trim()] = 1;
        }

        /// <summary>True if <see cref="RequestEndTurn"/> was set for this run/session; clears the flag.</summary>
        public static bool ConsumeEndTurn(string chatSessionKey = null)
        {
            var hit = EndTurnLocal.Value;
            EndTurnLocal.Value = false;
            if (!string.IsNullOrWhiteSpace(chatSessionKey)
                && EndTurnBySession.TryRemove(chatSessionKey.Trim(), out _))
                hit = true;
            return hit;
        }
    }
}
