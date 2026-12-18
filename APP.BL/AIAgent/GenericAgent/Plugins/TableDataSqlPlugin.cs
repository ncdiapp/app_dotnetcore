using System;
using App.BL.TenantBusiness;
using APP.Framework.Plugin;
using Newtonsoft.Json;

namespace App.BL.AIAgent.GenericAgent.Plugins;

public sealed class TableDataSqlPlugin
{
    [AgentTool("generate_table_upsert_sql_from_json_array",
        "Generate SQL from an existing local SQL Server table and a JSON object array. Uses physical primary keys and types. " +
        "Updates supplied fields, inserts missing keys; omitted fields remain unchanged on update. Generates SQL only, never executes it.")]
    public string GenerateTableUpsertQueryFromJsonArray(
        [AgentParam("Existing local table, optionally schema-qualified, e.g. dbo.Customer.")] string tableName,
        [AgentParam("JSON text containing an array of row objects; [] means zero rows.")] string jsonArray,
        AgentToolContext context = null)
    {
        try
        {
            var result = AppTableDataSqlBL.GenerateDetailed(tableName, jsonArray, context?.DataSourceId > 0 ? context.DataSourceId : null);
            return JsonConvert.SerializeObject(new { ok = true, sql = result.Sql, table = result.TableName,
                keyColumns = result.KeyColumns, sourceRowCount = result.SourceRowCount, schemaFingerprint = result.SchemaFingerprint });
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Data.SqlClient.SqlException)
        {
            return JsonConvert.SerializeObject(new { ok = false, error = ex.Message });
        }
    }
}
