using App.BL.AIAgent.GenericAgent;
using App.BL.AIAgent.GenericAgent.Plugins;
using App.BL.AIAgent.GenericAgent.WorkflowConfig;
using APP.Components.Dto;
using APP.Components.EntityDto;
using Newtonsoft.Json.Linq;

namespace APP.BL.Tests.WorkflowConfig;

public class WorkflowPeerTransactionPlanTests
{
    private const string Request = """
        1. Create a master detail transaction PlmImportQuery_EntityTable, use the talbe PlmImportQuery_EntityTable as root unit.
        2. on transaction PlmImportQuery_EntityTable, Create a command:
        Command name: "Execute one entity data insert query":
        Command is to execute SQL, the sql text is stored on table PlmImportQuery_EntityTable.QueryInsertData column, which should be a transaction field.
        3. Create a workflow. name: "4.5 Execute All Entity Table Insert Query"
        3.1. Create an iteration Task to Loop each row's EntityId on table [PlmImportQuery_EntityTable],
        use a new dataset: select * from PlmImportQuery_EntityTable where QueryInsertData is not null and QueryInsertData <> ''
        3.2. Inside the iteration loop, use EntityId as the loop key and call the external transaction's command.
        """;

    [Fact]
    public void Stored_sql_peer_pattern_does_not_replace_other_master_detail_or_literal_sql_requests()
    {
        Assert.True(WorkflowPeerTransactionPlan.Matches(Request));
        Assert.False(WorkflowPeerTransactionPlan.Matches("Create a master detail transaction on table Products and a Workflow to loop products and call an API command."));
        Assert.False(WorkflowPeerTransactionPlan.Matches("Create a master detail transaction on table Products with command Execute SQL SELECT 1 and a Workflow loop."));
    }

    [Fact]
    public void Peer_command_loop_shell_is_not_rejected_as_a_missing_child_Workflow()
    {
        var plan = WorkflowPeerTransactionPlan.Build(Request);
        var commands = new AppProjectWorkFlowActionExDto[]
        {
            new() { Id = 23, ActionType = 200, ActionAttribute = new() { IsWorkflowRootCommand = true,
                ChildActionList = new() { new() { CommandId = 24, CommandDisplay = "Iteration Task" } } } },
            new() { Id = 24, ActionType = 200, ActionAttribute = new() }
        };
        Assert.False(WorkflowLoopChildContract.Applies(plan));
        Assert.False(AgentPlanBL.LooksLoopCallChildWorkflow(Request));
        Assert.Null(WorkflowLoopChildContract.ScaffoldError(plan, commands, _ => throw new Exception("No child Workflow should be resolved.")));
        Assert.False(AgentPlanBL.LooksLoopCallChildWorkflow("Create a Workflow loop; attach_external the existing transaction's SQL command."));
    }

    [Theory]
    [InlineData("Create a parent Workflow; loop each EntityId and call child Workflow Create One PLM Entity Table.")]
    [InlineData("Create a Workflow loop to call the existing Workflow 2246.")]
    [InlineData("Create a Workflow iteration and attach_external an existing Workflow.")]
    public void Actual_child_Workflow_calls_still_require_a_real_child_reference(string request)
    {
        Assert.True(AgentPlanBL.LooksLoopCallChildWorkflow(request));
    }

    [Fact]
    public async Task Exact_request_keeps_transaction_creation_command_dataset_and_external_invocation_in_the_plan()
    {
        Assert.True(AgentPlanBL.LooksPeerTransactionCommand(Request));
        var plan = await AgentPlanPlannerBL.BuildWorkflowLedPlanAsync(Request, null!, null!, default);
        Assert.Equal(6, plan.Steps.Count);
        Assert.True(AgentPlanBL.IsCurrentStepScaffold(plan));
        Assert.Equal("app-builder", plan.Steps[1].OwnerSkillKey);
        Assert.Equal("Execute one entity data insert query", plan.Steps[2].TaskName);
        Assert.Equal(WorkflowPeerTransactionPlan.CommandKey, plan.Steps[2].TaskKey);
        var normalized = AgentPlanPlannerBL.ValidateAndNormalize(plan, true, out var error);
        Assert.NotNull(normalized);
        Assert.Null(error);
        Assert.Equal(6, normalized.Steps.Count);
        Assert.False(AgentPlanBL.IsScaffoldStep(normalized.Steps[2]));
        normalized.CurrentStepIndex = 1;
        Assert.Equal(AgentPlanRuntimeBL.NextActionKind.HandoffSpecialist, AgentPlanRuntimeBL.ResolveNextAction(normalized).Kind);
        Assert.Contains("exact SELECT", normalized.Steps[3].Detail);
        Assert.Contains("attach_external", normalized.Steps[4].Detail);
    }

    [Fact]
    public void Existing_2253_plan_can_recover_its_omitted_transaction_without_recreating_the_workflow()
    {
        var old = new AgentPlan
        {
            TemplateKey = AgentPlanBL.TemplateWorkflowLedConstruction, ScaffoldWorkflowTransactionId = 2253, CurrentStepIndex = 1,
            Steps = new()
            {
                new() { Title = "Create Automation + placeholder tasks", OwnerSkillKey = AgentPlanBL.WorkflowSkillKey },
                new() { Title = "Configure command on PlmImportQuery_EntityTable", OwnerSkillKey = AgentPlanBL.WorkflowSkillKey },
                new() { Title = "Done", Kind = "finish" }
            }
        };
        var messages = new[] { new JObject { ["role"] = "user", ["content"] = Request } };
        var fixedPlan = WorkflowPeerTransactionPlan.RepairMissingTransactionStep(old, messages);
        Assert.NotNull(fixedPlan);
        Assert.Equal(2253, fixedPlan.ScaffoldWorkflowTransactionId);
        Assert.Equal(1, fixedPlan.CurrentStepIndex);
        Assert.Equal("app-builder", AgentPlanBL.GetCurrentStep(fixedPlan).OwnerSkillKey);
        Assert.Null(WorkflowPeerTransactionPlan.RepairMissingTransactionStep(fixedPlan, messages));
        old.CurrentStepIndex = 2;
        Assert.Null(WorkflowPeerTransactionPlan.RepairMissingTransactionStep(old, messages));
        Assert.Equal(3, old.Steps.Count);
    }

    [Fact]
    public void Composition_only_scaffold_triggers_a_fresh_fill_turn_and_not_a_summary_only_stop()
    {
        var commands = new AppProjectWorkFlowActionExDto[]
        {
            new() { Id = 20, ActionType = 200 }, new() { Id = 21, ActionType = 200 }
        };
        var continuation = JObject.Parse("{workflowOwnedNext:true,agentPlanFinished:false}");
        Assert.True(WorkflowConfigPlanPlugin.ShouldContinueWorkflowAfterScaffold(continuation, commands));
        Assert.False(WorkflowConfigPlanPlugin.ShouldContinueWorkflowAfterScaffold(continuation, commands.Take(1).ToArray()));
        continuation["workflowOwnedNext"] = false;
        Assert.False(WorkflowConfigPlanPlugin.ShouldContinueWorkflowAfterScaffold(continuation, commands));
        continuation["nextAction"] = "HandoffSpecialist";
        Assert.True(WorkflowConfigPlanPlugin.ShouldContinueWorkflowAfterScaffold(continuation, commands));
        continuation["nextAction"] = "EvaluateCurrent";
        Assert.False(WorkflowConfigPlanPlugin.ShouldContinueWorkflowAfterScaffold(continuation, commands));
        continuation["nextSkillKey"] = "app-builder";
        Assert.True(WorkflowConfigPlanPlugin.ShouldContinueWorkflowAfterScaffold(continuation, commands));
        continuation["specialistHandoffProposed"] = true;
        Assert.False(WorkflowConfigPlanPlugin.ShouldContinueWorkflowAfterScaffold(continuation, commands));
    }

    [Fact]
    public void Business_sql_cannot_be_replaced_by_a_Workflow_owned_select_one_task()
    {
        var plan = WorkflowPeerTransactionPlan.Build(Request);
        var ops = new[] { new WorkflowChangeOp { Op = "add_task", Name = "Execute one entity data insert query", ActionType = 42, Sql = "SELECT 1" } };
        Assert.Contains("PEER_COMMAND_OWNER_REQUIRED", WorkflowPeerTransactionPlan.RejectOwnedCommand(plan, ops));
        Assert.Null(WorkflowPeerTransactionPlan.RejectOwnedCommand(plan, new[] { new WorkflowChangeOp { Op = "attach_external", Task = "30", Transaction = 2254 } }));
    }

    [Fact]
    public void Progress_summary_is_continued_but_blockers_user_interaction_and_done_are_respected()
    {
        var plan = WorkflowPeerTransactionPlan.Build(Request);
        plan.ScaffoldWorkflowTransactionId = 2253;
        plan.CurrentStepIndex = 2;
        Assert.True(WorkflowTurnRecovery.ShouldRetry(plan, "The task tree is saved.", false, false, 0, madeProgress: true));
        Assert.False(WorkflowTurnRecovery.ShouldRetry(plan, "Missing a usable key", false, false, 0));
        Assert.False(WorkflowTurnRecovery.ShouldRetry(plan, "Saved", true, false, 0, true));
        Assert.False(WorkflowTurnRecovery.ShouldRetry(plan, "Saved", false, false, WorkflowTurnRecovery.MaxProgressContinuations, true));
        plan.CurrentStepIndex = 5;
        Assert.False(WorkflowTurnRecovery.ShouldRetry(plan, "Done", false, false, 1, true));
        Assert.True(WorkflowTurnRecovery.IsConfigurationWrite("workflow_apply_configuration_plan", "{\"ok\":true,\"applied\":true}"));
        Assert.False(WorkflowTurnRecovery.IsConfigurationWrite("workflow_get_tasks_hierarchy", "{\"ok\":true}"));
        Assert.False(WorkflowTurnRecovery.IsConfigurationWrite("upsert_command", "{\"ok\":true,\"preview\":true}"));
        Assert.False(WorkflowTurnRecovery.IsConfigurationWrite("workflow_apply_configuration_plan", "{\"ok\":false}"));
    }

    [Fact]
    public void Validation_requires_enabled_loop_and_real_external_sql_field_binding()
    {
        var plan = WorkflowPeerTransactionPlan.Build(Request);
        var root = new AppProjectWorkFlowActionExDto { Id = 20, ActionType = 200, ActionAttribute = new()
        {
            IsWorkflowRootCommand = true, ChildActionList = new() { new() { CommandId = 21, CommandDisplay = "Loop" } }
        }};
        var loop = new AppProjectWorkFlowActionExDto { Id = 21, ActionType = 200, ActionAttribute = new() };
        var commands = new[] { root, loop };
        Assert.Contains(WorkflowPeerTransactionPlan.Validate(plan, commands, _ => Array.Empty<AppProjectWorkFlowActionExDto>()), e => e.Code == "PEER_ITERATION_MISSING");
        loop.ActionAttribute.IsBatchCommand = true;
        loop.ActionAttribute.BatchCommandSourceFromType = 1;
        loop.ActionAttribute.BatchCommandDataSetId = 2062;
        loop.ActionAttribute.BatchCommandSourceDataSetFieldName = "EntityId";
        loop.ActionAttribute.ChildActionList = new() { new() { ExternalTransactionId = 2254, CommandId = 30, CommandDisplay = "Execute SQL" } };
        var peer = new AppProjectWorkFlowActionExDto { Id = 30, ActionType = 42, Name = "Execute one entity data insert query", NotificationMessage = "SELECT 1" };
        Assert.Contains(WorkflowPeerTransactionPlan.Validate(plan, commands, _ => new[] { peer }), e => e.Code == "PEER_SQL_COMMAND_MISSING");
        peer.NotificationMessage = "[TF_150_QueryInsertData]";
        Assert.Empty(WorkflowPeerTransactionPlan.Validate(plan, commands, _ => new[] { peer }));
        loop.ActionAttribute.ChildActionList[0].IsSkip = true;
        Assert.NotEmpty(WorkflowPeerTransactionPlan.Validate(plan, commands, _ => new[] { peer }));
    }
}
