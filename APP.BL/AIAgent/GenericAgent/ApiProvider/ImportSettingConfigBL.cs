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
                if (mode == (int)EmAppSchemaDataSetMappingNodeProcessMode.CreateTable)
                {
                    logicalKeys = ProposeLogicalKeysForNode(n, sampleJson);
                    keyReason = logicalKeys.Count > 0
                        ? "Logical Key candidate(s): " + string.Join(", ", logicalKeys) + " (from field names / sample uniqueness — verify before Sync)."
                        : "No Logical Key candidate — user must set Is Logical Key before Sync/Import.";
                    reason = reason + " " + keyReason;
                }

                patches.Add(new
                {
                    node = n.NodeName,
                    processMode = mode,
                    processModeName = ProcessModeName(mode),
                    rollUpToParentNodeName = parent,
                    mappingToTableName = table,
                    logicalKeys,
                    reason
                });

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

            return new
            {
                settingParameterId = Convert.ToInt32(dto.Id),
                preference = preference,
                patchCount = patches.Count,
                patches,
                logicalKeyPlan,
                next = "ask_user with 2–3 BEST concrete node-named plans (include Logical Keys in the plan text). " +
                       "Never CreateTable nodes with zero scalar fields. " +
                       "When user picks a plan: import_cfg_apply_mapping_patch with processMode + logicalKeys (confirmed=true) immediately. " +
                       "Then explain Logical Keys to the user and ONE ask_user: " +
                       "(A) Review/adjust tables, columns, Logical Keys in the left editor — wait for me; " +
                       "(B) Looks good — Synchronize Table Structure now; " +
                       "(C) Stop here. Do NOT offer Import/Preview until Sync succeeds."
            };
        }

        /// <summary>Apply node patches. Returns null on success, else error message. Never returns full mapping.</summary>
        public static string ApplyMappingPatch(AppIntergrationSettingParameterExDto dto, JArray patches, string tablePrefix, out int appliedCount)
        {
            appliedCount = 0;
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

                    // Shorthand: logicalKeys: ["id","sku"] — sets IsLogicalKey on those columns and clears others.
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
                            if (c["overwriteType"] != null) prop.OverwirtType = c["overwriteType"]?.ToString();
                        }
                    }
                    appliedCount++;
                }
            }

            if (!string.IsNullOrWhiteSpace(tablePrefix))
                dto.TablePrefix = tablePrefix.Trim();

            if (appliedCount == 0 && string.IsNullOrWhiteSpace(tablePrefix))
                return "No matching nodes to patch (check node names) and no tablePrefix.";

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

        public static List<object> ListStagingTables(AppIntergrationSettingParameterExDto dto)
        {
            var names = dto?.SchemaDataSetMappingDto?.GeneratedTableNameList
                ?? new List<string>();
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
    }
}
