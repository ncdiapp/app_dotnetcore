using App.BL.AIAgent.GenericAgent;
using APP.Components.EntityDto;

namespace APP.BL.Tests.AIAgent;

public class AgentPlanSyncPointerTests
{
    [Fact]
    public void Sync_scaffold_applied_advances_past_scaffold()
    {
        var plan = AgentPlanBL.BuildWorkflowApiListLoopDetailPlan(includeForms: false);
        Assert.True(AgentPlanBL.IsCurrentStepScaffold(plan));

        var ok = AgentPlanBL.TrySyncPlanPointer(
            plan,
            AgentPlanBL.PlanSyncReason.ScaffoldApplied,
            null,
            out var updated);

        Assert.True(ok);
        Assert.False(AgentPlanBL.IsCurrentStepScaffold(updated));
        Assert.True(updated.CurrentStepIndex > plan.CurrentStepIndex);
    }

    [Fact]
    public void Sync_scaffold_noop_when_already_past_scaffold()
    {
        var plan = AgentPlanBL.BuildWorkflowApiListLoopDetailPlan(includeForms: false);
        plan.CurrentStepIndex = 1;

        var ok = AgentPlanBL.TrySyncPlanPointer(
            plan,
            AgentPlanBL.PlanSyncReason.ScaffoldApplied,
            null,
            out _);

        Assert.False(ok);
    }

    [Fact]
    public void Sync_model_advance_clamps_to_plus_one_without_jump_flag()
    {
        var plan = AgentPlanBL.BuildWorkflowApiListLoopDetailPlan(includeForms: false);
        plan.CurrentStepIndex = 1;

        var ok = AgentPlanBL.TrySyncPlanPointer(
            plan,
            AgentPlanBL.PlanSyncReason.ModelAdvance,
            new AgentPlanBL.PlanSyncEvidence { ToStepIndex = 4, AllowMultiStepJump = false },
            out var updated);

        Assert.True(ok);
        Assert.Equal(2, updated.CurrentStepIndex);
    }

    [Fact]
    public void Sync_model_advance_allows_multi_jump_with_flag()
    {
        var plan = AgentPlanBL.BuildWorkflowApiListLoopDetailPlan(includeForms: false);
        plan.CurrentStepIndex = 1;

        var ok = AgentPlanBL.TrySyncPlanPointer(
            plan,
            AgentPlanBL.PlanSyncReason.ModelAdvance,
            new AgentPlanBL.PlanSyncEvidence { ToStepIndex = 4, AllowMultiStepJump = true },
            out var updated);

        Assert.True(ok);
        Assert.Equal(4, updated.CurrentStepIndex);
    }

    [Fact]
    public void Sync_clamp_premature_done_pulls_back_when_bind_needed()
    {
        var plan = AgentPlanBL.BuildWorkflowApiListLoopDetailPlan(includeForms: false);
        plan.CurrentStepIndex = plan.Steps.Count; // Done

        var ok = AgentPlanBL.TrySyncPlanPointer(
            plan,
            AgentPlanBL.PlanSyncReason.ClampPrematureDone,
            new AgentPlanBL.PlanSyncEvidence { BindStillNeeded = true },
            out var updated);

        Assert.True(ok);
        Assert.False(AgentPlanBL.IsPlanCompleteOrFinish(updated));
    }

    [Fact]
    public void Fill_phase_blocks_leaf_tools_when_current_is_specialist()
    {
        var plan = AgentPlanBL.BuildWorkflowApiListLoopDetailPlan(includeForms: true);
        var formsIdx = plan.Steps.FindIndex(s =>
            string.Equals(s.OwnerSkillKey, "app-builder", StringComparison.OrdinalIgnoreCase));
        Assert.True(formsIdx >= 0);
        plan.CurrentStepIndex = formsIdx;

        Assert.True(AgentPlanBL.IsFillPhaseToolAllowed("propose_specialist_handoff", plan));
        Assert.True(AgentPlanBL.IsFillPhaseToolAllowed("agent_plan_advance", plan));
        Assert.False(AgentPlanBL.IsFillPhaseToolAllowed("workflow_config_one_task", plan));
        Assert.False(AgentPlanBL.IsFillPhaseToolAllowed("form_cfg_list", plan));
    }

    [Fact]
    public void Fill_phase_allows_workflow_tools_when_current_is_trunk()
    {
        var plan = AgentPlanBL.BuildWorkflowApiListLoopDetailPlan(includeForms: false);
        plan.CurrentStepIndex = 1; // past scaffold, workflow-owned fill

        Assert.True(AgentPlanBL.IsFillPhaseToolAllowed("workflow_plan_configuration", plan));
        Assert.True(AgentPlanBL.IsFillPhaseToolAllowed("api_cfg_list_apis", plan));
        Assert.True(AgentPlanBL.IsFillPhaseToolAllowed("agent_plan_advance", plan));
        Assert.False(AgentPlanBL.IsFillPhaseToolAllowed("approve_agent_plan", plan));
    }

    [Fact]
    public void Resolve_next_action_handoff_when_specialist_current()
    {
        var plan = AgentPlanBL.BuildWorkflowApiListLoopDetailPlan(includeForms: true);
        var formsIdx = plan.Steps.FindIndex(s =>
            string.Equals(s.OwnerSkillKey, "app-builder", StringComparison.OrdinalIgnoreCase));
        plan.CurrentStepIndex = formsIdx;

        var next = AgentPlanRuntimeBL.ResolveNextAction(plan);
        Assert.Equal(AgentPlanRuntimeBL.NextActionKind.HandoffSpecialist, next.Kind);
        Assert.Equal("app-builder", next.SkillKey);
    }
}
