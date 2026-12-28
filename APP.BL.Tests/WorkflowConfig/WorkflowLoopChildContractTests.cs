using App.BL;
using App.BL.AIAgent.GenericAgent;
using App.BL.AIAgent.GenericAgent.Plugins;
using App.BL.AIAgent.GenericAgent.WorkflowConfig;
using APP.Components.EntityDto;
using APP.Framework.Validation;
using Newtonsoft.Json.Linq;

namespace APP.BL.Tests.WorkflowConfig;

public class WorkflowLoopChildContractTests
{
    private static AgentPlan Plan() => new()
    {
        TemplateKey = "workflow_led_construction", Title = "Create parent Workflow with Iteration",
        Summary = "Loop each table row and call existing child Workflow",
        Steps = new() { new() { Title = "Attach child Workflow #2246", Detail = "attach_external to its root" } }
    };

    private static (List<AppProjectWorkFlowActionExDto> Parent, List<AppProjectWorkFlowActionExDto> Child) Example()
    {
        var root = new AppProjectWorkFlowActionExDto
        {
            Id = 13, ActionType = 200, ActionAttribute = new()
            {
                IsWorkflowRootCommand = true, ChildActionList = new()
                {
                    new() { CommandId = 14, CommandDisplay = "Loop Each EntityId" }
                }
            }
        };
        var loop = new AppProjectWorkFlowActionExDto
        {
            Id = 14, ActionType = 200, ActionAttribute = new()
            {
                IsBatchCommand = true, BatchCommandSourceFromType = 1, BatchCommandDataSetId = 83,
                BatchCommandSourceDataSetFieldName = "EntityId", IsLogCommandStartEnd = true, IsLogErrorDetails = true,
                ChildActionList = new()
                {
                    new() { ExternalTransactionId = 2246, CommandId = 99, CommandDisplay = "External: Create One PLM Entity Table",
                        IsGoToNextCommandWithError = true }
                }
            }
        };
        var child = new AppProjectWorkFlowActionExDto
        {
            Id = 99, CommandTransactionId = 2246, ActionType = 200, ActionAttribute = new()
            {
                IsWorkflowRootCommand = true, BatchLoopKeyMapToTransFieldId = 73,
                IsLogCommandStartEnd = true, IsLogErrorDetails = true, ChildActionList = new()
            }
        };
        return (new() { root, loop }, new() { child });
    }

    [Fact]
    public void Observed_empty_child_composition_cannot_complete_scaffold()
    {
        var (parent, child) = Example();
        parent[1].ActionAttribute.IsBatchCommand = false;
        parent[1].ActionAttribute.ChildActionList = new() { new() { CommandId = 15, CommandDisplay = "Call Child Workflow 2246" } };
        parent.Add(new() { Id = 15, ActionType = 200, Name = "Call Child Workflow 2246", ActionAttribute = new() });
        Assert.True(WorkflowLoopChildContract.Applies(Plan()));
        Assert.Contains("CHILD_WORKFLOW_REFERENCE_MISSING", WorkflowLoopChildContract.ScaffoldError(Plan(), parent, _ => child));
        Assert.NotEmpty(WorkflowLoopChildContract.Verify(parent, 2246, 73, "EntityId", true, _ => child));
    }

    [Fact]
    public void Initial_root_only_shell_is_allowed_without_advancing_as_completed()
    {
        var (parent, _) = Example();
        parent[0].ActionAttribute.ChildActionList.Clear();
        Assert.Null(WorkflowLoopChildContract.ScaffoldError(Plan(), parent.Take(1).ToList(), _ => null!));
    }

    [Fact]
    public void Real_reference_uses_distinct_workflow_and_root_command_ids()
    {
        var (parent, child) = Example();
        Assert.Null(WorkflowLoopChildContract.ScaffoldError(Plan(), parent, id => id == 2246 ? child : null!));
        Assert.Empty(WorkflowLoopChildContract.Verify(parent, 2246, 73, "EntityId", true, _ => child));
    }

    [Fact]
    public void Missing_child_cannot_be_replaced_with_another_workflow()
    {
        var (parent, child) = Example();
        parent[1].ActionAttribute.ChildActionList[0].ExternalTransactionId = 2249;
        Assert.NotNull(WorkflowLoopChildContract.ScaffoldError(Plan(), parent, _ => child));
        Assert.NotNull(WorkflowLoopChildContract.ScaffoldError(Plan(), parent, _ => null!));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Skipped_or_unreachable_child_does_not_count_as_a_real_call(bool skipped)
    {
        var (parent, child) = Example();
        if (skipped) parent[1].ActionAttribute.ChildActionList[0].IsSkip = true;
        else parent[0].ActionAttribute.ChildActionList.Clear();
        Assert.NotNull(WorkflowLoopChildContract.ScaffoldError(Plan(), parent, _ => child));
        Assert.NotEmpty(WorkflowLoopChildContract.Verify(parent, 2246, 73, "EntityId", true, _ => child));
    }

    [Fact]
    public void Loop_off_wrong_key_wrong_mapping_and_skip_policy_are_reported()
    {
        var (parent, child) = Example();
        parent[1].ActionAttribute.IsBatchCommand = false;
        Assert.Contains(WorkflowLoopChildContract.Verify(parent, 2246, 73, "EntityId", true, _ => child), e => e.Contains("No reachable enabled"));
        parent[1].ActionAttribute.IsBatchCommand = true;
        child[0].ActionAttribute.BatchLoopKeyMapToTransFieldId = null;
        parent[1].ActionAttribute.ChildActionList[0].IsGoToNextCommandWithError = false;
        var errors = WorkflowLoopChildContract.Verify(parent, 2246, 73, "EntityId", true, _ => child);
        Assert.Contains(errors, e => e.Contains("expected child input field"));
        Assert.Contains(errors, e => e.Contains("continue on error"));
        Assert.NotEmpty(WorkflowLoopChildContract.Verify(parent, 2246, 73, "OtherColumn", true, _ => child));
    }

    [Fact]
    public void Logging_disabled_or_child_suppressing_errors_cannot_be_verified()
    {
        var (parent, child) = Example();
        parent[1].ActionAttribute.IsLogErrorDetails = false;
        child[0].ActionAttribute.ChildActionList.Add(new() { CommandId = 100, IsGoToNextCommandWithError = true });
        var errors = WorkflowLoopChildContract.Verify(parent, 2246, 73, "EntityId", true, _ => child);
        Assert.Contains(errors, e => e.Contains("logging"));
        Assert.Contains(errors, e => e.Contains("hidden"));
    }

    [Fact]
    public void External_hierarchy_read_keeps_write_scope_bound_to_parent()
    {
        Assert.True(WorkflowConfigPlugin.IsWorkflowReadOrWriteInScope(2250, 2246, allowExternalRead: true));
        Assert.False(WorkflowConfigPlugin.IsWorkflowReadOrWriteInScope(2250, 2246, allowExternalRead: false));
        Assert.True(WorkflowConfigPlugin.IsWorkflowReadOrWriteInScope(2250, 2250, allowExternalRead: false));
    }

    [Fact]
    public void Attached_child_root_accepts_input_mapping_and_logging_but_preserves_structure()
    {
        var (_, child) = Example();
        child[0].ActionAttribute.BatchLoopKeyMapToTransFieldId = null;
        child[0].ActionAttribute.ChildActionList.Add(new() { CommandId = 100, CommandDisplay = "Create Table" });
        var options = JObject.Parse("{batchLoopKeyMapToFieldId:73,actionAttribute:{IsLogCommandStartEnd:true,IsLogErrorDetails:true}}");
        Assert.Null(WorkflowConfigPlanPlugin.ValidateRootDetailOptions(child[0], true, null!, options));
        Assert.Null(FormConfigCommandDataTransferService.ApplyCommandOptions(child[0], options));
        Assert.Equal(73, child[0].ActionAttribute.BatchLoopKeyMapToTransFieldId);
        Assert.True(child[0].ActionAttribute.IsWorkflowRootCommand);
        Assert.Equal(100, Assert.Single(child[0].ActionAttribute.ChildActionList).CommandId);
        Assert.NotNull(WorkflowConfigPlanPlugin.ValidateRootDetailOptions(child[0], true, "SELECT 1", options));
        Assert.NotNull(WorkflowConfigPlanPlugin.ValidateRootDetailOptions(child[0], true, null!,
            JObject.Parse("{actionAttribute:{IsWorkflowRootCommand:false}}")));
        Assert.NotNull(WorkflowConfigPlanPlugin.ValidateRootDetailOptions(child[0], true, null!,
            JObject.Parse("{actionAttribute:{ChildActionList:[]}}")));
    }

    [Fact]
    public void Parent_root_can_enable_iteration_without_losing_external_children()
    {
        var (parent, _) = Example();
        var options = JObject.Parse("{iteration:{enabled:true,sourceType:'dataset',dataSetId:83,keyFieldName:'EntityId'}}");
        Assert.Null(WorkflowConfigPlanPlugin.ValidateRootDetailOptions(parent[0], false, null!, options));
        Assert.Null(WorkflowIterationOptions.Apply(parent[0], options));
        Assert.True(parent[0].ActionAttribute.IsBatchCommand);
        Assert.True(parent[0].ActionAttribute.IsWorkflowRootCommand);
        Assert.Equal(14, Assert.Single(parent[0].ActionAttribute.ChildActionList).CommandId);
        Assert.NotNull(WorkflowConfigPlanPlugin.ValidateRootDetailOptions(parent[0], false, null!,
            JObject.Parse("{llmPrompt:{promptTemplate:'Replace root'}}")));
    }

    [Fact]
    public void Real_child_scaffold_queues_fill_but_finished_or_specialist_plan_does_not()
    {
        var (parent, _) = Example();
        Assert.True(WorkflowConfigPlanPlugin.ShouldContinueWorkflowAfterScaffold(JObject.Parse("{workflowOwnedNext:true}"), parent));
        Assert.False(WorkflowConfigPlanPlugin.ShouldContinueWorkflowAfterScaffold(JObject.Parse("{workflowOwnedNext:true,agentPlanFinished:true}"), parent));
        Assert.False(WorkflowConfigPlanPlugin.ShouldContinueWorkflowAfterScaffold(JObject.Parse("{specialistHandoffProposed:true}"), parent));
    }

    [Fact]
    public void Outcomes_keep_entity_key_and_real_failure_status_for_each_row()
    {
        var logs = new List<(string Status, string Message)>();
        var failed = new ValidationResult();
        failed.Items.Add(new ValidationItem(typeof(object), "SQL_ERROR", ValidationItemType.Error, "CREATE TABLE failed")
        { IsChildCommandValidationItem = true });
        WorkflowIterationOutcome.Record("EntityId", "4", new(), (s, m) => logs.Add((s, m)));
        WorkflowIterationOutcome.Record("EntityId", "5", failed, (s, m) => logs.Add((s, m)));
        WorkflowIterationOutcome.Record("EntityId", "6", new(), (s, m) => logs.Add((s, m)));
        Assert.Equal(new[] { "Message", "Error", "Message" }, logs.Select(l => l.Status));
        Assert.Contains("EntityId=4; Result=Succeeded", logs[0].Message);
        Assert.Contains("EntityId=5; Result=Failed", logs[1].Message);
        Assert.Contains("EntityId=6; Result=Succeeded", logs[2].Message);
        WorkflowIterationOutcome.Record("EntityId", "7", null!, (s, m) => logs.Add((s, m)));
        Assert.Equal("Error", logs[3].Status);
    }
}
