using System.Data;
using System.Data.SqlClient;
using System.Text.Json;
using System.Text.Json.Nodes;
using APP.TechPack.Services;

// Tenant-specific maintenance. Default is a read-only plan; --apply commits structure/config/SQL text.
// --validate-imports runs the regenerated scripts inside a savepoint and rolls back their data changes.
try
{
if (args.Length < 3) throw new ArgumentException("Usage: <appsettings.json> <database> <report.json> [--apply] [--validate-imports]");
bool apply = args.Contains("--apply"), validate = args.Contains("--validate-imports");
if (validate && !apply) throw new ArgumentException("Import validation requires --apply (its data changes are rolled back).");
using var config = JsonDocument.Parse(File.ReadAllText(args[0]));
var builder = new SqlConnectionStringBuilder(config.RootElement.GetProperty("ConnectionStrings")
    .GetProperty("AppMasterDBConnectionString").GetString()) { InitialCatalog = args[1] };
if (builder.InitialCatalog != "TenantDB_WORKFLOW10") throw new ArgumentException("This repair is scoped to TenantDB_WORKFLOW10.");
using var connection = new SqlConnection(builder.ConnectionString);
connection.Open();
using var transaction = apply ? connection.BeginTransaction(IsolationLevel.Serializable) : null;
SqlCommand Command(string sql, params (string Name, object? Value)[] parameters)
{
    var command = new SqlCommand(sql, connection, transaction) { CommandTimeout = 180 };
    foreach (var p in parameters) command.Parameters.Add(p.Name, SqlDbType.NVarChar, -1).Value = p.Value ?? DBNull.Value;
    return command;
}
object? Scalar(string sql, params (string Name, object? Value)[] parameters)
{ using var command = Command(sql, parameters); return command.ExecuteScalar(); }
void Execute(string sql, params (string Name, object? Value)[] parameters)
{ using var command = Command(sql, parameters); command.ExecuteNonQuery(); }
string Q(string name) => "[" + name.Replace("]", "]]") + "]";
string Table(string name) => "[dbo]." + Q(name);
var source = new List<Entity>();
using (var command = Command("SELECT EntityId,EntityCode,EntityMetaData,EntityDataCollection,ImportToTableName,QueryCreateTable,QueryInsertData FROM dbo.PlmImportQuery_EntityTable"))
using (var reader = command.ExecuteReader())
    while (reader.Read())
        source.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
            reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6)));
if (source.Count != 443) throw new InvalidOperationException("Source count changed; review the repair against the new dataset.");
var codes = source.Where(e => e.Type == "Association").ToDictionary(e => e.Id, e => e.Code);
var targets = source.ToDictionary(e => e.Id, e => e.Target);
var changes = new List<object>();
var occupied = targets.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
foreach (var group in source.Where(e => e.Type != "SystemTable").GroupBy(e => e.Target, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
{
    var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    using (var command = Command("SELECT name FROM sys.columns WHERE object_id=OBJECT_ID(@t,N'U')", ("@t", Table(group.Key))))
    using (var reader = command.ExecuteReader()) while (reader.Read()) existing.Add(reader.GetString(0));
    var compatible = group.Where(e => e.ColumnNames.All(existing.Contains)).OrderBy(e => int.Parse(e.Id)).ToArray();
    if (compatible.Length != 1) throw new InvalidOperationException("Cannot unambiguously preserve the existing collision table: " + group.Key);
    foreach (var entity in group.Where(e => e.Id != compatible[0].Id))
    {
        string suffix = "__Entity_" + entity.Id;
        string name = group.Key[..Math.Min(group.Key.Length, 128 - suffix.Length)] + suffix;
        if (!occupied.Add(name) || Scalar("SELECT OBJECT_ID(@t)", ("@t", Table(name))) is not DBNull)
            throw new InvalidOperationException("Proposed new collision target is already occupied: " + name);
        targets[entity.Id] = name;
        changes.Add(new { Kind = "TargetRename", EntityId = entity.Id, From = entity.Target, To = name });
    }
}
var keyLists = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
using (var command = Command("SELECT t.name,c.name FROM sys.tables t JOIN sys.indexes i ON i.object_id=t.object_id AND i.is_primary_key=1 AND i.is_disabled=0 JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE SCHEMA_NAME(t.schema_id)=N'dbo' ORDER BY t.name,ic.key_ordinal"))
using (var reader = command.ExecuteReader())
    while (reader.Read())
    {
        string name = reader.GetString(0);
        if (!keyLists.TryGetValue(name, out var keys)) keyLists[name] = keys = new List<string>();
        keys.Add(reader.GetString(1));
    }
var physicalKeys = keyLists.ToDictionary(p => p.Key, p => p.Value.ToArray(), StringComparer.OrdinalIgnoreCase);
var allParts = source.ToDictionary(e => e.Id, e => PlmEntitySqlGenerator.GetImportParts(e.Metadata, e.Data, codes, targets, physicalKeys));
var parts = allParts.Values.SelectMany(p => p).GroupBy(p => p.TableName, StringComparer.OrdinalIgnoreCase).ToArray();
foreach (var group in parts)
{
    var part = group.OrderByDescending(p => p.KeyColumns.Count).First();
    // System aliases may project subsets; relation definitions must agree on their full composite key.
    if (group.Any(p => p.KeyColumns.Count > 0 && !p.KeyColumns.SequenceEqual(part.KeyColumns, StringComparer.OrdinalIgnoreCase)))
        throw new InvalidOperationException("Inconsistent keys for target " + part.TableName);
    bool exists = Scalar("SELECT OBJECT_ID(@t,N'U')", ("@t", Table(part.TableName))) is not DBNull;
    if (!exists)
    {
        changes.Add(new { Kind = "CreateTable", Table = part.TableName, Keys = part.KeyColumns });
        if (apply) Execute(part.CreateTableSql);
        continue;
    }
    var columns = new List<(string Name, string Type, int MaxLength, bool Nullable, int Key, int Precision, int Scale, string? Collation)>();
    using (var command = Command("""
        SELECT c.name,ty.name,c.max_length,c.is_nullable,ISNULL(ic.key_ordinal,0),c.precision,c.scale,c.collation_name
        FROM sys.columns c JOIN sys.types ty ON ty.user_type_id=c.user_type_id
        LEFT JOIN sys.indexes i ON i.object_id=c.object_id AND i.is_primary_key=1
        LEFT JOIN sys.index_columns ic ON ic.object_id=c.object_id AND ic.index_id=i.index_id AND ic.column_id=c.column_id
        WHERE c.object_id=OBJECT_ID(@t,N'U') ORDER BY c.column_id
        """, ("@t", Table(part.TableName))))
    using (var reader = command.ExecuteReader())
        while (reader.Read()) columns.Add((reader.GetString(0), reader.GetString(1), reader.GetInt16(2), reader.GetBoolean(3), Convert.ToInt32(reader.GetValue(4)), Convert.ToInt32(reader.GetValue(5)), Convert.ToInt32(reader.GetValue(6)), reader.IsDBNull(7) ? null : reader.GetString(7)));
    var keys = columns.Where(c => c.Key > 0).OrderBy(c => c.Key).Select(c => c.Name).ToArray();
    foreach (string column in group.SelectMany(p => p.Columns).Distinct(StringComparer.OrdinalIgnoreCase))
        if (!columns.Any(c => c.Name.Equals(column, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Missing target column " + part.TableName + "." + column);
    if (keys.Length != 0)
    {
        if (!keys.SequenceEqual(part.KeyColumns, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("Physical primary key disagrees with PLM metadata: " + part.TableName);
        continue;
    }
    if (part.KeyColumns.Count < 2 || part.Columns.Count != part.KeyColumns.Count)
        throw new InvalidOperationException("Refusing to infer a primary key on a non-relation table: " + part.TableName);
    int length = 450 / part.KeyColumns.Count;
    string table = Table(part.TableName);
    var alterations = new List<string>();
    foreach (var key in part.KeyColumns)
    {
        var col = columns.Single(c => c.Name == key);
        string type = col.Type switch
        {
            "nvarchar" => $"NVARCHAR({(col.MaxLength < 0 ? length : Math.Min(length, col.MaxLength / 2))})",
            "varchar" => $"VARCHAR({(col.MaxLength < 0 ? length * 2 : Math.Min(length * 2, col.MaxLength))})",
            "int" or "bigint" or "smallint" or "tinyint" or "bit" or "uniqueidentifier" => col.Type,
            "decimal" or "numeric" => $"{col.Type}({col.Precision},{col.Scale})",
            _ => throw new InvalidOperationException("Unexpected relation key type: " + table + "." + key)
        };
        string overlong = col.Type is "nvarchar" or "varchar" ? $" OR DATALENGTH({Q(key)})>@max" : "";
        long invalid = Convert.ToInt64(Scalar($"SELECT COUNT_BIG(*) FROM {table} WHERE {Q(key)} IS NULL" + overlong, ("@max", length * 2)));
        if (invalid > 0) throw new InvalidOperationException("Cannot safely bound/not-null key " + table + "." + key);
        if (col.Collation != null && col.Collation.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
            throw new InvalidOperationException("Unexpected physical collation name.");
        alterations.Add($"ALTER TABLE {table} ALTER COLUMN {Q(key)} {type}" + (col.Collation == null ? "" : " COLLATE " + col.Collation) + " NOT NULL;");
    }
    string keyNames = string.Join(",", part.KeyColumns.Select(Q));
    if (Convert.ToInt64(Scalar($"SELECT COUNT_BIG(*) FROM (SELECT {keyNames} FROM {table} GROUP BY {keyNames} HAVING COUNT_BIG(*)>1) d")) != 0)
        throw new InvalidOperationException("Existing relation rows contain duplicate keys: " + table);
    long before = Convert.ToInt64(Scalar($"SELECT COUNT_BIG(*) FROM {table}"));
    changes.Add(new { Kind = "AddRelationPrimaryKey", Table = part.TableName, ExistingRows = before, KeyLength = length, Keys = part.KeyColumns });
    if (apply)
    {
        foreach (string alteration in alterations) Execute(alteration);
        Execute($"ALTER TABLE {table} ADD PRIMARY KEY CLUSTERED ({keyNames});");
        if (before != Convert.ToInt64(Scalar($"SELECT COUNT_BIG(*) FROM {table}"))) throw new InvalidOperationException("Row count changed during key repair.");
    }
}
var queries = source.ToDictionary(e => e.Id, e => (
    Create: PlmEntitySqlGenerator.GenerateCreateTable(e.Metadata, codes, targets).Sql,
    Insert: PlmEntitySqlGenerator.GenerateInsertData(e.Metadata, e.Data, codes, targets, physicalKeys).Sql));
if (queries.Values.Any(q => q.Create.TrimStart().StartsWith("--") || q.Insert.TrimStart().StartsWith("--")))
    throw new InvalidOperationException("Generated queries must not start with comments.");
string backup = Path.GetFullPath(args[2]) + ".before." + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfff") + ".json";
if (apply)
{
    // Backups contain tenant source data. Keep them in a private directory; never print their contents.
    string commandBackup = Convert.ToString(Scalar("SELECT (SELECT * FROM dbo.AppProjectWorkFlowAction WHERE WorkFlowActionID IN (2,31,32,34) FOR JSON PATH)"))!;
    File.WriteAllText(backup, JsonSerializer.Serialize(new { Database = connection.Database, Entities = source, Commands = JsonNode.Parse(commandBackup) }));
    int methodOne = Convert.ToInt32(Scalar("SELECT MethodRegisterID FROM dbo.AppExternalMethodRegister WHERE AssemblyName=N'APP.TechPack' AND MethodName=N'GenerateOnePlmEntityInsertDataQuery'"));
    int methodAll = Convert.ToInt32(Scalar("SELECT MethodRegisterID FROM dbo.AppExternalMethodRegister WHERE AssemblyName=N'APP.TechPack' AND MethodName=N'GenerateAllPlmEntityInsertDataQuery'"));
    if (methodOne == 0 || methodAll == 0) throw new InvalidOperationException("Missing PLM external method registrations.");
    foreach (var item in new[] { (Id: 31, Method: methodAll, Name: "Generate All PLM Entity Insert Queries"),
        (Id: 32, Method: methodOne, Name: "Generate One PLM Entity And Relations Insert Query") })
    {
        string json = Convert.ToString(Scalar("SELECT FormulaExpression FROM dbo.AppProjectWorkFlowAction WHERE WorkFlowActionID=@id", ("@id", item.Id)))!;
        var node = JsonNode.Parse(json)!.AsObject();
        node["ExternalMethodRegisterId"] = item.Method;
        node["TableUpsertSql"] = null;
        Execute("UPDATE dbo.AppProjectWorkFlowAction SET ActionType=38,Name=@name,FormulaExpression=@json WHERE WorkFlowActionID=@id",
            ("@name", item.Name), ("@json", node.ToJsonString()), ("@id", item.Id));
    }
    string compositeJson = Convert.ToString(Scalar("SELECT FormulaExpression FROM dbo.AppProjectWorkFlowAction WHERE WorkFlowActionID=34"))!;
    var composite = JsonNode.Parse(compositeJson)!.AsObject();
    foreach (var child in composite["ChildActionList"]!.AsArray())
        if (child?["CommandId"]?.GetValue<int>() == 32)
            child["CommandDisplay"] = "User Defined: Generate One PLM Entity And Relations Insert Query";
    Execute("UPDATE dbo.AppProjectWorkFlowAction SET FormulaExpression=@json WHERE WorkFlowActionID=34", ("@json", composite.ToJsonString()));
    foreach (var entity in source)
    {
        // Serializable locks keep API writes from racing the snapshot and regenerated outputs.
        Execute("UPDATE dbo.PlmImportQuery_EntityTable SET ImportToTableName=@t,QueryCreateTable=@c,QueryInsertData=@i WHERE EntityId=@id",
            ("@t", targets[entity.Id]), ("@c", queries[entity.Id].Create), ("@i", queries[entity.Id].Insert), ("@id", entity.Id));
    }
}
long validatedSourceRows = 0;
if (validate)
{
    Execute("SAVE TRANSACTION PlmRepairImportValidation;");
    foreach (var entity in source.OrderBy(e => int.Parse(e.Id)))
    {
        try { Execute(queries[entity.Id].Insert); }
        catch (Exception ex) { throw new InvalidOperationException("Import validation failed for EntityId " + entity.Id, ex); }
    }
    // Every expected row must be present by its complete key after all scripts, including shared targets.
    foreach (var part in allParts.Values.SelectMany(p => p))
    {
        using var data = JsonDocument.Parse(part.DataJson);
        long count = data.RootElement.GetArrayLength();
        if (count == 0) continue;
        string path(string key) => "N'$.\"" + key.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("'", "''") + "\"'";
        string predicate = string.Join(" AND ", part.KeyColumns.Select(k => $"t.{Q(k)}=JSON_VALUE(j.[value],{path(k)}) COLLATE DATABASE_DEFAULT"));
        long missing = Convert.ToInt64(Scalar($"SELECT COUNT_BIG(*) FROM OPENJSON(@data) j WHERE NOT EXISTS (SELECT 1 FROM {Table(part.TableName)} t WHERE {predicate})", ("@data", part.DataJson)));
        if (missing != 0) throw new InvalidOperationException("Missing keys after import validation: " + part.TableName);
        validatedSourceRows += count;
    }
    Execute("ROLLBACK TRANSACTION PlmRepairImportValidation;");
}
transaction?.Commit();
var report = new { Database = connection.Database, AtUtc = DateTimeOffset.UtcNow,
    Applied = apply, Entities = source.Count, UniqueTargetTables = parts.Length, QueriesGenerated = queries.Count,
    ImportScriptsValidated = validate ? source.Count : 0, ValidatedSourceRowsIncludingRelationCopies = validatedSourceRows,
    ImportDataChangesRolledBack = validate, Changes = changes };
File.WriteAllText(args[2], JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine(JsonSerializer.Serialize(report));
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.ToString());
    Environment.ExitCode = 1;
}

sealed record Entity(string Id, string Code, string Metadata, string Data, string Target, string? Create, string? Insert)
{
    public string Type { get { using var doc = JsonDocument.Parse(Metadata); return doc.RootElement.GetProperty("EntityTypeName").GetString()!; } }
    public string[] ColumnNames { get { using var doc = JsonDocument.Parse(Metadata); return doc.RootElement.GetProperty("ColumnList").EnumerateArray()
        .Select(c => c.GetProperty("Name").GetString()!).ToArray(); } }
}
