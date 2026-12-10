using System.Collections.Generic;
using App.BL.AIAgent.GenericAgent;
using Newtonsoft.Json.Linq;

namespace APP.BL.Tests.AIAgent;

public class StampChatOpenedFromCallerTests
{
    [Fact]
    public void TryFindCallerInMessages_reads_openedFromEditor_stamp()
    {
        var messages = new List<JObject>
        {
            new JObject
            {
                ["role"] = "user",
                ["content"] = "Opened from Workflow via editor UI.",
                ["sourceAgent"] = "app-workflow-configurator",
                ["sourceSessionKey"] = "workflow-config:1:9:default",
                ["openedFromEditor"] = true
            }
        };

        Assert.True(SpecialistHandoffPlugin.TryFindCallerInMessages(
            messages, out var skill, out var session, out var raw));
        Assert.Equal("app-workflow-configurator", skill);
        Assert.Equal("workflow-config:1:9:default", session);
        Assert.Equal("app-workflow-configurator", raw);
    }

    [Fact]
    public void TryFindCallerInMessages_skips_branchReturn_stamps()
    {
        var messages = new List<JObject>
        {
            new JObject
            {
                ["role"] = "user",
                ["content"] = "Returned from Import Setting",
                ["sourceAgent"] = "app-import-configurator",
                ["sourceSessionKey"] = "import-config:1:import:api:5",
                ["branchReturn"] = true
            },
            new JObject
            {
                ["role"] = "user",
                ["content"] = "Opened from Workflow",
                ["sourceAgent"] = "app-workflow-configurator",
                ["sourceSessionKey"] = "workflow-config:1:9:default",
                ["openedFromEditor"] = true
            }
        };

        Assert.True(SpecialistHandoffPlugin.TryFindCallerInMessages(
            messages, out var skill, out var session, out _));
        Assert.Equal("app-workflow-configurator", skill);
        Assert.Equal("workflow-config:1:9:default", session);
    }

    [Fact]
    public void TryFindCallerInMessages_empty_when_no_sourceSessionKey()
    {
        var messages = new List<JObject>
        {
            new JObject { ["role"] = "assistant", ["content"] = "Hello" }
        };
        Assert.False(SpecialistHandoffPlugin.TryFindCallerInMessages(
            messages, out _, out _, out _));
    }

    [Fact]
    public void StampChatOpenedFromCaller_rejects_empty_args()
    {
        Assert.False(SpecialistHandoffPlugin.StampChatOpenedFromCaller(
            "", "app-import-configurator", 1, 1, "caller", "app-workflow-configurator"));
        Assert.False(SpecialistHandoffPlugin.StampChatOpenedFromCaller(
            "import-config:1:x", "", 1, 1, "caller", "app-workflow-configurator"));
        Assert.False(SpecialistHandoffPlugin.StampChatOpenedFromCaller(
            "import-config:1:x", "app-import-configurator", 1, 1, "", "app-workflow-configurator"));
        Assert.False(SpecialistHandoffPlugin.StampImportChatOpenedFromCaller(
            "import-config:1:x", 0, 1, "caller", "app-workflow-configurator"));
    }

    [Fact]
    public void NormalizeCallerSkillKey_maps_universal()
    {
        Assert.Equal(
            GeneralAgentConstants.SkillKey,
            SpecialistHandoffPlugin.NormalizeCallerSkillKey("UniversalAgent"));
        Assert.Equal(
            "app-workflow-configurator",
            SpecialistHandoffPlugin.NormalizeCallerSkillKey("app-workflow-configurator"));
    }
}
