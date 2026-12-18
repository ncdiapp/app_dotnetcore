using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using System.Text.Json;

namespace App.BL.TenantBusiness;

/// <summary>Shared BL entry point for SQL generation from physical local-table metadata.</summary>
public static class AppTableDataSqlBL
{
    public static string GenerateTableUpsertQueryFromJsonArray(string tableName, string jsonArray)
        => GenerateDetailed(tableName, jsonArray, null).Sql;

    // Data source is trusted host context, not a business parameter supplied by JSON/the LLM.
    internal static TableUpsertSqlResult GenerateDetailed(string tableName, string jsonArray, int? dataSourceId)
    {
        var fixture = AppCacheManagerBL.GetOneDatabaseFixture(dataSourceId ?? AppDataSourceRegisterBL.GetDefaultDataSourceRegId()
            ?? throw new InvalidOperationException("A current tenant SQL Server data source is required."));
        if (fixture == null) throw new InvalidOperationException("The current tenant data source is not available.");
        using var connection = new SqlConnection(fixture.ConnectionString);
        connection.Open();
        return TableUpsertSqlGenerator.Generate(ReadSchema(connection, tableName), jsonArray);
    }

    // Exact same projection is embedded into the output SQL to detect physical schema changes.
    internal static string SchemaQuery(string tableExpression) => @"
SELECT c.name AS [Name], ty.name AS [Type], c.max_length AS [MaxLength],
 c.precision AS [Precision], c.scale AS [Scale], c.is_nullable AS [Nullable],
 c.is_identity AS [Identity],
 CONVERT(bit, CASE WHEN c.is_computed=1 OR c.generated_always_type<>0 OR ty.name IN ('timestamp','rowversion') OR c.is_hidden=1 THEN 1 ELSE 0 END) AS [ReadOnly],
 ISNULL(k.key_ordinal,0) AS [KeyOrdinal], CONVERT(bit, CASE WHEN c.default_object_id<>0 THEN 1 ELSE 0 END) AS [HasDefault],
 c.collation_name AS [Collation], c.default_object_id AS [DefaultObjectId], c.user_type_id AS [UserTypeId],
 c.encryption_type AS [EncryptionType], ty.is_user_defined AS [UserDefined]
FROM sys.columns AS c JOIN sys.types AS ty ON ty.user_type_id=c.user_type_id
LEFT JOIN (SELECT ic.object_id,ic.column_id,ic.key_ordinal FROM sys.indexes AS i
 JOIN sys.index_columns AS ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id WHERE i.is_primary_key=1 AND i.is_disabled=0) AS k
 ON k.object_id=c.object_id AND k.column_id=c.column_id
WHERE c.object_id=OBJECT_ID(" + tableExpression + @",N'U')
ORDER BY c.column_id FOR JSON PATH, INCLUDE_NULL_VALUES";

    internal static TableUpsertSchema ReadSchema(SqlConnection connection, string tableName)
    {
        var (schema, table) = TableUpsertSqlGenerator.ParseTableName(tableName);
        string qualified = TableUpsertSqlGenerator.Quote(schema) + "." + TableUpsertSqlGenerator.Quote(table);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT (" + SchemaQuery("@table") + ");";
        command.Parameters.Add("@table", SqlDbType.NVarChar, 517).Value = qualified;
        string metadata = Convert.ToString(command.ExecuteScalar()) ?? "[]";
        if (string.IsNullOrWhiteSpace(metadata))
            throw new ArgumentException("Local user table not found or its metadata is not accessible: " + qualified);
        using var doc = JsonDocument.Parse(metadata);
        var columns = new List<TableUpsertColumn>();
        foreach (var c in doc.RootElement.EnumerateArray())
        {
            if (c.GetProperty("UserDefined").GetBoolean() || c.GetProperty("EncryptionType").ValueKind != JsonValueKind.Null)
                throw new ArgumentException("User-defined SQL types and encrypted columns are not supported by JSON SQL generation.");
            columns.Add(new(c.GetProperty("Name").GetString()!, c.GetProperty("Type").GetString()!,
                c.GetProperty("MaxLength").GetInt32(), c.GetProperty("Precision").GetInt32(), c.GetProperty("Scale").GetInt32(),
                c.GetProperty("Nullable").GetBoolean(), c.GetProperty("Identity").GetBoolean(), c.GetProperty("ReadOnly").GetBoolean(),
                c.GetProperty("KeyOrdinal").GetInt32(), c.GetProperty("HasDefault").GetBoolean(),
                c.GetProperty("Collation").ValueKind == JsonValueKind.Null ? null : c.GetProperty("Collation").GetString()));
        }
        if (columns.Count == 0) throw new ArgumentException("Local user table not found or its metadata is not accessible: " + qualified);
        // Specialized table semantics cannot be represented by a generic UPDATE/INSERT batch.
        command.CommandText = "SELECT COUNT(*) FROM sys.tables WHERE object_id=OBJECT_ID(@table,N'U') AND (is_memory_optimized=1 OR temporal_type<>0 OR is_filetable=1)";
        if (Convert.ToInt32(command.ExecuteScalar()) != 0)
            throw new ArgumentException("Memory-optimized, temporal and FileTables are not supported.");
        return new(connection.Database, schema, table, metadata, columns);
    }
}
