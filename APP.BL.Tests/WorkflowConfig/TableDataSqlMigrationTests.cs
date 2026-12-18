using System.Data.SqlClient;
using System.Text.Json;

namespace APP.BL.Tests.WorkflowConfig;

public class TableDataSqlMigrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Upgrade_registers_for_three_agents_and_adopts_legacy_seed_idempotently_when_configured(bool legacySeed)
    {
        string? config = Environment.GetEnvironmentVariable("PLM_SQL_VALIDATION_CONFIG");
        if (string.IsNullOrWhiteSpace(config)) return;
        using var settings = JsonDocument.Parse(File.ReadAllText(config));
        var builder = new SqlConnectionStringBuilder(settings.RootElement.GetProperty("ConnectionStrings")
            .GetProperty("AppMasterDBConnectionString").GetString()) { InitialCatalog = "tempdb" };
        using var connection = new SqlConnection(builder.ConnectionString);
        connection.Open();
        void Execute(string sql) { using var cmd = new SqlCommand(sql, connection); cmd.ExecuteNonQuery(); }
        object? Scalar(string sql) { using var cmd = new SqlCommand(sql, connection); return cmd.ExecuteScalar(); }

        // Session-local copies only; no tenant registrations or subscriptions are changed.
        Execute("""
            CREATE TABLE #Libraries (LibraryKey NVARCHAR(100) PRIMARY KEY,DomainKey NVARCHAR(100),LibraryName NVARCHAR(200),Description NVARCHAR(MAX),ToolCategory NVARCHAR(50),IsActive BIT);
            CREATE TABLE #Tools (LibraryToolId INT IDENTITY PRIMARY KEY,LibraryKey NVARCHAR(100),ToolName NVARCHAR(200),ToolDescription NVARCHAR(MAX),ParameterSchemaJson NVARCHAR(MAX),ToolType NVARCHAR(50),ToolConfig NVARCHAR(MAX),IsActive BIT,SortOrder INT, UNIQUE(LibraryKey,ToolName));
            CREATE TABLE #Catalog (Source NVARCHAR(30),LibraryKey NVARCHAR(100),ToolName NVARCHAR(200),Description NVARCHAR(MAX),InputSummary NVARCHAR(1000),Risk NVARCHAR(10),SyncedAt DATETIME2 NOT NULL DEFAULT GETUTCDATE(), UNIQUE(LibraryKey,ToolName));
            CREATE TABLE #Agents (AgentID INT PRIMARY KEY,AgentCode NVARCHAR(100) UNIQUE,SystemPrompt NVARCHAR(MAX));
            CREATE TABLE #Subscriptions (AgentID INT,LibraryKey NVARCHAR(100),PRIMARY KEY(AgentID,LibraryKey));
            INSERT #Libraries VALUES(N'platform-database',N'platform',N'Database',N'existing',N'BuiltIn',1);
            INSERT #Tools (LibraryKey,ToolName,ToolDescription) VALUES(N'platform-database',N'other_tool',N'unchanged'),(N'workflow',N'workflow_plan_configuration',N'existing help');
            INSERT #Agents VALUES(10,N'app-builder',N'original'),(20,N'app-workflow-configurator',N'original'),(30,N'app-import-configurator',NULL),(40,N'unrelated-agent',N'leave this prompt alone');
            INSERT #Subscriptions VALUES(40,N'platform-database');
            """);
        if (legacySeed)
            Execute("""
                INSERT #Tools (LibraryKey,ToolName) VALUES(N'platform-database',N'generate_table_upsert_sql_from_json_array');
                INSERT #Catalog (LibraryKey,ToolName,Risk) VALUES(N'platform-database',N'generate_table_upsert_sql_from_json_array',N'read');
                """);

        string root = Directory.GetParent(Path.GetDirectoryName(Path.GetFullPath(config))!)!.FullName;
        string migration = File.ReadAllText(Path.Combine(root, "AppAI.Web", "Migrations", "V123__Table_Upsert_SQL_From_Json_Array_xhu.sql"));
        foreach (var pair in new[] { ("AppAgentToolLibrary", "Libraries"), ("AppAgentLibraryTool", "Tools"),
                     ("AppAgentToolCatalog", "Catalog"), ("AppAgentLibrarySubscription", "Subscriptions"), ("AppAgentSkillSet", "Agents") })
            migration = migration.Replace("dbo." + pair.Item1, "#" + pair.Item2);
        migration = migration.Replace("OBJECT_ID(N'#Catalog'", "OBJECT_ID(N'tempdb..#Catalog'");
        Execute(migration);
        Execute(migration);

        Assert.Equal(1, Scalar("SELECT COUNT(*) FROM #Tools WHERE LibraryKey=N'platform-table-data-sql' AND ToolName=N'generate_table_upsert_sql_from_json_array' AND IsActive=1"));
        Assert.Equal(1, Scalar("SELECT COUNT(*) FROM #Catalog WHERE LibraryKey=N'platform-table-data-sql' AND Risk=N'read'"));
        Assert.Equal(3, Scalar("SELECT COUNT(*) FROM #Subscriptions WHERE LibraryKey=N'platform-table-data-sql'"));
        Assert.Equal(0, Scalar("SELECT COUNT(*) FROM #Subscriptions WHERE LibraryKey=N'platform-table-data-sql' AND AgentID=40"));
        Assert.Equal(1, Scalar("SELECT COUNT(*) FROM #Subscriptions WHERE LibraryKey=N'platform-database' AND AgentID=40"));
        Assert.Equal(0, Scalar("SELECT COUNT(*) FROM #Tools WHERE LibraryKey=N'platform-database' AND ToolName=N'generate_table_upsert_sql_from_json_array'"));
        Assert.Equal(0, Scalar("SELECT COUNT(*) FROM #Catalog WHERE LibraryKey=N'platform-database' AND ToolName=N'generate_table_upsert_sql_from_json_array'"));
        Assert.Equal("unchanged", Scalar("SELECT ToolDescription FROM #Tools WHERE ToolName=N'other_tool'"));
        Assert.Equal("leave this prompt alone", Scalar("SELECT SystemPrompt FROM #Agents WHERE AgentID=40"));
        Assert.StartsWith("original", Convert.ToString(Scalar("SELECT SystemPrompt FROM #Agents WHERE AgentID=10")));
        string prompt = Convert.ToString(Scalar("SELECT SystemPrompt FROM #Agents WHERE AgentID=30"))!;
        Assert.Equal(1, prompt.Split("[TABLE_UPSERT_SQL_FROM_JSON_ARRAY_V123]").Length - 1);
        string help = Convert.ToString(Scalar("SELECT ToolDescription FROM #Tools WHERE ToolName=N'workflow_plan_configuration'"))!;
        Assert.Equal(1, help.Split("tableUpsertSql").Length - 1);
        using var toolConfig = JsonDocument.Parse(Convert.ToString(Scalar("SELECT ToolConfig FROM #Tools WHERE LibraryKey=N'platform-table-data-sql'"))!);
        Assert.Equal("GenerateTableUpsertQueryFromJsonArray", toolConfig.RootElement.GetProperty("MethodName").GetString());
        Assert.Equal(0, Scalar("SELECT @@TRANCOUNT"));
    }
}
