using App.BL.AIAgent.GenericAgent.Plugins;
using App.BL.AIAgent.GenericAgent.WorkflowConfig;
using APP.Components.EntityDto;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace APP.BL.Tests.WorkflowConfig;

public class WorkflowExternalEdgeTests
{
    private static List<AppProjectWorkFlowActionExDto> Commands() => new()
    {
        new() { Id = 9, ActionType = 200, Name = "3.1 Create All Entity Tables", ActionAttribute = new()
        {
            IsWorkflowRootCommand = true, ChildActionList = new()
            {
                new() { Sort = 1, ExternalTransactionId = 2247, CommandId = 3,
                    CommandDisplay = "External: 2.2 Create One Entity Table" },
                new() { Sort = 2, CommandId = 3, CommandDisplay = "Local command with same id" }
            }
        } },
        new() { Id = 3, ActionType = 49, Name = "Local Save", ActionAttribute = new() }
    };

    [Fact]
    public void Set_external_edge_updates_only_the_parent_reference_with_matching_workflow_and_command()
    {
        var commands = Commands();
        var ops = WorkflowChangeApplier.ParseOps(
            "[{op:'set_edge',parent:9,transaction:2247,task:3,continueOnError:true}]", out var error);
        Assert.Null(error);
        var result = WorkflowChangeApplier.Apply(commands, ops);
        Assert.True(result.Ok, result.Error);
        var edges = commands[0].ActionAttribute.ChildActionList;
        Assert.True(edges[0].IsGoToNextCommandWithError);
        Assert.Null(edges[1].IsGoToNextCommandWithError);
        Assert.Equal(2, edges.Count);
        Assert.Equal("External: 2.2 Create One Entity Table", edges[0].CommandDisplay);
    }

    [Fact]
    public void Missing_external_reference_is_not_attached_or_replaced_by_a_local_command()
    {
        var commands = Commands();
        var before = JsonConvert.SerializeObject(commands);
        var ops = WorkflowChangeApplier.ParseOps(
            "[{op:'set_edge',parent:9,transaction:9999,task:3,continueOnError:true}]", out _);
        var result = WorkflowChangeApplier.Apply(commands, ops);
        Assert.False(result.Ok);
        Assert.Contains("not attached", result.Error);
        Assert.Equal(before, JsonConvert.SerializeObject(commands));
    }

    [Theory]
    [InlineData("attach_external")]
    [InlineData("set_edge")]
    public void Observed_wrong_failure_option_cannot_silently_drop_the_requested_policy(string operation)
    {
        var ops = WorkflowChangeApplier.ParseOps("[{op:'" + operation
            + "',parent:9,transaction:2247,task:3,isContinueOnError:true}]", out var error);
        Assert.Null(ops);
        Assert.Contains("unsupported option", error);
        Assert.Contains("continueOnError", error);
    }

    [Theory]
    [InlineData("isContinueOnError:true")]
    [InlineData("continueOnError:true")]
    [InlineData("isGoToNextCommandWithError:true")]
    [InlineData("isLogCommandStartEnd:true,isLogErrorDetails:true")]
    [InlineData("actionAttribute:{IsLogCommandStartEnd:true,IsLogErrorDetails:true}")]
    public void Observed_peer_key_map_attempts_report_the_correct_edge_and_logging_tools(string extra)
    {
        var error = WorkflowConfigPlanPlugin.ValidatePeerKeyMapOptions(
            JObject.Parse("{commandId:3,batchLoopKeyMapToFieldId:37," + extra + "}"));
        Assert.NotNull(error);
        Assert.Contains("set_edge", error);
        Assert.Contains("commandId=<child root>", error);
    }

    [Fact]
    public void Actual_peer_key_mapping_is_still_supported() =>
        Assert.Null(WorkflowConfigPlanPlugin.ValidatePeerKeyMapOptions(
            JObject.Parse("{commandId:3,batchLoopKeyMapToFieldId:37}")));
}
