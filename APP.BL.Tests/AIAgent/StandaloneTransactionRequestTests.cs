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
