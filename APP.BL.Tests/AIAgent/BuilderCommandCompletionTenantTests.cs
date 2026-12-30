using System.Data.SqlClient;
using System.Text.Json;
using App.BL;
using App.BL.AIAgent.GenericAgent;
using APP.Framework;
using APP.Framework.Plugin;
using Newtonsoft.Json.Linq;
using Xunit.Abstractions;

namespace APP.BL.Tests.AIAgent;

[CollectionDefinition("BuilderCompletionTenant", DisableParallelization = true)]
public class BuilderCompletionTenantCollection { }

[Collection("BuilderCompletionTenant")]
public class BuilderCommandCompletionTenantTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "ReadOnlyTenantIntegration")]
    public void Saved_transaction_is_read_with_captured_context_and_no_ambient_identity_when_configured()
    {
        var config = Environment.GetEnvironmentVariable("PLM_SQL_VALIDATION_CONFIG");
        var database = Environment.GetEnvironmentVariable("BUILDER_COMPLETION_VALIDATION_DATABASE");
        if (string.IsNullOrWhiteSpace(config) || string.IsNullOrWhiteSpace(database)) return;
        SD.LLBLGen.Pro.ORMSupportClasses.RuntimeConfiguration.ConfigureDQE<SD.LLBLGen.Pro.DQE.SqlServer.SQLServerDQEConfiguration>(
            c => c.AddDbProviderFactory(typeof(SqlClientFactory), "System.Data.SqlClient"));
        using var settings = JsonDocument.Parse(File.ReadAllText(config));
        var builder = new SqlConnectionStringBuilder(settings.RootElement.GetProperty("ConnectionStrings")
            .GetProperty("AppMasterDBConnectionString").GetString()) { InitialCatalog = database };
        using var connection = new SqlConnection(builder.ConnectionString);
        connection.Open();
        var transactionName = Environment.GetEnvironmentVariable("BUILDER_COMPLETION_VALIDATION_TRANSACTION") ?? "PlmImportQuery_EntityTable";
        using var command = new SqlCommand("SELECT DB_NAME(); SELECT TransactionID FROM dbo.AppTransaction WHERE TransactionName=@name", connection);
        command.Parameters.AddWithValue("@name", transactionName);
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(database, reader.GetString(0));
        Assert.True(reader.NextResult());
        Assert.True(reader.Read());
        var transactionId = Convert.ToInt32(reader.GetValue(0));
        Assert.False(reader.Read());
        var context = new AgentToolContext {
            SkillKey = "app-builder", ConnectionString = builder.ConnectionString, DatabaseName = database,
            UserId = int.Parse(Environment.GetEnvironmentVariable("BUILDER_COMPLETION_VALIDATION_USER")!),
            CompanyId = int.Parse(Environment.GetEnvironmentVariable("BUILDER_COMPLETION_VALIDATION_COMPANY")!),
            DataSourceId = int.Parse(Environment.GetEnvironmentVariable("BUILDER_COMPLETION_VALIDATION_SOURCE")!)
        };
        var request = Environment.GetEnvironmentVariable("BUILDER_COMPLETION_VALIDATION_REQUEST") ?? """
            Create or reuse the Master-Detail transaction PlmImportQuery_EntityTable, rooted in existing table dbo.PlmImportQuery_EntityTable.
            Create the command "Generate one entity data insert query":
            Action Type: Generate Table Upsert SQL From Json Array (89).
            Table name input: field binding to ImportToTableName.
            JSON array input: field binding to EntityDataCollection.
            SQL output: QueryInsertData.
            Then create a composition command, "Generate Inser SQL and Save", which includes the generation command and a "save".
            """;
        var original = ServerContext.Instance.CurrnetClientIdentity;
        try
        {
            ServerContext.OverrideThreadIdentity(null);
            Assert.Null(ServerContext.Instance.CurrnetClientIdentity);
            var result = BuilderCommandCompletion.Check("app-builder", new[] { new JObject { ["role"] = "user", ["content"] = request } }, context);
            Assert.NotNull(result.Request);
            Assert.NotNull(result.Transaction);
            Assert.Equal(transactionId, Convert.ToInt32(result.Transaction.Id));
            var api = result.Request.ActionType == 59 ? result.Transaction.CommandActionList.FirstOrDefault(c =>
                string.Equals(c.Name, result.Request.CommandName, StringComparison.OrdinalIgnoreCase)) : null;
            var transfer = api?.DataTransferSettingId > 0 ? BuilderCommandCompletion.WithTenantContext(context,
                () => AppTransactionDataTransferSettingBL.RetrieveOneAppTransactionDataTransferSettingExDto(api.DataTransferSettingId.Value)) : null;
            Assert.Equal(BuilderCommandCompletion.Validate(result.Request, result.Transaction, transfer), result.Error);
            var expectedError = Environment.GetEnvironmentVariable("BUILDER_COMPLETION_VALIDATION_EXPECTED_ERROR");
            if (!string.IsNullOrWhiteSpace(expectedError)) Assert.Contains(expectedError, result.Error);
            Assert.Null(ServerContext.Instance.CurrnetClientIdentity);
            output.WriteLine($"Database={database}; TransactionId={transactionId}; SavedCommands={result.Transaction.CommandActionList?.Count ?? 0}; Completion={result.Error ?? "verified"}");
        }
        finally { ServerContext.OverrideThreadIdentity(original); }
    }
}
