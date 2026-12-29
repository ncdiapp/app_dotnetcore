using App.BL.AIAgent.GenericAgent;
using APP.Framework.Plugin;
using Microsoft.SemanticKernel;
using Newtonsoft.Json.Linq;

namespace APP.BL.Tests.AIAgent;

public class WorkflowCapabilityRoutingTests
{
    private static AgentPlan PeerPlan() => new()
    {
        TemplateKey = AgentPlanBL.TemplateWorkflowLedConstruction, FromPlanner = true,
        ScaffoldWorkflowTransactionId = 2255, CurrentStepIndex = 1,
        Steps = new()
        {
            new() { Title = "Create Automation + placeholder tasks", Kind = "trunk", OwnerSkillKey = AgentPlanBL.WorkflowSkillKey },
            new() { Title = "Create the requested Master-Detail transaction", Kind = "specialist", OwnerSkillKey = "app-builder" },
            new() { Title = "Configure the peer command", Kind = "trunk", OwnerSkillKey = AgentPlanBL.WorkflowSkillKey },
            new() { Title = "Done", Kind = "finish" }
        }
    };

    [Fact]
    public void Planned_branch_is_not_a_missing_capability_exception_and_cannot_open_an_unrelated_branch()
    {
        var plan = PeerPlan();
        Assert.True(AgentPlanBL.IsWorkflowTrunkPlan(plan));
        Assert.True(AgentCapabilityRoutingBL.IsPlannedWorkflowHandoff(plan, "APP-BUILDER"));
        Assert.False(AgentCapabilityRoutingBL.IsPlannedWorkflowHandoff(plan, "app-search-view-config"));
        plan.CurrentStepIndex = 0;
        Assert.False(AgentCapabilityRoutingBL.IsPlannedWorkflowHandoff(plan, "app-builder"));
        plan.CurrentStepIndex = 2;
        Assert.False(AgentCapabilityRoutingBL.IsPlannedWorkflowHandoff(plan, "app-builder"));
        plan.CurrentStepIndex = 3;
        Assert.False(AgentCapabilityRoutingBL.IsPlannedWorkflowHandoff(plan, "app-builder"));
    }

    [Fact]
    public void Mcp_inventory_obeys_the_same_plan_phase_as_registered_tools()
    {
        var plugin = KernelPluginFactory.CreateFromFunctions("mcp", new[]
        {
            KernelFunctionFactory.CreateFromMethod(() => "", "create_hierarchy_from_tables"),
            KernelFunctionFactory.CreateFromMethod(() => "", "workflow_get_tasks_hierarchy"),
            KernelFunctionFactory.CreateFromMethod(() => "", "upsert_command"),
            KernelFunctionFactory.CreateFromMethod(() => "", "upsert_data_transfer"),
            KernelFunctionFactory.CreateFromMethod(() => "", "get_data_transfers"),
            KernelFunctionFactory.CreateFromMethod(() => "", "get_data_transfer_detail"),
            KernelFunctionFactory.CreateFromMethod(() => "", "propose_specialist_handoff")
        });
        var plan = PeerPlan();
        var branchTools = AgentCapabilityRoutingBL.FilterPluginForWorkflowPhase(plugin, plan, false).Select(f => f.Name).ToArray();
        Assert.Equal(new[] { "propose_specialist_handoff" }, branchTools);
        Assert.Null(AgentCapabilityRoutingBL.ValidateMissingCapability("create_hierarchy_from_tables", branchTools,
            new[] { "create_hierarchy_from_tables" }));
        plan.CurrentStepIndex = 2;
        var trunkTools = AgentCapabilityRoutingBL.FilterPluginForWorkflowPhase(plugin, plan, false).Select(f => f.Name).ToArray();
        Assert.DoesNotContain("create_hierarchy_from_tables", trunkTools);
        Assert.Contains("workflow_get_tasks_hierarchy", trunkTools);
        Assert.Contains("upsert_command", trunkTools);
        Assert.Contains("upsert_data_transfer", trunkTools);
        Assert.Contains("get_data_transfers", trunkTools);
        Assert.Contains("get_data_transfer_detail", trunkTools);
        var shellTools = AgentCapabilityRoutingBL.FilterPluginForWorkflowPhase(plugin, plan, true).Select(f => f.Name).ToArray();
        Assert.DoesNotContain("create_hierarchy_from_tables", shellTools);
        Assert.DoesNotContain("propose_specialist_handoff", shellTools);
        Assert.DoesNotContain("upsert_data_transfer", shellTools);
        Assert.Contains("workflow_get_tasks_hierarchy", shellTools);
        Assert.Same(plugin, AgentCapabilityRoutingBL.FilterPluginForWorkflowPhase(plugin, null!, false));
    }

    [Fact]
    public void Workflow_fills_integration_locally_but_keeps_forms_handoff()
    {
        var plan = AgentPlanBL.BuildWorkflowInternalLiveImportPlan(includeForms: true);
        plan.CurrentStepIndex = 1;
        Assert.Equal(AgentPlanRuntimeBL.NextActionKind.ContinueInPlace, AgentPlanRuntimeBL.ResolveNextAction(plan).Kind);
        foreach (string tool in new[] { "api_cfg_get_provider", "api_cfg_upsert_provider", "api_cfg_upsert_api", "api_cfg_capture_sample", "import_cfg_ensure_tables" })
            Assert.True(AgentPlanBL.IsFillPhaseToolAllowed(tool, plan), tool);
        Assert.False(AgentPlanBL.IsFillPhaseToolAllowed("api_cfg_upsert_provider", new AgentPlan
        {
            Steps = plan.Steps, CurrentStepIndex = 0
        }));
        plan.CurrentStepIndex = 2;
        Assert.False(AgentPlanBL.IsCurrentStepScaffold(plan));
        Assert.True(AgentPlanBL.IsFillPhaseToolAllowed("workflow_config_one_task", plan));
        plan.CurrentStepIndex = 3;
        var next = AgentPlanRuntimeBL.ResolveNextAction(plan);
        Assert.Equal(AgentPlanRuntimeBL.NextActionKind.HandoffSpecialist, next.Kind);
        Assert.False(AgentPlanBL.IsFillPhaseToolAllowed("api_cfg_upsert_api", plan));
        Assert.True(AgentPlanBL.IsFillPhaseToolAllowed("propose_specialist_handoff", plan));
    }

    [Fact]
    public void Legacy_plan_normalization_preserves_progress_evidence_and_other_specialists()
    {
        var plan = AgentPlanBL.BuildWorkflowInternalLiveImportPlan(includeForms: true);
        plan.CurrentStepIndex = 1;
        plan.CurrentSubStepIndex = 2;
        var step = plan.Steps[1];
        step.OwnerSkillKey = AgentPlanBL.ImportSkillKey;
        step.Kind = "specialist";
        step.TaskKey = "import_entities";
        string evidence = step.DoneWhen;
        Assert.True(AgentCapabilityRoutingBL.NormalizeWorkflowIntegrationSteps(plan));
        Assert.False(AgentCapabilityRoutingBL.NormalizeWorkflowIntegrationSteps(plan));
        Assert.Equal(1, plan.CurrentStepIndex);
        Assert.Equal(2, plan.CurrentSubStepIndex);
        Assert.Equal(evidence, step.DoneWhen);
        Assert.Equal("import_entities", step.TaskKey);
        Assert.Equal(AgentPlanBL.WorkflowSkillKey, step.OwnerSkillKey);
        Assert.Equal("app-builder", plan.Steps[3].OwnerSkillKey);
        var standalone = new AgentPlan { Steps = new() { new AgentPlanStep { OwnerSkillKey = AgentPlanBL.ImportSkillKey } } };
        Assert.False(AgentCapabilityRoutingBL.NormalizeWorkflowIntegrationSteps(standalone));
        Assert.Equal(AgentPlanBL.ImportSkillKey, standalone.Steps[0].OwnerSkillKey);
    }

    [Fact]
    public async Task Missing_library_cannot_remove_interactive_recovery_and_registration_is_idempotent()
    {
        var kernel = Kernel.CreateBuilder().Build();
        var context = new AgentToolContext { SkillKey = AgentPlanBL.ImportSkillKey };
        Assert.True(AgentCapabilityRoutingBL.EnsureInteractiveHandoffTool(kernel, context, scaffoldOnly: false));
        Assert.False(AgentCapabilityRoutingBL.EnsureInteractiveHandoffTool(kernel, context, scaffoldOnly: false));
        var tool = Assert.Single(kernel.Plugins.SelectMany(p => p));
        Assert.Equal("propose_specialist_handoff", tool.Name);
        Assert.Contains(tool.Metadata.Parameters, p => p.Name == "requiredToolName");
        var response = await kernel.InvokeAsync(tool, new KernelArguments { ["targetSkillKey"] = AgentPlanBL.ImportSkillKey, ["reason"] = "test" });
        Assert.Contains("Cannot hand off to the same Specialist", response.ToString());
        Assert.False(AgentCapabilityRoutingBL.EnsureInteractiveHandoffTool(Kernel.CreateBuilder().Build(), context, scaffoldOnly: true));
        Assert.False(AgentCapabilityRoutingBL.EnsureInteractiveHandoffTool(Kernel.CreateBuilder().Build(), new AgentToolContext { IsDeterministic = true }, false));
    }

    [Fact]
    public void Prerequisite_recovery_requires_a_real_gap_and_a_capable_target()
    {
        string[] caller = { "ask_user", "propose_specialist_handoff" };
        string[] target = { "api_cfg_upsert_provider" };
        Assert.Null(AgentCapabilityRoutingBL.ValidateMissingCapability("api_cfg_upsert_provider", caller, target));
        Assert.Contains("available in this turn", AgentCapabilityRoutingBL.ValidateMissingCapability("API_CFG_UPSERT_PROVIDER", target, target));
        Assert.Contains("does not have", AgentCapabilityRoutingBL.ValidateMissingCapability("api_cfg_capture_sample", caller, target));
        Assert.Contains("inventory is unavailable", AgentCapabilityRoutingBL.ValidateMissingCapability("api_cfg_upsert_provider", null, target));
    }

    [Fact]
    public void Prerequisite_return_cannot_skip_to_a_future_branch_with_the_same_owner()
    {
        var plan = AgentPlanBL.BuildWorkflowInternalLiveImportPlan(includeForms: true);
        plan.CurrentStepIndex = 1;
        plan.CurrentSubStepIndex = 2;
        // App Builder is needed for a prerequisite now, while a full Forms branch remains later.
        var resumed = AgentPlanRuntimeBL.AdvanceAfterBranchReturn(plan, "app-builder", prerequisiteRecovery: true);
        Assert.Equal(1, resumed.CurrentStepIndex);
        Assert.Equal(2, resumed.CurrentSubStepIndex);
        Assert.Equal("app-builder", resumed.Steps[3].OwnerSkillKey);
        Assert.True(AgentCapabilityRoutingBL.IsPrerequisiteReason(AgentCapabilityRoutingBL.PrerequisiteReasonPrefix + "tool: reason"));
        Assert.True(AgentCapabilityRoutingBL.IsPrerequisiteBranch(new[] {
            new JObject { ["sourceSessionKey"] = "caller", ["prerequisiteRecovery"] = true },
            new JObject { ["sourceSessionKey"] = "nested", ["branchReturn"] = true, ["prerequisiteRecovery"] = false }
        }));
        Assert.False(AgentCapabilityRoutingBL.IsPrerequisiteBranch(new[] {
            new JObject { ["sourceSessionKey"] = "nested", ["branchReturn"] = true, ["prerequisiteRecovery"] = true },
            new JObject { ["sourceSessionKey"] = "caller" }
        }));
    }

    [Theory]
    [InlineData("App Builder Agent")]
    [InlineData("Import Setting Configurator Agent")]
    public void Prerequisite_return_does_not_trigger_legacy_full_branch_return_handlers(string specialist)
    {
        string content = "Returned from " + specialist + " " + AgentCapabilityRoutingBL.PrerequisiteReturnStatus;
        Assert.True(AgentCapabilityRoutingBL.IsPrerequisiteReturnStamp(content));
        foreach (string methodName in new[] { "LooksLikeImportSettingBranchReturn", "LooksLikeAppBuilderBranchReturn", "LooksLikeNonImportSpecialistBranchReturn", "LooksLikeStuckAfterImportBoundBeforeForms" })
        {
            var detector = typeof(SharedAgentEngine).GetMethod(methodName, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            Assert.False((bool)detector.Invoke(null, new object[] { content, new List<JObject>() })!, methodName);
        }
        Assert.False(AgentCapabilityRoutingBL.IsPrerequisiteReturnStamp("Returned from " + specialist + " (branch complete)."));
    }
}
