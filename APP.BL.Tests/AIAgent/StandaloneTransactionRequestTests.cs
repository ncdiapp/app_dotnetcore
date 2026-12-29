using App.BL.AIAgent.GenericAgent;
using App.BL.AIAgent.GenericAgent.Plugins;
using APP.Components.Dto;
using APP.Components.EntityDto;
using APP.Framework.Plugin;
using Newtonsoft.Json.Linq;

namespace APP.BL.Tests.AIAgent;

public class StandaloneTransactionRequestTests
{
    private const string Request = """
        Create or reuse the Master-Detail transaction "PlmImportQuery_EntityTable", using the existing table dbo.PlmImportQuery_EntityTable as its root unit.
        Include EntityId as the record key and QueryInsertData as a transaction field.
        On this transaction, create the command "Execute one entity data insert query":
        - Action: Execute SQL.
        - SQL source: the current record's QueryInsertData field, referenced using its actual transaction field token.
        - Load the existing record before executing the command.
        Save and verify the transaction and command configuration. Do not execute the SQL.
        """;

    private const string InlineSqlRequest = """
        Create or reuse the Master-Detail transaction "PlmImportQuery_EntityTable", using the existing table dbo.PlmImportQuery_EntityTable as its root unit.
        Include EntityId as the record key.
        On this transaction, create the command "Import Entity Relation Data From MetaData":
        - Action Type: Execute SQL.
        - SQL Query:
        SET NOCOUNT ON;
        DECLARE @EntityId nvarchar(4000) = [TF_xxxx_EntityId];
        DECLARE @Apply bit = 1;
        IF OBJECT_ID(N'dbo.Plm_Relation_ProductClass_ProductType',N'U') IS NULL
            THROW 51000, N'The saved user relation target is missing. Repair the Workflow/catalogue; no replacement table will be created.', 1;
        SELECT @EntityId;
        - Replace [TF_xxxx_EntityId] with the actual EntityId TransactionField token.
        - Load the existing record before executing the command.
        Save and verify the transaction and command configuration. Do not execute the SQL.
        """;

    [Fact]
    public async Task Inline_relation_sql_error_text_does_not_turn_a_transaction_command_request_into_workflow_construction()
    {
        Assert.True(StandaloneTransactionRequest.Matches(InlineSqlRequest));
        var result = await StandaloneTransactionRequest.TryRouteAsync(InlineSqlRequest, null!,
            new AgentToolContext { SkillKey = AgentPlanBL.WorkflowSkillKey }, goal =>
            {
                Assert.StartsWith(InlineSqlRequest, goal);
                Assert.Contains("[TF_xxxx_EntityId]", goal);
                Assert.Contains("Repair the Workflow/catalogue", goal);
                Assert.Contains("without executing business SQL", goal);
                return Task.FromResult("routed-to-builder");
            });
        Assert.Equal("routed-to-builder", result);
        Assert.False(StandaloneTransactionRequest.Matches(InlineSqlRequest
            + "\nThen create a Workflow to iterate all entity IDs and attach this command."));
    }

    [Theory]
    [InlineData("-- The Workflow runtime loads the transaction first.\nSELECT 1;")]
    [InlineData("/* Workflow Automation execution context */\nSELECT 1;")]
    [InlineData("THROW 51000, N'Workflow can''t find the table.', 1;")]
    [InlineData("```sql\nSELECT Workflow FROM Automation;\n```")]
    public void Implementation_comments_strings_and_code_fences_do_not_change_request_scope(string sql)
    {
        Assert.True(StandaloneTransactionRequest.Matches(Request + "\nSQL Query:\n" + sql));
        Assert.False(StandaloneTransactionRequest.Matches(Request + "\nSQL Query:\n" + sql
            + "\nThen create an Automation to loop the table."));
    }

    [Fact]
    public void Recovery_skips_generated_plan_answers_but_respects_a_new_explicit_workflow_request()
    {
        const string approval = "Approve — build, save and add Workflow to menu";
        var history = new List<JObject>
        {
            new() { ["role"] = "user", ["content"] = InlineSqlRequest },
            new() { ["role"] = "assistant", ["content"] = "Review the Workflow Steps.", ["askUserSummary"] = true },
            new() { ["role"] = "user", ["content"] = approval, ["askUserAnswer"] = true },
            new() { ["role"] = "assistant", ["content"] = "Create Workflow shell and Iteration." }
        };
        Assert.Equal(InlineSqlRequest, StandaloneTransactionRequest.ResolveGoal("continue", history));
        Assert.Equal(InlineSqlRequest, StandaloneTransactionRequest.ResolveGoal(approval, history));
        Assert.Null(StandaloneTransactionRequest.ResolveGoal("Create a Workflow to run the existing command.", history));
        history.Add(new() { ["role"] = "user", ["content"] = "Create a Workflow to run the existing command." });
        Assert.Null(StandaloneTransactionRequest.ResolveGoal("continue", history));
        history[^1]["askUserAnswer"] = true;
        Assert.Null(StandaloneTransactionRequest.ResolveGoal("Create a Workflow to run the existing command.", history));
        Assert.Null(StandaloneTransactionRequest.ResolveGoal("continue", history));
    }

    [Fact]
    public async Task Exact_split_request_routes_before_workflow_exploration_and_preserves_the_whole_goal()
    {
        var history = new List<JObject> { new() { ["role"] = "assistant", ["content"] = "Workflow 2250 is Done" } };
        var called = false;
        var result = await StandaloneTransactionRequest.TryRouteAsync(Request, history,
            new AgentToolContext { SkillKey = AgentPlanBL.WorkflowSkillKey }, goal =>
            {
                called = true;
                Assert.Contains(Request, goal);
                Assert.Contains("reuse an existing matching transaction", goal);
                Assert.Contains("Do not create, open or configure a Workflow", goal);
                return Task.FromResult("{\"ok\":true,\"proposed\":true}");
            });
        Assert.True(called);
        Assert.True(JObject.Parse(result).Value<bool>("proposed"));
    }

    [Fact]
    public void Resume_uses_latest_user_goal_and_does_not_restore_old_workflow_from_assistant_history()
    {
        var messages = new List<JObject>
        {
            new() { ["role"] = "user", ["content"] = Request },
            new() { ["role"] = "assistant", ["content"] = "Opened unrelated Workflow 2250" },
            new() { ["role"] = "user", ["content"] = "[platform_continue] Continue beside Workflow 2250" }
        };
        Assert.Equal(Request, StandaloneTransactionRequest.ResolveGoal("继续", messages));
        var next = "Create a Workflow to loop EntityId and call the existing transaction command.";
        Assert.Null(StandaloneTransactionRequest.ResolveGoal(next, messages));
        messages.Add(new() { ["role"] = "user", ["content"] = next });
        Assert.Null(StandaloneTransactionRequest.ResolveGoal("continue", messages));
    }

    [Theory]
    [InlineData("Create a master detail transaction on table X, then create a Workflow to loop its rows.")]
    [InlineData("Explain how to create a master detail transaction using a table.")]
    [InlineData("Create a Workflow that calls a command on an existing master detail transaction rooted in table X.")]
    public void Workflow_builds_and_explanations_are_not_standalone_transaction_actions(string request)
    {
        Assert.False(StandaloneTransactionRequest.Matches(request));
    }

    [Fact]
    public async Task Builder_and_deterministic_turns_are_not_rerouted()
    {
        foreach (var context in new[]
        {
            new AgentToolContext { SkillKey = AppBuilderEditorConstants.SkillKey },
            new AgentToolContext { SkillKey = AgentPlanBL.WorkflowSkillKey, IsDeterministic = true }
        })
            Assert.Null(await StandaloneTransactionRequest.TryRouteAsync(Request, null!, context,
                _ => throw new Exception("This turn must not be handed off.")));
    }

    [Fact]
    public void Unbound_builder_can_configure_the_explicit_business_transaction_without_opening_a_workflow()
    {
        var context = new AgentToolContext { SkillKey = AppBuilderEditorConstants.SkillKey, ChatSessionKey = Guid.NewGuid().ToString() };
        Assert.True(FormConfigPlugin.TryResolveTransactionId(context, 2256, out var id, out var error,
            loadUnboundBuilderTarget: n => new AppTransactionExDto { Id = n }));
        Assert.Equal(2256, id);
        Assert.Null(error);
    }

    [Fact]
    public void Explicit_builder_fallback_rejects_missing_targets_and_workflow_definitions()
    {
        var context = new AgentToolContext { SkillKey = AppBuilderEditorConstants.SkillKey, ChatSessionKey = Guid.NewGuid().ToString() };
        Assert.False(FormConfigPlugin.TryResolveTransactionId(context, 2256, out _, out var missing,
            loadUnboundBuilderTarget: _ => null!));
        Assert.Contains("not found", missing);
        Assert.False(FormConfigPlugin.TryResolveTransactionId(context, 2250, out _, out var wrongKind,
            loadUnboundBuilderTarget: n => new AppTransactionExDto { Id = n, BusinessScopeId = (int)EmAppTransactionScopeUsage.WorkflowAutomation }));
        Assert.Contains("not a Workflow", wrongKind);
    }

    [Fact]
    public void Bound_form_scope_and_invalid_host_remain_enforced()
    {
        var key = Guid.NewGuid().ToString();
        var context = new AgentToolContext { SkillKey = AppBuilderEditorConstants.SkillKey, ChatSessionKey = key };
        try
        {
            FormHostContextStore.Set(key, "{\"transactionId\":2249}");
            Assert.False(FormConfigPlugin.TryResolveTransactionId(context, 2256, out _, out _,
                loadUnboundBuilderTarget: _ => throw new Exception("Cannot bypass a bound form.")));
            Assert.True(FormConfigPlugin.TryResolveTransactionId(context, 2249, out var id, out _));
            Assert.Equal(2249, id);
            FormHostContextStore.Set(key, "invalid json");
            Assert.False(FormConfigPlugin.TryResolveTransactionId(context, 2256, out _, out _,
                loadUnboundBuilderTarget: _ => throw new Exception("Invalid hosts fail closed.")));
        }
        finally { FormHostContextStore.Clear(key); }
    }

    [Fact]
    public void Other_skills_cannot_use_the_unbound_builder_fallback()
    {
        foreach (var skill in new[] { AgentPlanBL.WorkflowSkillKey, FormConfigConstants.SkillKey, GeneralAgentConstants.SkillKey })
            Assert.False(FormConfigPlugin.TryResolveTransactionId(new AgentToolContext { SkillKey = skill }, 2256,
                out _, out _, loadUnboundBuilderTarget: _ => throw new Exception("Only App Builder can resolve this target.")));
    }
}
