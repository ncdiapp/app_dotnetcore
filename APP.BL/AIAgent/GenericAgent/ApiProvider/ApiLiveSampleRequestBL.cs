using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using APP.Components.EntityDto;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent.ApiProvider
{
    internal static class ApiLiveSampleRequestBL
    {
        // Validate before changing the DTO: Send Request saves it before making the HTTP call.
        internal static string Prepare(AppIntergrationSettingParameterExDto dto, string samplePayloadJson = null,
            string samplePathParamsJson = null, string sampleQueryParamsJson = null)
        {
            if (dto == null) return "API not found.";
            var method = (dto.HttpMethd ?? "").Trim();
            var isWrite = method.Equals("Post", StringComparison.OrdinalIgnoreCase)
                || method.Equals("Put", StringComparison.OrdinalIgnoreCase);
            if (!isWrite && !string.IsNullOrWhiteSpace(samplePayloadJson))
                return "samplePayloadJson is only a POST/PUT request body. For GET use samplePathParamsJson "
                    + "for URL path values and sampleQueryParamsJson for query values. It must never be saved as a GET response sample.";
            if (isWrite && string.IsNullOrWhiteSpace(samplePayloadJson) && string.IsNullOrWhiteSpace(dto.JsonSampleData))
                return "POST/PUT requires a request body in samplePayloadJson or existing JsonSampleData.";

            var cfg = dto.APIConfigParameters;
            if (cfg == null) return "API request configuration is missing.";
            var paths = new Dictionary<string, string>(cfg.PathParams ?? new Dictionary<string, string>());
            var queries = new Dictionary<string, string>(cfg.QueryParams ?? new Dictionary<string, string>());
            var error = MergeSamples(paths, samplePathParamsJson, "samplePathParamsJson");
            if (error != null) return error;
            error = MergeSamples(queries, sampleQueryParamsJson, "sampleQueryParamsJson");
            if (error != null) return error;
            foreach (Match match in Regex.Matches(cfg.Url ?? "", @"\{\{PathParams\.([^{}]+)\}\}"))
            {
                var key = match.Groups[1].Value;
                if (!paths.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
                    return "Required API path parameter '" + key + "' has no sample value. "
                        + "Use samplePathParamsJson with a concrete value from the user's example; keep runtime field mapping separate.";
            }

            cfg.PathParams = paths;
            cfg.QueryParams = queries;
            dto.APIConfigParameters = cfg;
            if (isWrite && !string.IsNullOrWhiteSpace(samplePayloadJson)) dto.JsonSampleData = samplePayloadJson;
            return null;
        }

        private static string MergeSamples(Dictionary<string, string> target, string json, string argument)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            JObject values;
            try { values = JObject.Parse(json); }
            catch { return argument + " must be a JSON object of parameter names and concrete sample values."; }
            foreach (var item in values.Properties())
            {
                var type = item.Value.Type;
                if (type != JTokenType.String && type != JTokenType.Integer
                    && type != JTokenType.Float && type != JTokenType.Boolean)
                    return argument + ": '" + item.Name + "' needs a concrete scalar sample value.";
                var value = item.Value.ToString();
                if (string.IsNullOrWhiteSpace(value) || value.Contains("{{") || value.Contains("[TF_") || value.Contains("[GlobalTF_"))
                    return argument + ": '" + item.Name + "' needs a concrete sample value, not a runtime field token.";
                target[item.Name] = value;
            }
            return null;
        }
    }
}
