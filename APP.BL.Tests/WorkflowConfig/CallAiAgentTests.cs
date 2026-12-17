using App.BL.AIAgent.GenericAgent;
using App.BL.AIAgent.GenericAgent.WorkflowConfig;
using APP.Components.Dto;
using APP.Components.EntityDto;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace APP.BL.Tests.WorkflowConfig;

public class CallAiAgentTests
{
    private const string Success = "{\"status\":\"Succeeded\",\"summary\":\"Verified\",\"outputs\":{\"table\":\"Plm_PDMTab\"}}";
    private static CommandAgentSettingDto Settings() => new()
    {
        EntryAgentSkillKey = "app-workflow-configurator", PromptTemplate = "Process [LOOPKEY]"
    };

    [Fact]
    public void Tokens_expand_once_using_actual_field_values_and_preserve_nulls()
    {
        var fields = new Dictionary<int, object> { [1] = "{{Loop.Key}}", [2] = DBNull.Value, [3] = "Payment Type" };
        var result = BackgroundAgentExecution.ExpandPrompt(
            "[LOOPKEY]/{{Loop.Key}}/{{Field.1}}/[TF_2_Empty]/{{Input.Code}}/{{Transaction.Id}}/{{Record.Id}}",
            "3541", fields, new Dictionary<string, int> { ["Code"] = 3 }, 25, "R1");
        Assert.Equal("3541/3541/{{Loop.Key}}//Payment Type/25/R1", result);
    }

    [Theory]
    [InlineData("{{Missing}}")]
    [InlineData("{{Field.123}}")]
    [InlineData("{{Input.Code}}")]
    [InlineData("[LOOPKEY]")]
    public void Missing_tokens_fail_before_invocation(string template)
        => Assert.Throws<InvalidOperationException>(() => BackgroundAgentExecution.ExpandPrompt(
            template, null!, new Dictionary<int, object>(), null!, 1, null!));

    [Theory]
    [InlineData("Done!")]
    [InlineData("{\"status\":\"WaitingForUser\",\"summary\":\"Wait\",\"outputs\":{}}")]
    [InlineData("{\"status\":\"Succeeded\",\"summary\":\"Done\"}")]
    public void Prose_proposals_and_incomplete_results_are_not_success(string value)
        => Assert.ThrowsAny<Exception>(() => BackgroundAgentExecution.ParseResult(value));

    [Fact]
    public void Decision_requires_actual_options_and_required_answers()
    {
        var question = new AgentAskUserEvent { Mode = "single_choice", Options = new() { new() { Id = "auto" } } };
        BackgroundAgentExecution.ValidateDecision(question, new() { SelectedIds = new() { "auto" } });
        Assert.Throws<InvalidOperationException>(() => BackgroundAgentExecution.ValidateDecision(question,
            new() { SelectedIds = new() { "invented" } }));
        Assert.Throws<InvalidOperationException>(() => BackgroundAgentExecution.ValidateDecision(question, new()));
        question.Fields.Add(new() { Name = "database", Required = true });
        Assert.Throws<InvalidOperationException>(() => BackgroundAgentExecution.ValidateDecision(question,
            new() { SelectedIds = new() { "auto" } }));
    }

    [Fact]
    public async Task Handoff_executes_child_and_resumes_parent_with_inherited_context()
    {
        var calls = new List<string>();
        var run = new BackgroundAgentExecution(default, Settings(), "Original goal", CancellationToken.None, (_, _) => { })
        { AgentAvailable = _ => true };
        run.InvokeAgent = async (skill, message, callbacks) =>
        {
            calls.Add(skill);
            Assert.Same(run, BackgroundAgentExecution.Current);
            Assert.NotNull(callbacks.OnAskUser);
            if (skill == "parent")
            {
                var child = await BackgroundAgentExecution.Current.HandoffAsync("child", "Import one entity", false);
                Assert.Equal("Succeeded", JObject.Parse(child).Value<string>("status"));
                calls.Add("parent resumed");
            }
            else Assert.Contains("Original goal", message);
            await callbacks.OnDone(Success);
        };
        await run.RunAsync("parent", "Process item");
        Assert.Equal(new[] { "parent", "child", "parent resumed" }, calls);
        Assert.Null(BackgroundAgentExecution.Current);
    }

    [Fact]
    public async Task Failure_and_exception_restore_context()
    {
        var run = new BackgroundAgentExecution(default, Settings(), "Goal", CancellationToken.None, (_, _) => { })
        {
            AgentAvailable = _ => true,
            InvokeAgent = (_, _, _) => throw new InvalidOperationException("Tool failed")
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => run.RunAsync("entry", "Goal"));
        Assert.Null(BackgroundAgentExecution.Current);
    }

    [Fact]
    public async Task Entire_chain_shares_step_budget_even_when_tool_catches_limit_error()
    {
        var settings = Settings(); settings.MaxSteps = 1;
        var run = new BackgroundAgentExecution(default, settings, "Goal", CancellationToken.None, (_, _) => { })
        { AgentAvailable = _ => true };
        run.InvokeAgent = async (_, _, cb) =>
        {
            try { run.Step("tool", new { }); } catch (InvalidOperationException) { }
            await cb.OnDone(Success);
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => run.RunAsync("entry", "Goal"));
    }

    [Fact]
    public async Task Handoff_depth_and_cancellation_are_enforced()
    {
        var settings = Settings(); settings.MaxHandoffDepth = 1;
        var run = new BackgroundAgentExecution(default, settings, "Goal", CancellationToken.None, (_, _) => { })
        { AgentAvailable = _ => true };
        run.InvokeAgent = async (_, _, cb) => { await run.HandoffAsync("child", "Goal", false); await cb.OnDone(Success); };
        await Assert.ThrowsAsync<InvalidOperationException>(() => run.RunAsync("entry", "Goal"));
        using var cts = new CancellationTokenSource(); cts.Cancel();
        var cancelled = new BackgroundAgentExecution(default, Settings(), "Goal", cts.Token, (_, _) => { })
        { AgentAvailable = _ => true };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.RunAsync("entry", "Goal"));
        Assert.Null(BackgroundAgentExecution.Current);
    }

    [Fact]
    public async Task Browser_host_operations_fail_immediately()
    {
        var run = new BackgroundAgentExecution(default, Settings(), "Goal", CancellationToken.None, (_, _) => { })
        { AgentAvailable = _ => true };
        run.InvokeAgent = async (_, _, cb) =>
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => cb.OnHostTool(new FormHostToolEvent()));
            await cb.OnDone(Success);
        };
        await run.RunAsync("entry", "Goal");
    }

    [Fact]
    public async Task Cancellation_stops_waiting_even_if_legacy_invocation_has_not_returned()
    {
        using var cts = new CancellationTokenSource();
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = new BackgroundAgentExecution(default, Settings(), "Goal", cts.Token, (_, _) => { })
        {
            AgentAvailable = _ => true,
            InvokeAgent = (_, _, _) => { cts.Cancel(); return pending.Task; }
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.RunAsync("entry", "Goal"));
        pending.SetResult();
        Assert.Null(BackgroundAgentExecution.Current);
    }

    [Fact]
    public async Task Separate_work_items_do_not_share_ambient_execution_context()
    {
        async Task RunItem(string goal)
        {
            var run = new BackgroundAgentExecution(default, Settings(), goal, CancellationToken.None, (_, _) => { })
            { AgentAvailable = _ => true };
            run.InvokeAgent = async (_, _, cb) =>
            {
                await Task.Yield();
                Assert.Same(run, BackgroundAgentExecution.Current);
                Assert.Equal(goal, BackgroundAgentExecution.Current.Goal);
                await cb.OnDone(Success);
            };
            await run.RunAsync("entry", goal);
        }
        await Task.WhenAll(RunItem("Entity 94"), RunItem("Entity 3541"));
        Assert.Null(BackgroundAgentExecution.Current);
    }

    [Fact]
    public void Agent_task_survives_plan_preview_and_attribute_serialization()
    {
        var root = new AppProjectWorkFlowActionExDto { Id = 1, ActionType = 200, Name = "Root",
            ActionAttribute = new() { IsWorkflowRootCommand = true, ChildActionList = new() } };
        var ops = WorkflowChangeApplier.ParseOps("""
            [{"op":"add_task","key":"agent","name":"Process entity","actionType":87,
              "aiAgent":{"entryAgentSkillKey":"app-workflow-configurator","promptTemplate":"Process [LOOPKEY]"}}]
            """, out var error);
        Assert.Null(error);
        var preview = WorkflowChangeApplier.Apply(new List<AppProjectWorkFlowActionExDto> { root }, ops);
        Assert.True(preview.Ok, preview.Error);
        var task = preview.Commands.Single(c => c.ActionType == 87);
        var saved = JsonConvert.DeserializeObject<AppActionAttributeDto>(JsonConvert.SerializeObject(task.ActionAttribute));
        Assert.Equal("app-workflow-configurator", saved!.AiAgent.EntryAgentSkillKey);
        Assert.Equal(saved.AiAgent.PromptTemplate, preview.NewTasks.Single().AiAgent.PromptTemplate);
        Assert.DoesNotContain(WorkflowValidator.Validate(preview.Commands), i => i.Severity == "error");
    }

    [Fact]
    public void Existing_task_options_accept_valid_agent_settings_and_reject_missing_prompt()
    {
        var command = new AppProjectWorkFlowActionExDto { Id = 7, ActionType = 87 };
        var options = JObject.Parse("""
            {"aiAgent":{"entryAgentSkillKey":"app-workflow-configurator","promptTemplate":"Process [LOOPKEY]"}}
            """);
        Assert.Null(App.BL.AIAgent.GenericAgent.Plugins.FormConfigCommandDataTransferService.ApplyCommandOptions(command, options));
        Assert.Equal("Process [LOOPKEY]", command.ActionAttribute.AiAgent.PromptTemplate);
        options["aiAgent"]!["promptTemplate"] = "";
        Assert.Contains("prompt", App.BL.AIAgent.GenericAgent.Plugins.FormConfigCommandDataTransferService.ApplyCommandOptions(command, options));
    }

    [Fact]
    public void Agent_task_with_missing_configuration_is_rejected()
    {
        var cmd = new AppProjectWorkFlowActionExDto { Id = 1, ActionType = 87, Name = "Agent", ActionAttribute = new() };
        Assert.Contains(WorkflowValidator.Validate(new[] { cmd }), i => i.Code == "AI_AGENT_CONFIG");
        var cfg = Settings(); cfg.MaxSteps = 0;
        Assert.NotNull(cfg.Validate());
    }
}
