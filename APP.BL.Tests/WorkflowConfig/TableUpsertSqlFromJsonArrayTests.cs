using System.Data.SqlClient;
using System.Text.Json;
using App.BL.TenantBusiness;
using App.BL.AIAgent.GenericAgent.WorkflowConfig;
using App.BL.AIAgent.GenericAgent.Plugins;
using APP.Components.EntityDto;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace APP.BL.Tests.WorkflowConfig;

public class TableUpsertSqlFromJsonArrayTests
{
    [Fact]
    public void Transaction_command_type_gate_accepts_upsert_and_options_preserve_field_bindings()
    {
        // UpsertCommand checks this gate before parsing options, including in dry-run mode.
        var allowed = (HashSet<int>)typeof(FormConfigCommandDataTransferService)
            .GetField("AllowedCommandActionTypes", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .GetValue(null)!;
        Assert.Contains(89, allowed);
        Assert.DoesNotContain(1, allowed);
        Assert.DoesNotContain(90, allowed);
        var command = new AppProjectWorkFlowActionExDto { CommandTransactionId = 2257, ActionType = 89 };
        var options = JObject.Parse("""
            {"tableUpsertSql":{"tableNameInput":{"source":"field","fieldId":207},
              "jsonArrayInput":{"source":"field","fieldId":206},"resultFieldId":198}}
            """);
        Assert.Null(FormConfigCommandDataTransferService.ApplyCommandOptions(command, options));
        var saved = JsonConvert.DeserializeObject<AppProjectWorkFlowActionExDto>(JsonConvert.SerializeObject(command))!;
        Assert.Equal(2257, saved.CommandTransactionId);
        Assert.Equal(89, saved.ActionType);
        Assert.Equal("field", saved.ActionAttribute.TableUpsertSql.TableNameInput.Source);
        Assert.Equal(207, saved.ActionAttribute.TableUpsertSql.TableNameInput.FieldId);
        Assert.Equal("field", saved.ActionAttribute.TableUpsertSql.JsonArrayInput.Source);
        Assert.Equal(206, saved.ActionAttribute.TableUpsertSql.JsonArrayInput.FieldId);
        Assert.Equal(198, saved.ActionAttribute.TableUpsertSql.ResultFieldId);
        command.ActionType = 88;
        Assert.Contains("require", FormConfigCommandDataTransferService.ApplyCommandOptions(command, options));
    }

    private static TableUpsertColumn Column(string name, string type = "nvarchar", bool key = false, bool nullable = true,
        int length = -1, int precision = 38, int scale = 8, bool identity = false, bool readOnly = false)
        => new(name, type, length, precision, scale, nullable, identity, readOnly, key ? 1 : 0, false, null);
    private static TableUpsertSchema Schema(params TableUpsertColumn[] columns) => new("tempdb", "dbo", "Example", "[]", columns);
    private static TableUpsertSchema Basic => Schema(Column("Id", "int", true, false), Column("Name"), Column("Note"));

    [Theory]
    [InlineData("Customer", "dbo", "Customer")]
    [InlineData("[a.b].[x]]y]", "a.b", "x]y")]
    [InlineData("dbo.Customer", "dbo", "Customer")]
    public void Table_names_are_parsed_as_identifiers(string value, string schema, string table)
        => Assert.Equal((schema, table), TableUpsertSqlGenerator.ParseTableName(value));

    [Theory]
    [InlineData("db.dbo.T")]
    [InlineData("dbo.T; DROP TABLE x")]
    [InlineData("dbo.")]
    [InlineData("#T")]
    [InlineData("[unclosed")]
    public void Invalid_or_external_table_names_are_rejected(string value)
        => Assert.Throws<ArgumentException>(() => TableUpsertSqlGenerator.ParseTableName(value));

    [Fact]
    public void Missing_and_null_fields_have_different_update_groups_and_long_unicode_is_preserved()
    {
        string text = "中文 ');--\r\n" + new string('字', 9000);
        string data = System.Text.Json.JsonSerializer.Serialize(new object[] {
            new { Id = 1, Name = text }, new { Id = 2, Note = (string?)null }
        });
        var result = TableUpsertSqlGenerator.Generate(Basic, data);
        Assert.Equal(2, result.SourceRowCount);
        Assert.StartsWith("IF DB_NAME()", result.Sql);
        Assert.Contains("SET [Name] =", result.Sql);
        Assert.Contains("SET [Note] =", result.Sql);
        Assert.DoesNotContain("SET [Name] = s.[c1], [Note]", result.Sql);
        Assert.Contains("SAVE TRANSACTION JsonTableUpsert", result.Sql);
        Assert.Contains("InsertedCount", result.Sql);
        Assert.Contains("[c0] int NULL", result.Sql);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[1]")]
    [InlineData("[{\"Id\":1,\"Id\":2}]")]
    [InlineData("[{\"Id\":1,\"Unknown\":2}]")]
    [InlineData("[{\"Name\":\"missing key\"}]")]
    [InlineData("[{\"Id\":2147483648}]")]
    [InlineData("[{\"Id\":1.1}]")]
    public void Invalid_payload_is_not_silently_repaired(string data)
        => Assert.Throws<ArgumentException>(() => TableUpsertSqlGenerator.Generate(Basic, data));

    [Fact]
    public void Physical_keys_and_read_only_columns_are_enforced()
    {
        Assert.Contains("TABLE_PRIMARY_KEY_REQUIRED", Assert.Throws<ArgumentException>(() =>
            TableUpsertSqlGenerator.Generate(Schema(Column("Id")), "[]")).Message);
        var computed = Schema(Column("Id", "int", true, false), Column("Computed", readOnly: true));
        Assert.Throws<ArgumentException>(() => TableUpsertSqlGenerator.Generate(computed, "[{\"Id\":1,\"Computed\":\"x\"}]"));
        var empty = TableUpsertSqlGenerator.Generate(Basic, "[]");
        Assert.Equal(0, empty.SourceRowCount);
        Assert.StartsWith("SELECT 0 AS InsertedCount", empty.Sql);
    }

    [Theory]
    [InlineData("123456789012345678901234567890.12345678")]
    [InlineData("1.234e2")]
    [InlineData("0")]
    public void Decimal_does_not_pass_through_double(string number)
    {
        var schema = Schema(Column("Id", "int", true, false), Column("Value", "decimal"));
        var result = TableUpsertSqlGenerator.Generate(schema, "[{\"Id\":1,\"Value\":" + number + "}]");
        Assert.Contains("decimal(38,8)", result.Sql);
        if (number.StartsWith("123456")) Assert.Contains(number, result.Sql);
        if (number == "1.234e2") Assert.Contains("123.4", result.Sql);
        Assert.Throws<ArgumentException>(() => TableUpsertSqlGenerator.Generate(schema, "[{\"Id\":1,\"Value\":0.123456789}]"));
    }

    [Fact]
    public void Typed_values_reject_rounding_and_tool_contract_has_only_two_business_inputs()
    {
        var schema = Schema(Column("Id", "int", true, false), Column("Date", "datetime2", scale: 3),
            Column("Flag", "bit"), Column("Guid", "uniqueidentifier"), Column("Money", "money", precision: 19, scale: 4));
        TableUpsertSqlGenerator.Generate(schema, """[{"Id":1,"Date":"2026-12-18T12:34:56.123","Flag":true,"Guid":"e680cbfd-c46c-4f93-b158-20b926e657d8","Money":922337203685477.5807}]""");
        foreach (string invalid in new[] { "\"Date\":\"2026-12-18T12:34:56.1234\"", "\"Flag\":2", "\"Guid\":\"invalid\"", "\"Money\":922337203685477.5808" })
            Assert.Throws<ArgumentException>(() => TableUpsertSqlGenerator.Generate(schema, "[{\"Id\":1," + invalid + "}]"));
        Assert.Throws<ArgumentException>(() => TableUpsertSqlGenerator.Generate(Schema(Column("Id", "int", true, false), Column("Date", "datetime")),
            """[{"Id":1,"Date":"9999-12-31T23:59:59.9999999"}]"""));
        var args = typeof(TableDataSqlPlugin).GetMethod("GenerateTableUpsertQueryFromJsonArray")!.GetParameters();
        Assert.Equal(new[] { "tableName", "jsonArray", "context" }, args.Select(p => p.Name));
        Assert.Equal("read", ToolRiskGuesser.Guess("generate_table_upsert_sql_from_json_array"));
    }

    [Fact]
    public void Binding_and_plan_configuration_round_trip_and_failures_preserve_output()
    {
        var settings = new CommandTableUpsertSqlSettingDto
        {
            TableNameInput = new() { Source = "constant", Value = "dbo.Example" },
            JsonArrayInput = new() { Source = "field", FieldId = 10 }, ResultFieldId = 20
        };
        var root = new AppProjectWorkFlowActionExDto { Id = 1, Name = "Root", ActionType = 200,
            ActionAttribute = new() { IsWorkflowRootCommand = true, ChildActionList = new() } };
        var ops = WorkflowChangeApplier.ParseOps("""
            [{"op":"add_task","key":"sql","name":"Generate SQL","actionType":89,
              "tableUpsertSql":{"tableNameInput":{"source":"constant","value":"dbo.Example"},
                "jsonArrayInput":{"source":"field","fieldId":10},"resultFieldId":20}}]
            """, out var error);
        Assert.Null(error);
        var preview = WorkflowChangeApplier.Apply(new List<AppProjectWorkFlowActionExDto> { root }, ops);
        Assert.True(preview.Ok, preview.Error);
        Assert.Equal(20, preview.Commands.Single(c => c.ActionType == 89).ActionAttribute.TableUpsertSql.ResultFieldId);
        // Apply reconstructs persisted commands from NewTasks rather than saving the preview DTO.
        var persist = typeof(WorkflowConfigPlanPlugin).GetMethod("BuildNewCommand", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var saved = (AppProjectWorkFlowActionExDto)persist.Invoke(null, new object[] { 1, preview.NewTasks.Single() })!;
        Assert.Equal(20, saved.ActionAttribute.TableUpsertSql.ResultFieldId);
        Assert.DoesNotContain(WorkflowValidator.Validate(preview.Commands), i => i.Severity == "error");
        var command = new AppProjectWorkFlowActionExDto { Id = 7, ActionType = 89 };
        Assert.Null(FormConfigCommandDataTransferService.ApplyCommandOptions(command, JObject.FromObject(new { tableUpsertSql = settings })));
        settings.ResultFieldId = 10;
        Assert.NotNull(settings.Validate());
        settings.ResultFieldId = 20;
        var transaction = new AppTransactionExDto();
        transaction.AppTransactionUnitList.Add(new AppTransactionUnitExDto { Id = 1 });
        transaction.AppTransactionUnitList.Add(new AppTransactionUnitExDto { Id = 2 });
        transaction.AppTransactionUnitList.Single(u => (int)u.Id == 1).AppTransactionFieldList.Add(new() { Id = 10, TransactionUnitId = 1, DataBaseFieldName = "Data" });
        transaction.AppTransactionUnitList.Single(u => (int)u.Id == 2).AppTransactionFieldList.Add(new() { Id = 20, TransactionUnitId = 2, DataBaseFieldName = "Sql", ControlType = 4, DataType = 16, DataRetrieveType = 1 });
        transaction.DictAllTransactionUnitIdExDto = transaction.AppTransactionUnitList.ToDictionary(u => u.Id.ToString(), u => u);
        var form = new AppMasterDetailDto { RootUnitId = 1, DictOneToOneFields = new() { ["Data"] = "[{\"Id\":1}]" },
            DictSiblingOneToOneFields = new() { ["2"] = new() { ["Sql"] = "old" } } };
        Assert.Throws<ArgumentException>(() => AppTableUpsertSqlCommandBL.Execute(form, transaction, settings,
            (_, _, _) => throw new ArgumentException("bad data")));
        Assert.False(form.IsDirty);
        Assert.Equal("old", form.DictSiblingOneToOneFields["2"]["Sql"]);
        var generated = AppTableUpsertSqlCommandBL.Execute(form, transaction, settings, (table, data, _) =>
        {
            Assert.Equal("dbo.Example", table);
            return TableUpsertSqlGenerator.Generate(Basic, data);
        });
        Assert.True(form.IsDirty);
        Assert.Equal(generated.Sql, form.DictSiblingOneToOneFields["2"]["Sql"]);
        settings.JsonArrayInput = new() { Source = "iterationKey" };
        form.BatchCommandIterationRecordKey = "[]";
        AppTableUpsertSqlCommandBL.Execute(form, transaction, settings, (_, json, _) =>
        {
            Assert.Equal("[]", json);
            return TableUpsertSqlGenerator.Generate(Basic, json);
        });
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(0, true)]
    [InlineData(1, true)] // RelationalTable: normal generated form fields, including QueryInsertData.
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, false)]
    public void Output_accepts_local_table_source_and_reports_external_source_details(int? source, bool accepted)
    {
        var transaction = new AppTransactionExDto();
        var unit = new AppTransactionUnitExDto { Id = 10 };
        unit.AppTransactionFieldList.Add(new() { Id = 166, TransactionUnitId = 10, DataBaseFieldName = "QueryInsertData",
            ControlType = 2, DataType = 1, IsReadonly = false, DataRetrieveType = source });
        transaction.AppTransactionUnitList.Add(unit);
        transaction.DictAllTransactionUnitIdExDto = new() { ["10"] = unit };
        var form = new AppMasterDetailDto { RootUnitId = 10, DictOneToOneFields = new() { ["QueryInsertData"] = "old SQL" } };
        var config = new CommandTableUpsertSqlSettingDto { TableNameInput = new() { Source = "constant", Value = "dbo.Example" },
            JsonArrayInput = new() { Source = "constant", Value = "[]" }, ResultFieldId = 166 };
        bool generated = false;
        TableUpsertSqlResult Generate(string _, string json, int? ds)
        {
            generated = true;
            return TableUpsertSqlGenerator.Generate(Basic, json);
        }
        if (accepted)
        {
            var result = AppTableUpsertSqlCommandBL.Execute(form, transaction, config, Generate);
            Assert.True(generated);
            Assert.True(form.IsDirty);
            Assert.Equal(result.Sql, form.DictOneToOneFields["QueryInsertData"]);
        }
        else
        {
            var error = Assert.Throws<ArgumentException>(() => AppTableUpsertSqlCommandBL.Execute(form, transaction, config, Generate));
            Assert.Contains("166 (QueryInsertData)", error.Message);
            Assert.Contains($"DataRetrieveType={source}", error.Message);
            Assert.False(generated);
            Assert.False(form.IsDirty);
            Assert.Equal("old SQL", form.DictOneToOneFields["QueryInsertData"]);
        }
    }

    [Fact]
    public void SqlServer_round_trips_defaults_identity_and_atomic_failures_when_configured()
    {
        string? config = Environment.GetEnvironmentVariable("PLM_SQL_VALIDATION_CONFIG");
        if (string.IsNullOrWhiteSpace(config)) return;
        using var settings = JsonDocument.Parse(File.ReadAllText(config));
        var builder = new SqlConnectionStringBuilder(settings.RootElement.GetProperty("ConnectionStrings")
            .GetProperty("AppMasterDBConnectionString").GetString()) { InitialCatalog = "tempdb" };
        using var connection = new SqlConnection(builder.ConnectionString);
        connection.Open();
        // Isolated disposable tables in tempdb: never write the tenant's business tables.
        string table = "dbo.JsonUpsertValidation_" + Guid.NewGuid().ToString("N");
        string identityTable = table + "_Identity";
        void Execute(string sql)
        {
            using var cmd = connection.CreateCommand(); cmd.CommandText = sql; cmd.CommandTimeout = 120; cmd.ExecuteNonQuery();
        }
        object? Scalar(string sql)
        {
            using var cmd = connection.CreateCommand(); cmd.CommandText = sql; return cmd.ExecuteScalar();
        }
        string Generate(string json) => TableUpsertSqlGenerator.Generate(AppTableDataSqlBL.ReadSchema(connection, table), json).Sql;
        try
        {
            Assert.Contains("not found", Assert.Throws<ArgumentException>(() =>
                AppTableDataSqlBL.ReadSchema(connection, table + "_Missing")).Message);
            Execute($"CREATE TABLE {table} (Id INT PRIMARY KEY, Name NVARCHAR(MAX), Note NVARCHAR(30) DEFAULT N'default', Amount DECIMAL(38,8), RequiredValue INT NOT NULL DEFAULT 9, CHECK (Name<>N'bad'));");
            string special = "中文 ');--\r\n" + new string('字', 9000);
            string data = System.Text.Json.JsonSerializer.Serialize(new[] { new { Id = 1, Name = special } });
            Execute(Generate(data)); Execute(Generate(data));
            Assert.Equal(1, Scalar($"SELECT COUNT(*) FROM {table}"));
            Assert.Equal(special, Scalar($"SELECT Name FROM {table} WHERE Id=1"));
            Assert.Equal("default", Scalar($"SELECT Note FROM {table} WHERE Id=1"));
            Execute(Generate("[{\"Id\":1,\"Note\":null},{\"Id\":2,\"Amount\":123456789012345678901234567890.12345678}]"));
            Assert.Equal(special, Scalar($"SELECT Name FROM {table} WHERE Id=1"));
            Assert.Equal(DBNull.Value, Scalar($"SELECT Note FROM {table} WHERE Id=1"));
            Assert.Equal("123456789012345678901234567890.12345678", Scalar($"SELECT CONVERT(VARCHAR(60),Amount) FROM {table} WHERE Id=2"));
            Assert.Throws<SqlException>(() => Execute(Generate("[{\"Id\":1,\"Name\":\"rollback\"},{\"Id\":3,\"Name\":\"bad\"}]")));
            Assert.Equal(special, Scalar($"SELECT Name FROM {table} WHERE Id=1"));
            Assert.Equal(0, Scalar("SELECT @@TRANCOUNT"));
            Assert.Throws<SqlException>(() => Execute(Generate("[{\"Id\":1},{\"Id\":\"01\"}]")));
            string stale = Generate("[{\"Id\":1}]");
            Execute($"ALTER TABLE {table} ADD Added INT NULL;");
            Assert.Throws<SqlException>(() => Execute(stale));
            Execute("BEGIN TRANSACTION;");
            Execute(Generate("[{\"Id\":1,\"Name\":\"ambient\"}]"));
            Assert.Equal(1, Scalar("SELECT @@TRANCOUNT"));
            Execute("ROLLBACK TRANSACTION;");
            Assert.Equal(special, Scalar($"SELECT Name FROM {table} WHERE Id=1"));
            Execute($"CREATE TABLE {identityTable} (Id INT IDENTITY PRIMARY KEY, Name NVARCHAR(20) NOT NULL DEFAULT N'auto');");
            string Identity(string json) => TableUpsertSqlGenerator.Generate(AppTableDataSqlBL.ReadSchema(connection, identityTable), json).Sql;
            Execute(Identity("[{}, {\"Name\":\"second\"}]"));
            Assert.Equal(2, Scalar($"SELECT COUNT(*) FROM {identityTable}"));
            Execute(Identity("[{\"Id\":1,\"Name\":\"changed\"}]"));
            Assert.Equal("changed", Scalar($"SELECT Name FROM {identityTable} WHERE Id=1"));
            Assert.Throws<SqlException>(() => Execute(Identity("[{\"Id\":999,\"Name\":\"missing\"}]")));
            Assert.Equal(2, Scalar($"SELECT COUNT(*) FROM {identityTable}"));
        }
        finally { Execute($"IF @@TRANCOUNT>0 ROLLBACK TRANSACTION; DROP TABLE IF EXISTS {identityTable}; DROP TABLE IF EXISTS {table};"); }
    }

    [Fact]
    public void SqlServer_checks_composite_keys_collation_encodings_types_and_required_columns_when_configured()
    {
        string? config = Environment.GetEnvironmentVariable("PLM_SQL_VALIDATION_CONFIG");
        if (string.IsNullOrWhiteSpace(config)) return;
        using var settings = JsonDocument.Parse(File.ReadAllText(config));
        var builder = new SqlConnectionStringBuilder(settings.RootElement.GetProperty("ConnectionStrings")
            .GetProperty("AppMasterDBConnectionString").GetString()) { InitialCatalog = "tempdb" };
        using var connection = new SqlConnection(builder.ConnectionString);
        connection.Open();
        string table = "dbo.JsonUpsertTypes_" + Guid.NewGuid().ToString("N");
        void Execute(string sql) { using var cmd = new SqlCommand(sql, connection); cmd.ExecuteNonQuery(); }
        object? Scalar(string sql) { using var cmd = new SqlCommand(sql, connection); return cmd.ExecuteScalar(); }
        string Generate(string json) => TableUpsertSqlGenerator.Generate(AppTableDataSqlBL.ReadSchema(connection, table), json).Sql;
        try
        {
            Execute($"CREATE TABLE {table} (Code NVARCHAR(30) COLLATE Latin1_General_100_CI_AI NOT NULL, Seq INT NOT NULL, RequiredValue INT NOT NULL, TextValue VARCHAR(10) COLLATE Latin1_General_100_CI_AS, Flag BIT, Uid UNIQUEIDENTIFIER, Day DATE, At TIME(3), Stamp DATETIMEOFFSET(3), PRIMARY KEY(Code,Seq));");
            Execute(Generate("""[{"Code":"alpha","Seq":1,"RequiredValue":10,"TextValue":"café","Flag":true,"Uid":"e680cbfd-c46c-4f93-b158-20b926e657d8","Day":"2026-12-18","At":"12:34:56.123","Stamp":"2026-12-18T12:34:56.123-05:00"}]"""));
            Assert.Equal("café", Scalar($"SELECT TextValue FROM {table}"));
            Assert.Equal(true, Scalar($"SELECT Flag FROM {table}"));
            Assert.Equal(new Guid("e680cbfd-c46c-4f93-b158-20b926e657d8"), Scalar($"SELECT Uid FROM {table}"));
            Assert.Equal(new TimeSpan(0, 12, 34, 56, 123), Scalar($"SELECT At FROM {table}"));
            Assert.Equal(new DateTimeOffset(2026, 12, 18, 12, 34, 56, 123, TimeSpan.FromHours(-5)), Scalar($"SELECT Stamp FROM {table}"));
            Execute(Generate("""[{"Code":"ALPHA","Seq":1,"TextValue":"patch"}]"""));
            Assert.Equal(10, Scalar($"SELECT RequiredValue FROM {table}"));
            Assert.Throws<SqlException>(() => Execute(Generate("""[{"Code":"alpha","Seq":1},{"Code":"álpha ","Seq":1,"TextValue":"dup"}]""")));
            Assert.Throws<SqlException>(() => Execute(Generate("""[{"Code":"new","Seq":1}]""")));
            Assert.Throws<SqlException>(() => Execute(Generate("""[{"Code":"alpha","Seq":1,"TextValue":"中文"}]""")));
            Assert.Throws<SqlException>(() => Execute(Generate("""[{"Code":"alpha","Seq":1,"TextValue":"12345678901"}]""")));
            Assert.Equal("patch", Scalar($"SELECT TextValue FROM {table}"));
            Execute($"ALTER TABLE {table} DROP CONSTRAINT " + TableUpsertSqlGenerator.Quote(Convert.ToString(Scalar($"SELECT name FROM sys.key_constraints WHERE parent_object_id=OBJECT_ID('{table}')"))!) + ";");
            Assert.Contains("TABLE_PRIMARY_KEY_REQUIRED", Assert.Throws<ArgumentException>(() => Generate("[]")).Message);
        }
        finally { Execute($"IF @@TRANCOUNT>0 ROLLBACK TRANSACTION; DROP TABLE IF EXISTS {table};"); }
    }
}
