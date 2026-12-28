using System.Reflection;
using App.BL.AIAgent.GenericAgent;
using AppAgentToolRegisterDto = App.BL.TenantBusiness.AppAgentToolRegisterDto;
using APP.Components.EntityDto;
using Newtonsoft.Json.Linq;

namespace APP.BL.Tests.AIAgent;

public class BuilderCommandCompletionTests
{
    private const string Request = "Create or reuse the Master-Detail transaction \"PlmImportQuery_EntityTable\", using the existing table dbo.PlmImportQuery_EntityTable as its root unit. "
        + "Include EntityId as the record key and QueryInsertData as a transaction field. On this transaction, create the command \"Execute one entity data insert query\": "
        + "Action: Execute SQL. SQL source: the current record's QueryInsertData field, referenced using its actual transaction field token. "
        + "Load the existing record before executing the command. Save and verify the transaction and command configuration. Do not execute the SQL.";

    private const string GenerateRequest = """
        Create or reuse the Master-Detail transaction PlmImportQuery_EntityTable, rooted in the existing table dbo.PlmImportQuery_EntityTable.
        Create the command "Generate one entity data insert query":
        - Action Type: Generate Table Upsert SQL From Json Array (89).
        - Table name input: field binding to ImportToTableName.
        - JSON array input: field binding to EntityDataCollection.
        - SQL output: QueryInsertData.
        Save the transaction and command configuration. Read back and verify all three bindings without executing SQL.
        """;

    [Theory]
    [InlineData("valid", true)]
    [InlineData("missing", false)]
    [InlineData("type", false)]
    [InlineData("owner", false)]
    [InlineData("table", false)]
    [InlineData("json", false)]
    [InlineData("output", false)]
    [InlineData("constant", false)]
    public void Generation_completion_checks_owner_type_and_all_three_actual_field_bindings(string scenario, bool valid)
    {
        var transaction = Transaction();
        transaction.AppTransactionUnitList.Single().AppTransactionFieldList.Add(new() { Id = 206, DataBaseFieldName = "EntityDataCollection" });
        transaction.AppTransactionUnitList.Single().AppTransactionFieldList.Add(new() { Id = 207, DataBaseFieldName = "ImportToTableName" });
        var settings = new CommandTableUpsertSqlSettingDto {
            TableNameInput = new() { Source = "field", FieldId = 207 },
            JsonArrayInput = new() { Source = "field", FieldId = 206 }, ResultFieldId = 185
        };
        var command = new AppProjectWorkFlowActionExDto {
            Id = 79, Name = "Generate one entity data insert query", ActionType = 89,
            CommandTransactionId = 2256, ActionAttribute = new() { TableUpsertSql = settings }
        };
        if (scenario != "missing") transaction.CommandActionList.Add(command);
        if (scenario == "type") command.ActionType = 42;
        if (scenario == "owner") command.CommandTransactionId = 99;
        if (scenario == "table") settings.TableNameInput.FieldId = 206;
        if (scenario == "json") settings.JsonArrayInput.FieldId = 207;
        if (scenario == "output") settings.ResultFieldId = 999;
        if (scenario == "constant") settings.TableNameInput = new() { Source = "constant", Value = "ImportToTableName" };
        var requirement = BuilderCommandCompletion.Parse(new[] { new JObject { ["role"] = "user", ["content"] = GenerateRequest } });
        Assert.NotNull(requirement);
        Assert.Equal(89, requirement.ActionType);
        Assert.Equal(valid, BuilderCommandCompletion.Validate(requirement, transaction) == null);
    }

    [Fact]
    public void Generation_request_takes_precedence_over_old_execute_request_in_handoff_and_chat_history()
    {
        var handoff = "Transferred from Workflow Builder Agent.\nOriginal user request:\n" + Request
            + "\nGoal:\n- " + GenerateRequest + "\n\nDecisions already made:\n- " + Request;
        var requirement = BuilderCommandCompletion.Parse(new[] {
            new JObject { ["role"] = "user", ["content"] = Request },
            new JObject { ["role"] = "user", ["content"] = handoff },
            new JObject { ["role"] = "user", ["content"] = "[platform_continue] Continue this specialist branch." }
        });
        Assert.NotNull(requirement);
        Assert.Equal(89, requirement.ActionType);
        Assert.Equal("Generate one entity data insert query", requirement.CommandName);
    }

    private static AppTransactionExDto Transaction() => new()
    {
        Id = 2256, TransactionName = "PlmImportQuery_EntityTable",
        AppTransactionUnitList = new() { new() { Id = 11, AppTransactionFieldList = new() {
            new() { Id = 182, DataBaseFieldName = "EntityId" },
            new() { Id = 185, DataBaseFieldName = "QueryInsertData" }
        } } },
        CommandActionList = new()
    };

    [Fact]
    public void Existing_transaction_without_command_is_not_a_completed_branch()
    {
        var requirement = BuilderCommandCompletion.Parse(new[] { new JObject { ["role"] = "user", ["content"] = Request } });
        Assert.NotNull(requirement);
        Assert.Equal("QueryInsertData", requirement.FieldName);
        Assert.Contains("not saved", BuilderCommandCompletion.Validate(requirement, Transaction()));
    }

    [Theory]
    [InlineData(42, "[TF_185_QueryInsertData]", true)]
    [InlineData(42, "[TF_182_EntityId]", false)]
    [InlineData(42, "SELECT 1", false)]
    [InlineData(49, "[TF_185_QueryInsertData]", false)]
    public void Completion_checks_saved_type_and_actual_requested_field(int actionType, string sql, bool valid)
    {
        var transaction = Transaction();
        transaction.CommandActionList.Add(new() {
            Id = 78, Name = "Execute one entity data insert query", ActionType = actionType, NotificationMessage = sql
        });
        var requirement = BuilderCommandCompletion.Parse(new[] { new JObject { ["role"] = "user", ["content"] = Request } });
        Assert.Equal(valid, BuilderCommandCompletion.Validate(requirement, transaction) == null);
    }

    [Fact]
    public void Real_handoff_preserves_the_end_of_the_original_request()
    {
        var messages = new List<JObject> { new() { ["role"] = "user", ["content"] = Request } };
        var type = typeof(UniversalAgentWorkflowBL);
        var evidence = type.GetMethod("BuildEvidence", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, new object[] { messages });
        var block = (string)type.GetMethod("BuildOriginalUserRequestBlock", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, new[] { evidence })!;
        Assert.Contains(Request, block);
        Assert.Contains("Do not execute the SQL.", block);
        Assert.NotNull(BuilderCommandCompletion.Parse(new[] { new JObject { ["role"] = "user", ["content"] = block } }));
    }

    [Fact]
    public void Workflow_trunk_does_not_force_its_later_command_step_into_the_builder_branch()
    {
        Assert.Null(BuilderCommandCompletion.Parse(new[] {
            new JObject { ["role"] = "user", ["content"] = Request + " Then create a Workflow to loop the table and execute this command." }
        }));
    }

    [Fact]
    public void Builder_gets_command_configuration_and_kb_but_no_command_execution_or_other_form_mutations()
    {
        AppAgentToolRegisterDto Tool(string library, string name, bool active = true) => new(0, library, name, "", "{}", "BuiltIn", "{}", active);
        var selected = BuilderCommandCapabilities.Select(new[] {
            Tool("platform-form-config", "upsert_command"), Tool("platform-form-config", "get_command_detail"),
            Tool("agent-files", "file_read"), Tool("platform-form-config", "delete_command"),
            Tool("platform-form-config", "execute_command"), Tool("platform-form-config", "upsert_command", false),
            Tool("unrelated", "upsert_command")
        }).ToList();
        Assert.Equal(new[] { "upsert_command", "get_command_detail", "file_read" }, selected.Select(t => t.ToolName));
        Assert.True(BuilderCommandCapabilities.Applies("app-builder"));
        Assert.False(BuilderCommandCapabilities.Applies(AgentPlanBL.WorkflowSkillKey));
    }
}
