using System.Data.SqlClient;
using System.Text.Json;
using App.BL;

namespace APP.BL.Tests.AIAgent;

public class WorkflowIntegrationMigrationTests
{
    [Fact]
    public void Fresh_tenant_and_upgrade_have_workflow_tools_and_preserve_specialist_recovery_when_configured()
    {
        string? config = Environment.GetEnvironmentVariable("PLM_SQL_VALIDATION_CONFIG");
        if (string.IsNullOrWhiteSpace(config)) return;
        using var settings = JsonDocument.Parse(File.ReadAllText(config));
        var builder = new SqlConnectionStringBuilder(settings.RootElement.GetProperty("ConnectionStrings")
            .GetProperty("AppMasterDBConnectionString").GetString()) { InitialCatalog = "master" };
        string database = "WorkflowToolsValidation_" + Guid.NewGuid().ToString("N");
        using var admin = new SqlConnection(builder.ConnectionString);
        admin.Open();
        void AdminExecute(string sql) { using var cmd = new SqlCommand(sql, admin); cmd.ExecuteNonQuery(); }
        AdminExecute($"CREATE DATABASE [{database}]");
        try
        {
            builder.InitialCatalog = database;
            string root = Directory.GetParent(Path.GetDirectoryName(Path.GetFullPath(config))!)!.FullName;
            string folder = Path.Combine(root, "AppAI.Web", "Migrations");
            // Use the same complete migration chain as ProvisionNewTenant, starting with an empty database.
            Assert.True(AppTenantMigrationRunnerBL.RunPendingMigrations(builder.ConnectionString, folder, null) > 0);
            Assert.Equal(0, AppTenantMigrationRunnerBL.RunPendingMigrations(builder.ConnectionString, folder, null));
            using var connection = new SqlConnection(builder.ConnectionString);
            connection.Open();
            void Execute(string sql) { using var cmd = new SqlCommand(sql, connection) { CommandTimeout = 120 }; cmd.ExecuteNonQuery(); }
            object Scalar(string sql) { using var cmd = new SqlCommand(sql, connection); return cmd.ExecuteScalar(); }
            string[] required = { "api_cfg_list_providers", "api_cfg_get_provider", "api_cfg_upsert_provider", "api_cfg_list_apis",
                "api_cfg_get_api", "api_cfg_upsert_api", "api_cfg_capture_sample", "api_cfg_test_api", "api_cfg_open",
                "import_cfg_ensure_tables", "propose_specialist_handoff", "workflow_find_prompt_skills", "workflow_verify_api_llm_sql_pipeline" };
            void AssertTools()
            {
                foreach (string tool in required)
                {
                    using var cmd = new SqlCommand("""
                        SELECT COUNT(*) FROM dbo.AppAgentSkillSet a
                        JOIN dbo.AppAgentLibrarySubscription s ON s.AgentID=a.AgentID
                        JOIN dbo.AppAgentToolLibrary l ON l.LibraryKey=s.LibraryKey AND l.IsActive=1
                        JOIN dbo.AppAgentLibraryTool t ON t.LibraryKey=l.LibraryKey AND t.IsActive=1
                        WHERE a.AgentCode=N'app-workflow-configurator' AND t.ToolName=@tool
                        AND NOT EXISTS(SELECT 1 FROM dbo.AppAgentToolExclusion x
                            WHERE x.AgentID=a.AgentID AND x.LibraryKey=t.LibraryKey AND x.ToolName=t.ToolName)
                        """, connection);
                    cmd.Parameters.AddWithValue("@tool", tool);
                    Assert.True(Convert.ToInt32(cmd.ExecuteScalar()) > 0, "Workflow missing " + tool);
                }
                Assert.Equal(1, Scalar("SELECT COUNT(*) FROM dbo.AppAgentSkillSet WHERE AgentCode=N'app-workflow-configurator' AND SystemPrompt LIKE N'%[[]WORKFLOW_INLINE_INTEGRATION_V125]%'"));
                Assert.Equal(0, Scalar("SELECT COUNT(*) FROM dbo.AppAgentSkillSet WHERE IsActive=1 AND COALESCE(ExecutionMode,'Interactive')='Interactive' AND SystemPrompt NOT LIKE N'%[[]SPECIALIST_CAPABILITY_RECOVERY_V125]%'"));
                Assert.Equal(0, Scalar("SELECT COUNT(*) FROM dbo.AppAgentLibraryTool WHERE ToolName=N'propose_specialist_handoff' AND LibraryKey IN (N'platform-multi-agent',N'platform-data-integration-config') AND JSON_VALUE(ParameterSchemaJson,'$.properties.requiredToolName.type') IS NULL"));
            }
            AssertTools();
            // Simulate an older tenant with missing subscriptions/registrations and historical exclusions.
            Execute("""
                DELETE s FROM dbo.AppAgentLibrarySubscription s JOIN dbo.AppAgentSkillSet a ON a.AgentID=s.AgentID
                WHERE a.AgentCode=N'app-workflow-configurator' AND s.LibraryKey=N'platform-api-integration-config';
                DELETE dbo.AppAgentLibraryTool WHERE LibraryKey=N'platform-api-integration-config' AND ToolName=N'api_cfg_get_provider';
                UPDATE dbo.AppAgentLibraryTool SET IsActive=0 WHERE LibraryKey=N'platform-api-integration-config' AND ToolName=N'api_cfg_upsert_provider';
                UPDATE dbo.AppAgentToolLibrary SET IsActive=0 WHERE LibraryKey=N'platform-api-integration-config';
                INSERT dbo.AppAgentToolExclusion(AgentID,LibraryKey,ToolName)
                SELECT AgentID,N'platform-api-integration-config',N'api_cfg_get_provider'
                FROM dbo.AppAgentSkillSet WHERE AgentCode=N'app-workflow-configurator';
                """);
            string migration = File.ReadAllText(Path.Combine(folder, "V125__Workflow_Integration_Tools_And_Handoff_Recovery_xhu.sql"));
            Execute(migration);
            Execute(migration);
            string inputsMigration = File.ReadAllText(Path.Combine(folder, "V126__Preserve_Supplied_Api_Inputs_xhu.sql"));
            Execute(inputsMigration);
            Execute(inputsMigration);
            string pipelineMigration = File.ReadAllText(Path.Combine(folder, "V127__Workflow_Api_Llm_Sql_Bindings_xhu.sql"));
            Execute(pipelineMigration);
            Execute(pipelineMigration);
            string loopChildMigration = File.ReadAllText(Path.Combine(folder, "V128__Workflow_Loop_Child_Reference_xhu.sql"));
            Execute(loopChildMigration);
            Execute(loopChildMigration);
            AssertTools();
            string prompt = (string)Scalar("SELECT SystemPrompt FROM dbo.AppAgentSkillSet WHERE AgentCode=N'app-workflow-configurator'");
            Assert.Equal(1, prompt.Split("[WORKFLOW_INLINE_INTEGRATION_V125]").Length - 1);
            Assert.Equal(1, prompt.Split("[SPECIALIST_CAPABILITY_RECOVERY_V125]").Length - 1);
            Assert.Equal(1, prompt.Split("[SUPPLIED_API_INPUTS_V126]").Length - 1);
            Assert.Equal(1, prompt.Split("[WORKFLOW_API_LLM_SQL_V127]").Length - 1);
            Assert.Equal(1, prompt.Split("[WORKFLOW_LOOP_CHILD_V128]").Length - 1);
            Assert.Equal(1, Scalar("SELECT COUNT(*) FROM dbo.AppAgentLibraryTool WHERE LibraryKey=N'platform-workflow-config' AND ToolName=N'workflow_validate' AND JSON_VALUE(ParameterSchemaJson,'$.properties.expectedChildWorkflowTransactionId.type')=N'integer' AND JSON_VALUE(ParameterSchemaJson,'$.properties.requireContinueOnError.type')=N'boolean'"));
            Assert.Equal(0, Scalar("SELECT @@TRANCOUNT"));
        }
        finally
        {
            SqlConnection.ClearAllPools();
            AdminExecute($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]");
        }
    }
}
