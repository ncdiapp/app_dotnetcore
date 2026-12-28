using App.BL.AIAgent.GenericAgent;
using App.BL.AIAgent.GenericAgent.WorkflowConfig;
using Newtonsoft.Json.Linq;

namespace APP.BL.Tests.WorkflowConfig;

public class WorkflowBuildApprovalTests
{
    private static AgentPlan ActivePlan() => new()
    {
        TemplateKey = AgentPlanBL.TemplateWorkflowLedConstruction,
        ScaffoldWorkflowTransactionId = 2250,
        CurrentStepIndex = 1,
        Steps = new()
        {
            new() { Title = "Create Automation + placeholder tasks", Kind = "trunk", OwnerSkillKey = AgentPlanBL.WorkflowSkillKey },
            new() { Title = "Configure Iteration and child binding", Kind = "specialist", OwnerSkillKey = AgentPlanBL.WorkflowSkillKey },
            new() { Title = "Done", Kind = "finish" }
        }
    };

    [Fact]
    public void Observed_parent_loop_and_logging_changes_share_the_build_approval()
    {
        var plan = ActivePlan();
        var combined = JObject.Parse("""
            {"iteration":{"enabled":true,"sourceType":"dataset","dataSetId":2059,"keyFieldName":"EntityID"},
             "peerKeyMap":{"commandId":7,"batchLoopKeyMapToFieldId":73},
             "actionAttribute":{"IsLogCommandStartEnd":true,"IsLogErrorDetails":true}}
            """);
        Assert.True(WorkflowBuildApproval.AllowsTask(plan, 2250, false, false, null!, combined));
        Assert.True(WorkflowBuildApproval.AllowsChanges(plan, 2250, new List<WorkflowChangeOp>
        {
            new() { Op = "rename_task", Task = "14", Name = "Iterate PLM Entities" },
            new() { Op = "set_edge", Task = "7", Parent = "14", ContinueOnError = true }
        }));
        var log = new JObject { ["actionAttribute"] = combined["actionAttribute"]!.DeepClone() };
        Assert.True(WorkflowBuildApproval.AllowsTask(plan, 2250, false, true, null!, log));
    }

    [Fact]
    public void Child_invocation_mapping_and_outcome_logging_are_covered_but_its_logic_is_not()
    {
        var options = JObject.Parse("""
            {"batchLoopKeyMapToFieldId":73,"actionAttribute":{"IsLogCommandStartEnd":true,"IsLogErrorDetails":true}}
            """);
        var plan = ActivePlan();
        Assert.True(WorkflowBuildApproval.AllowsTask(plan, 2250, true, true, null!, options));
        Assert.False(WorkflowBuildApproval.AllowsTask(plan, 2250, true, false, null!, options));
        Assert.False(WorkflowBuildApproval.AllowsTask(plan, 2250, true, true, "SELECT 1", options));
        options["actionAttribute"]!["IsLogApiPayload"] = true;
        Assert.False(WorkflowBuildApproval.AllowsTask(plan, 2250, true, true, null!, options));
        options.Remove("actionAttribute");
        options["llmPrompt"] = new JObject { ["promptTemplate"] = "Changed shared logic" };
        Assert.False(WorkflowBuildApproval.AllowsTask(plan, 2250, true, true, null!, options));
    }

    [Theory]
    [InlineData("remove_task")]
    [InlineData("remove_param")]
    [InlineData("detach")]
    [InlineData("detach_external")]
    [InlineData("publish_to_menu")]
    [InlineData("upsert_start_trigger")]
    [InlineData("create_workflow")]
    [InlineData("unknown_operation")]
    public void Separate_decisions_are_not_hidden_in_an_otherwise_routine_package(string operation)
    {
        Assert.False(WorkflowBuildApproval.AllowsChanges(ActivePlan(), 2250, new List<WorkflowChangeOp>
        {
            new() { Op = "rename_task", Task = "14", Name = "Loop" }, new() { Op = operation }
        }));
    }

    [Fact]
    public void Moving_the_same_child_reference_is_routine_but_replacing_its_target_is_a_decision()
    {
        var move = new List<WorkflowChangeOp>
        {
            new() { Op = "detach_external", Transaction = 2249, Task = "7" },
            new() { Op = "attach_external", Transaction = 2249, Task = "7", Parent = "14" }
        };
        Assert.True(WorkflowBuildApproval.AllowsChanges(ActivePlan(), 2250, move));
        move[1].Transaction = 2251;
        Assert.False(WorkflowBuildApproval.AllowsChanges(ActivePlan(), 2250, move));
        move[1].Transaction = 2249;
        move[1].Task = "8";
        Assert.False(WorkflowBuildApproval.AllowsChanges(ActivePlan(), 2250, move));
        move[0] = new() { Op = "detach", Task = "14" };
        move[1] = new() { Op = "attach_task", Task = "14", Parent = "13" };
        Assert.True(WorkflowBuildApproval.AllowsChanges(ActivePlan(), 2250, move));
    }

    [Fact]
    public void Approval_does_not_leak_to_existing_workflows_or_other_specialists_or_completed_plans()
    {
        var plan = ActivePlan();
        Assert.False(WorkflowBuildApproval.Covers(plan, 2249));
        Assert.False(WorkflowBuildApproval.Covers(null!, 2250));
        plan.ScaffoldWorkflowTransactionId = 0;
        Assert.False(WorkflowBuildApproval.Covers(plan, 2250));
        plan.ScaffoldWorkflowTransactionId = 2250;
        plan.CurrentStepIndex = 0;
        Assert.False(WorkflowBuildApproval.Covers(plan, 2250));
        plan.CurrentStepIndex = 1;
        plan.Steps[1].OwnerSkillKey = "app-import-configurator";
        Assert.False(WorkflowBuildApproval.Covers(plan, 2250));
        plan.CurrentStepIndex = 2;
        Assert.False(WorkflowBuildApproval.Covers(plan, 2250));
        plan.CurrentStepIndex = 3;
        Assert.False(WorkflowBuildApproval.Covers(plan, 2250));
    }

    [Fact]
    public void Name_resolution_is_available_before_scaffold_without_enabling_writes_to_children()
    {
        Assert.True(AgentPlanBL.IsScaffoldPhaseToolAllowed("workflow_list_workflows"));
        Assert.True(AgentPlanBL.IsScaffoldPhaseToolAllowed("workflow_get_tasks_hierarchy"));
        Assert.False(AgentPlanBL.IsScaffoldPhaseToolAllowed("workflow_config_one_task"));
        Assert.False(AgentPlanBL.IsScaffoldPhaseToolAllowed("execute_sql"));
    }
}
