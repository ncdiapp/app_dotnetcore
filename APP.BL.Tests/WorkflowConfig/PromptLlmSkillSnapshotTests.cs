using App.BL.AIAgent.GenericAgent;
using APP.Components.EntityDto;
using Newtonsoft.Json;

namespace APP.BL.Tests.WorkflowConfig;

public class PromptLlmSkillSnapshotTests
{
    private static CommandLlmSkillRefDto Reference(int id = 7) => new() { DataSourceId = 2100, SkillId = id, Name = "Display hint" };
    private static CommandLlmPromptSettingDto Setting(string prompt = "Item [LOOPKEY]: {{Field.10}}") => new()
    { PromptTemplate = prompt, ResultFieldId = 20, Skills = new() { Reference() } };
    private static AppProjectWorkFlowActionDto Command(CommandLlmPromptSettingDto setting) => new()
    { Id = 2, ActionType = 88, ActionAttribute = new() { LlmPrompt = setting } };
    private static AppAISkillDto Skill(string content = "First version") => new()
    { SkillId = 7, Name = "Summarize", Description = "Rules", IsActive = true, SkillContent = content };

    [Fact]
    public async Task Workflow_captures_nested_skills_before_iterations_and_next_run_gets_edits()
    {
        var skill = Skill(); var loads = 0;
        var cfg = Setting(); var captured = new List<PromptLlmCapturedSkill>();
        var root = new AppProjectWorkFlowActionDto { Id = 1, ActionType = 200,
            WorkflowChildTreeNodes = new() { Command(cfg) } };
        using (PromptLlmExecutionBL.BeginWorkflowRun(new[] { root }, (_, _) => { loads++; return skill; }, captured.Add))
        {
            Assert.Equal(1, loads);
            skill.SkillContent = "Edited during run"; skill.Name = "Renamed"; skill.IsActive = false;
            for (var i = 0; i < 3; i++)
            {
                await PromptLlmExecutionBL.ExecuteCoreAsync(cfg, new Dictionary<int, object> { [10] = "Value " + i },
                    i.ToString(), 1, null!, (prompt, _) =>
                    {
                        Assert.Contains("Name: Summarize", prompt);
                        Assert.Contains("First version", prompt);
                        Assert.Contains($"Item {i}: Value {i}", prompt);
                        Assert.DoesNotContain("Edited during run", prompt);
                        return Task.FromResult("reply");
                    }, loadSkill: (_, _) => throw new Exception("Run must reuse captured skills"));
            }
        }
        var original = Assert.Single(captured);
        Assert.Equal(64, original.ContentHash.Length);
        skill.IsActive = true;
        using (PromptLlmExecutionBL.BeginWorkflowRun(new[] { root }, (_, _) => { loads++; return skill; }, captured.Add)) { }
        Assert.Equal(2, loads);
        Assert.NotEqual(original.ContentHash, captured[1].ContentHash);
        Assert.Equal("Renamed", captured[1].Name);
        var result = await PromptLlmExecutionBL.ExecuteCoreAsync(Setting("hello"), new Dictionary<int, object>(), null!, 1,
            null!, (prompt, _) => { Assert.Contains("Edited during run", prompt); return Task.FromResult("reply"); },
            loadSkill: (_, _) => skill);
        Assert.Equal("reply", result);
    }

    [Fact]
    public async Task Concurrent_and_nested_runs_keep_their_own_skill_snapshots()
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        async Task Run(string version)
        {
            using var scope = PromptLlmExecutionBL.BeginWorkflowRun(new[] { Command(Setting("hello")) }, (_, _) => Skill(version));
            if (Interlocked.Increment(ref count) == 2) ready.SetResult();
            await ready.Task;
            using (PromptLlmExecutionBL.BeginWorkflowRun(new[] { Command(Setting("hello")) }, (_, _) => Skill("nested")))
            {
                await Invoke("nested");
            }
            await Invoke(version);
        }
        async Task Invoke(string version) => await PromptLlmExecutionBL.ExecuteCoreAsync(Setting("hello"),
            new Dictionary<int, object>(), null!, 1, null!, (prompt, _) =>
            { Assert.Contains("Content:\n" + version, prompt); return Task.FromResult("reply"); });
        await Task.WhenAll(Run("tenant A"), Run("tenant B")).WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void Preview_and_runtime_share_assembly_and_explicit_tokens_avoid_duplicate_selected_skill()
    {
        var cfg = Setting("Before {{Skill.2100.7}} after {{Field.10}}");
        cfg.Skills.Add(Reference()); cfg.ResultFieldId = null;
        var snapshot = new PromptLlmSkillSnapshot((_, _) => Skill("Keep {{Field.99}} literal"));
        var preview = PromptLlmExecutionBL.ResolvePrompt(cfg, new Dictionary<int, object> { [10] = "sample" }, null!, 1, null!, snapshot);
        Assert.StartsWith("Before Use this skill:", preview.Prompt);
        Assert.EndsWith("after sample", preview.Prompt);
        Assert.Contains("{{Field.99}}", preview.Prompt);
        Assert.Single(preview.Skills);
        var serialized = JsonConvert.SerializeObject(preview);
        Assert.DoesNotContain("\"Text\"", serialized);
        Assert.Contains("ContentHash", serialized);
        Assert.Null(cfg.ValidatePrompt());
        Assert.NotNull(cfg.Validate());
    }

    [Fact]
    public async Task Failed_capture_does_not_replace_an_enclosing_run_and_new_references_are_refused()
    {
        using var scope = PromptLlmExecutionBL.BeginWorkflowRun(new[] { Command(Setting("hello")) }, (_, _) => Skill("outer"));
        Assert.Throws<InvalidOperationException>(() => PromptLlmExecutionBL.BeginWorkflowRun(
            new[] { Command(Setting("hello")) }, (_, _) => null!));
        await PromptLlmExecutionBL.ExecuteCoreAsync(Setting("hello"), new Dictionary<int, object>(), null!, 1, null!,
            (prompt, _) => { Assert.Contains("outer", prompt); return Task.FromResult("reply"); });
        var changed = Setting("{{Skill.2100.8}}");
        await Assert.ThrowsAsync<InvalidOperationException>(() => PromptLlmExecutionBL.ExecuteCoreAsync(changed,
            new Dictionary<int, object>(), null!, 1, null!, (_, _) => throw new Exception("Must not call LLM")));
    }

    [Fact]
    public void Invalid_selected_references_are_configuration_errors()
    {
        var cfg = Setting(); cfg.Skills.Add(new() { DataSourceId = 0, SkillId = 7 });
        Assert.Contains("data source", cfg.Validate());
    }

    [Fact]
    public void Explicitly_skipped_subtrees_do_not_load_skills()
    {
        var root = new AppProjectWorkFlowActionDto { ActionType = 200,
            ActionAttribute = new() { ChildActionList = new() { new() { CommandId = 2, IsSkip = true } } },
            WorkflowChildTreeNodes = new() { Command(Setting("hello")) } };
        using var scope = PromptLlmExecutionBL.BeginWorkflowRun(new[] { root }, (_, _) => throw new Exception("Skipped skill must not load"));
    }
}
