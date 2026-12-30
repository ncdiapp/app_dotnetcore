using System.Reflection;
using App.BL.AIAgent.GenericAgent;
using AppAgentToolRegisterDto = App.BL.TenantBusiness.AppAgentToolRegisterDto;
using APP.Components.EntityDto;
using APP.Components.Dto;
using APP.Framework;
using APP.Framework.Communication;
using APP.Framework.Plugin;
using Newtonsoft.Json.Linq;

namespace APP.BL.Tests.AIAgent;

public class BuilderCommandCompletionTests
{
    private const string ApiRequest = """
        Create or reuse the Master-Detail transaction Plm_TabList___PLM_GetAllTabs, rooted in the existing table dbo.Plm_TabList___PLM_GetAllTabs.
        1. Create a command "Get one Plm Tab MetaData From API":
        which calls the PLM API of Tab MetaData, use the transaction's entityId as api path parameter, and then stores the full JSON response text on PlmTabMetaData Field.
        Get PLM Tab MetaData by TabId (the TabId is the path parameter), returns one JSON Object.
        http://localhost/PlmAg/webapi/Metadata/Tab/3994
        2. Then create a composition command, "Generate Inser SQL and Save", which includes the 2 commands, "Get one Plm Tab MetaData From API" and a "save".
        """;

    [Theory]
    [InlineData("valid", true)]
    [InlineData("save-only", false)]
    [InlineData("no-transfer", false)]
    [InlineData("wrong-type", false)]
    [InlineData("wrong-owner", false)]
    [InlineData("wrong-transfer", false)]
    [InlineData("transfer-owner", false)]
    [InlineData("transfer-type", false)]
    [InlineData("wrong-api", false)]
    [InlineData("wrong-key", false)]
    [InlineData("wrong-param", false)]
    [InlineData("constant-param", false)]
    [InlineData("wrong-output", false)]
    [InlineData("partial-response", false)]
    [InlineData("named-response", false)]
    [InlineData("no-composition", false)]
    [InlineData("reversed", false)]
    public void Api_completion_requires_saved_call_mapping_and_ordered_save(string scenario, bool valid)
    {
        var requirement = BuilderCommandCompletion.Parse(new[] { new JObject { ["role"] = "user", ["content"] = ApiRequest } });
        Assert.NotNull(requirement);
        Assert.Equal(59, requirement.ActionType);
        Assert.Equal("PlmTabMetaData", requirement.FieldName);
        Assert.Equal("Generate Inser SQL and Save", requirement.CompositionName);
        Assert.True(requirement.RequiresSave);
        var transaction = Transaction();
        transaction.TransactionName = "Plm_TabList___PLM_GetAllTabs";
        var fields = transaction.AppTransactionUnitList.Single().AppTransactionFieldList.ToList();
        fields[0].DataBaseFieldName = "TabID";
        fields[0].IsPrimaryKey = true;
        fields[1].DataBaseFieldName = "PlmTabMetaData";
        var api = new AppProjectWorkFlowActionExDto {
            Id = 79, Name = requirement.CommandName, ActionType = 59, CommandTransactionId = 2256, DataTransferSettingId = 7
        };
        var composition = new AppProjectWorkFlowActionExDto {
            Id = 81, Name = requirement.CompositionName, ActionType = 200, CommandTransactionId = 2256,
            ActionAttribute = new() { ChildActionList = new() {
                new() { CommandId = 79, Sort = 1, CommandDisplay = requirement.CommandName },
                new() { CommandId = 80, Sort = 2, CommandDisplay = "Save" }
            } }
        };
        transaction.CommandActionList.Add(new() { Id = 80, Name = "Save", ActionType = 49, CommandTransactionId = 2256 });
        if (scenario != "save-only") transaction.CommandActionList.Add(api);
        if (scenario != "no-composition") transaction.CommandActionList.Add(composition);
        var transfer = new AppTransactionDataTransferSettingExDto {
            Id = 7, TransactionId = 2256, TransferTypeId = 4, InternalCode = "12", TargetApiOperationId = 12,
            TargetApiInputParameterList = new() { "Path Parameter - TabId" },
            AppTransactionSaveAsMappingList = new() {
                new() { Name = "Path Parameter - TabId", SourceFiledId = 182, IsBlankTargetField = false },
                new() { Name = "", TargetFiledId = 185, IsBlankTargetField = true, JsonPropertyPathName = "$" }
            }
        };
        var request = transfer.AppTransactionSaveAsMappingList.First();
        var response = transfer.AppTransactionSaveAsMappingList.Last();
        if (scenario == "wrong-type") api.ActionType = 49;
        if (scenario == "wrong-owner") api.CommandTransactionId = 1;
        if (scenario == "wrong-transfer") api.DataTransferSettingId = 99;
        if (scenario == "transfer-owner") transfer.TransactionId = 1;
        if (scenario == "transfer-type") transfer.TransferTypeId = 3;
        if (scenario == "wrong-api") transfer.InternalCode = "99";
        if (scenario == "wrong-key") request.SourceFiledId = 185;
        if (scenario == "wrong-param") request.Name = "Path Parameter - EntityId";
        if (scenario == "constant-param") { request.SourceFiledId = null; request.JsonPropertyPathName = "3994"; }
        if (scenario == "wrong-output") response.TargetFiledId = 999;
        if (scenario == "partial-response") response.JsonPropertyPathName = "$.TabId";
        if (scenario == "named-response") response.Name = "PlmTabMetaData";
        if (scenario == "reversed") composition.ActionAttribute.ChildActionList[0].Sort = 3;
        Assert.Equal(valid, BuilderCommandCompletion.Validate(requirement, transaction, scenario == "no-transfer" ? null : transfer) == null);
    }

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
    [InlineData("duplicate", false)]
    [InlineData("type", false)]
    [InlineData("owner", false)]
    [InlineData("children", false)]
    [InlineData("order", false)]
    [InlineData("same-sort", false)]
    [InlineData("missing-sort", false)]
    [InlineData("wrong-id", false)]
    [InlineData("external", false)]
    [InlineData("external-rid", false)]
    [InlineData("skipped", false)]
    [InlineData("conditional", false)]
    [InlineData("continue-on-error", false)]
    [InlineData("batch", false)]
    [InlineData("missing-save", false)]
    [InlineData("save-type", false)]
    [InlineData("save-owner", false)]
    [InlineData("missing-attributes", false)]
    public void Composition_completion_requires_saved_generation_then_save_on_the_same_transaction(string scenario, bool valid)
    {
        const string compositionName = "Generate Inser SQL and Save";
        var request = BuilderCommandCompletion.Parse(new[] { new JObject { ["role"] = "user",
            ["content"] = GenerateRequest + " Then create a composition command, \"" + compositionName
                + "\", which includes the 2 commands, \"Generate one entity data insert query\" and a \"save\"." } });
        Assert.NotNull(request);
        Assert.Equal(compositionName, request.CompositionName);
        Assert.True(request.RequiresSave);
        var transaction = Transaction();
        transaction.AppTransactionUnitList.Single().AppTransactionFieldList.Add(new() { Id = 206, DataBaseFieldName = "EntityDataCollection" });
        transaction.AppTransactionUnitList.Single().AppTransactionFieldList.Add(new() { Id = 207, DataBaseFieldName = "ImportToTableName" });
        transaction.CommandActionList.Add(new() {
            Id = 79, Name = request.CommandName, ActionType = 89, CommandTransactionId = 2256,
            ActionAttribute = new() { TableUpsertSql = new() {
                TableNameInput = new() { Source = "field", FieldId = 207 },
                JsonArrayInput = new() { Source = "field", FieldId = 206 }, ResultFieldId = 185
            } }
        });
        var save = new AppProjectWorkFlowActionExDto { Id = 80, Name = "Save", ActionType = 49, CommandTransactionId = 2256 };
        var composition = new AppProjectWorkFlowActionExDto {
            Id = 81, Name = compositionName, ActionType = 200, CommandTransactionId = 2256,
            ActionAttribute = new() { ChildActionList = new() {
                new() { CommandId = 79, Sort = 1, CommandDisplay = request.CommandName },
                new() { CommandId = 80, Sort = 2, CommandDisplay = "Save" }
            } }
        };
        if (scenario != "missing-save") transaction.CommandActionList.Add(save);
        if (scenario != "missing") transaction.CommandActionList.Add(composition);
        if (scenario == "duplicate") transaction.CommandActionList.Add(new() { Id = 82, Name = compositionName });
        if (scenario == "type") composition.ActionType = 42;
        if (scenario == "owner") composition.CommandTransactionId = 1;
        var children = composition.ActionAttribute.ChildActionList;
        if (scenario == "children") children.Clear();
        if (scenario == "order") children[0].Sort = 3;
        if (scenario == "same-sort") children[0].Sort = 2;
        if (scenario == "missing-sort") children[0].Sort = null;
        if (scenario == "wrong-id") children[0].CommandId = 999;
        if (scenario == "external") children[0].ExternalTransactionId = 99;
        if (scenario == "external-rid") children[0].ExternalTransactionRId = "other";
        if (scenario == "skipped") children[0].IsSkip = true;
        if (scenario == "conditional") children[0].PredictValue = 1;
        if (scenario == "continue-on-error") children[0].IsGoToNextCommandWithError = true;
        if (scenario == "batch") composition.ActionAttribute.IsBatchCommand = true;
        if (scenario == "save-type") save.ActionType = 42;
        if (scenario == "save-owner") save.CommandTransactionId = 99;
        if (scenario == "missing-attributes") composition.ActionAttribute = null;
        Assert.Equal(valid, BuilderCommandCompletion.Validate(request, transaction) == null);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Completion_restores_captured_tenant_and_preserves_prior_identity_even_on_error(bool fail)
    {
        var original = ServerContext.Instance.CurrnetClientIdentity;
        IClientIdentity prior = new AppClientIdentity { CurrentUserDataBaseName = "OtherTenant", UserId = 9 };
        var context = new AgentToolContext {
            ConnectionString = "Server=example.invalid;Database=TenantDB_WORKFLOW13;Integrated Security=True",
            DatabaseName = "TenantDB_WORKFLOW13", UserId = 15814, CompanyId = 6059, DataSourceId = 2111,
            UserSessionId = "test-session", LoginUserType = 2
        };
        try
        {
            ServerContext.OverrideThreadIdentity(prior);
            int Read()
            {
                var identity = Assert.IsType<AppClientIdentity>(ServerContext.Instance.CurrnetClientIdentity);
                Assert.Equal(context.ConnectionString, identity.CurrentUserDbConnectionString);
                Assert.Equal(context.DatabaseName, identity.CurrentUserDataBaseName);
                Assert.Equal(context.UserId, identity.UserId);
                Assert.Equal(context.CompanyId, identity.CurrentWorkingCompanyId);
                Assert.Equal(context.DataSourceId, identity.DataSourceId);
                Assert.Equal(context.UserSessionId, identity.SessionId);
                Assert.Equal(context.LoginUserType, identity.CurrentLoginUserType);
                if (fail) throw new InvalidOperationException("read failed");
                return 1;
            }
            if (fail) Assert.Throws<InvalidOperationException>(() => BuilderCommandCompletion.WithTenantContext(context, Read));
            else Assert.Equal(1, BuilderCommandCompletion.WithTenantContext(context, Read));
            Assert.Same(prior, ServerContext.Instance.CurrnetClientIdentity);
        }
        finally { ServerContext.OverrideThreadIdentity(original); }
    }

    [Fact]
    public void Missing_captured_context_never_falls_back_to_another_tenant()
    {
        var invoked = false;
        Assert.Throws<InvalidOperationException>(() => BuilderCommandCompletion.WithTenantContext(new AgentToolContext(), () => invoked = true));
        Assert.False(invoked);
    }

    [Fact]
    public void Latest_composition_handoff_retains_the_full_active_goal()
    {
        var goal = GenerateRequest + "\n- Then create a composition command, \"Generate Inser SQL and Save\", "
            + "which includes the 2 commands, \"Generate one entity data insert query\" and a \"save\".";
        var handoff = "Transferred from Workflow Builder Agent.\nOriginal user request:\n" + Request
            + "\nFlow-tree: Complete this branch only.\n\nGoal:\n- " + goal
            + "\n\nDecisions already made:\n- Routed to App Builder Agent.";
        var requirement = BuilderCommandCompletion.Parse(new[] { new JObject { ["role"] = "user", ["content"] = handoff } });
        Assert.NotNull(requirement);
        Assert.Equal(89, requirement.ActionType);
        Assert.Equal("Generate Inser SQL and Save", requirement.CompositionName);
        Assert.True(requirement.RequiresSave);
    }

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
            Tool("platform-form-config", "get_data_transfers"), Tool("platform-form-config", "get_data_transfer_detail"),
            Tool("platform-form-config", "upsert_data_transfer"), Tool("platform-form-config", "delete_data_transfer"),
            Tool("platform-form-config", "execute_command"), Tool("platform-form-config", "upsert_command", false),
            Tool("unrelated", "upsert_command")
        }).ToList();
        Assert.Equal(new[] { "upsert_command", "get_command_detail", "file_read", "get_data_transfers", "get_data_transfer_detail", "upsert_data_transfer" }, selected.Select(t => t.ToolName));
        Assert.True(BuilderCommandCapabilities.Applies("app-builder"));
        Assert.False(BuilderCommandCapabilities.Applies(AgentPlanBL.WorkflowSkillKey));
    }
}
