using App.BL.AIAgent.GenericAgent.Plugins;
using Newtonsoft.Json.Linq;

namespace APP.BL.Tests.WorkflowConfig;

public class WorkflowConfigOneTaskDiffHumanTests
{
    [Fact]
    public void Iteration_fields_collapse_to_one_plain_sentence()
    {
        var before = JObject.Parse(@"{
          ""commandId"": 4,
          ""name"": ""Import PLM Material Iteration Loop"",
          ""actionAttribute"": { ""IsBatchCommand"": false }
        }");
        var after = JObject.Parse(@"{
          ""commandId"": 4,
          ""name"": ""Import PLM Material Iteration Loop"",
          ""actionAttribute"": {
            ""IsBatchCommand"": true,
            ""BatchCommandSourceFromType"": 1,
            ""BatchCommandDataSetId"": 2058,
            ""BatchCommandSourceDataSetFieldName"": ""ProductReferenceId"",
            ""IsLogCommandStartEnd"": true,
            ""IsLogErrorDetails"": true,
            ""EmAppValidationResultPreference"": 1
          }
        }");

        var lines = WorkflowConfigPlanPlugin.DiffCommandHuman(before, after);
        Assert.Contains(lines, l => l.StartsWith("Enable Iteration Main Loop", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("DataSet 2058", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("ProductReferenceId", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.StartsWith("IsBatchCommand", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(lines, l => l.StartsWith("BatchCommandDataSetId", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(lines, l => l.Contains("logging", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Peer_key_map_is_one_line()
    {
        var before = JObject.Parse(@"{ ""actionAttribute"": { } }");
        var after = JObject.Parse(@"{ ""actionAttribute"": { ""BatchLoopKeyMapToTransFieldId"": 21 } }");
        var lines = WorkflowConfigPlanPlugin.DiffCommandHuman(before, after);
        Assert.Single(lines);
        Assert.Contains("Map Iteration KEY", lines[0]);
        Assert.Contains("21", lines[0]);
    }

    [Fact]
    public void Humanize_plan_step_strips_json_blobs()
    {
        var raw = "update task settings {\"IsBatchCommand\":true,\"BatchCommandDataSetId\":2058,\"ChildActionList\":[1,2,3]} on Composition";
        var human = WorkflowConfigPlanPlugin.HumanizePlanStepSummary(raw);
        Assert.DoesNotContain("IsBatchCommand", human);
        Assert.Contains("Composition", human);
    }
}
