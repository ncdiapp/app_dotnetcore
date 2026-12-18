using System.Data.SqlClient;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using App.BL.TenantBusiness;
using APP.TechPack.Services;
using APP.TechPack;
using APP.Components.EntityDto;
using APP.Framework.Communication;
using APP.Framework.Plugin;

namespace APP.BL.Tests.WorkflowConfig;

/// <summary>Explicitly opted-in, read-only audit of a completed PLM generation workflow.</summary>
public class PlmEntityWorkflowAuditTests
{
    [Fact]
    public void Audit_saved_generation_results_when_requested()
    {
        string? database = Environment.GetEnvironmentVariable("PLM_ENTITY_AUDIT_DATABASE");
        string? config = Environment.GetEnvironmentVariable("PLM_SQL_VALIDATION_CONFIG");
        string? output = Environment.GetEnvironmentVariable("PLM_ENTITY_AUDIT_OUTPUT");
        if (string.IsNullOrWhiteSpace(database) || string.IsNullOrWhiteSpace(config) || string.IsNullOrWhiteSpace(output)) return;
        using var settings = JsonDocument.Parse(File.ReadAllText(config));
        var builder = new SqlConnectionStringBuilder(settings.RootElement.GetProperty("ConnectionStrings")
            .GetProperty("AppMasterDBConnectionString").GetString()) { InitialCatalog = database };
        using var connection = new SqlConnection(builder.ConnectionString);
        using var schemaConnection = new SqlConnection(builder.ConnectionString);
        connection.Open(); schemaConnection.Open();
        var codes = new Dictionary<string, string>();
        var targets = new Dictionary<string, string>();
        using (var catalogue = new SqlCommand("SELECT EntityId,EntityCode,ImportToTableName,EntityType,IsRelationEntity FROM dbo.PlmImportQuery_EntityTable", schemaConnection))
        using (var catalogueReader = catalogue.ExecuteReader())
            while (catalogueReader.Read())
            {
                string id = catalogueReader.GetString(0);
                targets[id] = catalogueReader.GetString(2);
                if ((!catalogueReader.IsDBNull(3) && catalogueReader.GetInt32(3) == 6) || (!catalogueReader.IsDBNull(4) && catalogueReader.GetBoolean(4)))
                    codes[id] = catalogueReader.GetString(1);
            }
        var keyLists = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        using (var keys = new SqlCommand("SELECT t.name,c.name FROM sys.tables t JOIN sys.indexes i ON i.object_id=t.object_id AND i.is_primary_key=1 AND i.is_disabled=0 JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE SCHEMA_NAME(t.schema_id)=N'dbo' ORDER BY t.name,ic.key_ordinal", schemaConnection))
        using (var keyReader = keys.ExecuteReader())
            while (keyReader.Read())
            {
                string table = keyReader.GetString(0);
                if (!keyLists.TryGetValue(table, out var list)) keyLists[table] = list = new();
                list.Add(keyReader.GetString(1));
            }
        var physicalKeys = keyLists.ToDictionary(p => p.Key, p => p.Value.ToArray(), StringComparer.OrdinalIgnoreCase);
        using var command = new SqlCommand("SELECT EntityId,EntityCode,ImportToTableName,EntityMetaData,EntityDataCollection,QueryInsertData,QueryCreateTable FROM dbo.PlmImportQuery_EntityTable ORDER BY TRY_CONVERT(INT,EntityId),EntityId", connection);
        command.CommandTimeout = 120;
        using var reader = command.ExecuteReader();
        var rows = new List<Dictionary<string, object?>>();
        var relations = new List<Dictionary<string, object?>>();
        var snapshots = new List<(string Target, string EntityId, string Data)>();
        while (reader.Read())
        {
            string Get(int i) => reader.IsDBNull(i) ? "" : reader.GetString(i);
            string id = Get(0), code = Get(1), target = Get(2), data = Get(4), sql = Get(5);
            var row = new Dictionary<string, object?> { ["EntityId"] = id, ["EntityCode"] = code, ["Target"] = target,
                ["HasSql"] = !string.IsNullOrWhiteSpace(sql), ["SqlCharacters"] = sql.Length,
                ["HasLeadingComment"] = sql.TrimStart().StartsWith("--"), ["HasCreateSql"] = !string.IsNullOrWhiteSpace(Get(6)) };
            rows.Add(row);
            try
            {
                using var metadata = JsonDocument.Parse(Get(3));
                var m = metadata.RootElement;
                string type = m.GetProperty("EntityTypeName").GetString()!;
                string expected = "Plm_" + (type == "SystemTable" ? m.GetProperty("TableName").GetString()
                    : Regex.Replace(m.GetProperty("EntityCode").GetString()!, "[^A-Za-z0-9_]", ""));
                row["Type"] = type; row["ExpectedTarget"] = expected;
                row["TargetNameMatches"] = target == expected || target == expected[..Math.Min(expected.Length, 128 - ("__Entity_" + id).Length)] + "__Entity_" + id;
                if (m.TryGetProperty("Relations", out var relationObject) && relationObject.ValueKind == JsonValueKind.Object)
                    foreach (var relation in relationObject.EnumerateObject())
                    {
                        var r = relation.Value;
                        int count = r.TryGetProperty("MappingData", out var mappings) && mappings.ValueKind == JsonValueKind.Array ? mappings.GetArrayLength() : 0;
                        object? relationId = r.TryGetProperty("RelationEntityId", out var rid) ? rid.ToString() : null;
                        relations.Add(new() { ["OwnerEntityId"] = id, ["RelationName"] = relation.Name,
                            ["RelationEntityId"] = relationId, ["MappingRows"] = count });
                    }
                using var collection = JsonDocument.Parse(data);
                row["CollectionRows"] = collection.RootElement.GetArrayLength();
                var parts = PlmEntitySqlGenerator.GetImportParts(Get(3), data, codes, targets, physicalKeys);
                row["CoveredTables"] = parts.Select(p => p.TableName).ToArray();
                row["ImportRowsIncludingRelations"] = parts.Sum(p => { using var rows = JsonDocument.Parse(p.DataJson); return rows.RootElement.GetArrayLength(); });
                if (type == "Association") data = parts[0].DataJson;
                using var ownData = JsonDocument.Parse(data);
                row["OwnImportRows"] = ownData.RootElement.GetArrayLength();
                snapshots.Add((target, id, data));
                var schema = AppTableDataSqlBL.ReadSchema(schemaConnection, target);
                row["KeyColumns"] = schema.Columns.Where(c => c.KeyOrdinal > 0).OrderBy(c => c.KeyOrdinal).Select(c => c.Name).ToArray();
                physicalKeys[target] = (string[])row["KeyColumns"]!;
                row["PhysicalColumns"] = schema.Columns.Select(c => c.Name).ToArray();
                var columnNames = schema.Columns.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (m.TryGetProperty("ColumnList", out var metadataColumns) && metadataColumns.ValueKind == JsonValueKind.Array)
                    row["MissingMetadataColumns"] = metadataColumns.EnumerateArray().Select(c => c.GetProperty("Name").GetString()!)
                        .Where(n => !columnNames.Contains(n)).ToArray();
                row["UnknownJsonColumns"] = collection.RootElement.EnumerateArray().SelectMany(r => r.EnumerateObject())
                    .Select(p => p.Name).Where(n => !columnNames.Contains(n)).Distinct().ToArray();
                _ = TableUpsertSqlGenerator.Generate(schema, data);
                var generated = PlmEntitySqlGenerator.GenerateInsertData(Get(3), Get(4), codes, targets, physicalKeys);
                row["GenerationOk"] = true;
                row["SavedMatchesCurrentGenerator"] = Normalize(sql) == Normalize(generated.Sql);
                row["SavedCreateMatchesCurrentGenerator"] = Normalize(Get(6)) == Normalize(PlmEntitySqlGenerator.GenerateCreateTable(Get(3), codes, targets).Sql);
                if (Environment.GetEnvironmentVariable("PLM_ENTITY_AUDIT_REQUIRE_VALID") == "1"
                    && (id is "1" or "3506" or "3673" or "3804" or "3806" || code == "CurrentProductRefEntity"))
                {
                    var form = new AppMasterDetailDto { DictOneToOneFields = new()
                    {
                        ["EntityId"] = id, ["EntityMetaData"] = Get(3), ["EntityDataCollection"] = Get(4),
                        ["ImportToTableName"] = target, ["QueryCreateTable"] = "", ["QueryInsertData"] = ""
                    } };
                    var result = Assert.IsType<OperationCallResult<AppMasterDetailDto>>(new PluginEntry().Execute(form,
                        new PluginContext(builder.ConnectionString, "GenerateOnePlmEntityInsertDataQuery")));
                    Assert.True(result.IsSuccessful, result.ValidationResult.ToString());
                    Assert.Equal(Normalize(sql), Normalize(form.DictOneToOneFields["QueryInsertData"].ToString()!));
                }
                var keys = schema.Columns.Where(c => c.KeyOrdinal > 0).OrderBy(c => c.KeyOrdinal).ToArray();
                string KeyExpression(TableUpsertColumn key)
                {
                    string path = "$.\"" + key.Name.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
                    return "CONVERT(" + key.SqlType + ", JSON_VALUE(j.[value], " + TableUpsertSqlGenerator.Literal(path) + "), 127)"
                        + (key.IsText && key.Collation != null ? " COLLATE " + key.Collation : "");
                }
                using var duplicatesCommand = schemaConnection.CreateCommand();
                duplicatesCommand.CommandTimeout = 120;
                duplicatesCommand.CommandText = "SELECT COUNT_BIG(*) FROM (SELECT " + string.Join(",", keys.Select((k,i) => KeyExpression(k) + " AS k" + i))
                    + " FROM OPENJSON(@data) AS j GROUP BY " + string.Join(",", keys.Select(KeyExpression)) + " HAVING COUNT_BIG(*)>1) AS d;";
                duplicatesCommand.Parameters.Add("@data", System.Data.SqlDbType.NVarChar, -1).Value = data;
                row["DuplicateKeyGroups"] = Convert.ToInt64(duplicatesCommand.ExecuteScalar());
            }
            catch (Exception ex) when (ex is ArgumentException or SqlException or JsonException or InvalidOperationException)
            { row["GenerationOk"] = false; row["Error"] = ex.Message; }
        }
        var duplicates = rows.Where(r => r.ContainsKey("ExpectedTarget"))
            .GroupBy(r => Convert.ToString(r["Target"])!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => new { Table = g.Key, Entities = g.Select(r => new { Id = r["EntityId"], Code = r["EntityCode"] }).ToArray() }).ToArray();
        var crossEntityConflicts = new List<object>();
        foreach (var duplicate in duplicates)
        {
            if (!physicalKeys.TryGetValue(duplicate.Table, out var keys) || keys.Length == 0) continue;
            var seen = new Dictionary<string, Dictionary<string, (string EntityId, string? Value)>>(StringComparer.Ordinal);
            long conflicts = 0;
            var samples = new List<object>();
            foreach (var snapshot in snapshots.Where(s => string.Equals(s.Target, duplicate.Table, StringComparison.OrdinalIgnoreCase)))
            {
                using var data = JsonDocument.Parse(snapshot.Data);
                foreach (var item in data.RootElement.EnumerateArray())
                {
                    var fields = item.EnumerateObject().ToDictionary(p => p.Name, p => Scalar(p.Value), StringComparer.OrdinalIgnoreCase);
                    if (keys.Any(k => !fields.ContainsKey(k))) continue;
                    string key = JsonSerializer.Serialize(keys.Select(k => fields[k]));
                    if (!seen.TryGetValue(key, out var values)) seen[key] = values = new(StringComparer.OrdinalIgnoreCase);
                    foreach (var field in fields)
                    {
                        if (values.TryGetValue(field.Key, out var previous) && previous.EntityId != snapshot.EntityId && previous.Value != field.Value)
                        {
                            conflicts++;
                            if (samples.Count < 5) samples.Add(new { FirstEntityId = previous.EntityId, OtherEntityId = snapshot.EntityId, Column = field.Key });
                        }
                        else values[field.Key] = (snapshot.EntityId, field.Value);
                    }
                }
            }
            crossEntityConflicts.Add(new { Table = duplicate.Table, ConflictingValues = conflicts, Samples = samples });
        }
        var report = new { Database = database, AuditedAtUtc = DateTimeOffset.UtcNow,
            Total = rows.Count, HasSql = rows.Count(r => Equals(r["HasSql"], true)),
            GenerationOk = rows.Count(r => r.TryGetValue("GenerationOk", out var ok) && Equals(ok, true)),
            MatchingSavedSql = rows.Count(r => r.TryGetValue("SavedMatchesCurrentGenerator", out var ok) && Equals(ok, true)),
            NamingCollisions = duplicates, CrossEntityValueConflicts = crossEntityConflicts, Rows = rows, Relations = relations };
        File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        if (Environment.GetEnvironmentVariable("PLM_ENTITY_AUDIT_REQUIRE_VALID") == "1")
        {
            Assert.Equal(rows.Count, report.GenerationOk);
            Assert.Equal(rows.Count, report.MatchingSavedSql);
            Assert.All(rows, r =>
            {
                Assert.Equal(true, r["TargetNameMatches"]);
                Assert.Equal(false, r["HasLeadingComment"]);
                Assert.Equal(true, r["SavedCreateMatchesCurrentGenerator"]);
            });
        }
    }

    private static string? Scalar(JsonElement value) => value.ValueKind switch
    { JsonValueKind.Null => null, JsonValueKind.String => value.GetString(), _ => value.GetRawText() };

    private static string Normalize(string sql)
    {
        sql = sql.Replace("\r\n", "\n").TrimStart();
        while (sql.StartsWith("--"))
        {
            int end = sql.IndexOf('\n');
            sql = end < 0 ? "" : sql.Substring(end + 1).TrimStart();
        }
        return sql.TrimEnd();
    }
}
