using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace APP.TechPack.Services;

/// <summary>
/// Deterministic, preview-only implementation of the PLM Entity Table Generator rules.
/// Metadata is authoritative; ControlType is deliberately not interpreted as a SQL type.
/// </summary>
public static class PlmEntitySqlGenerator
{
    public sealed record Result(string Sql, IReadOnlyList<string> Warnings);
    public sealed record ImportPart(string TableName, string MetadataJson, string DataJson,
        IReadOnlyList<string> Columns, IReadOnlyList<string> KeyColumns, string CreateTableSql);
    private sealed record Column(string Name, bool IsKey);
    private sealed record Definition(string TableName, List<Column> Columns, JsonElement? Relation);

    /// <summary>Generates the current entity and every immediate Relations entry.</summary>
    public static Result GenerateCreateTable(string metadataJson, IReadOnlyDictionary<string, string>? associationEntityCodes = null,
        IReadOnlyDictionary<string, string>? targetTableNames = null)
    {
        var parts = ExpandMetadata(metadataJson, associationEntityCodes, targetTableNames);
        return Combine(parts.Select(GenerateSingleCreateTable).ToList(), scoped: false);
    }

    /// <summary>Generates one atomic upsert script for the current entity and all its relations.</summary>
    public static Result GenerateInsertData(string metadataJson, string? dataJson,
        IReadOnlyDictionary<string, string>? associationEntityCodes = null,
        IReadOnlyDictionary<string, string>? targetTableNames = null,
        IReadOnlyDictionary<string, string[]>? physicalKeys = null)
    {
        var parts = ExpandMetadata(metadataJson, associationEntityCodes, targetTableNames);
        return Combine(parts.Select(part => GenerateSingleInsertData(ApplyPhysicalKeys(part, physicalKeys), dataJson)).ToList(), scoped: true);
    }

    /// <summary>Resolves PLM-specific data sources without executing SQL or changing the source JSON.</summary>
    public static IReadOnlyList<ImportPart> GetImportParts(string metadataJson, string? dataJson,
        IReadOnlyDictionary<string, string>? associationEntityCodes = null,
        IReadOnlyDictionary<string, string>? targetTableNames = null,
        IReadOnlyDictionary<string, string[]>? physicalKeys = null)
    {
        return ExpandMetadata(metadataJson, associationEntityCodes, targetTableNames).Select(rawPart =>
        {
            string part = ApplyPhysicalKeys(rawPart, physicalKeys);
            using var doc = Parse(part, "EntityMetaData", JsonValueKind.Object);
            var definition = ReadDefinition(doc.RootElement, new List<string>());
            string data;
            if (definition.Relation is JsonElement relation)
            {
                if (!relation.TryGetProperty("MappingData", out var mappings) || mappings.ValueKind != JsonValueKind.Array)
                    throw Invalid("The matching relation must contain a MappingData array.");
                data = mappings.GetRawText();
            }
            else
            {
                using var rows = Parse(dataJson, "EntityDataCollection", JsonValueKind.Array);
                data = rows.RootElement.GetRawText();
            }
            return new ImportPart(definition.TableName, part, data,
                definition.Columns.Select(c => c.Name).ToArray(),
                definition.Columns.Where(c => c.IsKey).Select(c => c.Name).ToArray(), GenerateSingleCreateTable(part).Sql);
        }).ToArray();
    }

    // Some system aliases omit key flags while sharing a real local table. Only that table's
    // physical PK can supply the missing flags; never infer a key from a column's name.
    private static string ApplyPhysicalKeys(string metadata, IReadOnlyDictionary<string, string[]>? physicalKeys)
    {
        if (physicalKeys == null) return metadata;
        using var doc = Parse(metadata, "EntityMetaData", JsonValueKind.Object);
        var definition = ReadDefinition(doc.RootElement, new List<string>());
        if (definition.Relation != null || definition.Columns.Any(c => c.IsKey)
            || !physicalKeys.TryGetValue(definition.TableName, out var keys) || keys.Length == 0) return metadata;
        if (keys.Any(key => !definition.Columns.Any(c => c.Name.Equals(key, StringComparison.OrdinalIgnoreCase))))
            throw Invalid("The physical primary key is not included in this entity's ColumnList: " + definition.TableName);
        var node = JsonNode.Parse(metadata)!.AsObject();
        foreach (var column in node["ColumnList"]!.AsArray())
            column!["IsKeyColumn"] = keys.Contains(column["Name"]!.GetValue<string>(), StringComparer.OrdinalIgnoreCase);
        return node.ToJsonString();
    }

    // User-defined relation keys can contain historical display names. The catalogue supplies
    // the current association EntityCode; system relations without an entity ID use their key.
    private static List<string> ExpandMetadata(string metadataJson, IReadOnlyDictionary<string, string>? catalogue,
        IReadOnlyDictionary<string, string>? targets)
    {
        string ApplyTarget(string json)
        {
            using var validated = Parse(json, "EntityMetaData", JsonValueKind.Object);
            var node = JsonNode.Parse(json)!.AsObject();
            string? id = node["EntityId"]?.ToString();
            // Only trusted local catalogue entries can override the source naming convention.
            node.Remove("_ImportTarget");
            if (id != null && targets != null && targets.TryGetValue(id, out string? target))
            {
                ValidateIdentifier(target);
                node["_ImportTarget"] = target;
            }
            return node.ToJsonString();
        }
        metadataJson = ApplyTarget(metadataJson);
        using var doc = Parse(metadataJson, "EntityMetaData", JsonValueKind.Object);
        var metadata = doc.RootElement;
        var parts = new List<string> { metadataJson };
        bool association = RequiredString(metadata, "EntityTypeName") == "Association";
        string? ownId = Scalar(metadata, "EntityId");
        if (!metadata.TryGetProperty("Relations", out var relations) || relations.ValueKind == JsonValueKind.Null)
            return parts;
        RequireKind(relations, JsonValueKind.Object, "Relations");
        var tableNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        tableNames.Add(ReadDefinition(metadata, new List<string>()).TableName);
        foreach (var property in relations.EnumerateObject())
        {
            RequireKind(property.Value, JsonValueKind.Object, "Relation " + property.Name);
            string? id = Scalar(property.Value, "RelationEntityId");
            if (association && id != null && id == ownId) continue; // Already represented by the current entity.
            string code = property.Name;
            if (id != null && (catalogue == null || !catalogue.TryGetValue(id, out code!)))
                throw Invalid($"RelationEntityId {id} requires its association EntityCode from PlmImportQuery_EntityTable.");
            if (!property.Value.TryGetProperty("MappingEntities", out var entities))
                throw Invalid($"Relation '{property.Name}' is missing MappingEntities.");
            property.Value.TryGetProperty("MappingData", out var data);
            string syntheticId = id ?? property.Name;
            // Reuse the same definition/row validation for standalone and embedded relations.
            string part = ApplyTarget(JsonSerializer.Serialize(new
            {
                EntityId = syntheticId, EntityTypeName = "Association", EntityCode = code,
                ColumnList = Array.Empty<object>(),
                Relations = new Dictionary<string, object>
                {
                    [property.Name] = new
                    {
                        RelationEntityId = syntheticId, MappingEntities = entities,
                        MappingData = data.ValueKind == JsonValueKind.Undefined ? (object?)null : data
                    }
                }
            }));
            using var partDoc = JsonDocument.Parse(part);
            string table = ReadDefinition(partDoc.RootElement, new List<string>()).TableName;
            if (!tableNames.Add(table))
                throw Invalid($"Multiple entities/relations resolve to target table '{table}' in this record. Resolve the naming collision.");
            parts.Add(part);
        }
        return parts;
    }

    private static Result Combine(List<Result> parts, bool scoped)
    {
        if (parts.Count == 1) return parts[0];
        // Each EXEC has its own variable scope; all tables participate in one transaction.
        var sql = new StringBuilder()
            .AppendLine("DECLARE @PlmBatchOwnTransaction BIT = CASE WHEN @@TRANCOUNT = 0 THEN 1 ELSE 0 END;")
            .AppendLine("IF @PlmBatchOwnTransaction = 1 BEGIN TRANSACTION; ELSE SAVE TRANSACTION PlmEntityBatch;")
            .AppendLine("BEGIN TRY");
        foreach (var part in parts)
        {
            if (scoped) sql.Append("    EXEC sys.sp_executesql ").Append(Literal(part.Sql)).AppendLine(";");
            else sql.AppendLine(part.Sql);
        }
        sql.AppendLine("    IF @PlmBatchOwnTransaction = 1 COMMIT TRANSACTION;")
            .AppendLine("END TRY")
            .AppendLine("BEGIN CATCH")
            .AppendLine("    IF @PlmBatchOwnTransaction = 1 AND XACT_STATE() <> 0 ROLLBACK TRANSACTION;")
            .AppendLine("    ELSE IF @PlmBatchOwnTransaction = 0 AND XACT_STATE() = 1 ROLLBACK TRANSACTION PlmEntityBatch;")
            .AppendLine("    THROW;")
            .AppendLine("END CATCH;");
        return new Result(sql.ToString(), parts.SelectMany(p => p.Warnings).Distinct().ToList());
    }

    private static Result GenerateSingleCreateTable(string metadataJson)
    {
        using var document = Parse(metadataJson, "EntityMetaData", JsonValueKind.Object);
        var warnings = new List<string>();
        var definition = ReadDefinition(document.RootElement, warnings);
        var keys = definition.Columns.Where(c => c.IsKey).ToList();
        var sql = new StringBuilder();
        string table = Qualified(definition.TableName);
        sql.AppendLine($"IF OBJECT_ID({Literal(table)}) IS NOT NULL AND OBJECT_ID({Literal(table)}, N'U') IS NULL")
            .AppendLine("    THROW 50000, N'The target name is already used by a non-table object.', 1;")
            .AppendLine($"IF OBJECT_ID({Literal(table)}, N'U') IS NULL")
            .AppendLine("BEGIN")
            .AppendLine($"    CREATE TABLE {table} (");
        var clauses = definition.Columns.Select(c =>
            $"        {Quote(c.Name)} {SqlType(c, keys.Count)} {(c.IsKey ? "NOT NULL" : "NULL")}").ToList();
        if (keys.Count > 0)
        {
            // Constraint names share a schema namespace and must fit sysname as well.
            string constraint = "PK_" + definition.TableName;
            if (constraint.Length > 128)
                constraint = constraint.Substring(0, 95) + "_" +
                    Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(constraint))).Substring(0, 32);
            clauses.Add($"        CONSTRAINT {Quote(constraint)} PRIMARY KEY CLUSTERED ({JoinColumns(keys)})");
        }
        sql.AppendLine(string.Join(",\n", clauses)).AppendLine("    );").AppendLine("END;");
        return new Result(sql.ToString(), warnings);
    }

    private static Result GenerateSingleInsertData(string metadataJson, string? dataJson)
    {
        using var document = Parse(metadataJson, "EntityMetaData", JsonValueKind.Object);
        var warnings = new List<string>();
        var definition = ReadDefinition(document.RootElement, warnings);
        JsonDocument? dataDocument = null;
        try
        {
            JsonElement data;
            if (definition.Relation is JsonElement relation)
            {
                // An association imports only its own mapping, never all Relations on an entity.
                if (!relation.TryGetProperty("MappingData", out data) || data.ValueKind != JsonValueKind.Array)
                    throw Invalid("The matching relation must contain a MappingData array.");
            }
            else
            {
                dataDocument = Parse(dataJson, "EntityDataCollection", JsonValueKind.Array);
                data = dataDocument.RootElement;
            }

            if (data.GetArrayLength() == 0)
                return new Result("SELECT 0 AS InsertedCount, 0 AS UpdatedCount;\n", warnings);

            var keys = definition.Columns.Where(c => c.IsKey).ToList();
            if (keys.Count == 0)
                throw Invalid("Cannot generate an upsert without primary-key metadata in ColumnList.");

            var rows = NormalizeRows(data, definition, keys.Count);
            string table = Qualified(definition.TableName);
            string columnNames = JoinColumns(definition.Columns);
            string sourceNames = string.Join(", ", definition.Columns.Select(c => "s." + Quote(c.Name)));
            string predicate = string.Join(" AND ", keys.Select(c => $"t.{Quote(c.Name)} = s.{Quote(c.Name)}"));
            var values = definition.Columns.Where(c => !c.IsKey).ToList();
            var sql = new StringBuilder();
            sql.AppendLine($"IF OBJECT_ID({Literal(table)}, N'U') IS NULL")
                .AppendLine("    THROW 50000, N'Target table is missing. Execute QueryCreateTable first.', 1;")
                .Append("DECLARE @PlmJson NVARCHAR(MAX) = ");
            // A Unicode literal exceeding 4,000 characters is itself NVARCHAR(MAX).
            // One literal avoids expression-stack limits AND quadratic multi-MB concatenation.
            string json = JsonSerializer.Serialize(rows);
            sql.Append(Literal(json)).AppendLine(";")
                .AppendLine("DECLARE @PlmSource TABLE (")
                .AppendLine(string.Join(",\n", definition.Columns.Select(c => $"    {Quote(c.Name)} NVARCHAR(MAX) COLLATE DATABASE_DEFAULT NULL")))
                .AppendLine(");")
                .AppendLine($"INSERT INTO @PlmSource ({columnNames})")
                .AppendLine($"SELECT {columnNames} FROM OPENJSON(@PlmJson) WITH (")
                .AppendLine(string.Join(",\n", definition.Columns.Select((c, i) => $"    {Quote(c.Name)} NVARCHAR(MAX) '$[{i}]'")))
                .AppendLine(");")
                .AppendLine($"IF EXISTS (SELECT 1 FROM @PlmSource GROUP BY {JoinColumns(keys)} HAVING COUNT_BIG(*) > 1)")
                .AppendLine("    THROW 50000, N'Duplicate source keys under the database collation. Resolve these before importing.', 1;")
                .AppendLine("DECLARE @PlmOwnTransaction BIT = CASE WHEN @@TRANCOUNT = 0 THEN 1 ELSE 0 END;")
                .AppendLine("IF @PlmOwnTransaction = 1 BEGIN TRANSACTION; ELSE SAVE TRANSACTION PlmEntityImport;")
                .AppendLine("BEGIN TRY");
            if (values.Count > 0)
            {
                sql.AppendLine("    UPDATE t WITH (UPDLOCK, HOLDLOCK)")
                    .AppendLine("    SET " + string.Join(", ", values.Select(c => $"{Quote(c.Name)} = s.{Quote(c.Name)}")))
                    .AppendLine($"    FROM {table} AS t INNER JOIN @PlmSource AS s ON {predicate};");
            }
            sql.AppendLine($"    INSERT INTO {table} ({columnNames})")
                .AppendLine($"    SELECT {sourceNames} FROM @PlmSource AS s")
                .AppendLine($"    WHERE NOT EXISTS (SELECT 1 FROM {table} AS t WITH (UPDLOCK, HOLDLOCK) WHERE {predicate});")
                .AppendLine("    IF @PlmOwnTransaction = 1 COMMIT TRANSACTION;")
                .AppendLine("END TRY")
                .AppendLine("BEGIN CATCH")
                .AppendLine("    IF @PlmOwnTransaction = 1 AND XACT_STATE() <> 0 ROLLBACK TRANSACTION;")
                .AppendLine("    ELSE IF @PlmOwnTransaction = 0 AND XACT_STATE() = 1 ROLLBACK TRANSACTION PlmEntityImport;")
                .AppendLine("    THROW;")
                .AppendLine("END CATCH;");
            return new Result(sql.ToString(), warnings);
        }
        finally { dataDocument?.Dispose(); }
    }

    private static Definition ReadDefinition(JsonElement metadata, List<string> warnings)
    {
        string type = RequiredString(metadata, "EntityTypeName");
        string code = RequiredString(metadata, "EntityCode");
        string table = type == "SystemTable"
            ? "Plm_" + RequiredString(metadata, "TableName")
            : "Plm_" + Regex.Replace(code, "[^A-Za-z0-9_]", "");
        if (metadata.TryGetProperty("_ImportTarget", out var target)) table = target.GetString()!;
        if (table == "Plm_") throw Invalid("EntityCode has no ASCII letters, digits or underscores after sanitizing.");
        ValidateIdentifier(table);
        if (!metadata.TryGetProperty("ColumnList", out var list) || list.ValueKind != JsonValueKind.Array)
            throw Invalid("ColumnList must exist and be an array.");
        var columns = new List<Column>();
        foreach (var entry in list.EnumerateArray())
        {
            RequireKind(entry, JsonValueKind.Object, "ColumnList entry");
            string name = RequiredString(entry, "Name");
            ValidateIdentifier(name);
            bool key = entry.TryGetProperty("IsKeyColumn", out var flag) && flag.ValueKind == JsonValueKind.True;
            columns.Add(new Column(name, key));
        }
        JsonElement? relation = null;
        if (type == "Association")
        {
            relation = FindRelation(metadata);
            if (!relation.Value.TryGetProperty("MappingEntities", out var entities) || entities.ValueKind != JsonValueKind.Array
                || entities.GetArrayLength() < 2 || entities.GetArrayLength() > 16)
                throw Invalid("A relation requires between 2 and 16 MappingEntities.");
            var mappingColumns = entities.EnumerateArray().Select(e => RequiredString(e, "EntityCode")).ToList();
            foreach (string name in mappingColumns) ValidateIdentifier(name);
            if (columns.Count == 0)
                columns = mappingColumns.Select(name => new Column(name, true)).ToList();
            else if (columns.Count != mappingColumns.Count || !columns.Select(c => c.Name).ToHashSet(StringComparer.Ordinal).SetEquals(mappingColumns))
                throw Invalid("Association ColumnList must match MappingEntities.EntityCode exactly.");
            else if (!columns.Any(c => c.IsKey))
                columns = columns.Select(c => c with { IsKey = true }).ToList();
            if (columns.Any(c => !c.IsKey))
                throw Invalid("All relation mapping columns must form the composite primary key.");
        }
        if (columns.Count == 0 || columns.Count > 1024)
            throw Invalid("A table requires between 1 and 1024 columns.");
        if (columns.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != columns.Count)
            throw Invalid("Column names must be unique (case insensitive).");
        int keyCount = columns.Count(c => c.IsKey);
        if (keyCount > 16) throw Invalid("A clustered primary key cannot contain more than 16 columns.");
        warnings.Add("Fallback SQL types: key columns use NVARCHAR; other columns use NVARCHAR(MAX). ControlType is not a SQL type mapping.");
        if (keyCount == 0) warnings.Add("ColumnList does not identify a primary key; none has been inferred.");
        if (keyCount > 1)
            warnings.Add($"Composite key columns use NVARCHAR({450 / keyCount}) each to fit SQL Server's 900-byte clustered-key limit.");
        if (metadata.TryGetProperty("KeyColumn", out var topKey) && topKey.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(topKey.GetString())
            && !columns.Any(c => c.IsKey && c.Name == topKey.GetString()))
            warnings.Add("Top-level KeyColumn conflicts with ColumnList flags; only ColumnList flags were used.");
        return new Definition(table, columns, relation);
    }

    private static JsonElement FindRelation(JsonElement metadata)
    {
        string entityId = Scalar(metadata, "EntityId") ?? throw Invalid("Association EntityId is required to select its own relation.");
        if (!metadata.TryGetProperty("Relations", out var relations) || relations.ValueKind != JsonValueKind.Object)
            throw Invalid("Association Relations must be an object.");
        var matches = relations.EnumerateObject()
            .Where(p => p.Value.ValueKind == JsonValueKind.Object && Scalar(p.Value, "RelationEntityId") == entityId)
            .Select(p => p.Value).ToList();
        if (matches.Count != 1)
            throw Invalid($"Expected exactly one Relations node with RelationEntityId = {entityId}; found {matches.Count}.");
        return matches[0];
    }

    private static List<string?[]> NormalizeRows(JsonElement data, Definition definition, int keyCount)
    {
        var rows = new List<string?[]>();
        var byKey = new Dictionary<string, string?[]>(StringComparer.Ordinal);
        var names = definition.Columns.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        int index = 0;
        foreach (var row in data.EnumerateArray())
        {
            index++;
            RequireKind(row, JsonValueKind.Object, $"Data row {index}");
            foreach (var property in row.EnumerateObject())
                if (!names.Contains(property.Name))
                    throw Invalid($"Data row {index} contains column '{property.Name}' which is absent from the table definition.");
            var values = new string?[definition.Columns.Count];
            var keyValues = new List<string>();
            for (int i = 0; i < definition.Columns.Count; i++)
            {
                var column = definition.Columns[i];
                row.TryGetProperty(column.Name, out var value);
                values[i] = ValueText(value);
                if (!column.IsKey) continue;
                if (values[i] == null) throw Invalid($"Data row {index} has a missing/null key '{column.Name}'.");
                if (values[i]!.Length > 450 / keyCount)
                    throw Invalid($"Data row {index} key '{column.Name}' exceeds the default key length {450 / keyCount}.");
                keyValues.Add(values[i]!);
            }
            string key = JsonSerializer.Serialize(keyValues);
            if (byKey.TryGetValue(key, out var previous))
            {
                if (!previous.SequenceEqual(values))
                    throw Invalid($"Data row {index} repeats a key with conflicting values.");
                continue;
            }
            byKey.Add(key, values);
            rows.Add(values);
        }
        return rows;
    }

    private static string? ValueText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Undefined or JsonValueKind.Null => null,
        JsonValueKind.String => value.GetString(),
        _ => value.GetRawText(), // preserve number precision, booleans, and nested JSON
    };

    private static JsonDocument Parse(string? json, string field, JsonValueKind kind)
    {
        if (string.IsNullOrWhiteSpace(json)) throw Invalid($"{field} is missing or empty.");
        JsonDocument document;
        try { document = JsonDocument.Parse(json); }
        catch (JsonException ex) { throw Invalid($"{field} is not valid JSON: {ex.Message}"); }
        try
        {
            RequireKind(document.RootElement, kind, field);
            ValidateProperties(document.RootElement);
            return document;
        }
        catch { document.Dispose(); throw; }
    }

    private static void ValidateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw Invalid($"Duplicate JSON property '{property.Name}'.");
                ValidateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) ValidateProperties(item);
    }

    private static string RequiredString(JsonElement element, string name)
    {
        RequireKind(element, JsonValueKind.Object, name + " parent");
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
            throw Invalid($"{name} must be a nonempty string.");
        return value.GetString()!;
    }

    private static string? Scalar(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? ValueText(value) : null;

    private static void ValidateIdentifier(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier) || identifier.Length > 128 || identifier.EndsWith(' ') || identifier.Any(char.IsControl))
            throw Invalid("SQL identifiers must be nonempty, at most 128 UTF-16 characters, without control characters or trailing spaces.");
    }

    private static void RequireKind(JsonElement value, JsonValueKind kind, string name)
    {
        if (value.ValueKind != kind) throw Invalid($"{name} must be a JSON {kind}.");
    }

    private static string SqlType(Column column, int keys) => column.IsKey ? $"NVARCHAR({450 / keys})" : "NVARCHAR(MAX)";
    private static string JoinColumns(IEnumerable<Column> columns) => string.Join(", ", columns.Select(c => Quote(c.Name)));
    private static string Qualified(string table) => "[dbo]." + Quote(table);
    private static string Quote(string identifier) => "[" + identifier.Replace("]", "]]") + "]";
    private static string Literal(string text) => "N'" + text.Replace("'", "''") + "'";
    private static ArgumentException Invalid(string message) => new(message);
}
