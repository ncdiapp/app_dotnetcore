using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using APP.Components.Dto;
using APP.Components.EntityDto;
using APP.Framework;
using ExchangeBL;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent.ApiProvider
{
    /// <summary>
    /// Compact Import Setting helpers for agent tools (JSON/API SchemaDataSetMapping).
    /// Never returns full SchemaDataSetMapping (can be multi-MB).
    /// </summary>
    public static class ImportSettingConfigBL
    {
        public const string KindJson = "json";
        public const string KindApi = "api";
        public const string KindExcel = "excel";

        /// <summary>AI sample for JSON file Import Setting setup (structure + types only). Runtime bulk import may use larger files.</summary>
        public const long MaxJsonFileSampleBytes = 500L * 1024;

        /// <summary>AI sample for Excel file Import Setting setup. Runtime bulk import may use larger files.</summary>
        public const long MaxExcelFileSampleBytes = 500L * 1024;

        /// <summary>Existing analyze/update cap for API Import Setting samples (unchanged).</summary>
        public const int MaxApiSampleChars = 500_000;

        public static bool IsOversizedJsonFileSample(long byteCount) =>
            byteCount > MaxJsonFileSampleBytes;

        public static bool IsOversizedExcelFileSample(long byteCount) =>
            byteCount > MaxExcelFileSampleBytes;

        /// <summary>
        /// Tool Error for oversized JSON file samples. Agent should ask_user for a minimized sample (prompt has full copy).
        /// </summary>
        public static string OversizedJsonFileSampleError(long actualBytes, string fileName = null)
        {
            var name = string.IsNullOrWhiteSpace(fileName) ? "JSON file" : fileName.Trim();
            var mb = actualBytes / (1024.0 * 1024.0);
            var sizeLabel = mb >= 1.0
                ? "~" + mb.ToString("0.#") + " MB"
                : "~" + (actualBytes / 1024.0).ToString("0.#") + " KB";
            return "JSON file sample too large for AI Import Setting setup: `" + name + "` is " + sizeLabel
                + " (" + actualBytes + " bytes), limit is " + MaxJsonFileSampleBytes + " bytes (500 KB). "
                + "AI only configures Import Setting + JSON↔table mapping — keep every property and at least 1 record (ideally 1–5) for types; omit bulk rows. "
                + "Use the full file later for runtime import. Tell the user briefly, then call import_cfg_pick_json_sample() with NO suggestedPath to open upload now (do not ask_user for a path menu).";
        }

        /// <summary>
        /// Tool Error for oversized Excel file samples. Agent should ask_user for a minimized sample (prompt has full copy).
        /// </summary>
        public static string OversizedExcelFileSampleError(long actualBytes, string fileName = null)
        {
            var name = string.IsNullOrWhiteSpace(fileName) ? "Excel file" : fileName.Trim();
            var mb = actualBytes / (1024.0 * 1024.0);
            var sizeLabel = mb >= 1.0
                ? "~" + mb.ToString("0.#") + " MB"
                : "~" + (actualBytes / 1024.0).ToString("0.#") + " KB";
            return "Excel file sample too large for AI Import Setting setup: `" + name + "` is " + sizeLabel
                + " (" + actualBytes + " bytes), limit is " + MaxExcelFileSampleBytes + " bytes (500 KB). "
                + "AI only needs sheets/columns + types — keep all intended columns and header + about 5–20 data rows per sheet. "
                + "Use the full workbook later for runtime import. Tell the user briefly and have them upload a minimized Excel sample now (do not list Import Settings as ask_user options).";
        }

        public static string MappingCodeForKind(string kind)
        {
            if (string.Equals(kind, KindApi, StringComparison.OrdinalIgnoreCase))
                return EmAppIntergrationSettingParameterUsageType.ApiTableImportSetting.ToString();
            if (string.Equals(kind, KindJson, StringComparison.OrdinalIgnoreCase))
                return EmAppIntergrationSettingParameterUsageType.JsonFileTableImportSetting.ToString();
            return null;
        }

        public static bool IsJsonOrApiImport(AppIntergrationSettingParameterExDto dto)
        {
            if (dto == null) return false;
            var code = dto.MappingInternalCode ?? "";
            return string.Equals(code, EmAppIntergrationSettingParameterUsageType.JsonFileTableImportSetting.ToString(), StringComparison.OrdinalIgnoreCase)
                || string.Equals(code, EmAppIntergrationSettingParameterUsageType.ApiTableImportSetting.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        public static string KindOf(AppIntergrationSettingParameterExDto dto)
        {
            if (dto == null) return null;
            if (string.Equals(dto.MappingInternalCode, EmAppIntergrationSettingParameterUsageType.ApiTableImportSetting.ToString(), StringComparison.OrdinalIgnoreCase))
                return KindApi;
            if (string.Equals(dto.MappingInternalCode, EmAppIntergrationSettingParameterUsageType.JsonFileTableImportSetting.ToString(), StringComparison.OrdinalIgnoreCase))
                return KindJson;
            return null;
        }

        /// <summary>True when HostContext is the Import Setting visual editor (left pane), not list/chat-only.</summary>
        public static bool IsImportSettingEditorHost(string hostContextJson)
        {
            if (string.IsNullOrWhiteSpace(hostContextJson)) return false;
            try
            {
                var jo = JObject.Parse(hostContextJson);
                var mode = (jo.Value<string>("mode") ?? "").Trim();
                return string.Equals(mode, "editor", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// After apply_mapping_patch: next steps depend on whether the left Import Setting editor is open.
        /// Chat-only / Auto-suggest: finish the recommended path (Sync → Test Import) without left-editor Review asks.
        /// </summary>
        public static string PostMappingSyncAskNext(bool editorOpen)
        {
            if (editorOpen)
            {
                return "Left editor is open — Process Mode / Logical Keys should show in the left grid NOW. " +
                       "Briefly note Logical Keys. ONLY THEN ONE ask_user: " +
                       "(A) I will review/adjust tables, columns, Logical Keys in the left editor — wait for me; " +
                       "(B) Looks good — Synchronize Table Structure now; " +
                       "(C) Stop here. " +
                       "Do NOT ask Review/Sync before the left pane reflects mapping. " +
                       "If B: import_cfg_inspect_staging_tables then import_cfg_ensure_tables → request_import_setting_reload. If C: STOP.";
            }

            return "HostContext is NOT Import Setting editor (Auto-suggest / chat-only / Workflow branch — no left mapping UI). " +
                   "User already chose the recommended mapping path — finish it end-to-end NOW without pausing for UI review. " +
                   "✗ FORBIDDEN ask_user: 'review/adjust in the left editor', 'Open Import Setting Editor', Sync-only menus, Stop forks, or Open Preview Tables. " +
                   "✓ Immediately continue in this same turn / next tools: " +
                   "1) import_cfg_inspect_staging_tables; " +
                   "2) import_cfg_ensure_tables (use tool HITL confirmed=true after preview; if existing tables ask Drop|Modify|Leave only when inspect requires it); " +
                   "3) import_cfg_test_import (tool HITL confirmed=true after preview); " +
                   "4) On success: ✗ FORBIDDEN Open Preview Tables (no left editor) — propose_specialist_handoff(returnToCaller=true, seedGoal=settingParameterId + tables + remaining trunk). " +
                   "Only STOP or ask_user if ensure_tables / test_import fails.";
        }

        public static object MappingSummary(AppIntergrationSettingParameterExDto dto, string nodeFilter = null, int? takeNodes = null)
        {
            var mapping = dto?.SchemaDataSetMappingDto;
            var nodes = mapping?.NodeSettingDtoList ?? new List<SchemaDataSetMappingDefinitionDto>();
            IEnumerable<SchemaDataSetMappingDefinitionDto> query = nodes;
            if (!string.IsNullOrWhiteSpace(nodeFilter))
            {
                var f = nodeFilter.Trim();
                query = nodes.Where(n =>
                    string.Equals(n.NodeName, f, StringComparison.OrdinalIgnoreCase)
                    || (n.NodeName != null && n.NodeName.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0));
            }
            var take = takeNodes.GetValueOrDefault(80);
            if (take < 1) take = 80;
            if (take > 200) take = 200;

            var list = query.Take(take).Select(n =>
            {
                var props = n.Properties ?? new List<SchemaDataSetMappingDefinitionPropertyDto>();
                object detail = null;
                if (!string.IsNullOrWhiteSpace(nodeFilter)
                    && string.Equals(n.NodeName, nodeFilter.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    detail = props.Select(p => new
                    {
                        name = p.PropertyName,
                        type = p.Type,
                        overwriteType = p.OverwirtType,
                        isLogicalKey = p.IsLogicalKey,
                        isCreateColumn = p.IsCreateColumn
                    }).ToList();
                }
                return new
                {
                    node = n.NodeName,
                    processMode = n.ProcessMode,
                    processModeName = ProcessModeName(n.ProcessMode),
                    table = n.MappingToTableName,
                    rollUpToParent = n.RollUpToParentNodeName,
                    isSingleField = n.IsSingleField,
                    propertyCount = props.Count,
                    createColumnCount = props.Count(p => p.IsCreateColumn),
                    logicalKeys = props.Where(p => p.IsLogicalKey).Select(p => p.PropertyName).ToList(),
                    columns = detail
                };
            }).ToList();

            return new
            {
                settingParameterId = dto?.Id == null ? (int?)null : Convert.ToInt32(dto.Id),
                kind = KindOf(dto),
                actionCode = dto?.ActionCode,
                tablePrefix = dto?.TablePrefix,
                dataSourceId = dto?.DataSourceId,
                rootNodeName = mapping?.RootNodeName,
                tables = mapping?.GeneratedTableNameList,
                nodeCount = nodes.Count,
                returned = list.Count,
                nodes = list,
                note = "Full SchemaDataSetMapping is omitted (can be multi-MB). Pass node= exact NodeName for column details."
            };
        }

        public static string ProcessModeName(int? mode) => mode switch
        {
            1 => "CreateTable",
            2 => "AggregateToParent",
            3 => "SerializeToParent",
            4 => "MapToExistingTable",
            0 => "Ignore",
            _ => mode?.ToString() ?? "unset"
        };

        /// <summary>Walk sample JSON into a compact tree with suggested process modes.</summary>
        public static object AnalyzeSampleJson(string sampleJson, int maxDepth = 6, int maxChildren = 40)
        {
            if (string.IsNullOrWhiteSpace(sampleJson))
                return new { error = "sampleJson is empty." };
            JToken root;
            try { root = JToken.Parse(sampleJson); }
            catch (Exception ex) { return new { error = "Invalid JSON: " + ex.Message }; }

            var nodes = new List<object>();
            Walk(root, "", "root", 0, maxDepth, maxChildren, nodes, null);

            return new
            {
                rootType = root.Type.ToString(),
                nodeCount = nodes.Count,
                suggestions = nodes,
                heuristics =
                    "Arrays of objects with fields → CreateTable. Nested objects with scalars → AggregateToParent. " +
                    "Primitive arrays / nodes with zero scalar fields → Ignore (never CreateTable). " +
                    "Prefer 1 root entity table + a few array children that have columns."
            };
        }

        static void Walk(JToken token, string path, string name, int depth, int maxDepth, int maxChildren, List<object> outNodes, string parentPath)
        {
            if (depth > maxDepth || outNodes.Count >= 120) return;

            if (token is JObject obj)
            {
                var props = obj.Properties().Take(maxChildren).ToList();
                int scalar = props.Count(p => p.Value is JValue);
                int objects = props.Count(p => p.Value is JObject);
                int arrays = props.Count(p => p.Value is JArray);
                string suggestion = depth == 0
                    ? "CreateTable"
                    : (scalar == 0
                        ? "Ignore"
                        : (scalar > 0 && arrays == 0 && objects <= 2 ? "AggregateToParent" : (objects + arrays > 0 ? "CreateTableOrIgnore" : "AggregateToParent")));
                string reason = depth == 0
                    ? "Root object / entity."
                    : (scalar == 0
                        ? "No scalar fields — Ignore (never Create Table)."
                        : (arrays > 0
                            ? "Contains arrays — likely child tables or ignore nested arrays."
                            : "Scalar-heavy object — good Aggregate into parent."));

                outNodes.Add(new
                {
                    path = string.IsNullOrEmpty(path) ? name : path,
                    name,
                    kind = "Object",
                    parent = parentPath,
                    depth,
                    scalarProps = scalar,
                    objectProps = objects,
                    arrayProps = arrays,
                    suggestedProcessMode = suggestion,
                    reason
                });

                foreach (var p in props)
                {
                    var childPath = string.IsNullOrEmpty(path) ? p.Name : path + "." + p.Name;
                    Walk(p.Value, childPath, p.Name, depth + 1, maxDepth, maxChildren, outNodes, string.IsNullOrEmpty(path) ? name : path);
                }
            }
            else if (token is JArray arr)
            {
                var first = arr.FirstOrDefault(t => t is JObject) as JObject;
                int itemScalar = first?.Properties().Count(p => p.Value is JValue) ?? 0;
                int sampleCount = Math.Min(arr.Count, 3);
                string arrMode = first != null && itemScalar > 0 ? "CreateTable" : "Ignore";
                string arrReason = first == null
                    ? "Primitive array — Ignore (never Create Table; no column fields)."
                    : (itemScalar > 0
                        ? "Array of objects with fields — typical Create New Table (FK to parent)."
                        : "Array of objects with no scalar fields — Ignore (never Create Table).");
                outNodes.Add(new
                {
                    path = string.IsNullOrEmpty(path) ? name : path,
                    name,
                    kind = "Array",
                    parent = parentPath,
                    depth,
                    itemCountSample = arr.Count,
                    itemIsObject = first != null,
                    itemScalarProps = itemScalar,
                    suggestedProcessMode = arrMode,
                    reason = arrReason
                });
                if (first != null)
                {
                    var itemPath = (string.IsNullOrEmpty(path) ? name : path) + "[]";
                    Walk(first, itemPath, name + "Item", depth + 1, maxDepth, maxChildren, outNodes, string.IsNullOrEmpty(path) ? name : path);
                }
                _ = sampleCount;
            }
        }

        /// <summary>Scalar / column-worthy properties only (not Array/Object/None navigation).</summary>
        static int CountColumnWorthyProperties(SchemaDataSetMappingDefinitionDto n)
        {
            if (n?.Properties == null || n.Properties.Count == 0) return 0;
            return n.Properties.Count(IsColumnWorthyProperty);
        }

        static bool IsColumnWorthyProperty(SchemaDataSetMappingDefinitionPropertyDto p)
        {
            if (p == null || string.IsNullOrWhiteSpace(p.PropertyName)) return false;
            var t = (p.Type ?? "").Trim();
            if (string.Equals(t, "Array", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(t, "Object", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(t, "None", StringComparison.OrdinalIgnoreCase)) return false;
            // Staging FK helper columns — never treat as business logical keys.
            if (string.Equals(p.PropertyName, "ForeginKeyId", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(p.PropertyName, "InternalKeyId", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(p.PropertyName, "InternalForeginKeyId", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(p.PropertyName, "ExternalKeyId", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(p.PropertyName, "ExternalForeginKeyId", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        static bool LooksLikeIntegerType(string type) =>
            string.Equals((type ?? "").Trim(), "Integer", StringComparison.OrdinalIgnoreCase)
            || string.Equals((type ?? "").Trim(), "Int", StringComparison.OrdinalIgnoreCase)
            || string.Equals((type ?? "").Trim(), "Long", StringComparison.OrdinalIgnoreCase);

        /// <summary>True when a JSON number/string integer is outside SQL int (Int32) range.</summary>
        static bool JsonIntegerExceedsInt32(JToken tok)
        {
            if (tok == null || tok.Type == JTokenType.Null) return false;
            if (tok.Type == JTokenType.Integer)
            {
                try
                {
                    var v = tok.Value<long>();
                    return v > int.MaxValue || v < int.MinValue;
                }
                catch
                {
                    return true;
                }
            }
            if (tok.Type == JTokenType.Float)
            {
                try
                {
                    var d = tok.Value<double>();
                    return d > int.MaxValue || d < int.MinValue;
                }
                catch { return false; }
            }
            if (tok.Type == JTokenType.String
                && long.TryParse(tok.ToString(), System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed > int.MaxValue || parsed < int.MinValue;
            }
            return false;
        }

        static void ScanTreeForBigintPropertyNames(JToken token, HashSet<string> need, int depth, int maxDepth = 10)
        {
            if (token == null || depth > maxDepth || need.Count > 80) return;
            if (token is JObject obj)
            {
                foreach (var p in obj.Properties())
                {
                    if (JsonIntegerExceedsInt32(p.Value))
                        need.Add(p.Name);
                    else
                        ScanTreeForBigintPropertyNames(p.Value, need, depth + 1, maxDepth);
                }
            }
            else if (token is JArray arr)
            {
                foreach (var item in arr.Take(40))
                    ScanTreeForBigintPropertyNames(item, need, depth + 1, maxDepth);
            }
        }

        /// <summary>
        /// From sample JSON: which properties on a node need Overwrite Type=bigint
        /// (any observed value outside Int32). Most ints stay default — do NOT blanket-bigint.
        /// </summary>
        static HashSet<string> PropertiesNeedingBigintFromSample(string nodeName, string sampleJson, int maxObjects = 40)
        {
            var need = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(sampleJson) || string.IsNullOrWhiteSpace(nodeName)) return need;
            JToken root;
            try { root = JToken.Parse(sampleJson); }
            catch { return need; }

            var leaf = nodeName;
            var idx = leaf.LastIndexOf("___", StringComparison.Ordinal);
            if (idx >= 0) leaf = leaf.Substring(idx + 3);

            var objects = new List<JObject>();
            CollectNamedArrayObjects(root, leaf, objects, 0, maxObjects);
            if (objects.Count == 0 && root is JArray rootArr)
            {
                foreach (var item in rootArr.OfType<JObject>().Take(maxObjects))
                    objects.Add(item);
            }
            if (objects.Count == 0 && root is JObject rootObj)
                objects.Add(rootObj);

            foreach (var o in objects)
            {
                foreach (var p in o.Properties())
                {
                    if (need.Contains(p.Name)) continue;
                    if (JsonIntegerExceedsInt32(p.Value))
                        need.Add(p.Name);
                }
            }

            // Fallback only if this node had no sample objects: scan tree, but caller still filters by Integer-typed props.
            if (need.Count == 0 && objects.Count == 0)
                ScanTreeForBigintPropertyNames(root, need, 0);

            return need;
        }

        /// <summary>
        /// TSql generator recognizes Overwrite Type "long" (UI: Long Integer) → SQL bigint.
        /// Legacy agent writes used "bigint", which previously fell through to int — normalize both to "long".
        /// </summary>
        public static int NormalizeOverwriteTypesForSqlGenerator(AppIntergrationSettingParameterExDto dto)
        {
            int fixedCount = 0;
            var nodes = dto?.SchemaDataSetMappingDto?.NodeSettingDtoList;
            if (nodes == null) return 0;
            foreach (var n in nodes)
            {
                if (n?.Properties == null) continue;
                foreach (var prop in n.Properties)
                {
                    var ow = (prop.OverwirtType ?? "").Trim();
                    if (string.Equals(ow, "bigint", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(ow, "int64", StringComparison.OrdinalIgnoreCase))
                    {
                        prop.OverwirtType = "long";
                        fixedCount++;
                    }
                }
            }
            return fixedCount;
        }

        /// <summary>
        /// At mapping-apply time: set OverwirtType=long (UI Long Integer → SQL bigint) for CreateTable columns
        /// whose sample values exceed Int32. Must happen here (not during Import). Returns "node.column" applied.
        /// </summary>
        public static List<string> ApplySampleDrivenBigintOverwrites(AppIntergrationSettingParameterExDto dto)
        {
            var applied = new List<string>();
            var sample = dto?.JsonSampleData;
            var nodes = dto?.SchemaDataSetMappingDto?.NodeSettingDtoList;
            if (string.IsNullOrWhiteSpace(sample) || nodes == null) return applied;

            NormalizeOverwriteTypesForSqlGenerator(dto);

            foreach (var n in nodes)
            {
                if (string.IsNullOrWhiteSpace(n.NodeName) || n.Properties == null) continue;
                var mode = n.ProcessMode.GetValueOrDefault(0);
                if (mode != (int)EmAppSchemaDataSetMappingNodeProcessMode.CreateTable
                    && mode != (int)EmAppSchemaDataSetMappingNodeProcessMode.MapToExistingTable)
                    continue;

                var needBigint = PropertiesNeedingBigintFromSample(n.NodeName, sample);
                if (needBigint.Count == 0) continue;

                foreach (var prop in n.Properties.Where(IsColumnWorthyProperty))
                {
                    if (!needBigint.Contains(prop.PropertyName)) continue;
                    // Only upgrade integer-like defaults; leave string/max alone.
                    if (!LooksLikeIntegerType(prop.Type) && !string.IsNullOrWhiteSpace(prop.Type)
                        && !string.Equals(prop.Type, "Number", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var ow = (prop.OverwirtType ?? "").Trim();
                    if (string.Equals(ow, "long", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(ow, "bigint", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!string.IsNullOrWhiteSpace(ow)
                        && !string.Equals(ow, "int", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(ow, "integer", StringComparison.OrdinalIgnoreCase))
                        continue;

                    // Must be "long" — UI PROPERTY_FORMAT_LIST Id and TSqlTypeResolver.ResolveInteger.
                    prop.OverwirtType = "long";
                    applied.Add(n.NodeName + "." + prop.PropertyName);
                }
            }
            return applied;
        }

        static readonly string[] PreferredLogicalKeyNames =
        {
            "id", "sku", "handle", "code", "key", "uuid", "guid",
            "external_id", "externalid", "product_id", "variant_id",
            "admin_graphql_api_id", "name", "title"
        };

        /// <summary>
        /// Suggest Logical Key column names for a CreateTable node from property names + optional sample uniqueness.
        /// </summary>
        public static List<string> ProposeLogicalKeysForNode(SchemaDataSetMappingDefinitionDto n, string sampleJson = null)
        {
            var props = (n?.Properties ?? new List<SchemaDataSetMappingDefinitionPropertyDto>())
                .Where(IsColumnWorthyProperty)
                .ToList();
            if (props.Count == 0) return new List<string>();

            foreach (var pref in PreferredLogicalKeyNames)
            {
                var hit = props.FirstOrDefault(p => string.Equals(p.PropertyName, pref, StringComparison.OrdinalIgnoreCase));
                if (hit != null)
                    return new List<string> { hit.PropertyName };
            }

            var endsWithId = props.FirstOrDefault(p =>
                p.PropertyName.EndsWith("Id", StringComparison.OrdinalIgnoreCase)
                || p.PropertyName.EndsWith("_id", StringComparison.OrdinalIgnoreCase));
            if (endsWithId != null)
                return new List<string> { endsWithId.PropertyName };

            // Optional: from sample, pick first scalar field that looks unique across sibling objects for this node leaf name.
            var fromSample = ProposeLogicalKeyFromSample(n.NodeName, props.Select(p => p.PropertyName).ToList(), sampleJson);
            if (fromSample != null)
                return new List<string> { fromSample };

            // Weak fallback — first column; agent must tell user to verify.
            return new List<string> { props[0].PropertyName };
        }

        static string ProposeLogicalKeyFromSample(string nodeName, List<string> propNames, string sampleJson)
        {
            if (string.IsNullOrWhiteSpace(sampleJson) || propNames == null || propNames.Count == 0) return null;
            JToken root;
            try { root = JToken.Parse(sampleJson); }
            catch { return null; }

            var leaf = nodeName ?? "";
            var idx = leaf.LastIndexOf("___", StringComparison.Ordinal);
            if (idx >= 0) leaf = leaf.Substring(idx + 3);
            if (string.IsNullOrWhiteSpace(leaf)) return null;

            var objects = new List<JObject>();
            CollectNamedArrayObjects(root, leaf, objects, 0, 40);
            if (objects.Count < 2) return null;

            foreach (var name in propNames)
            {
                var values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool allPresent = true;
                foreach (var o in objects)
                {
                    var tok = o.Properties()
                        .FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                        ?.Value;
                    if (tok == null || tok.Type == JTokenType.Null)
                    {
                        allPresent = false;
                        break;
                    }
                    if (tok is JValue)
                        values.Add(tok.ToString());
                    else
                    {
                        allPresent = false;
                        break;
                    }
                }
                if (allPresent && values.Count == objects.Count)
                    return name;
            }
            return null;
        }

        static void CollectNamedArrayObjects(JToken token, string arrayName, List<JObject> outObjects, int depth, int max)
        {
            if (token == null || depth > 12 || outObjects.Count >= max) return;
            if (token is JObject obj)
            {
                foreach (var p in obj.Properties())
                {
                    if (string.Equals(p.Name, arrayName, StringComparison.OrdinalIgnoreCase) && p.Value is JArray arrMatch)
                    {
                        foreach (var item in arrMatch.OfType<JObject>())
                        {
                            outObjects.Add(item);
                            if (outObjects.Count >= max) return;
                        }
                    }
                    else
                        CollectNamedArrayObjects(p.Value, arrayName, outObjects, depth + 1, max);
                }
            }
            else if (token is JArray arr)
            {
                foreach (var item in arr.Take(20))
                    CollectNamedArrayObjects(item, arrayName, outObjects, depth + 1, max);
            }
        }

        public static object ProposeMapping(AppIntergrationSettingParameterExDto dto, string preference = null)
        {
            var mapping = dto?.SchemaDataSetMappingDto;
            var nodes = mapping?.NodeSettingDtoList ?? new List<SchemaDataSetMappingDefinitionDto>();
            var pref = (preference ?? "").ToLowerInvariant();
            bool preferLean = pref.Contains("lean") || pref.Contains("minimal") || pref.Contains("partial") || pref.Contains("精简");
            var sampleJson = dto?.JsonSampleData;

            var patches = new List<object>();
            var logicalKeyPlan = new List<object>();
            var createTableLines = new List<string>();
            var ignoreLeafNames = new List<string>();
            string LeafName(string node)
            {
                if (string.IsNullOrWhiteSpace(node)) return node ?? "";
                var i = node.LastIndexOf("___", StringComparison.Ordinal);
                return i >= 0 ? node.Substring(i + 3) : node;
            }
            foreach (var n in nodes)
            {
                if (string.IsNullOrWhiteSpace(n.NodeName)) continue;
                var parts = n.NodeName.Split(new[] { "___" }, StringSplitOptions.None);
                bool isRootish = parts.Length <= 1;
                bool looksArrayChild = parts.Length >= 2;
                bool isRoot = isRootish
                    || string.Equals(n.NodeName, mapping?.RootNodeName, StringComparison.OrdinalIgnoreCase);
                int columnProps = CountColumnWorthyProperties(n);
                int mode;
                string reason;
                // Never Create Table for nodes with no column fields (e.g. primitive arrays like options.values).
                if (!isRoot && columnProps == 0)
                {
                    mode = (int)EmAppSchemaDataSetMappingNodeProcessMode.Ignore;
                    reason = "No scalar/column fields — do not Create Table (empty or navigation-only node).";
                }
                else if (isRoot)
                {
                    mode = (int)EmAppSchemaDataSetMappingNodeProcessMode.CreateTable;
                    reason = "Root / primary entity.";
                }
                else if (preferLean && parts.Length > 2)
                {
                    mode = (int)EmAppSchemaDataSetMappingNodeProcessMode.Ignore;
                    reason = "Lean plan: deep nodes ignored.";
                }
                else if (columnProps > 0 && n.Properties != null && n.Properties.All(p =>
                             p.Type != "Array" && p.Type != "None" && p.Type != "Object"))
                {
                    mode = (int)EmAppSchemaDataSetMappingNodeProcessMode.RollUpToParent;
                    reason = "Scalar-only object → Aggregate To Parent.";
                }
                else if (looksArrayChild && columnProps > 0)
                {
                    mode = preferLean && parts.Length > 2
                        ? (int)EmAppSchemaDataSetMappingNodeProcessMode.Ignore
                        : (int)EmAppSchemaDataSetMappingNodeProcessMode.CreateTable;
                    reason = mode == 1 ? "Array/child with fields → Create Table." : "Lean: ignore deep child.";
                }
                else
                {
                    mode = (int)EmAppSchemaDataSetMappingNodeProcessMode.Ignore;
                    reason = "Default Ignore — confirm with user.";
                }

                string parent = null;
                if (mode == (int)EmAppSchemaDataSetMappingNodeProcessMode.RollUpToParent)
                {
                    var idx = n.NodeName.LastIndexOf("___", StringComparison.Ordinal);
                    if (idx > 0) parent = n.NodeName.Substring(0, idx);
                }

                string table = mode == (int)EmAppSchemaDataSetMappingNodeProcessMode.CreateTable
                    ? (string.IsNullOrWhiteSpace(n.MappingToTableName) ? n.NodeName.Replace("___", "_") : n.MappingToTableName)
                    : null;

                List<string> logicalKeys = null;
                string keyReason = null;
                List<object> columnPatches = null;
                if (mode == (int)EmAppSchemaDataSetMappingNodeProcessMode.CreateTable)
                {
                    logicalKeys = ProposeLogicalKeysForNode(n, sampleJson);
                    keyReason = logicalKeys.Count > 0
                        ? "Logical Key candidate(s): " + string.Join(", ", logicalKeys) + " (from field names / sample uniqueness — verify before Sync)."
                        : "No Logical Key candidate — user must set Is Logical Key before Sync/Import.";
                    reason = reason + " " + keyReason;

                    // ALL columns: Overwrite Type=long (UI Long Integer → SQL bigint) when sample exceeds Int32.
                    var bigintFromSample = PropertiesNeedingBigintFromSample(n.NodeName, sampleJson);
                    columnPatches = new List<object>();
                    foreach (var prop in (n.Properties ?? new List<SchemaDataSetMappingDefinitionPropertyDto>()).Where(IsColumnWorthyProperty))
                    {
                        bool isKey = logicalKeys != null
                            && logicalKeys.Any(k => string.Equals(k, prop.PropertyName, StringComparison.OrdinalIgnoreCase));
                        bool needsBigint = bigintFromSample.Contains(prop.PropertyName);
                        if (!isKey && !needsBigint) continue;
                        if (needsBigint)
                        {
                            columnPatches.Add(new
                            {
                                name = prop.PropertyName,
                                isLogicalKey = isKey,
                                overwriteType = "long"
                            });
                        }
                        else if (isKey)
                        {
                            columnPatches.Add(new
                            {
                                name = prop.PropertyName,
                                isLogicalKey = true
                            });
                        }
                    }
                    if (columnPatches.Count == 0) columnPatches = null;
                    else if (bigintFromSample.Count > 0)
                        reason += " Sample values exceed Int32 → Overwrite Type long (SQL bigint) for: "
                            + string.Join(", ", bigintFromSample.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)) + ".";
                }

                patches.Add(new
                {
                    node = n.NodeName,
                    processMode = mode,
                    processModeName = ProcessModeName(mode),
                    rollUpToParentNodeName = parent,
                    mappingToTableName = table,
                    logicalKeys,
                    columns = columnPatches,
                    reason
                });

                if (mode == (int)EmAppSchemaDataSetMappingNodeProcessMode.CreateTable)
                {
                    // ask_user option text: table + Logical Key only — do NOT mention Overwrite Type here.
                    var keyLabel = logicalKeys != null && logicalKeys.Count > 0
                        ? string.Join(", ", logicalKeys)
                        : "(set manually)";
                    createTableLines.Add("• " + LeafName(n.NodeName) + " — Key: " + keyLabel);
                }
                else if (mode == (int)EmAppSchemaDataSetMappingNodeProcessMode.Ignore
                         && n.NodeName.IndexOf("___", StringComparison.Ordinal) >= 0
                         && ignoreLeafNames.Count < 8)
                {
                    var leaf = LeafName(n.NodeName);
                    if (!ignoreLeafNames.Contains(leaf, StringComparer.OrdinalIgnoreCase))
                        ignoreLeafNames.Add(leaf);
                }

                if (logicalKeys != null && logicalKeys.Count > 0)
                {
                    logicalKeyPlan.Add(new
                    {
                        node = n.NodeName,
                        table,
                        logicalKeys,
                        note = keyReason
                    });
                }
            }

            var fullPlanDisplay = "Plan 1 (Full Normalized Relational):\n"
                + string.Join("\n", createTableLines)
                + (ignoreLeafNames.Count > 0
                    ? "\nIgnore:\n" + string.Join("\n", ignoreLeafNames.Select(x => "• " + x))
                    : "");

            var coreOnly = createTableLines.Take(Math.Min(2, createTableLines.Count)).ToList();
            var leanPlanDisplay = "Plan 2 (Core Entities Only):\n"
                + string.Join("\n", coreOnly)
                + (createTableLines.Count > coreOnly.Count
                    ? "\nIgnore deeper tables:\n" + string.Join("\n",
                        createTableLines.Skip(coreOnly.Count).Select(r => "• " + r.TrimStart('•', ' ').Split(new[] { " — Key:" }, StringSplitOptions.None)[0].Trim() + " (skipped)"))
                    : "");

            return new
            {
                settingParameterId = Convert.ToInt32(dto.Id),
                preference = preference,
                patchCount = patches.Count,
                patches,
                logicalKeyPlan,
                suggestedAskUserOptions = new object[]
                {
                    new { id = "plan_full", display = fullPlanDisplay },
                    new { id = "plan_core", display = leanPlanDisplay },
                    new { id = "manual", display = "I will configure myself in the editor" }
                },
                next = "ask_user using suggestedAskUserOptions Display as-is (multi-line: title + ONE table per line '• products — Key: id'). " +
                       "Do NOT mention Overwrite Type / bigint in option text — only table + Logical Key. " +
                       "Do NOT pack tables into one comma-separated sentence. " +
                       "Never CreateTable nodes with zero scalar fields. " +
                       "When user picks a plan: import_cfg_apply_mapping_patch(confirmed=true, patchesJson=<this patches> OR planPreference=plan_full|plan_core). " +
                       "If patchesJson is omitted, apply regenerates the recommended proposal (plan_full by default). " +
                       "Then follow apply_mapping_patch.next (editor vs chat-only Sync path)."
            };
        }

        /// <summary>Pull patches JArray from <see cref="ProposeMapping"/> anonymous result.</summary>
        public static JArray ExtractPatchesArray(object proposeMappingResult)
        {
            if (proposeMappingResult == null) return null;
            try
            {
                var jo = proposeMappingResult as JObject ?? JObject.FromObject(proposeMappingResult);
                var arr = jo["patches"] as JArray ?? jo["Patches"] as JArray;
                return arr != null && arr.Count > 0 ? arr : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Apply node patches. Returns null on success, else error message. Never returns full mapping.</summary>
        public static string ApplyMappingPatch(AppIntergrationSettingParameterExDto dto, JArray patches, string tablePrefix, out int appliedCount)
            => ApplyMappingPatch(dto, patches, tablePrefix, out appliedCount, out _);

        /// <summary>Apply node patches. Also applies sample-driven bigint Overwrite Types before save.</summary>
        public static string ApplyMappingPatch(
            AppIntergrationSettingParameterExDto dto,
            JArray patches,
            string tablePrefix,
            out int appliedCount,
            out List<string> bigintOverwrites)
        {
            appliedCount = 0;
            bigintOverwrites = new List<string>();
            if (dto?.SchemaDataSetMappingDto?.NodeSettingDtoList == null)
                return "Setting has no NodeSettingDtoList.";
            if ((patches == null || patches.Count == 0) && string.IsNullOrWhiteSpace(tablePrefix))
                return "patchesJson or tablePrefix is required.";

            var dict = dto.SchemaDataSetMappingDto.NodeSettingDtoList
                .Where(n => !string.IsNullOrWhiteSpace(n.NodeName))
                .GroupBy(n => n.NodeName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            if (patches != null)
            {
                foreach (var p in patches)
                {
                    if (p is not JObject jo) continue;
                    var node = (jo["node"] ?? jo["NodeName"])?.ToString();
                    if (string.IsNullOrWhiteSpace(node) || !dict.TryGetValue(node, out var n)) continue;

                    if (jo["processMode"] != null || jo["ProcessMode"] != null)
                    {
                        var modeTok = jo["processMode"] ?? jo["ProcessMode"];
                        int? mode = modeTok.Type == JTokenType.Integer ? modeTok.Value<int>() : (int?)null;
                        if (mode.HasValue)
                        {
                            n.ProcessMode = mode;
                            if (mode == (int)EmAppSchemaDataSetMappingNodeProcessMode.RollUpToParent)
                            {
                                var parent = (jo["rollUpToParentNodeName"] ?? jo["RollUpToParentNodeName"])?.ToString();
                                if (string.IsNullOrWhiteSpace(parent))
                                {
                                    var idx = n.NodeName.LastIndexOf("___", StringComparison.Ordinal);
                                    parent = idx > 0 ? n.NodeName.Substring(0, idx) : null;
                                }
                                n.RollUpToParentNodeName = parent;
                            }
                            else
                            {
                                n.RollUpToParentNodeName = null;
                            }
                        }
                    }
                    if (jo["mappingToTableName"] != null || jo["MappingToTableName"] != null)
                        n.MappingToTableName = (jo["mappingToTableName"] ?? jo["MappingToTableName"])?.ToString();
                    if (jo["rollUpToParentNodeName"] != null || jo["RollUpToParentNodeName"] != null)
                        n.RollUpToParentNodeName = (jo["rollUpToParentNodeName"] ?? jo["RollUpToParentNodeName"])?.ToString();

                    // Shorthand: logicalKeys: ["id","sku"] — sets IsLogical Key on those columns and clears others.
                    // Do NOT auto-bigint here — Overwrite Type comes from columns[].overwriteType (sample-driven).
                    var lkTok = jo["logicalKeys"] ?? jo["LogicalKeys"];
                    if (lkTok is JArray lkArr && n.Properties != null)
                    {
                        var names = new HashSet<string>(
                            lkArr.Select(t => t?.ToString()).Where(s => !string.IsNullOrWhiteSpace(s)),
                            StringComparer.OrdinalIgnoreCase);
                        foreach (var prop in n.Properties)
                        {
                            if (!IsColumnWorthyProperty(prop)) continue;
                            prop.IsLogicalKey = names.Contains(prop.PropertyName);
                        }
                    }

                    if (jo["columns"] is JArray cols && n.Properties != null)
                    {
                        foreach (var c in cols.OfType<JObject>())
                        {
                            var cname = (c["name"] ?? c["PropertyName"])?.ToString();
                            if (string.IsNullOrWhiteSpace(cname)) continue;
                            var prop = n.Properties.FirstOrDefault(x => string.Equals(x.PropertyName, cname, StringComparison.OrdinalIgnoreCase));
                            if (prop == null) continue;
                            if (c["isCreateColumn"] != null) prop.IsCreateColumn = c["isCreateColumn"].Value<bool>();
                            if (c["isLogicalKey"] != null) prop.IsLogicalKey = c["isLogicalKey"].Value<bool>();
                            if (c["overwriteType"] != null)
                            {
                                var ot = (c["overwriteType"]?.ToString() ?? "").Trim();
                                // Generator + UI use "long"; coerce legacy "bigint".
                                if (string.Equals(ot, "bigint", StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(ot, "int64", StringComparison.OrdinalIgnoreCase))
                                    ot = "long";
                                prop.OverwirtType = ot;
                            }
                        }
                    }
                    appliedCount++;
                }
            }

            if (!string.IsNullOrWhiteSpace(tablePrefix))
                dto.TablePrefix = tablePrefix.Trim();

            if (appliedCount == 0 && string.IsNullOrWhiteSpace(tablePrefix))
                return "No matching nodes to patch (check node names) and no tablePrefix.";

            // Sample-driven Overwrite Type=long (SQL bigint) MUST be applied at mapping time (before Sync/Import).
            // Do not rely on the agent remembering columns[].overwriteType — they often omit it.
            bigintOverwrites = ApplySampleDrivenBigintOverwrites(dto);

            // Persist SchemaDataSetMapping as the same DTO JSON the editor Save uses (includes HierachyNodeNameList).
            // NEVER use GenerateSchemaDataSetMappingJsonStringFromMappingDto here — that NJsonSchema format
            // deserializes without HierachyNodeNameList and the editor shows an empty JSON tree.
            var schemaJson = Newtonsoft.Json.JsonConvert.SerializeObject(dto.SchemaDataSetMappingDto);
            if (string.IsNullOrWhiteSpace(schemaJson) || schemaJson == "null")
                return "Failed to serialize SchemaDataSetMappingDto after patch.";

            var saveMap = DataExchangeSettingBL.UpdateSchemaMapping(Convert.ToInt32(dto.Id), schemaJson);
            if (saveMap.HasErrors)
                return ApiIntegrationConfigBL.ValidationMessages(saveMap) ?? "UpdateSchemaMapping failed.";

            if (!string.IsNullOrWhiteSpace(tablePrefix))
            {
                var fresh = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(dto.Id);
                if (fresh != null)
                {
                    fresh.TablePrefix = tablePrefix.Trim();
                    fresh.IsModified = true;
                    var saveDto = AppIntergrationSettingBL.SaveAppIntergrationSettingParameterExDto(fresh);
                    if (!saveDto.IsSuccessful)
                        return ApiIntegrationConfigBL.ValidationMessages(saveDto.ValidationResult) ?? "Save TablePrefix failed.";
                }
            }

            return null;
        }

        /// <summary>Full staging table names expected from CreateTable / MapToExisting mapping.</summary>
        public static List<string> ExpectedStagingTableNames(AppIntergrationSettingParameterExDto dto)
        {
            var names = new List<string>();
            var fromList = dto?.SchemaDataSetMappingDto?.GeneratedTableNameList;
            if (fromList != null && fromList.Count > 0)
                names.AddRange(fromList.Where(n => !string.IsNullOrWhiteSpace(n)));

            var prefix = (dto?.TablePrefix ?? "").Trim();
            var split = "___";
            var nodes = dto?.SchemaDataSetMappingDto?.NodeSettingDtoList ?? new List<SchemaDataSetMappingDefinitionDto>();
            foreach (var n in nodes)
            {
                var mode = n.ProcessMode.GetValueOrDefault(0);
                if (mode != (int)EmAppSchemaDataSetMappingNodeProcessMode.CreateTable
                    && mode != (int)EmAppSchemaDataSetMappingNodeProcessMode.MapToExistingTable)
                    continue;
                var leaf = string.IsNullOrWhiteSpace(n.MappingToTableName) ? n.NodeName : n.MappingToTableName;
                if (string.IsNullOrWhiteSpace(leaf)) continue;
                var full = string.IsNullOrWhiteSpace(prefix) ? leaf : (prefix + split + leaf);
                if (!names.Contains(full, StringComparer.OrdinalIgnoreCase))
                    names.Add(full);
            }
            return names.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        }

        static bool MappingWantsBigint(SchemaDataSetMappingDefinitionPropertyDto prop)
        {
            var ow = (prop?.OverwirtType ?? "").Trim();
            if (string.Equals(ow, "bigint", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ow, "long", StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        static bool DbTypeIsInt32Family(string dataType)
        {
            var t = (dataType ?? "").Trim().ToLowerInvariant();
            return t == "int" || t == "integer" || t == "smallint" || t == "tinyint";
        }

        /// <summary>
        /// Compare mapping (esp. Overwrite Type bigint) to physical staging tables.
        /// Sync without forceDrop only ADDS missing columns — it does NOT change int→bigint.
        /// </summary>
        public static object InspectStagingTablesVsMapping(AppIntergrationSettingParameterExDto dto)
        {
            var expected = ExpectedStagingTableNames(dto);
            var existing = new List<string>();
            var missing = new List<string>();
            var typeMismatches = new List<object>();

            if (!dto.DataSourceId.HasValue)
            {
                return new
                {
                    dataSourceId = (int?)null,
                    expectedTables = expected,
                    existingTables = existing,
                    missingTables = expected,
                    typeMismatches,
                    note = "DataSourceId missing — cannot inspect physical tables.",
                    syncWithoutDropLimitation = "Without Drop & recreate, existing column types are NOT altered (int stays int even if mapping says bigint)."
                };
            }

            Dictionary<string, Dictionary<string, string>> tableColumns = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var fixture = AppCacheManagerBL.GetOneDatabaseFixture(dto.DataSourceId.Value);
                if (fixture != null && !string.IsNullOrWhiteSpace(fixture.ConnectionString))
                {
                    using var conn = new SqlConnection(fixture.ConnectionString);
                    conn.Open();
                    foreach (var tableName in expected)
                    {
                        using var cmd = new SqlCommand(@"
SELECT COLUMN_NAME, DATA_TYPE
FROM INFORMATION_SCHEMA.COLUMNS
WHERE TABLE_NAME = @t", conn);
                        cmd.Parameters.AddWithValue("@t", tableName);
                        var cols = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        using var r = cmd.ExecuteReader();
                        while (r.Read())
                            cols[r.GetString(0)] = r.GetString(1);
                        if (cols.Count > 0)
                        {
                            existing.Add(tableName);
                            tableColumns[tableName] = cols;
                        }
                        else
                            missing.Add(tableName);
                    }
                }
                else
                    missing.AddRange(expected);
            }
            catch
            {
                missing = expected.ToList();
                existing.Clear();
            }

            var prefix = (dto.TablePrefix ?? "").Trim();
            var split = "___";
            var nodes = dto.SchemaDataSetMappingDto?.NodeSettingDtoList ?? new List<SchemaDataSetMappingDefinitionDto>();
            foreach (var n in nodes)
            {
                var mode = n.ProcessMode.GetValueOrDefault(0);
                if (mode != (int)EmAppSchemaDataSetMappingNodeProcessMode.CreateTable
                    && mode != (int)EmAppSchemaDataSetMappingNodeProcessMode.MapToExistingTable)
                    continue;
                var leaf = string.IsNullOrWhiteSpace(n.MappingToTableName) ? n.NodeName : n.MappingToTableName;
                if (string.IsNullOrWhiteSpace(leaf)) continue;
                var full = string.IsNullOrWhiteSpace(prefix) ? leaf : (prefix + split + leaf);
                if (!tableColumns.TryGetValue(full, out var cols)) continue;
                foreach (var prop in (n.Properties ?? new List<SchemaDataSetMappingDefinitionPropertyDto>()).Where(IsColumnWorthyProperty))
                {
                    if (!MappingWantsBigint(prop)) continue;
                    if (!cols.TryGetValue(prop.PropertyName, out var dbType)) continue;
                    if (DbTypeIsInt32Family(dbType))
                    {
                        typeMismatches.Add(new
                        {
                            table = full,
                            column = prop.PropertyName,
                            mappingOverwriteType = prop.OverwirtType,
                            databaseType = dbType,
                            issue = "Mapping wants bigint but database column is still " + dbType + ". Sync without Drop will NOT widen the type — Import will overflow."
                        });
                    }
                }
            }

            return new
            {
                dataSourceId = dto.DataSourceId,
                expectedTables = expected,
                existingTables = existing,
                missingTables = missing,
                typeMismatches,
                hasExistingTables = existing.Count > 0,
                hasTypeMismatches = typeMismatches.Count > 0,
                syncWithoutDropLimitation = "Without Drop & recreate, existing column types are NOT altered (int stays int even if Overwrite Type shows bigint in the editor).",
                askUserWhenExisting =
                    "Staging tables already exist. ask_user ONE of: " +
                    "(A) Drop & recreate staging tables — applies bigint and other type changes; " +
                    "(B) Modify — add missing columns only (will NOT change int→bigint); " +
                    "(C) Leave tables unchanged — skip Sync. " +
                    "Then call import_cfg_ensure_tables with existingTableAction=drop|modify|leave and confirmed=true."
            };
        }

        public static List<object> ListStagingTables(AppIntergrationSettingParameterExDto dto)
        {
            var names = ExpectedStagingTableNames(dto);
            if (names.Count == 0 && !string.IsNullOrWhiteSpace(dto?.TablePrefix))
            {
                // Fallback: prefix match via INFORMATION_SCHEMA when list empty
                names = ProbeTablesByPrefix(dto);
            }

            var rows = new List<object>();
            if (!dto.DataSourceId.HasValue) return rows;
            var fixture = AppCacheManagerBL.GetOneDatabaseFixture(dto.DataSourceId.Value);
            if (fixture == null || string.IsNullOrWhiteSpace(fixture.ConnectionString)) return names.Select(n => (object)new { table = n, rowCount = (long?)null }).ToList();

            foreach (var name in names.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                long? count = null;
                try
                {
                    using var conn = new SqlConnection(fixture.ConnectionString);
                    conn.Open();
                    using var cmd = new SqlCommand($"SELECT COUNT_BIG(*) FROM [{name.Replace("]", "]]")}]", conn);
                    cmd.CommandTimeout = 60;
                    count = Convert.ToInt64(cmd.ExecuteScalar());
                }
                catch { /* table may not exist */ }
                rows.Add(new { table = name, rowCount = count });
            }
            return rows;
        }

        static List<string> ProbeTablesByPrefix(AppIntergrationSettingParameterExDto dto)
        {
            var list = new List<string>();
            if (!dto.DataSourceId.HasValue || string.IsNullOrWhiteSpace(dto.TablePrefix)) return list;
            try
            {
                var fixture = AppCacheManagerBL.GetOneDatabaseFixture(dto.DataSourceId.Value);
                if (fixture == null) return list;
                using var conn = new SqlConnection(fixture.ConnectionString);
                conn.Open();
                using var cmd = new SqlCommand(
                    "SELECT TABLE_NAME FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_TYPE='BASE TABLE' AND TABLE_NAME LIKE @p + '%' ORDER BY TABLE_NAME",
                    conn);
                cmd.Parameters.AddWithValue("@p", dto.TablePrefix + "___");
                using var r = cmd.ExecuteReader();
                while (r.Read()) list.Add(r.GetString(0));
            }
            catch { }
            return list;
        }

        public static object PreviewTableColumns(AppIntergrationSettingParameterExDto dto, string tableName)
        {
            if (!dto.DataSourceId.HasValue)
                return new { error = "DataSourceId missing on setting." };
            if (string.IsNullOrWhiteSpace(tableName))
                return new { error = "tableName is required." };
            var fixture = AppCacheManagerBL.GetOneDatabaseFixture(dto.DataSourceId.Value);
            if (fixture == null)
                return new { error = "Cannot load datasource fixture." };
            var cols = new List<object>();
            try
            {
                using var conn = new SqlConnection(fixture.ConnectionString);
                conn.Open();
                using var cmd = new SqlCommand(@"
SELECT COLUMN_NAME, DATA_TYPE, CHARACTER_MAXIMUM_LENGTH
FROM INFORMATION_SCHEMA.COLUMNS
WHERE TABLE_NAME = @t
ORDER BY ORDINAL_POSITION", conn);
                cmd.Parameters.AddWithValue("@t", tableName);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    cols.Add(new
                    {
                        name = r.GetString(0),
                        dataType = r.GetString(1),
                        maxLen = r.IsDBNull(2) ? (int?)null : r.GetInt32(2)
                    });
                }
            }
            catch (Exception ex)
            {
                return new { error = ex.Message, table = tableName };
            }
            return new { table = tableName, columnCount = cols.Count, columns = cols };
        }

        /// <summary>
        /// Live-import Import Setting branch is ready to returnToCaller when schema mapping
        /// and staging tables exist. Sample proves create-from-sample started; once mapping
        /// nodes exist, empty JsonSampleData must not block Return (ApiTableImportSetting
        /// Retrieve substitutes parent sample, which may be empty while staging is complete).
        /// Test import / preview are optional.
        /// </summary>
        public static (bool Ok, string Reason) EvaluateBranchReady(int settingParameterId)
        {
            if (settingParameterId <= 0)
                return (false, "settingParameterId missing");

            var dto = AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(settingParameterId);
            if (dto?.Id == null)
                return (false, "SettingParameterId " + settingParameterId + " not found");
            if (!IsJsonOrApiImport(dto))
                return (false, "SettingParameterId " + settingParameterId + " is not a Json/API Import Setting");

            var mapping = dto.SchemaDataSetMappingDto;
            var nodes = mapping?.NodeSettingDtoList;
            var hasMapping = mapping != null && nodes != null && nodes.Count > 0;

            // Require sample only before mapping exists. After ensure_tables, mapping +
            // GeneratedTableNameList are the durable readiness signal.
            if (string.IsNullOrWhiteSpace(dto.JsonSampleData) && !hasMapping)
            {
                if (string.Equals(KindOf(dto), KindApi, StringComparison.OrdinalIgnoreCase))
                {
                    return (false,
                        "JsonSampleData is empty — api_cfg_capture_sample on parent ApiOperation → import_cfg_create_from_api first");
                }
                return (false,
                    "JsonSampleData is empty — finish pick sample → create_from_json_file / create_from_api first");
            }

            if (!hasMapping)
                return (false, "SchemaDataSetMapping missing — create/reset from sample, then propose/apply mapping");

            var tables = ExpectedStagingTableNames(dto);
            if (tables == null || tables.Count == 0)
                return (false, "no staging tables in mapping — run propose/apply mapping then import_cfg_ensure_tables");

            // Prefer GeneratedTableNameList populated (ensure_tables / create with createTables).
            var generated = mapping.GeneratedTableNameList;
            if (generated == null || generated.Count == 0)
                return (false, "GeneratedTableNameList empty — call import_cfg_ensure_tables before returnToCaller");

            return (true, null);
        }
    }
}
