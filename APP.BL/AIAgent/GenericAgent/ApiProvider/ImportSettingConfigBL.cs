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
                    "Arrays of objects → CreateTable (child tables). Nested objects with scalars → AggregateToParent. " +
                    "Deep decorative / sparse nodes → Ignore. Prefer 1 root entity table + a few array children."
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
                    : (scalar > 0 && arrays == 0 && objects <= 2 ? "AggregateToParent" : (objects + arrays > 0 ? "CreateTableOrIgnore" : "AggregateToParent"));
                string reason = depth == 0
                    ? "Root object / entity."
                    : (arrays > 0
                        ? "Contains arrays — likely child tables or ignore nested arrays."
                        : (scalar > 0 ? "Scalar-heavy object — good Aggregate into parent." : "Nested structure — discuss with user."));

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
                int sampleCount = Math.Min(arr.Count, 3);
                outNodes.Add(new
                {
                    path = string.IsNullOrEmpty(path) ? name : path,
                    name,
                    kind = "Array",
                    parent = parentPath,
                    depth,
                    itemCountSample = arr.Count,
                    itemIsObject = first != null,
                    suggestedProcessMode = first != null ? "CreateTable" : "Ignore",
                    reason = first != null
                        ? "Array of objects — typical Create New Table (FK to parent)."
                        : "Primitive array — often Ignore or serialize."
                });
                if (first != null)
                {
                    var itemPath = (string.IsNullOrEmpty(path) ? name : path) + "[]";
                    Walk(first, itemPath, name + "Item", depth + 1, maxDepth, maxChildren, outNodes, string.IsNullOrEmpty(path) ? name : path);
                }
                _ = sampleCount;
            }
        }

        public static object ProposeMapping(AppIntergrationSettingParameterExDto dto, string preference = null)
        {
            var mapping = dto?.SchemaDataSetMappingDto;
            var nodes = mapping?.NodeSettingDtoList ?? new List<SchemaDataSetMappingDefinitionDto>();
            var pref = (preference ?? "").ToLowerInvariant();
            bool preferLean = pref.Contains("lean") || pref.Contains("minimal") || pref.Contains("partial") || pref.Contains("精简");

            var patches = new List<object>();
            foreach (var n in nodes)
            {
                if (string.IsNullOrWhiteSpace(n.NodeName)) continue;
                var parts = n.NodeName.Split(new[] { "___" }, StringSplitOptions.None);
                bool isRootish = parts.Length <= 1;
                bool looksArrayChild = parts.Length >= 2;
                int mode;
                string reason;
                if (isRootish || string.Equals(n.NodeName, mapping?.RootNodeName, StringComparison.OrdinalIgnoreCase))
                {
                    mode = (int)EmAppSchemaDataSetMappingNodeProcessMode.CreateTable;
                    reason = "Root / primary entity.";
                }
                else if (preferLean && parts.Length > 2)
                {
                    mode = (int)EmAppSchemaDataSetMappingNodeProcessMode.Ignore;
                    reason = "Lean plan: deep nodes ignored.";
                }
                else if (n.Properties != null && n.Properties.Count > 0 && n.Properties.All(p =>
                             p.Type != "Array" && p.Type != "None" && p.Type != "Object"))
                {
                    mode = (int)EmAppSchemaDataSetMappingNodeProcessMode.RollUpToParent;
                    reason = "Scalar-only object → Aggregate To Parent.";
                }
                else if (looksArrayChild)
                {
                    mode = preferLean && parts.Length > 2
                        ? (int)EmAppSchemaDataSetMappingNodeProcessMode.Ignore
                        : (int)EmAppSchemaDataSetMappingNodeProcessMode.CreateTable;
                    reason = mode == 1 ? "Likely array/child collection → Create Table." : "Lean: ignore deep child.";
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

                patches.Add(new
                {
                    node = n.NodeName,
                    processMode = mode,
                    processModeName = ProcessModeName(mode),
                    rollUpToParentNodeName = parent,
                    mappingToTableName = table,
                    reason
                });
            }

            return new
            {
                settingParameterId = Convert.ToInt32(dto.Id),
                preference = preference,
                patchCount = patches.Count,
                patches,
                next = "ask_user with 2–3 BEST concrete node-named plans (e.g. all CreateTable; products+variants only). " +
                       "Do NOT include Open-editor here — that is a separate prior gate. " +
                       "If already in editor, last option may be configure-myself in the left pane. " +
                       "When user picks a plan: import_cfg_apply_mapping_patch(..., confirmed=true) immediately — " +
                       "NO second 'Confirm Mapping Patches' ask_user."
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

            dto.IsModified = true;

            if (appliedCount > 0)
            {
                var schemaJson = AppIntergrationSettingBL.GenerateSchemaDataSetMappingJsonStringFromMappingDto(dto.SchemaDataSetMappingDto);
                if (string.IsNullOrWhiteSpace(schemaJson))
                    return "Failed to serialize SchemaDataSetMapping after patch.";

                var saveMap = DataExchangeSettingBL.UpdateSchemaMapping(Convert.ToInt32(dto.Id), schemaJson);
                if (saveMap.HasErrors)
                    return ApiIntegrationConfigBL.ValidationMessages(saveMap) ?? "UpdateSchemaMapping failed.";
            }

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
