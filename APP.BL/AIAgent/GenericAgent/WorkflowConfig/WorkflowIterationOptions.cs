using System;
using APP.Components.Dto;
using APP.Components.EntityDto;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent.WorkflowConfig
{
    /// <summary>
    /// Maps simple agent-facing Iteration options onto <see cref="AppActionAttributeDto"/>.
    /// Used by <c>workflow_config_one_task</c> / <c>upsert_command</c> so the model does not hand-edit
    /// IsBatchCommand / BatchCommand* / BatchLoopKeyMapToTransFieldId.
    /// </summary>
    public static class WorkflowIterationOptions
    {
        /// <summary>
        /// Apply convenience keys from optionsJson. Returns an error message, or null on success / nothing to do.
        /// Supported:
        /// <list type="bullet">
        /// <item><c>iteration</c>: { enabled, sourceType: dataset|search|childUnit|1|2|3, dataSetId, keyFieldName, searchId, keyViewFieldId, childUnitId }</item>
        /// <item><c>batchLoopKeyMapToFieldId</c> / <c>batchLoopKeyMapToTransFieldId</c> (int; null/0 clears)</item>
        /// <item><c>batchLoopKeyMapToFieldName</c> (resolved via <paramref name="resolveFieldIdByName"/>)</item>
        /// </list>
        /// </summary>
        public static string Apply(
            AppProjectWorkFlowActionExDto cmd,
            JObject jo,
            Func<int, string, int?> resolveFieldIdByName = null)
        {
            if (cmd == null || jo == null) return null;

            cmd.ActionAttribute ??= new AppActionAttributeDto();
            var attr = cmd.ActionAttribute;
            var touched = false;

            // ── Child / peer KEY → Level-1 field (BatchLoopKeyMapToTransFieldId) ──────────
            if (TryGetPropertyIncludingNull(jo, out var mapTok,
                    "batchLoopKeyMapToFieldId", "BatchLoopKeyMapToFieldId",
                    "batchLoopKeyMapToTransFieldId", "BatchLoopKeyMapToTransFieldId"))
            {
                if (mapTok == null || mapTok.Type == JTokenType.Null)
                {
                    attr.BatchLoopKeyMapToTransFieldId = null;
                    touched = true;
                }
                else if (int.TryParse(mapTok.ToString(), out var mapId))
                {
                    attr.BatchLoopKeyMapToTransFieldId = mapId > 0 ? mapId : (int?)null;
                    touched = true;
                }
                else
                    return "batchLoopKeyMapToFieldId must be an integer field id (or null to clear).";
            }
            else if (TryGetToken(jo, out var mapNameTok,
                         "batchLoopKeyMapToFieldName", "BatchLoopKeyMapToFieldName")
                     && mapNameTok != null && mapNameTok.Type != JTokenType.Null
                     && !string.IsNullOrWhiteSpace(mapNameTok.ToString()))
            {
                var fieldName = mapNameTok.ToString().Trim();
                var txId = cmd.CommandTransactionId ?? cmd.TransactionId;
                if (!txId.HasValue || txId.Value <= 0)
                    return "batchLoopKeyMapToFieldName needs a command that belongs to a Transaction.";
                if (resolveFieldIdByName == null)
                    return "batchLoopKeyMapToFieldName cannot be resolved in this context; pass batchLoopKeyMapToFieldId instead.";
                var resolved = resolveFieldIdByName(txId.Value, fieldName);
                if (!resolved.HasValue || resolved.Value <= 0)
                    return $"No Level-1 field named '{fieldName}' on Transaction {txId.Value}. Pass batchLoopKeyMapToFieldId from get_unit_fields / find_fields.";
                attr.BatchLoopKeyMapToTransFieldId = resolved.Value;
                touched = true;
            }

            // ── Shell Iteration Main Loop ────────────────────────────────────────────────
            JObject iter = null;
            if (jo["iteration"] is JObject iterObj) iter = iterObj;
            else if (jo["Iteration"] is JObject iterObj2) iter = iterObj2;

            if (iter == null)
            {
                // Allow bare isBatchCommand=false to disable without a full iteration object.
                var bare = FirstNullableBool(jo, "isBatchCommand", "IsBatchCommand");
                if (bare == false)
                {
                    attr.IsBatchCommand = false;
                    touched = true;
                }
                return null;
            }

            if (cmd.ActionType != WorkflowContractCatalog.CompositionActionType)
                return "optionsJson.iteration requires a Composition (actionType 200) command. Create/attach the Composition with workflow_plan_configuration first.";

            var enabled = FirstNullableBool(iter, "enabled", "Enabled", "isBatchCommand", "IsBatchCommand");
            if (enabled == false)
            {
                attr.IsBatchCommand = false;
                // Keep prior source fields so re-enable is easy; UI does the same when unchecking.
                touched = true;
                return null;
            }
            if (enabled != true
                && iter["sourceType"] == null && iter["SourceType"] == null
                && iter["dataSetId"] == null && iter["searchId"] == null && iter["childUnitId"] == null)
            {
                return "optionsJson.iteration needs enabled=true (or sourceType + ids), or enabled=false to turn Iteration off.";
            }

            attr.IsBatchCommand = true;
            attr.IsLogCommandStartEnd = true;
            attr.IsLogErrorDetails = true;

            var sourceTypeRaw = FirstNonEmptyString(iter, "sourceType", "SourceType", "type", "Type");
            int? sourceType = ParseSourceType(sourceTypeRaw);
            if (!sourceType.HasValue)
                sourceType = FirstNullableInt(iter, "batchCommandSourceFromType", "BatchCommandSourceFromType", "sourceFromType");

            if (!sourceType.HasValue)
                return "optionsJson.iteration.sourceType is required when enabling Iteration: dataset | search | childUnit (or 1|2|3).";

            attr.BatchCommandSourceFromType = sourceType.Value;
            switch (sourceType.Value)
            {
                case (int)EmAppBatchCommandSourceFrom.DataSet:
                {
                    var dsId = FirstNullableInt(iter, "dataSetId", "DataSetId", "batchCommandDataSetId", "BatchCommandDataSetId");
                    var keyCol = FirstNonEmptyString(iter, "keyFieldName", "KeyFieldName",
                        "batchCommandSourceDataSetFieldName", "BatchCommandSourceDataSetFieldName", "keyColumn", "keyField");
                    if (!dsId.HasValue || dsId.Value <= 0)
                        return "optionsJson.iteration for dataset needs dataSetId (>0).";
                    if (string.IsNullOrWhiteSpace(keyCol))
                        return "optionsJson.iteration for dataset needs keyFieldName (DataSet KEY column name, e.g. ReferenceId).";
                    attr.BatchCommandDataSetId = dsId.Value;
                    attr.BatchCommandSourceDataSetFieldName = keyCol.Trim();
                    attr.BatchCommandSearchId = null;
                    attr.BatchCommandSourceViewFieldId = null;
                    attr.ForeachLoopSourceUnitId = null;
                    break;
                }
                case (int)EmAppBatchCommandSourceFrom.Search:
                {
                    var searchId = FirstNullableInt(iter, "searchId", "SearchId", "batchCommandSearchId", "BatchCommandSearchId");
                    var viewFieldId = FirstNullableInt(iter, "keyViewFieldId", "KeyViewFieldId",
                        "batchCommandSourceViewFieldId", "BatchCommandSourceViewFieldId", "viewFieldId", "ViewFieldId");
                    if (!searchId.HasValue || searchId.Value <= 0)
                        return "optionsJson.iteration for search needs searchId (>0).";
                    if (!viewFieldId.HasValue || viewFieldId.Value <= 0)
                        return "optionsJson.iteration for search needs keyViewFieldId (Search view field id for the KEY).";
                    attr.BatchCommandSearchId = searchId.Value;
                    attr.BatchCommandSourceViewFieldId = viewFieldId.Value;
                    attr.BatchCommandDataSetId = null;
                    attr.BatchCommandSourceDataSetFieldName = null;
                    attr.ForeachLoopSourceUnitId = null;
                    break;
                }
                case (int)EmAppBatchCommandSourceFrom.ChildUnit:
                {
                    var unitId = FirstNullableInt(iter, "childUnitId", "ChildUnitId",
                        "foreachLoopSourceUnitId", "ForeachLoopSourceUnitId", "unitId", "UnitId");
                    if (!unitId.HasValue || unitId.Value <= 0)
                        return "optionsJson.iteration for childUnit needs childUnitId (>0).";
                    attr.ForeachLoopSourceUnitId = unitId.Value;
                    attr.BatchCommandDataSetId = null;
                    attr.BatchCommandSourceDataSetFieldName = null;
                    attr.BatchCommandSearchId = null;
                    attr.BatchCommandSourceViewFieldId = null;
                    break;
                }
                default:
                    return "optionsJson.iteration.sourceType must be dataset|search|childUnit (or 1|2|3).";
            }

            _ = touched;
            return null;
        }

        static int? ParseSourceType(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var s = raw.Trim();
            if (int.TryParse(s, out var n) && n >= 1 && n <= 3) return n;
            s = s.ToLowerInvariant();
            if (s == "dataset" || s == "data_set" || s == "ds") return (int)EmAppBatchCommandSourceFrom.DataSet;
            if (s == "search" || s == "searchview" || s == "search_view") return (int)EmAppBatchCommandSourceFrom.Search;
            if (s == "childunit" || s == "child_unit" || s == "child" || s == "unit") return (int)EmAppBatchCommandSourceFrom.ChildUnit;
            return null;
        }

        static bool TryGetToken(JObject jo, out JToken tok, params string[] keys)
        {
            tok = null;
            if (jo == null || keys == null) return false;
            foreach (var key in keys)
            {
                if (string.IsNullOrEmpty(key)) continue;
                if (jo.TryGetValue(key, StringComparison.OrdinalIgnoreCase, out tok)
                    && tok != null && tok.Type != JTokenType.Null)
                    return true;
            }
            tok = null;
            return false;
        }

        /// <summary>True when the property exists, even if its value is JSON null (used to clear KEY map).</summary>
        static bool TryGetPropertyIncludingNull(JObject jo, out JToken tok, params string[] keys)
        {
            tok = null;
            if (jo == null || keys == null) return false;
            foreach (var key in keys)
            {
                if (string.IsNullOrEmpty(key)) continue;
                var prop = jo.Property(key, StringComparison.OrdinalIgnoreCase);
                if (prop == null) continue;
                tok = prop.Value;
                return true;
            }
            return false;
        }

        static string FirstNonEmptyString(JObject jo, params string[] keys)
        {
            if (jo == null || keys == null) return null;
            foreach (var key in keys)
            {
                if (!TryGetToken(jo, out var tok, key)) continue;
                var s = tok.Type == JTokenType.String ? tok.Value<string>() : tok.ToString();
                if (!string.IsNullOrWhiteSpace(s)) return s;
            }
            return null;
        }

        static int? FirstNullableInt(JObject jo, params string[] keys)
        {
            if (jo == null || keys == null) return null;
            foreach (var key in keys)
            {
                if (!TryGetToken(jo, out var tok, key)) continue;
                if (tok.Type == JTokenType.Integer) return tok.Value<int>();
                if (int.TryParse(tok.ToString(), out var v)) return v;
            }
            return null;
        }

        static bool? FirstNullableBool(JObject jo, params string[] keys)
        {
            if (jo == null || keys == null) return null;
            foreach (var key in keys)
            {
                if (!TryGetToken(jo, out var tok, key)) continue;
                if (tok.Type == JTokenType.Boolean) return tok.Value<bool>();
                if (bool.TryParse(tok.ToString(), out var v)) return v;
                if (tok.Type == JTokenType.Integer) return tok.Value<int>() != 0;
            }
            return null;
        }
    }
}
