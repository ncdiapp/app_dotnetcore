using App.BL.AIAgent.GenericAgent;
using App.BL.AIAgent.GenericAgent.Plugins;
using App.BL.AIAgent.GenericAgent.WorkflowConfig;
using APP.Components.EntityDto;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace APP.BL.Tests.WorkflowConfig;

public class PromptAiLlmTests
{
    private static CommandLlmPromptSettingDto Settings(string prompt = "Summarize {{Field.10}} for [LOOPKEY]")
        => new() { PromptTemplate = prompt, ResultFieldId = 20 };

    [Fact]
    public async Task One_request_expands_current_values_once_and_returns_reply_unchanged()
    {
        var calls = 0;
        const string reply = " \n```json\n{\"result\":\"value\"}\n```\n ";
        var result = await PromptLlmExecutionBL.ExecuteCoreAsync(Settings(),
            new Dictionary<int, object> { [10] = "{{Loop.Key}}" }, "3541", 1, "R1", (prompt, _) =>
            {
                calls++;
                Assert.Equal("Summarize {{Loop.Key}} for 3541", prompt);
                Assert.Null(BackgroundAgentExecution.Current);
                return Task.FromResult(reply);
            });
        Assert.Equal(1, calls);
        Assert.Equal(reply, result);
    }

    [Theory]
    [InlineData("{{Field.999}}")]
    [InlineData("{{Unknown}}")]
    [InlineData("[LOOPKEY]")]
    public async Task Unresolved_tokens_fail_before_request(string prompt)
    {
        var calls = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => PromptLlmExecutionBL.ExecuteCoreAsync(
            Settings(prompt), new Dictionary<int, object>(), null!, 1, null!, (_, _) =>
            { calls++; return Task.FromResult("answer"); }));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Skill_tokens_load_latest_name_description_and_content_once_per_skill()
    {
        var loads = new List<(int, int)>();
        var skill = new AppAISkillDto { IsActive = true, Name = "Updated name", Description = "Updated description",
            SkillContent = "Keep {{Field.999}}, {{Skill.2100.2}} and [LOOPKEY] literal inside skill content." };
        var result = await PromptLlmExecutionBL.ExecuteCoreAsync(
            Settings("{{Skill.2100.7}}\nInput: {{Field.10}}\n{{Skill.2100.7}}\n{{Skill.2200.7}}"),
            new Dictionary<int, object> { [10] = "{{Skill.2100.99}}" }, null!, 1, null!, (prompt, _) =>
            {
                var expanded = $"Use this skill:\nName: {skill.Name}\nDescription: {skill.Description}\nContent:\n{skill.SkillContent}";
                Assert.Equal($"{expanded}\nInput: {{{{Skill.2100.99}}}}\n{expanded}\n{expanded}", prompt);
                Assert.Null(BackgroundAgentExecution.Current);
                return Task.FromResult("answer");
            }, loadSkill: (sourceId, skillId) => { loads.Add((sourceId, skillId)); return skill; });
        Assert.Equal("answer", result);
        Assert.Equal(new[] { (2100, 7), (2200, 7) }, loads);
    }

    [Theory]
    [InlineData("{{Skill.abc.7}}")]
    [InlineData("{{Skill.2100.0}}")]
    [InlineData("{{Skill.2100.-7}}")]
    [InlineData("{{Skill.7}}")]
    [InlineData("{{Skill.2100.7.extra}}")]
    public async Task Invalid_skill_tokens_fail_before_loading_or_request(string token)
    {
        var loads = 0; var calls = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => PromptLlmExecutionBL.ExecuteCoreAsync(
            Settings(token), new Dictionary<int, object>(), null!, 1, null!, (_, _) =>
            { calls++; return Task.FromResult("answer"); }, loadSkill: (_, _) => { loads++; return null!; }));
        Assert.Equal(0, loads); Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("inactive")]
    [InlineData("empty")]
    [InlineData("forbidden")]
    public async Task Unavailable_skill_fails_before_request(string reason)
    {
        var calls = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => PromptLlmExecutionBL.ExecuteCoreAsync(
            Settings("{{Skill.2100.7}}"), new Dictionary<int, object>(), null!, 1, null!, (_, _) =>
            { calls++; return Task.FromResult("answer"); }, loadSkill: (_, _) => reason switch
            {
                "missing" => null!,
                "inactive" => new() { IsActive = false, SkillContent = "content" },
                "empty" => new() { IsActive = true, SkillContent = " " },
                _ => throw new InvalidOperationException("Skill data source is unavailable to the current tenant.")
            }));
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \n\t")]
    public async Task Empty_reply_is_a_command_error(string reply)
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => PromptLlmExecutionBL.ExecuteCoreAsync(
            Settings("hello"), new Dictionary<int, object>(), null!, 1, null!, (_, _) => Task.FromResult(reply)));
        Assert.Contains("no response", ex.Message);
    }

    [Fact]
    public async Task Provider_errors_are_propagated()
    {
        var failure = new InvalidOperationException("Provider unavailable");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => PromptLlmExecutionBL.ExecuteCoreAsync(
            Settings("hello"), new Dictionary<int, object>(), null!, 1, null!, (_, _) => Task.FromException<string>(failure)));
        Assert.Same(failure, error);
    }

    [Fact]
    public async Task Timeout_bounds_wait_even_if_provider_ignores_cancellation()
    {
        var cfg = Settings("hello"); cfg.TimeoutSeconds = 1;
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var error = await Assert.ThrowsAsync<OperationCanceledException>(() => PromptLlmExecutionBL.ExecuteCoreAsync(
                cfg, new Dictionary<int, object>(), null!, 1, null!, (_, _) => pending.Task).WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Contains("timed out", error.Message);
        }
        finally { pending.TrySetResult("late reply"); }
    }

    [Fact]
    public async Task Already_cancelled_command_does_not_call_provider()
    {
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        var calls = 0;
        await Assert.ThrowsAsync<OperationCanceledException>(() => PromptLlmExecutionBL.ExecuteCoreAsync(
            Settings("hello"), new Dictionary<int, object>(), null!, 1, null!, (_, _) =>
            { calls++; return Task.FromResult("answer"); }, cancellation: cancel.Token));
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Result_field_rejects_numeric_keys_and_oversize_text()
    {
        var field = new AppTransactionFieldExDto { ControlType = 4, DataType = 16, MaxCharLegnth = 4 };
        PromptLlmExecutionBL.ValidateResultField(field, "text");
        Assert.Throws<InvalidOperationException>(() => PromptLlmExecutionBL.ValidateResultField(field, "longer"));
        field.IsPrimaryKey = true;
        Assert.Throws<InvalidOperationException>(() => PromptLlmExecutionBL.ValidateResultField(field));
        field.IsPrimaryKey = false; field.DataType = 2;
        Assert.Throws<InvalidOperationException>(() => PromptLlmExecutionBL.ValidateResultField(field));
        field.DataType = 16; field.ControlType = 6;
        Assert.Throws<InvalidOperationException>(() => PromptLlmExecutionBL.ValidateResultField(field));
    }

    [Fact]
    public void Llm_task_survives_plan_preview_and_attribute_serialization()
    {
        var root = new AppProjectWorkFlowActionExDto { Id = 1, ActionType = 200, Name = "Root",
            ActionAttribute = new() { IsWorkflowRootCommand = true, ChildActionList = new() } };
        var ops = WorkflowChangeApplier.ParseOps("""
            [{"op":"add_task","key":"llm","name":"Summarize","actionType":88,
              "llmPrompt":{"promptTemplate":"Summarize [LOOPKEY]","resultFieldId":20,
                "skills":[{"dataSourceId":2100,"skillId":7,"name":"Summarize"}]}}]
            """, out var error);
        Assert.Null(error);
        var preview = WorkflowChangeApplier.Apply(new List<AppProjectWorkFlowActionExDto> { root }, ops);
        Assert.True(preview.Ok, preview.Error);
        var task = preview.Commands.Single(c => c.ActionType == 88);
        var saved = JsonConvert.DeserializeObject<AppActionAttributeDto>(JsonConvert.SerializeObject(task.ActionAttribute));
        Assert.Equal(20, saved!.LlmPrompt.ResultFieldId);
        Assert.Equal(120, saved.LlmPrompt.TimeoutSeconds);
        Assert.Equal(2100, Assert.Single(saved.LlmPrompt.Skills).DataSourceId);
        Assert.Equal(7, Assert.Single(preview.NewTasks.Single().LlmPrompt.Skills).SkillId);
        Assert.Equal(saved.LlmPrompt.PromptTemplate, preview.NewTasks.Single().LlmPrompt.PromptTemplate);
        Assert.DoesNotContain(WorkflowValidator.Validate(preview.Commands), i => i.Severity == "error");
    }

    [Fact]
    public void Missing_configuration_is_rejected_by_plan_and_validator()
    {
        var root = new AppProjectWorkFlowActionExDto { Id = 1, ActionType = 200, Name = "Root",
            ActionAttribute = new() { IsWorkflowRootCommand = true, ChildActionList = new() } };
        var ops = WorkflowChangeApplier.ParseOps("""
            [{"op":"add_task","key":"llm","name":"Summarize","actionType":88}]
            """, out _);
        var preview = WorkflowChangeApplier.Apply(new List<AppProjectWorkFlowActionExDto> { root }, ops);
        Assert.False(preview.Ok);
        Assert.Contains("llmPrompt", preview.Error);
        var task = new AppProjectWorkFlowActionExDto { Id = 2, ActionType = 88, Name = "LLM", ActionAttribute = new() };
        Assert.Contains(WorkflowValidator.Validate(new[] { task }), i => i.Code == "AI_LLM_CONFIG");
        var cfg = Settings(); cfg.ResultFieldId = null; Assert.NotNull(cfg.Validate());
        cfg.ResultFieldId = 20; cfg.TimeoutSeconds = 0; Assert.NotNull(cfg.Validate());
    }

    [Fact]
    public void Editing_options_checks_type_and_keeps_previous_settings_on_invalid_prompt()
    {
        var command = new AppProjectWorkFlowActionExDto { Id = 7, ActionType = 88 };
        var options = JObject.Parse("""
            {"llmPrompt":{"promptTemplate":"Summarize [LOOPKEY]","resultFieldId":20}}
            """);
        Assert.Null(FormConfigCommandDataTransferService.ApplyCommandOptions(command, options));
        options["llmPrompt"]!["promptTemplate"] = "";
        Assert.Contains("prompt", FormConfigCommandDataTransferService.ApplyCommandOptions(command, options));
        Assert.Equal("Summarize [LOOPKEY]", command.ActionAttribute.LlmPrompt.PromptTemplate);
        command.ActionType = 87;
        Assert.Contains("88", FormConfigCommandDataTransferService.ApplyCommandOptions(command, options));
    }
}
