using System;
using System.Collections.Generic;
using System.Linq;
using System.Data.SqlClient;
using System.Data;
using APP.Components.EntityDto;
using APP.Framework.Communication;

namespace APP.TechPack.Services;

/// <summary>Generates SQL text; batch operations persist that text, never execute it.</summary>
internal static class PlmEntitySqlCommandService
{
    private const string SourceTable = "[dbo].[PlmImportQuery_EntityTable]";

    internal static OperationCallResult<AppMasterDetailDto> Generate(AppMasterDetailDto formData, bool createTable, string connectionString)
    {
        var result = new OperationCallResult<AppMasterDetailDto> { Object = formData };
        string output = createTable ? "QueryCreateTable" : "QueryInsertData";
        try
        {
            var candidates = new List<Dictionary<string, object>>();
            if (formData.DictOneToOneFields?.ContainsKey("EntityMetaData") == true)
                candidates.Add(formData.DictOneToOneFields);
            if (formData.DictSiblingOneToOneFields != null)
                candidates.AddRange(formData.DictSiblingOneToOneFields.Values
                    .Where(fields => fields != null && fields.ContainsKey("EntityMetaData")));
            if (candidates.Count != 1)
                throw new ArgumentException("Expected one current entity record containing EntityMetaData in the master or a sibling unit. Detail grids are not implicitly processed.");
            var fields = candidates[0];
            if (!fields.ContainsKey(output))
                throw new ArgumentException($"Include {output} in the same transaction unit as EntityMetaData.");
            var catalogue = ReadAssociationCodes(connectionString);
            var generated = GenerateQuery(fields, createTable, catalogue);
            // Assign only after complete validation, so a failed generation preserves the old query.
            fields[output] = generated.Sql;
            formData.IsDirty = true;
            foreach (string warning in generated.Warnings)
                result.ValidationResult.AddWarning(typeof(AppMasterDetailDto), "PlmSqlGeneration_Convention", warning);
        }
        catch (ArgumentException ex)
        {
            result.ValidationResult.AddError(typeof(AppMasterDetailDto), "PlmSqlGeneration_InvalidInput", ex.Message);
        }
        catch (SqlException ex)
        {
            result.ValidationResult.AddError(typeof(AppMasterDetailDto), "PlmSqlGeneration_CatalogueReadFailed",
                "Could not read relation EntityCode mappings from the current tenant's PlmImportQuery_EntityTable: " + ex.Message);
        }
        return result;
    }

    // Both One and All use this core, including relation expansion and validation.
    private static PlmEntitySqlGenerator.Result GenerateQuery(Dictionary<string, object> fields, bool createTable,
        IReadOnlyDictionary<string, string>? catalogue)
    {
        string metadata = fields["EntityMetaData"]?.ToString() ?? string.Empty;
        fields.TryGetValue("EntityDataCollection", out var data);
        return createTable
            ? PlmEntitySqlGenerator.GenerateCreateTable(metadata, catalogue)
            : PlmEntitySqlGenerator.GenerateInsertData(metadata, data?.ToString(), catalogue);
    }

    internal static OperationCallResult<AppMasterDetailDto> GenerateAll(AppMasterDetailDto formData, bool createTable,
        string connectionString)
    {
        var result = new OperationCallResult<AppMasterDetailDto> { Object = formData };
        try
        {
            if (formData.IsDirty)
                throw new ArgumentException("Save the current form before generating all entities. Batch generation uses saved tenant records.");
            using var connection = new SqlConnection(connectionString);
            connection.Open();
            GenerateAllOnConnection(formData, createTable, connection, SourceTable, result);
        }
        catch (Exception ex) when (ex is ArgumentException or SqlException or InvalidOperationException)
        {
            result.ValidationResult.AddError(typeof(AppMasterDetailDto), "PlmSqlGeneration_BatchFailed", ex.Message);
        }
        return result;
    }

    // The table argument is supplied only by trusted code (production uses SourceTable).
    // An open connection also lets integration tests exercise the real loop on a session-local table.
    private static void GenerateAllOnConnection(AppMasterDetailDto formData, bool createTable, SqlConnection connection,
        string table, OperationCallResult<AppMasterDetailDto> result)
    {
        if (formData.IsDirty)
            throw new ArgumentException("Save the current form before generating all entities.");
        string output = createTable ? "QueryCreateTable" : "QueryInsertData";
        var ids = new List<string>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = $"SELECT EntityId FROM {table} GROUP BY EntityId " +
                "HAVING EntityId IS NULL OR LTRIM(RTRIM(EntityId)) = N'' OR COUNT_BIG(*) <> 1";
            using var reader = command.ExecuteReader();
            if (reader.Read())
                throw new ArgumentException("Batch generation requires a nonempty, unique EntityId for every source row. No queries were changed.");
        }
        var catalogue = ReadAssociationCodes(connection, table);
        using (var command = connection.CreateCommand())
        {
            command.CommandText = $"SELECT EntityId FROM {table} ORDER BY EntityId";
            using var reader = command.ExecuteReader();
            while (reader.Read()) ids.Add(reader.GetString(0));
        }

        int succeeded = 0, failed = 0;
        foreach (string id in ids)
        {
            try
            {
                var fields = new Dictionary<string, object>();
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = $"SELECT EntityMetaData, " +
                        (createTable ? "NULL" : "EntityDataCollection") + $", [{output}] FROM {table} WHERE EntityId = @id";
                    command.Parameters.Add("@id", SqlDbType.NVarChar, -1).Value = id;
                    using var reader = command.ExecuteReader();
                    if (!reader.Read()) throw new ArgumentException("The source row was removed during generation.");
                    fields["EntityMetaData"] = reader.IsDBNull(0) ? null! : reader.GetString(0);
                    fields["EntityDataCollection"] = reader.IsDBNull(1) ? null! : reader.GetString(1);
                    fields[output] = reader.IsDBNull(2) ? null! : reader.GetString(2);
                    if (reader.Read()) throw new ArgumentException("EntityId is no longer unique.");
                }
                var generated = GenerateQuery(fields, createTable, catalogue);
                // Each row commits separately. Guard against edits made while its SQL was generated.
                using (var transaction = connection.BeginTransaction())
                using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    string Same(string column, string parameter) =>
                        $" AND (([{column}] IS NULL AND {parameter} IS NULL) OR " +
                        $"CONVERT(VARBINARY(MAX), [{column}]) = CONVERT(VARBINARY(MAX), {parameter}))";
                    command.CommandText = $"SET NOCOUNT ON; UPDATE {table} SET [{output}] = @sql WHERE EntityId = @id" +
                        Same("EntityMetaData", "@metadata") + Same(output, "@previous") +
                        (createTable ? "" : Same("EntityDataCollection", "@data")) + "; SELECT @@ROWCOUNT;";
                    command.Parameters.Add("@id", SqlDbType.NVarChar, -1).Value = id;
                    command.Parameters.Add("@sql", SqlDbType.NVarChar, -1).Value = generated.Sql;
                    command.Parameters.Add("@metadata", SqlDbType.NVarChar, -1).Value = fields["EntityMetaData"] ?? DBNull.Value;
                    command.Parameters.Add("@previous", SqlDbType.NVarChar, -1).Value = fields[output] ?? DBNull.Value;
                    if (!createTable)
                        command.Parameters.Add("@data", SqlDbType.NVarChar, -1).Value = fields["EntityDataCollection"] ?? DBNull.Value;
                    if (Convert.ToInt32(command.ExecuteScalar()) != 1)
                        throw new ArgumentException("Source data or the output query changed during generation; this row was not overwritten.");
                    transaction.Commit();
                }
                succeeded++;
                SynchronizeCurrentOutput(formData, id, fields, output, generated.Sql, createTable);
                foreach (string warning in generated.Warnings)
                    result.ValidationResult.AddWarning(typeof(AppMasterDetailDto), "PlmSqlGeneration_Convention", $"EntityId {id}: {warning}");
            }
            catch (Exception ex) when (ex is ArgumentException or SqlException)
            {
                failed++;
                result.ValidationResult.AddError(typeof(AppMasterDetailDto), "PlmSqlGeneration_RowFailed", $"EntityId {id}: {ex.Message}");
            }
        }
        result.ValidationResult.AddMessage(typeof(AppMasterDetailDto), "PlmSqlGeneration_BatchSummary",
            $"{output}: processed {ids.Count} entities; saved {succeeded}; failed {failed}. " +
            "Successful rows are already saved; failed rows retain their previous query. Generated SQL was not executed.");
    }

    private static void SynchronizeCurrentOutput(AppMasterDetailDto form, string id, Dictionary<string, object> source,
        string output, string sql, bool createTable)
    {
        var units = new List<Dictionary<string, object>>();
        if (form.DictOneToOneFields != null) units.Add(form.DictOneToOneFields);
        if (form.DictSiblingOneToOneFields != null)
            units.AddRange(form.DictSiblingOneToOneFields.Values.Where(fields => fields != null));
        foreach (var fields in units)
            if (fields.TryGetValue("EntityId", out var currentId) && currentId?.ToString() == id && fields.ContainsKey(output)
                && fields.TryGetValue("EntityMetaData", out var metadata) && Equals(metadata?.ToString(), source["EntityMetaData"])
                && (createTable || (fields.TryGetValue("EntityDataCollection", out var data) && Equals(data?.ToString(), source["EntityDataCollection"]))))
                fields[output] = sql; // Already saved: do not mark the form dirty.
    }

    private static IReadOnlyDictionary<string, string>? ReadAssociationCodes(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return null;
        using var connection = new SqlConnection(connectionString);
        connection.Open();
        return ReadAssociationCodes(connection, SourceTable);
    }

    private static IReadOnlyDictionary<string, string> ReadAssociationCodes(SqlConnection connection, string table)
    {
        var codes = new Dictionary<string, string>(StringComparer.Ordinal);
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT EntityId, EntityCode FROM {table} WHERE EntityType = 6 OR IsRelationEntity = 1";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (reader.IsDBNull(0) || reader.IsDBNull(1))
                throw new ArgumentException("Association catalogue entries require EntityId and EntityCode.");
            string id = reader.GetString(0);
            string code = reader.GetString(1);
            if (!codes.TryAdd(id, code))
                throw new ArgumentException($"Association EntityId {id} is duplicated in the catalogue.");
        }
        return codes;
    }
}
