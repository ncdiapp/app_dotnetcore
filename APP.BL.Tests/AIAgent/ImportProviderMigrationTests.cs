using System.Data.SqlClient;
using System.Text.Json;

namespace APP.BL.Tests.AIAgent;

public class ImportProviderMigrationTests
{
    [Fact]
    public void Upgrade_exposes_provider_creation_only_to_import_agent_and_is_idempotent_when_configured()
    {
        string? config = Environment.GetEnvironmentVariable("PLM_SQL_VALIDATION_CONFIG");
        if (string.IsNullOrWhiteSpace(config)) return;
        using var settings = JsonDocument.Parse(File.ReadAllText(config));
        var builder = new SqlConnectionStringBuilder(settings.RootElement.GetProperty("ConnectionStrings")
            .GetProperty("AppMasterDBConnectionString").GetString()) { InitialCatalog = "tempdb" };
        using var connection = new SqlConnection(builder.ConnectionString);
        connection.Open();
        void Execute(string sql) { using var cmd = new SqlCommand(sql, connection); cmd.ExecuteNonQuery(); }
        object Scalar(string sql) { using var cmd = new SqlCommand(sql, connection); return cmd.ExecuteScalar(); }
        Execute("""
            CREATE TABLE #Libraries (LibraryKey NVARCHAR(100) PRIMARY KEY);
            CREATE TABLE #Agents (AgentID INT PRIMARY KEY,AgentCode NVARCHAR(100),SystemPrompt NVARCHAR(MAX));
            CREATE TABLE #Subscriptions (AgentID INT,LibraryKey NVARCHAR(100),PRIMARY KEY(AgentID,LibraryKey));
            CREATE TABLE #Exclusions (AgentID INT,LibraryKey NVARCHAR(100),ToolName NVARCHAR(200));
            INSERT #Libraries VALUES(N'platform-api-integration-config');
            INSERT #Agents VALUES(10,N'app-import-configurator',N'original'),(20,N'app-api-configurator',N'unchanged');
            INSERT #Exclusions VALUES
                (10,N'platform-api-integration-config',N'api_cfg_upsert_provider'),
                (10,N'platform-api-integration-config',N'api_cfg_delete_provider'),
                (20,N'platform-api-integration-config',N'api_cfg_upsert_provider');
            """);
        string root = Directory.GetParent(Path.GetDirectoryName(Path.GetFullPath(config))!)!.FullName;
        string migration = File.ReadAllText(Path.Combine(root, "AppAI.Web", "Migrations", "V124__Import_Agent_Provider_Creation_xhu.sql"));
        foreach (var (table, local) in new[] { ("AppAgentSkillSet", "Agents"), ("AppAgentToolLibrary", "Libraries"),
                     ("AppAgentLibrarySubscription", "Subscriptions"), ("AppAgentToolExclusion", "Exclusions") })
            migration = migration.Replace("dbo." + table, "#" + local);
        Execute(migration);
        Execute(migration);
        Assert.Equal(1, Scalar("SELECT COUNT(*) FROM #Subscriptions WHERE AgentID=10 AND LibraryKey=N'platform-api-integration-config'"));
        Assert.Equal(0, Scalar("SELECT COUNT(*) FROM #Subscriptions WHERE AgentID=20"));
        Assert.Equal(0, Scalar("SELECT COUNT(*) FROM #Exclusions WHERE AgentID=10 AND ToolName=N'api_cfg_upsert_provider'"));
        Assert.Equal(1, Scalar("SELECT COUNT(*) FROM #Exclusions WHERE AgentID=10 AND ToolName=N'api_cfg_delete_provider'"));
        Assert.Equal(1, Scalar("SELECT COUNT(*) FROM #Exclusions WHERE AgentID=20 AND ToolName=N'api_cfg_upsert_provider'"));
        Assert.Equal("unchanged", Scalar("SELECT SystemPrompt FROM #Agents WHERE AgentID=20"));
        string prompt = (string)Scalar("SELECT SystemPrompt FROM #Agents WHERE AgentID=10");
        Assert.StartsWith("original", prompt);
        Assert.Equal(1, prompt.Split("[IMPORT_API_PROVIDER_CREATION_V124]").Length - 1);
        Assert.Equal(0, Scalar("SELECT @@TRANCOUNT"));
    }
}
