using System.Data.SqlClient;
using System.Text.Json;
using App.BL;
using App.BL.AIAgent.GenericAgent.ApiProvider;
using App.BL.AIAgent.GenericAgent.Plugins;
using APP.Components.Dto;
using APP.Framework;
using Newtonsoft.Json.Linq;

namespace APP.BL.Tests.AIAgent;

public class ApiProviderValidationTests
{
    [Theory]
    [InlineData("apiUrl")]
    [InlineData("ApiUrl")]
    [InlineData("url")]
    [InlineData("Url")]
    public void Supported_http_url_fields_identify_third_party_apis(string urlField)
    {
        var patch = new JObject { ["apiConfig"] = new JObject { [urlField] = "http://example.invalid/entities" } };
        Assert.True(ApiIntegrationConfigBL.LooksLikeThirdPartyHttpOp(patch));
        patch["transactionId"] = 123;
        Assert.False(ApiIntegrationConfigBL.LooksLikeThirdPartyHttpOp(patch));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    public void Invalid_provider_ids_are_rejected_without_a_database(int? providerId)
    {
        string error = ApiIntegrationConfigPlugin.ValidateApiProvider(providerId);
        Assert.Contains("positive existing provider ID", error);
        Assert.Contains("api_cfg_upsert_provider", error);
    }

    [Fact]
    public async Task Empty_tenant_seeds_builtin_and_rejects_missing_providers_before_preview_or_save_when_configured()
    {
        string? config = Environment.GetEnvironmentVariable("PLM_SQL_VALIDATION_CONFIG");
        string? sourceDatabase = Environment.GetEnvironmentVariable("API_PROVIDER_VALIDATION_DATABASE");
        if (string.IsNullOrWhiteSpace(config) || string.IsNullOrWhiteSpace(sourceDatabase)) return;
        SD.LLBLGen.Pro.ORMSupportClasses.RuntimeConfiguration.ConfigureDQE<SD.LLBLGen.Pro.DQE.SqlServer.SQLServerDQEConfiguration>(
            c => c.AddDbProviderFactory(typeof(SqlClientFactory), "System.Data.SqlClient"));
        using var settings = JsonDocument.Parse(File.ReadAllText(config));
        var builder = new SqlConnectionStringBuilder(settings.RootElement.GetProperty("ConnectionStrings")
            .GetProperty("AppMasterDBConnectionString").GetString());
        // Create a disposable schema copy, never delete providers in a real tenant.
        sourceDatabase = sourceDatabase.Replace("]", "]]");
        string database = "ApiProviderValidation_" + Guid.NewGuid().ToString("N");
        builder.InitialCatalog = "master";
        using var admin = new SqlConnection(builder.ConnectionString);
        admin.Open();
        void Execute(string sql) { using var cmd = new SqlCommand(sql, admin); cmd.ExecuteNonQuery(); }
        object Scalar(string sql) { using var cmd = new SqlCommand(sql, admin); return cmd.ExecuteScalar(); }
        Execute($"CREATE DATABASE [{database}]");
        var previousIdentity = ServerContext.Instance.CurrnetClientIdentity;
        try
        {
            foreach (string table in new[] { "AppIntergrationSetting", "AppIntergrationSettingParameter" })
                Execute($"SELECT TOP(0) * INTO [{database}].dbo.[{table}] FROM [{sourceDatabase}].dbo.[{table}]");
            builder.InitialCatalog = database;
            ServerContext.OverrideThreadIdentity(new AppClientIdentity
            {
                CurrentUserDbConnectionString = builder.ConnectionString,
                CurrentUserDataBaseName = database,
                UserId = 1,
                CurrentWorkingCompanyId = 1
            });

            var plugin = new ApiIntegrationConfigPlugin();
            // This was the original crash: list -> ensure missing built-in -> null.IsNew.
            var list = JObject.Parse(plugin.ListProviders(includeAppBuiltIn: false));
            Assert.True(list.Value<bool>("ok"), list.ToString());
            Assert.Equal(0, list.Value<int>("count"));
            Assert.Null(AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingExDto(999999));
            AppIntergrationSettingBL.EnsureAppBuiltInProviderExists();
            Assert.Equal(1, Scalar($"SELECT COUNT(*) FROM [{database}].dbo.AppIntergrationSetting WHERE IntergrationSettingID=1"));
            Assert.True(JObject.Parse(plugin.GetProvider(providerId: 1)).Value<bool>("ok"));
            Assert.True(JObject.Parse(plugin.ListApis()).Value<bool>("ok"));
            Assert.Null(ApiIntegrationConfigPlugin.ValidateApiProvider(1));
            var missing = JObject.Parse(plugin.GetProvider(providerId: 999999));
            Assert.False(missing.Value<bool>("ok"));
            Assert.Contains("not found", missing.Value<string>("error"));

            string dto = """
                {"providerId":999999,"actionCode":"ValidationOnly","httpMethod":"Get",
                 "apiConfig":{"apiUrl":"http://example.invalid/entities","method":"GET"}}
                """;
            var wrongProvider = JObject.Parse(await plugin.UpsertApi(dtoJson: dto.Replace("999999", "1"), dryRun: true));
            Assert.False(wrongProvider.Value<bool>("ok"));
            Assert.Contains("3rd-party", wrongProvider.Value<string>("error"));
            foreach (bool dryRun in new[] { true, false })
            {
                var result = JObject.Parse(await plugin.UpsertApi(dtoJson: dto, dryRun: dryRun, confirmed: !dryRun));
                Assert.False(result.Value<bool>("ok"));
                Assert.Contains("Provider 999999 not found", result.Value<string>("error"));
                Assert.DoesNotContain("FOREIGN KEY", result.ToString());
            }
            Assert.Equal(0, Scalar($"SELECT COUNT(*) FROM [{database}].dbo.AppIntergrationSettingParameter"));

            // Existing API updates must validate a changed provider as well.
            Execute($"INSERT [{database}].dbo.AppIntergrationSettingParameter (IntergrationSettingID,ActionCode,MappingInternalCode,HttpMethd) VALUES(1,N'Existing',N'ApiOperation',N'Get')");
            int apiId = Convert.ToInt32(Scalar($"SELECT SettingParameterID FROM [{database}].dbo.AppIntergrationSettingParameter"));
            var update = JObject.Parse(await plugin.UpsertApi(settingParameterId: apiId,
                dtoJson: "{\"providerId\":999999}", confirmed: true));
            Assert.False(update.Value<bool>("ok"));
            Assert.Contains("Provider 999999 not found", update.Value<string>("error"));
            Assert.Equal(1, Scalar($"SELECT IntergrationSettingID FROM [{database}].dbo.AppIntergrationSettingParameter"));

            // A fresh tenant can also create a provider directly, preserving reserved id=1.
            Execute($"DELETE FROM [{database}].dbo.AppIntergrationSettingParameter; DELETE FROM [{database}].dbo.AppIntergrationSetting; DBCC CHECKIDENT ('[{database}].dbo.AppIntergrationSetting', RESEED, 0) WITH NO_INFOMSGS;");
            Assert.NotNull(AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingExDto(1));
            Execute($"DELETE FROM [{database}].dbo.AppIntergrationSetting; DBCC CHECKIDENT ('[{database}].dbo.AppIntergrationSetting', RESEED, 0) WITH NO_INFOMSGS;");
            var provider = JObject.Parse(plugin.UpsertProvider(dtoJson:
                """{"name":"Validation PLM","internalCode":"ValidationPlm","restApiUrl":"http://example.invalid"}""",
                confirmed: true));
            Assert.True(provider.Value<bool>("ok"), provider.ToString());
            int providerId = provider.Value<int>("providerId");
            Assert.True(providerId > 1);
            Assert.Null(ApiIntegrationConfigPlugin.ValidateApiProvider(providerId));
            var preview = JObject.Parse(await plugin.UpsertApi(dtoJson: dto.Replace("999999", providerId.ToString()), dryRun: true));
            Assert.True(preview.Value<bool>("ok"), preview.ToString());
            Assert.True(preview.Value<bool>("preview"));
        }
        finally
        {
            ServerContext.OverrideThreadIdentity(previousIdentity);
            SqlConnection.ClearAllPools();
            Execute($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE");
            Execute($"DROP DATABASE [{database}]");
        }
    }
}
