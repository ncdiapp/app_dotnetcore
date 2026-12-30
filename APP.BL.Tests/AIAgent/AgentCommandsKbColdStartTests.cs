using App.BL.AIAgent.GenericAgent;
using App.BL.AIAgent.GenericAgent.Plugins;
using APP.Framework;
using APP.Framework.Plugin;
using Newtonsoft.Json.Linq;

namespace APP.BL.Tests.AIAgent;

// AppPaths reads a process-wide environment variable; these tests must run in isolation.
[CollectionDefinition("AgentCommandsKbFiles", DisableParallelization = true)]
public class AgentCommandsKbFilesCollection { }

[Collection("AgentCommandsKbFiles")]
public class AgentCommandsKbColdStartTests : IDisposable
{
    private readonly string? previousRoot = Environment.GetEnvironmentVariable(AppPaths.DataRootEnvironmentVariable);
    private readonly string root = Path.Combine(Path.GetTempPath(), "AppAI-KbTests-" + Guid.NewGuid().ToString("N"));
    private readonly AgentToolContext context = new() { CompanyId = 123, SkillKey = "app-builder", ChatSessionKey = Guid.NewGuid().ToString("N") };

    public AgentCommandsKbColdStartTests() => Environment.SetEnvironmentVariable(AppPaths.DataRootEnvironmentVariable, root);

    [Fact]
    public void Reading_shared_default_source_initializes_company_seeds_without_opening_configurator()
    {
        var starter = GenericAgentFileBL.ResolveStarter("app-configurator", "commands-knowledge.md", context.CompanyId);
        Assert.False(File.Exists(starter));
        var kb = GenericAgentFileBL.ReadDefaultSourceText("app-configurator", "commands-knowledge.md", context.CompanyId);
        Assert.True(AgentCommandsKbSessionStore.IsUsableKbContent(kb.Content));
        Assert.True(File.Exists(starter));
    }

    [Fact]
    public async Task Builder_file_read_loads_shared_kb_on_first_chat_and_deduplicates_later_reads()
    {
        var plugin = new AgentFilePlugin();
        var first = await plugin.Read(context, default, "source/commands-knowledge.md");
        Assert.False(AgentThinkNarrator.IsSoftFailure(first), first);
        Assert.True(AgentCommandsKbSessionStore.IsUsableKbContent(JObject.Parse(first).Value<string>("Content")));
        Assert.True(AgentCommandsKbSessionStore.HasLoaded(context.ChatSessionKey));
        var second = JObject.Parse(await plugin.Read(context, default, "source/commands-knowledge.md"));
        Assert.True(second.Value<bool>("AlreadyLoaded"));
        Assert.Null(second.Value<string>("Content"));
    }

    [Fact]
    public void Auto_load_before_upsert_uses_shared_packaged_seed_on_a_cold_company()
    {
        Assert.False(AgentCommandsKbSessionStore.HasLoaded(context.ChatSessionKey));
        Assert.Null(AgentCommandsKbSessionStore.EnsureLoadedOrError(context));
        Assert.True(AgentCommandsKbSessionStore.HasLoaded(context.ChatSessionKey));
    }

    [Theory]
    [InlineData("")]
    [InlineData("source/missing.txt")]
    [InlineData("source/missing.xlsx")]
    [InlineData("source/invalid.xlsx")]
    [InlineData("source/commands-knowledge.md")]
    public async Task Missing_invalid_and_disabled_files_report_failure_without_marking_kb_loaded(string path)
    {
        GenericAgentFileBL.EnsureRoot(context.ChatSessionKey, context.CompanyId, context.SkillKey);
        GenericAgentFileBL.WriteText(context.ChatSessionKey, "source/invalid.xlsx", "not an Excel file", context.CompanyId);
        GenericAgentFileBL.WriteText(context.ChatSessionKey, "source/commands-knowledge.md", "this file is disabled", context.CompanyId);
        var result = await new AgentFilePlugin().Read(context, default, path);
        Assert.False(JObject.Parse(result).Value<bool?>("ok"), result);
        Assert.True(AgentThinkNarrator.IsSoftFailure(result), result);
        Assert.False(AgentCommandsKbSessionStore.HasLoaded(context.ChatSessionKey));
    }

    public void Dispose()
    {
        AgentCommandsKbSessionStore.Clear(context.ChatSessionKey);
        Environment.SetEnvironmentVariable(AppPaths.DataRootEnvironmentVariable, previousRoot);
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}
