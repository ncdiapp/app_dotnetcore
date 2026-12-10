using System;
using System.Collections.Concurrent;

namespace App.BL.AIAgent.GenericAgent.ApiProvider
{
    /// <summary>
    /// Forces live api_cfg_capture_sample after 3rd-party upsert before Import Setting create.
    /// Prevents inventing JsonSampleData in upsert_api and building wrong mappings.
    /// </summary>
    public static class ApiLiveSampleGateBL
    {
        static readonly ConcurrentDictionary<string, byte> NeedsCapture =
            new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        static readonly ConcurrentDictionary<string, byte> Captured =
            new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

        static string Key(string chatSessionKey, int apiOperationId) =>
            (chatSessionKey ?? "").Trim() + "|" + apiOperationId;

        public static void MarkUpsertNeedsCapture(string chatSessionKey, int apiOperationId)
        {
            if (string.IsNullOrWhiteSpace(chatSessionKey) || apiOperationId <= 0) return;
            var k = Key(chatSessionKey, apiOperationId);
            NeedsCapture[k] = 1;
            Captured.TryRemove(k, out _);
        }

        public static void MarkCaptured(string chatSessionKey, int apiOperationId)
        {
            if (string.IsNullOrWhiteSpace(chatSessionKey) || apiOperationId <= 0) return;
            var k = Key(chatSessionKey, apiOperationId);
            Captured[k] = 1;
            NeedsCapture.TryRemove(k, out _);
        }

        public static bool WasCaptured(string chatSessionKey, int apiOperationId)
        {
            if (string.IsNullOrWhiteSpace(chatSessionKey) || apiOperationId <= 0) return false;
            return Captured.ContainsKey(Key(chatSessionKey, apiOperationId));
        }

        public static bool NeedsLiveCapture(string chatSessionKey, int apiOperationId)
        {
            if (string.IsNullOrWhiteSpace(chatSessionKey) || apiOperationId <= 0) return false;
            var k = Key(chatSessionKey, apiOperationId);
            if (Captured.ContainsKey(k)) return false;
            return NeedsCapture.ContainsKey(k);
        }

        /// <summary>Null = ok; otherwise error for create_from_api.</summary>
        public static string RefuseCreateWithoutLiveSample(
            string chatSessionKey,
            int apiOperationId,
            bool hasJsonSampleData)
        {
            if (NeedsLiveCapture(chatSessionKey, apiOperationId))
            {
                return "LIVE_SAMPLE_REQUIRED: API " + apiOperationId
                    + " was created/updated in this chat without api_cfg_capture_sample. "
                    + "✗ FORBIDDEN: invent JsonSampleData / fake response JSON. "
                    + "REQUIRED NOW: api_cfg_capture_sample(settingParameterId=" + apiOperationId
                    + ", confirmed=true) to GET the real response, then retry import_cfg_create_from_api.";
            }

            if (!hasJsonSampleData)
            {
                return "LIVE_SAMPLE_REQUIRED: API " + apiOperationId
                    + " has no JsonSampleData. Call api_cfg_capture_sample (UI Send Request) first — "
                    + "do not invent response JSON.";
            }

            return null;
        }
    }
}
