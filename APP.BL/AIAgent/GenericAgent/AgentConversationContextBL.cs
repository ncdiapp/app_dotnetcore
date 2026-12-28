using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent
{
    /// <summary>Resume the saved conversation even when a newly mounted editor sends no history.</summary>
    internal static class AgentConversationContextBL
    {
        internal const string SuppliedInputsInstructions = @"

## Reuse the user's supplied integration inputs
Before asking for API details, read the user requests already in this conversation. Carry the supplied endpoint URLs, request headers/credentials, destination table names and corrections through Workflow/editor continuation and API/Import configuration.
An empty provider/API list means there is no saved configuration; it does NOT mean the user has not supplied the API URL or headers. Resolve by the supplied URL; create the missing provider/API with those inputs. Do not ask a generic new/existing/provide-details menu when the request already specifies the endpoint and no matching saved API exists.
Generate reasonable provider names/internalCode and API actionCode from the request/endpoint; these implementation names do not require the user to fill an API details form. Ask only for genuinely missing or conflicting facts. For a clearly read/list endpoint with no body and no contrary method evidence, propose GET in the preview. If the method is genuinely ambiguous, ask only that method; never ask the user to re-enter the known URL or token. Preserve normal preview/confirmation, duplicate reuse/create choices for actual saved matches, and sample/mapping gates.
Never silently replace the requested destination table with a generated staging name. Never print a supplied secret back into a question or final response.";

        internal static List<JObject> ResolveRunHistory(List<JObject> persisted, List<JObject> supplied, string currentMessage)
        {
            // Saved turns include completed HITL answers and caller/plan metadata that the UI may omit.
            var source = persisted != null && persisted.Any(IsConversationTurn) ? persisted : supplied;
            var result = (source ?? new List<JObject>()).Where(m => m != null
                    && !(m.Value<string>("role") == "system" && m.Value<string>("content") == "[run_in_progress]"))
                .Select(m => (JObject)m.DeepClone()).ToList();
            // Some clients already saved the active user bubble; it is sent separately by the engine.
            var last = result.LastOrDefault();
            if (last?.Value<string>("role") == "user"
                && last["content"]?.Type == JTokenType.String
                && string.Equals(last.Value<string>("content")?.Trim(), currentMessage?.Trim(), StringComparison.Ordinal))
                result.RemoveAt(result.Count - 1);
            return result;
        }

        private static bool IsConversationTurn(JObject message) => message != null
            && (message.Value<string>("role") == "user" || message.Value<string>("role") == "assistant")
            && (message["content"] is JArray || !string.IsNullOrWhiteSpace(message["content"]?.ToString()) || message["toolSteps"] != null);

        internal static string RefuseRepeatedApiInputs(IEnumerable<JObject> messages, string fieldsJson, string optionsJson)
        {
            var requests = (messages ?? Enumerable.Empty<JObject>()).Where(m => m != null
                    && string.Equals(m.Value<string>("role"), "user", StringComparison.OrdinalIgnoreCase)
                    && m["content"]?.Type == JTokenType.String)
                .Select(m => m.Value<string>("content") ?? "").ToList();
            if (!requests.Any(HasSuppliedApiEndpoint))
                return null;

            JArray fields;
            JArray options;
            try { fields = string.IsNullOrWhiteSpace(fieldsJson) ? new JArray() : JArray.Parse(fieldsJson); }
            catch { fields = new JArray(); }
            try { options = string.IsNullOrWhiteSpace(optionsJson) ? new JArray() : JArray.Parse(optionsJson); }
            catch { options = new JArray(); }
            var duplicates = fields.OfType<JObject>().Select(f => (f.Value<string>("name") ?? f.Value<string>("Name") ?? "")
                    .Replace("_", "").Replace("-", "").ToLowerInvariant())
                .Where(n => n == "apiurl" || n == "endpointurl" || n == "apiendpointurl").Distinct().ToList();
            if (duplicates.Count > 0)
                return "API_INPUT_ALREADY_PROVIDED: the user already supplied endpoint URL(s) in this conversation. "
                    + "Read and use the applicable original URL, headers and destination table (including later corrections). "
                    + "Do not ask for these again or expose credentials. For multiple endpoints, ask which operation if ambiguous. "
                    + "Generate actionCode/provider names. If HTTP method or another real fact is unknown, ask ONLY that missing fact. "
                    + "Use api_cfg_list_apis(urlContains=the supplied URL), then configure using api_cfg_upsert_provider / api_cfg_upsert_api; keep confirmation gates.";
            if (options.OfType<JObject>().Any(o => string.Equals(o.Value<string>("id"), "other_describe", StringComparison.OrdinalIgnoreCase)
                || string.Equals(o.Value<string>("id"), "provide_api_details", StringComparison.OrdinalIgnoreCase)))
                return "API_INPUT_ALREADY_PROVIDED: do not ask a generic endpoint-discovery menu. Use the supplied URL/headers/table, "
                    + "resolve an actual saved API by URL, and create the missing configuration when none matches. "
                    + "Only offer reuse/create when a real matching saved API exists; preserve mutation confirmation.";
            return null;
        }

        private static bool HasSuppliedApiEndpoint(string text)
        {
            if (!Regex.IsMatch(text, @"\b(api|rest|endpoint)\b|apiUrl|接口", RegexOptions.IgnoreCase)) return false;
            // A documentation/reference link alone is not a supplied operation endpoint.
            if (Regex.IsMatch(text, @"\b(documentation|docs|swagger|openapi)\b|接口文档", RegexOptions.IgnoreCase)
                && !Regex.IsMatch(text, @"\bendpoint\b|apiUrl|/webapi/|接口地址", RegexOptions.IgnoreCase)) return false;
            return Regex.IsMatch(text, @"https?://[^\s<>""']+", RegexOptions.IgnoreCase);
        }
    }
}
