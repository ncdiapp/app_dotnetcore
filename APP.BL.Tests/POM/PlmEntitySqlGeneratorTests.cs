using System.Data.SqlClient;
using System.Text.Json;
using System.Text.RegularExpressions;
using APP.Components.EntityDto;
using APP.Framework.Communication;
using APP.Framework.Plugin;
using APP.TechPack;
using APP.TechPack.Services;

namespace APP.BL.Tests.POM;

public class PlmEntitySqlGeneratorTests
{
    private const string Simple = """
        {"EntityTypeName":"UserDefined","EntityCode":"Test Entity-中文","ColumnList":[
        {"Name":"Id","IsKeyColumn":true},{"Name":"Display"}]}
        """;

    private const string Relation = """
        {"EntityId":3672,"EntityTypeName":"Association","EntityCode":"Relation_End Use 1_Collection 1",
        "ColumnList":[],"Relations":{
        "Relation_Platform_Environment":{"RelationEntityId":3672,
        "MappingEntities":[{"EntityId":3667,"EntityCode":"Platform"},{"EntityId":3668,"EntityCode":"Environment"}],
        "MappingData":[{"Platform":3831,"Environment":3839},{"Platform":3831,"Environment":3839}]}}}
        """;

    private const string ParentWithRelations = """
        {"EntityId":3504,"EntityTypeName":"UserDefined","EntityCode":"Parent",
        "ColumnList":[{"Name":"Id","IsKeyColumn":true},{"Name":"Display"}],"Relations":{
        "Historical_Name":{"RelationEntityId":3672,
        "MappingEntities":[{"EntityId":3667,"EntityCode":"Platform"},{"EntityId":3668,"EntityCode":"Environment"}],
        "MappingData":[{"Platform":3831,"Environment":3839}]},
        "System_Group":{"Source":"System_Defined_Relation",
        "MappingEntities":[{"EntityCode":"A"},{"EntityCode":"B"},{"EntityCode":"C"}],
        "MappingData":[{"A":1,"B":2,"C":3}]}}}
        """;

    private static readonly Dictionary<string, string> RelationCatalogue = new()
    {
        ["3672"] = "Relation_End Use 1_Collection 1"
    };

    [Fact]
    public void ImportParts_UseLocalTargetsAndRelationMappingsWithoutChangingMetadata()
    {
        var targets = new Dictionary<string, string> { ["3504"] = "Plm_Parent_3504", ["3672"] = "Plm_Relation_3672" };
        var parts = PlmEntitySqlGenerator.GetImportParts(ParentWithRelations, "[{\"Id\":42}]", RelationCatalogue, targets);
        Assert.Equal(3, parts.Count);
        Assert.Equal("Plm_Parent_3504", parts[0].TableName);
        Assert.Contains("42", parts[0].DataJson);
        Assert.Equal("Plm_Relation_3672", parts[1].TableName);
        Assert.Contains("3839", parts[1].DataJson);
        Assert.Equal(new[] { "Platform", "Environment" }, parts[1].KeyColumns);
        Assert.Equal("Plm_System_Group", parts[2].TableName);
        string create = PlmEntitySqlGenerator.GenerateCreateTable(ParentWithRelations, RelationCatalogue, targets).Sql;
        string insert = PlmEntitySqlGenerator.GenerateInsertData(ParentWithRelations, "[{\"Id\":42}]", RelationCatalogue, targets).Sql;
        Assert.Contains("[Plm_Parent_3504]", create);
        Assert.Contains("[Plm_Relation_3672]", insert);
        Assert.DoesNotContain("--", insert);
        Assert.Throws<ArgumentException>(() => PlmEntitySqlGenerator.GenerateCreateTable(ParentWithRelations, RelationCatalogue,
            new Dictionary<string, string> { ["3504"] = new string('x', 129) }));
    }

    [Fact]
    public void Insert_SystemAliasCanUseTheActualPhysicalPrimaryKeyWhenFlagsAreMissing()
    {
        string metadata = """
            {"EntityTypeName":"SystemTable","EntityCode":"Alias","TableName":"Shared",
             "ColumnList":[{"Name":"Id"},{"Name":"Display"}]}
            """;
        Assert.Throws<ArgumentException>(() => PlmEntitySqlGenerator.GenerateInsertData(metadata, "[{\"Id\":1}]"));
        var keys = new Dictionary<string, string[]> { ["Plm_Shared"] = new[] { "Id" } };
        string sql = PlmEntitySqlGenerator.GenerateInsertData(metadata, "[{\"Id\":1}]", physicalKeys: keys).Sql;
        Assert.Contains("t.[Id] = s.[Id]", sql);
        Assert.Single(PlmEntitySqlGenerator.GetImportParts(metadata, "[{\"Id\":1}]", physicalKeys: keys)[0].KeyColumns);
        Assert.Throws<ArgumentException>(() => PlmEntitySqlGenerator.GenerateInsertData(metadata, "[{\"Id\":1}]",
            physicalKeys: new Dictionary<string, string[]> { ["Plm_Shared"] = new[] { "MissingKey" } }));
    }

    [Fact]
    public void Parent_GeneratesAllRelationsUsingCanonicalAssociationNamesAndSystemKeys()
    {
        string create = PlmEntitySqlGenerator.GenerateCreateTable(ParentWithRelations, RelationCatalogue).Sql;
        Assert.Equal(3, Regex.Matches(create, "CREATE TABLE").Count);
        Assert.Contains("[Plm_Parent]", create);
        Assert.Contains("[Plm_Relation_EndUse1_Collection1]", create);
        Assert.Contains("[Plm_System_Group]", create);
        Assert.DoesNotContain("Plm_Historical_Name", create);
        Assert.Contains("PRIMARY KEY CLUSTERED ([A], [B], [C])", create);
        Assert.Contains("[A] NVARCHAR(150) NOT NULL", create);
        string insert = PlmEntitySqlGenerator.GenerateInsertData(ParentWithRelations, "[{\"Id\":1}]", RelationCatalogue).Sql;
        Assert.Equal(3, Regex.Matches(insert, "EXEC sys.sp_executesql").Count);
        Assert.Contains("SAVE TRANSACTION PlmEntityBatch", insert);
        Assert.Contains("3839", insert);
        Assert.Throws<ArgumentException>(() => PlmEntitySqlGenerator.GenerateCreateTable(ParentWithRelations));
    }

    [Fact]
    public void Parent_RejectsSanitizedRelationTableNameCollisions()
    {
        string metadata = ParentWithRelations.Replace("\"System_Group\":", "\"Parent\":");
        Assert.Throws<ArgumentException>(() => PlmEntitySqlGenerator.GenerateCreateTable(metadata, RelationCatalogue));
    }

    [Fact]
    public void Create_UsesSkillNamingAndTypes()
    {
        var result = PlmEntitySqlGenerator.GenerateCreateTable(Simple);
        Assert.Contains("CREATE TABLE [dbo].[Plm_TestEntity]", result.Sql);
        Assert.Contains("[Id] NVARCHAR(450) NOT NULL", result.Sql);
        Assert.Contains("[Display] NVARCHAR(MAX) NULL", result.Sql);
        Assert.Contains("PRIMARY KEY CLUSTERED ([Id])", result.Sql);
        Assert.Contains("OBJECT_ID(N'[dbo].[Plm_TestEntity]', N'U') IS NULL", result.Sql);
        Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public void Create_SystemTablePreservesTableNameAndQuotesIdentifiers()
    {
        string metadata = """
            {"EntityTypeName":"SystemTable","EntityCode":"Ignored","TableName":"a]'table",
            "ColumnList":[{"Name":"x]y","IsKeyColumn":true}]}
            """;
        string sql = PlmEntitySqlGenerator.GenerateCreateTable(metadata).Sql;
        Assert.Contains("CREATE TABLE [dbo].[Plm_a]]'table]", sql);
        Assert.Contains("OBJECT_ID(N'[dbo].[Plm_a]]''table]'", sql);
        Assert.Contains("[x]]y] NVARCHAR(450)", sql);
    }

    [Fact]
    public void Create_KeyFlagsMustBeBooleanAndTopLevelKeyDoesNotOverrideThem()
    {
        var result = PlmEntitySqlGenerator.GenerateCreateTable("""
            {"EntityTypeName":"Enum","EntityCode":"E","KeyColumn":"Id",
            "ColumnList":[{"Name":"Id","IsKeyColumn":"true"},{"Name":"X","IsKeyColumn":1}]}
            """);
        Assert.DoesNotContain("PRIMARY KEY", result.Sql);
        Assert.Contains(result.Warnings, w => w.Contains("conflicts"));
        Assert.Throws<ArgumentException>(() => PlmEntitySqlGenerator.GenerateInsertData("""
            {"EntityTypeName":"Enum","EntityCode":"E","ColumnList":[{"Name":"Id"}]}
            """, "[{\"Id\":1}]"));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"EntityTypeName\":\"Enum\",\"EntityCode\":\"中文\",\"ColumnList\":[]}")]
    [InlineData("{\"EntityTypeName\":\"Enum\",\"EntityCode\":\"E\",\"ColumnList\":[{\"Name\":\"Id\"},{\"Name\":\"id\"}]}")]
    [InlineData("{\"EntityTypeName\":\"Enum\",\"EntityCode\":\"E\",\"ColumnList\":[{\"Name\":\"\"}]}")]
    [InlineData("{\"EntityTypeName\":\"Enum\",\"EntityCode\":\"E\",\"ColumnList\":null}")]
    [InlineData("{\"EntityTypeName\":\"Enum\",\"EntityCode\":\"E\",\"EntityCode\":\"X\",\"ColumnList\":[]}")]
    public void Create_RejectsInvalidMetadata(string metadata) =>
        Assert.Throws<ArgumentException>(() => PlmEntitySqlGenerator.GenerateCreateTable(metadata));

    [Fact]
    public void Relation_UsesEntityIdForSelectionAndMappingEntitiesForColumns()
    {
        string create = PlmEntitySqlGenerator.GenerateCreateTable(Relation).Sql;
        Assert.Contains("[Plm_Relation_EndUse1_Collection1]", create);
        Assert.Contains("[Platform] NVARCHAR(225) NOT NULL", create);
        Assert.Contains("PRIMARY KEY CLUSTERED ([Platform], [Environment])", create);
        string insert = PlmEntitySqlGenerator.GenerateInsertData(Relation, "not used").Sql;
        Assert.Contains("3831", insert);
        Assert.Contains("3839", insert);
        Assert.DoesNotContain("UPDATE t", insert); // Pure mapping table has no non-key columns.
        Assert.Contains("WHERE NOT EXISTS", insert);
    }

    [Fact]
    public void Relation_RejectsMissingOrAmbiguousRelationIdentity()
    {
        Assert.Throws<ArgumentException>(() => PlmEntitySqlGenerator.GenerateCreateTable(Relation.Replace("\"RelationEntityId\":3672", "\"RelationEntityId\":99")));
        Assert.Throws<ArgumentException>(() => PlmEntitySqlGenerator.GenerateCreateTable(Relation.Replace("\"Relations\":{", "\"Relations\":{\"Duplicate\":{\"RelationEntityId\":3672},")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[{\"Display\":\"missing key\"}]")]
    [InlineData("[{\"Id\":1,\"Extra\":2}]")]
    [InlineData("[{\"Id\":1,\"Display\":\"a\"},{\"Id\":1,\"Display\":\"b\"}]")]
    public void Insert_RejectsInvalidDataInsteadOfDroppingIt(string? data) =>
        Assert.Throws<ArgumentException>(() => PlmEntitySqlGenerator.GenerateInsertData(Simple, data));

    [Fact]
    public void Insert_EmptyArrayIsExplicitNoOp()
    {
        string sql = PlmEntitySqlGenerator.GenerateInsertData(Simple, "[]").Sql;
        Assert.StartsWith("SELECT 0 AS InsertedCount, 0 AS UpdatedCount;", sql);
        Assert.DoesNotContain("DELETE", sql);
    }

    [Fact]
    public void Insert_PreservesLargeNumbersAndUsesMaxForLongValues()
    {
        string text = new('x', 12000);
        string data = "[{\"Id\":123456789012345678901234567890,\"Display\":\"" + text + "\"}]";
        string sql = PlmEntitySqlGenerator.GenerateInsertData(Simple, data).Sql;
        Assert.Contains("123456789012345678901234567890", sql);
        Assert.Contains("DECLARE @PlmJson NVARCHAR(MAX) = N'", sql);
        Assert.DoesNotContain("SET @PlmJson", sql);
        Assert.Contains("NVARCHAR(MAX) '$[1]'", sql);
        Assert.Contains("SAVE TRANSACTION PlmEntityImport", sql);
        Assert.Contains("UPDATE t WITH (UPDLOCK, HOLDLOCK)", sql);
    }

    [Theory]
    [InlineData("GenerateOnePlmEntityCreateTableQuery", "QueryCreateTable")]
    [InlineData("GenerateOnePlmEntityInsertDataQuery", "QueryInsertData")]
    public void Plugin_UpdatesOnlyCurrentRecordOutputAndMarksFormDirty(string method, string output)
    {
        var fields = new Dictionary<string, object>
        {
            ["EntityMetaData"] = Simple, ["EntityDataCollection"] = "[{\"Id\":1,\"Display\":\"one\"}]",
            ["QueryCreateTable"] = "previous create", ["QueryInsertData"] = "previous insert"
        };
        var form = new AppMasterDetailDto
        {
            DictOneToOneFields = new(), DictSiblingOneToOneFields = new() { ["10"] = fields }
        };
        var result = Assert.IsType<OperationCallResult<AppMasterDetailDto>>(
            new PluginEntry().Execute(form, new PluginContext("", method)));
        Assert.True(result.IsSuccessful);
        Assert.Same(form, result.Object);
        Assert.True(form.IsDirty);
        Assert.NotEqual(output == "QueryCreateTable" ? "previous create" : "previous insert", fields[output]);
        Assert.Equal(output == "QueryCreateTable" ? "previous insert" : "previous create",
            fields[output == "QueryCreateTable" ? "QueryInsertData" : "QueryCreateTable"]);
    }

    [Fact]
    public void Plugin_ErrorPreservesPreviousSqlAndDirtyFlag()
    {
        var form = new AppMasterDetailDto
        {
            DictOneToOneFields = new() { ["EntityMetaData"] = "invalid", ["QueryCreateTable"] = "previous" }
        };
        var result = RunCreatePlugin(form);
        Assert.False(result.IsSuccessful);
        Assert.False(form.IsDirty);
        Assert.Equal("previous", form.DictOneToOneFields["QueryCreateTable"]);
    }

    [Fact]
    public void Plugin_AmbiguousUnitsAreNotSilentlyProcessed()
    {
        var form = new AppMasterDetailDto
        {
            DictOneToOneFields = new() { ["EntityMetaData"] = Simple, ["QueryCreateTable"] = "old" },
            DictSiblingOneToOneFields = new() { ["10"] = new() { ["EntityMetaData"] = Simple } }
        };
        Assert.False(RunCreatePlugin(form).IsSuccessful);
        Assert.Equal("old", form.DictOneToOneFields["QueryCreateTable"]);
    }

    [Theory]
    [InlineData("GenerateAllPlmEntityCreateTableQuery")]
    [InlineData("GenerateAllPlmEntityInsertDataQuery")]
    public void Plugin_AllRejectsUnsavedFormBeforeOpeningDatabase(string method)
    {
        var form = new AppMasterDetailDto { IsDirty = true };
        var result = Assert.IsType<OperationCallResult<AppMasterDetailDto>>(
            new PluginEntry().Execute(form, new PluginContext("", method)));
        Assert.False(result.IsSuccessful);
        Assert.Contains(result.ValidationResult.Items, item => item.Message.Contains("Save the current form"));
    }

    [Fact]
    public void Plugin_ExposesFourPlmMasterDetailMethodsForRegistration()
    {
        var methods = typeof(PluginEntry).GetMethods(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
            .Where(method => method.Name.StartsWith("Generate") && method.Name.Contains("PlmEntity"))
            .ToArray();
        Assert.Equal(4, methods.Length);
        foreach (var method in methods)
        {
            Assert.Equal(typeof(OperationCallResult<AppMasterDetailDto>), method.ReturnType);
            Assert.Equal(typeof(AppMasterDetailDto), method.GetParameters()[0].ParameterType);
        }
    }

    [Fact]
    public void SqlServer_BatchAndRegistration_WhenConfigured()
    {
        string? config = Environment.GetEnvironmentVariable("PLM_SQL_VALIDATION_CONFIG");
        if (string.IsNullOrEmpty(config)) return;
        using var settings = JsonDocument.Parse(File.ReadAllText(config));
        var builder = new SqlConnectionStringBuilder(settings.RootElement.GetProperty("ConnectionStrings")
            .GetProperty("AppMasterDBConnectionString").GetString()) { InitialCatalog = "TenantDB_WORKFLOW10" };
        using var connection = new SqlConnection(builder.ConnectionString);
        connection.Open();
        Execute(connection, """
            CREATE TABLE #PlmBatchValidation (
                EntityId NVARCHAR(MAX), EntityCode NVARCHAR(MAX), EntityType INT, IsRelationEntity BIT,
                EntityMetaData NVARCHAR(MAX), EntityDataCollection NVARCHAR(MAX),
                QueryCreateTable NVARCHAR(MAX), QueryInsertData NVARCHAR(MAX), ImportToTableName NVARCHAR(128));
            """);
        void Add(string id, string metadata, string? data, string code = "", bool association = false)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO #PlmBatchValidation VALUES (@id,@code,@type,@relation,@meta,@data,N'old create',N'old insert',NULL)";
            command.Parameters.AddWithValue("@id", id);
            command.Parameters.AddWithValue("@code", code);
            command.Parameters.AddWithValue("@type", association ? 6 : 4);
            command.Parameters.AddWithValue("@relation", association);
            command.Parameters.AddWithValue("@meta", metadata);
            command.Parameters.Add("@data", System.Data.SqlDbType.NVarChar, -1).Value = (object?)data ?? DBNull.Value;
            command.ExecuteNonQuery();
        }
        OperationCallResult<AppMasterDetailDto> Run(bool create, AppMasterDetailDto? form = null)
        {
            form ??= new AppMasterDetailDto();
            var result = new OperationCallResult<AppMasterDetailDto> { Object = form };
            var service = typeof(PluginEntry).Assembly.GetType("APP.TechPack.Services.PlmEntitySqlCommandService")!;
            service.GetMethod("GenerateAllOnConnection", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                .Invoke(null, new object[] { form, create, connection, "[#PlmBatchValidation]", result });
            return result;
        }
        Add("1", Simple, "[{\"Id\":1}]");
        Add("2", "invalid", "[]");
        Add("3", Simple, null);
        Add("4", Simple.Replace("\"IsKeyColumn\":true", "\"IsKeyColumn\":false"), "[{\"Id\":1}]");
        Add("3504", ParentWithRelations, "[{\"Id\":1}]");
        Add("3672", Relation, "[]", RelationCatalogue["3672"], true);
        var currentFields = new Dictionary<string, object>
        {
            ["EntityId"] = "1", ["EntityMetaData"] = Simple, ["EntityDataCollection"] = "[{\"Id\":1}]",
            ["QueryCreateTable"] = "old create", ["QueryInsertData"] = "old insert"
        };
        var currentForm = new AppMasterDetailDto { DictOneToOneFields = currentFields };
        var createResult = Run(true, currentForm);
        Assert.Equal(1, createResult.ValidationResult.ErrorCount);
        Assert.Contains(createResult.ValidationResult.Items, item => item.Message.Contains("saved 5; failed 1"));
        Assert.Equal("old create", Scalar(connection, "SELECT QueryCreateTable FROM #PlmBatchValidation WHERE EntityId=N'2'"));
        Assert.Equal("old insert", Scalar(connection, "SELECT QueryInsertData FROM #PlmBatchValidation WHERE EntityId=N'1'"));
        Assert.False(currentForm.IsDirty);
        Assert.Equal(currentFields["QueryCreateTable"], Scalar(connection, "SELECT QueryCreateTable FROM #PlmBatchValidation WHERE EntityId=N'1'"));
        string expected = PlmEntitySqlGenerator.GenerateCreateTable(ParentWithRelations, RelationCatalogue).Sql;
        Assert.Equal(expected, Scalar(connection, "SELECT QueryCreateTable FROM #PlmBatchValidation WHERE EntityId=N'3504'"));
        var insertResult = Run(false, currentForm);
        Assert.Equal(3, insertResult.ValidationResult.ErrorCount);
        Assert.Contains(insertResult.ValidationResult.Items, item => item.Message.Contains("saved 3; failed 3"));
        Assert.Equal(PlmEntitySqlGenerator.GenerateInsertData(Simple, "[{\"Id\":1}]").Sql, currentFields["QueryInsertData"]);
        Assert.Equal("old insert", Scalar(connection, "SELECT QueryInsertData FROM #PlmBatchValidation WHERE EntityId=N'3'"));
        Assert.Equal(0, Scalar(connection, "SELECT @@TRANCOUNT"));
        Assert.Equal(insertResult.ValidationResult.ErrorCount, Run(false).ValidationResult.ErrorCount);

        // A target write failure rolls back only that row; subsequent rows still succeed.
        Execute(connection, "ALTER TABLE #PlmBatchValidation ADD CHECK (EntityId<>N'0' OR QueryCreateTable=N'old create');");
        Add("0", Simple, "[]");
        Assert.Equal(2, Run(true).ValidationResult.ErrorCount);
        Assert.Equal("old create", Scalar(connection, "SELECT QueryCreateTable FROM #PlmBatchValidation WHERE EntityId=N'0'"));
        Assert.Equal(0, Scalar(connection, "SELECT @@TRANCOUNT"));
        Add("1", Simple, "[]");
        var duplicate = Assert.Throws<System.Reflection.TargetInvocationException>(() => Run(true));
        Assert.IsType<ArgumentException>(duplicate.InnerException);

        // Exercise the deployment script on a temporary registration table, preserving old IDs.
        Execute(connection, """
            CREATE TABLE #PlmRegistrationValidation (
                MethodRegisterID INT IDENTITY(1,1), MethodDisplayName NVARCHAR(100) COLLATE DATABASE_DEFAULT,
                AssemblyName NVARCHAR(500) COLLATE DATABASE_DEFAULT, TypeName NVARCHAR(500) COLLATE DATABASE_DEFAULT,
                MethodName NVARCHAR(500) COLLATE DATABASE_DEFAULT, InputParameterList NVARCHAR(500) COLLATE DATABASE_DEFAULT);
            INSERT INTO #PlmRegistrationValidation (AssemblyName,TypeName,MethodName)
            VALUES (N'APP.TechPack',N'APP.TechPack.PluginEntry',N'GeneratePlmEntityCreateTableQuery'),
                   (N'APP.TechPack',N'APP.TechPack.PluginEntry',N'GeneratePlmEntityInsertDataQuery');
            """);
        string registerPath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(config)!, "..", "APP.TechPack", "Sql", "Register_PlmEntitySqlGenerators.sql"));
        string registration = File.ReadAllText(registerPath).Replace("dbo.AppExternalMethodRegister", "#PlmRegistrationValidation");
        Execute(connection, registration);
        Execute(connection, registration);
        Assert.Equal(4, Scalar(connection, "SELECT COUNT(*) FROM #PlmRegistrationValidation"));
        Assert.Equal(1, Scalar(connection, "SELECT MethodRegisterID FROM #PlmRegistrationValidation WHERE MethodName=N'GenerateOnePlmEntityCreateTableQuery'"));
        Assert.Equal(2, Scalar(connection, "SELECT MethodRegisterID FROM #PlmRegistrationValidation WHERE MethodName=N'GenerateOnePlmEntityInsertDataQuery'"));
        Assert.Equal(0, Scalar(connection, "SELECT @@TRANCOUNT"));
        Execute(connection, "INSERT INTO #PlmRegistrationValidation (AssemblyName,TypeName,MethodName) VALUES (N'APP.TechPack',N'APP.TechPack.PluginEntry',N'GeneratePlmEntityCreateTableQuery');");
        Assert.Throws<SqlException>(() => Execute(connection, registration));
        Assert.Equal(5, Scalar(connection, "SELECT COUNT(*) FROM #PlmRegistrationValidation"));
        Assert.Equal(0, Scalar(connection, "SELECT @@TRANCOUNT"));
    }

    // Opt-in SQL validation. Reads the source table and writes ONLY session-local #temp tables.
    // Configure a local appsettings path via PLM_SQL_VALIDATION_CONFIG. No credentials in test output.
    [Fact]
    public void SqlServer_CorpusAndRoundTrips_WhenConfigured()
    {
        string? config = Environment.GetEnvironmentVariable("PLM_SQL_VALIDATION_CONFIG");
        if (string.IsNullOrEmpty(config)) return;
        using var settings = JsonDocument.Parse(File.ReadAllText(config));
        var builder = new SqlConnectionStringBuilder(settings.RootElement.GetProperty("ConnectionStrings")
            .GetProperty("AppMasterDBConnectionString").GetString()) { InitialCatalog = "TenantDB_WORKFLOW10" };
        using var connection = new SqlConnection(builder.ConnectionString);
        connection.Open();
        var corpus = new List<(string Id, string Metadata, string? Data)>();
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT EntityId, EntityMetaData, EntityDataCollection FROM dbo.PlmImportQuery_EntityTable";
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) corpus.Add((reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        }
        Assert.NotEmpty(corpus);
        var catalogue = corpus.Select(row => JsonSerializer.Deserialize<JsonElement>(row.Metadata))
            .Where(meta => meta.GetProperty("EntityTypeName").GetString() == "Association")
            .ToDictionary(meta => meta.GetProperty("EntityId").ToString(), meta => meta.GetProperty("EntityCode").GetString()!);
        var failures = new List<string>();
        foreach (var row in corpus)
        {
            var temporaryTables = new Dictionary<string, string>();
            try
            {
                string create = PlmEntitySqlGenerator.GenerateCreateTable(row.Metadata, catalogue).Sql;
                Execute(connection, TempSql(create, temporaryTables));
                Execute(connection, TempSql(create, temporaryTables)); // Existing table is a no-op.
                if (row.Data == null)
                {
                    Assert.Throws<ArgumentException>(() => PlmEntitySqlGenerator.GenerateInsertData(row.Metadata, row.Data, catalogue));
                    continue;
                }
                using var meta = JsonDocument.Parse(row.Metadata);
                if (meta.RootElement.GetProperty("EntityTypeName").GetString() != "Association"
                    && !meta.RootElement.GetProperty("ColumnList").EnumerateArray()
                        .Any(c => c.TryGetProperty("IsKeyColumn", out var key) && key.ValueKind == JsonValueKind.True))
                {
                    var error = Assert.Throws<ArgumentException>(() => PlmEntitySqlGenerator.GenerateInsertData(row.Metadata, row.Data, catalogue));
                    Assert.Contains("without primary-key metadata", error.Message);
                    continue;
                }
                string insert = PlmEntitySqlGenerator.GenerateInsertData(row.Metadata, row.Data, catalogue).Sql;
                Execute(connection, TempSql(insert, temporaryTables));
                var first = temporaryTables.Values.ToDictionary(name => name,
                    name => Convert.ToInt32(Scalar(connection, $"SELECT COUNT(*) FROM [{name}]")));
                Execute(connection, TempSql(insert, temporaryTables));
                foreach (var table in first)
                    Assert.Equal(table.Value, Convert.ToInt32(Scalar(connection, $"SELECT COUNT(*) FROM [{table.Key}]")));
            }
            catch (Exception ex) { failures.Add($"Entity {row.Id}: {ex.Message}"); }
            finally
            {
                foreach (string table in temporaryTables.Values)
                    Execute(connection, $"DROP TABLE IF EXISTS [{table}];");
            }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures.Take(15)) + $"\nFailures: {failures.Count}");

        // Full command also resolves renamed association IDs through the tenant catalogue.
        var parentForm = new AppMasterDetailDto
        {
            DictOneToOneFields = new()
            {
                ["EntityMetaData"] = ParentWithRelations, ["EntityDataCollection"] = "[{\"Id\":1,\"Display\":\"before\"}]",
                ["ImportToTableName"] = "Plm_Parent",
                ["QueryCreateTable"] = "", ["QueryInsertData"] = ""
            }
        };
        var parentResult = Assert.IsType<OperationCallResult<AppMasterDetailDto>>(new PluginEntry().Execute(parentForm,
            new PluginContext(builder.ConnectionString, "GenerateOnePlmEntityInsertDataQuery")));
        Assert.True(parentResult.IsSuccessful, parentResult.ValidationResult.ToString());
        Assert.Contains("[Plm_Relation_EndUse1_Collection1]", parentForm.DictOneToOneFields["QueryInsertData"].ToString());

        var parentTables = new Dictionary<string, string>();
        try
        {
            Execute(connection, TempSql(PlmEntitySqlGenerator.GenerateCreateTable(ParentWithRelations, RelationCatalogue).Sql, parentTables));
            Execute(connection, TempSql(parentForm.DictOneToOneFields["QueryInsertData"].ToString()!, parentTables));
            string mappingTable = parentTables["[dbo].[Plm_Relation_EndUse1_Collection1]"];
            Execute(connection, $"ALTER TABLE [{mappingTable}] ADD CHECK ([Environment] <> N'bad');");
            string changed = ParentWithRelations.Replace("\"Environment\":3839", "\"Environment\":\"bad\"");
            string failing = PlmEntitySqlGenerator.GenerateInsertData(changed,
                "[{\"Id\":1,\"Display\":\"after\"}]", RelationCatalogue).Sql;
            Assert.Throws<SqlException>(() => Execute(connection, TempSql(failing, parentTables)));
            Assert.Equal("before", Scalar(connection, "SELECT Display FROM #PlmSqlValidation"));
            Assert.Equal(0, Scalar(connection, "SELECT @@TRANCOUNT"));
        }
        finally
        {
            foreach (string table in parentTables.Values) Execute(connection, $"DROP TABLE IF EXISTS [{table}];");
        }

        // Actual SQL round trip: Unicode, quote/bracket injection strings, long text, JSON, null, bool,
        // numeric precision, and updating existing rows. All stay in the temporary table.
        string special = "中文 '); DROP TABLE x;-- ]\r\n" + new string('字', 9000);
        string metadata = """
            {"EntityTypeName":"UserDefined","EntityCode":"RoundTrip","ColumnList":[
            {"Name":"Id","IsKeyColumn":true},{"Name":"a]b'\""},{"Name":"N"},{"Name":"B"},{"Name":"Null"},{"Name":"Nested"}]}
            """;
        var data = new[] { new Dictionary<string, object?>
        {
            ["Id"] = "1", ["a]b'\""] = special, ["N"] = 12345678901234567890.123456789m,
            ["B"] = true, ["Null"] = null, ["Nested"] = new { text = "nested" }
        } };
        try
        {
            Execute(connection, TempSql(PlmEntitySqlGenerator.GenerateCreateTable(metadata).Sql));
            Execute(connection, TempSql(PlmEntitySqlGenerator.GenerateInsertData(metadata, JsonSerializer.Serialize(data)).Sql));
            Assert.Equal(special, Scalar(connection, "SELECT [a]]b'\"] FROM #PlmSqlValidation"));
            Assert.Equal("12345678901234567890.123456789", Scalar(connection, "SELECT N FROM #PlmSqlValidation"));
            Assert.Equal("true", Scalar(connection, "SELECT B FROM #PlmSqlValidation"));
            Assert.Equal(DBNull.Value, Scalar(connection, "SELECT [Null] FROM #PlmSqlValidation"));
            Assert.Equal("{\"text\":\"nested\"}", Scalar(connection, "SELECT Nested FROM #PlmSqlValidation"));
            data[0]["a]b'\""] = "updated";
            Execute(connection, TempSql(PlmEntitySqlGenerator.GenerateInsertData(metadata, JsonSerializer.Serialize(data)).Sql));
            Assert.Equal("updated", Scalar(connection, "SELECT [a]]b'\"] FROM #PlmSqlValidation"));
            Assert.Equal(1, Scalar(connection, "SELECT COUNT(*) FROM #PlmSqlValidation"));

            // An insert constraint failure must also roll back the preceding update.
            Execute(connection, "ALTER TABLE #PlmSqlValidation ADD CHECK (N <> N'bad');");
            data[0]["a]b'\""] = "should roll back";
            var badRows = data.Append(new Dictionary<string, object?> { ["Id"] = "2", ["N"] = "bad" });
            Assert.Throws<SqlException>(() => Execute(connection,
                TempSql(PlmEntitySqlGenerator.GenerateInsertData(metadata, JsonSerializer.Serialize(badRows)).Sql)));
            Assert.Equal("updated", Scalar(connection, "SELECT [a]]b'\"] FROM #PlmSqlValidation"));
            Assert.Equal(0, Scalar(connection, "SELECT @@TRANCOUNT"));

            // Successful imports inside a caller's transaction must not commit that transaction.
            Execute(connection, "BEGIN TRANSACTION;");
            try
            {
                Execute(connection, TempSql(PlmEntitySqlGenerator.GenerateInsertData(metadata, JsonSerializer.Serialize(data)).Sql));
                Assert.Equal(1, Scalar(connection, "SELECT @@TRANCOUNT"));
            }
            finally { Execute(connection, "IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;"); }
            Assert.Equal("updated", Scalar(connection, "SELECT [a]]b'\"] FROM #PlmSqlValidation"));

            // SQL comparisons ignore trailing spaces, unlike the JSON-side exact deduplication.
            var duplicateKeys = data.Append(new Dictionary<string, object?> { ["Id"] = "1 " });
            Assert.Throws<SqlException>(() => Execute(connection,
                TempSql(PlmEntitySqlGenerator.GenerateInsertData(metadata, JsonSerializer.Serialize(duplicateKeys)).Sql)));
            Assert.Equal("updated", Scalar(connection, "SELECT [a]]b'\"] FROM #PlmSqlValidation"));
        }
        finally { Execute(connection, "DROP TABLE IF EXISTS #PlmSqlValidation;"); }
    }

    private static string TempSql(string sql, Dictionary<string, string>? tables = null)
    {
        tables ??= new Dictionary<string, string>();
        sql = Regex.Replace(sql, @"\[dbo\]\.\[(?:[^\]]|\]\])+\]", match =>
        {
            if (!tables.TryGetValue(match.Value, out string? name))
            {
                name = tables.Count == 0 ? "#PlmSqlValidation" : "#PlmSqlValidation_" + tables.Count;
                tables.Add(match.Value, name);
            }
            return "[" + name + "]";
        });
        foreach (string table in tables.Values)
            sql = sql.Replace($"'[{table}]'", $"'tempdb..{table}'");
        // #temp columns otherwise inherit tempdb's collation, unlike real dbo target tables.
        sql = Regex.Replace(sql, @"NVARCHAR\((?:MAX|\d+)\) (?=(?:NOT )?NULL)", "$0COLLATE DATABASE_DEFAULT ");
        return Regex.Replace(sql, @"CONSTRAINT \[(?:[^\]]|\]\])+\] ", "");
    }

    private static OperationCallResult<AppMasterDetailDto> RunCreatePlugin(AppMasterDetailDto form) =>
        Assert.IsType<OperationCallResult<AppMasterDetailDto>>(new PluginEntry().Execute(form,
            new PluginContext("", "GenerateOnePlmEntityCreateTableQuery")));

    private static void Execute(SqlConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandTimeout = 120;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static object? Scalar(SqlConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }
}
