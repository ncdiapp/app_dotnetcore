using App.BL.AIAgent.GenericAgent;
using APP.Components.Dto;
using APP.Components.EntityDto;

namespace APP.BL.Tests.AIAgent;

public class AgentPlanApiListLoopDetailTests
{
    private const string UserPrompt =
        "I need to import some material product data from a PLM system using APIs provided by that system.\n" +
        "all PLM API need to set api header parameter: IntergrationAccessToken=xxx\n" +
        "1. List all referenceids of material product:\n" +
        "http://localhost/PlmAg/webapi/DataExchange/Material_GetAllR?dataparam=%5B%5D\n" +
        "2. Get one material product details data by its' referenceid:\n" +
        "http://localhost/PlmAg/webapi/Plm/Product/getMaterial?referenceid=3981\n" +
        "Give me a solution and complete the import of all these material product details data.";

    [Fact]
    public void Detects_plm_list_and_detail_api_import()
    {
        Assert.True(AgentPlanBL.LooksApiListLoopDetail(UserPrompt));
        Assert.True(AgentPlanBL.LooksWorkflowOwnedLiveImport(UserPrompt));
    }

    [Fact]
    public void Builds_plain_language_steps_ui_plan_without_requiring_handoffs()
    {
        var plan = AgentPlanBL.BuildWorkflowApiListLoopDetailPlan(includeForms: false);
        Assert.Equal(AgentPlanBL.TemplateWorkflowApiListLoopDetail, plan.TemplateKey);
        Assert.True(plan.Steps.Count >= 5);
        Assert.Contains(plan.Steps, s => s.TaskKey == "import_list_ids"
            && s.SubSteps.Any(sub => sub.Detail.Contains("api_cfg_capture_sample")));
        Assert.Contains(plan.Steps, s => s.Title.IndexOf("ID", StringComparison.OrdinalIgnoreCase) >= 0);
        Assert.Contains(plan.Steps, s => s.TaskKey == "iterate_each_id");
        Assert.Contains(plan.Steps, s => s.Kind == "finish");
        // No Import Setting Specialist jump required for the core trunk.
        Assert.DoesNotContain(plan.Steps, s =>
            string.Equals(s.OwnerSkillKey, AgentPlanBL.ImportSkillKey, StringComparison.OrdinalIgnoreCase));
        Assert.True(plan.Steps.Count(s => s.Kind == "trunk") >= 3);
    }

    [Fact]
    public void Optional_forms_step_uses_app_builder()
    {
        var plan = AgentPlanBL.BuildWorkflowApiListLoopDetailPlan(includeForms: true);
        Assert.Contains(plan.Steps, s =>
            string.Equals(s.OwnerSkillKey, "app-builder", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Single_json_file_import_is_not_list_loop_detail()
    {
        Assert.False(AgentPlanBL.LooksApiListLoopDetail(
            "I have a JSON file. Create Import Setting and Workflow to import live data."));
    }

    [Fact]
    public void Reconcile_advances_one_task_at_a_time_when_list_iteration_and_detail_key_map_exist()
    {
        var plan = AgentPlanBL.BuildWorkflowApiListLoopDetailPlan(includeForms: false);
        plan.CurrentStepIndex = 2; // Current is Iteration; reconciliation advances only one task at a time.

        var cmds = BuildCompleteListLoopCommands();
        var suggested = AgentPlanBL.SuggestApiListLoopDetailCurrentIndex(plan, cmds);
        Assert.NotNull(suggested);
        Assert.True(suggested.Value > plan.CurrentStepIndex);
        var advanced = AgentPlanBL.AdvanceToStepIndex(plan, suggested.Value);
        Assert.Equal(3, advanced.CurrentStepIndex);
        Assert.False(AgentPlanBL.IsPlanCompleteOrFinish(advanced));
        var finish = AgentPlanBL.SuggestApiListLoopDetailCurrentIndex(advanced, cmds);
        Assert.NotNull(finish);
        Assert.True(AgentPlanBL.IsPlanCompleteOrFinish(AgentPlanBL.AdvanceToStepIndex(advanced, finish.Value)));
    }

    [Fact]
    public void Suggests_Done_when_already_on_Automate_and_tree_complete()
    {
        var plan = AgentPlanBL.BuildWorkflowApiListLoopDetailPlan(includeForms: false);
        plan.CurrentStepIndex = 3; // stuck on Automate with tree already complete
        var suggested = AgentPlanBL.SuggestApiListLoopDetailCurrentIndex(plan, BuildCompleteListLoopCommands());
        Assert.NotNull(suggested);
        var advanced = AgentPlanBL.AdvanceToStepIndex(plan, suggested.Value);
        Assert.True(AgentPlanBL.IsPlanCompleteOrFinish(advanced));
    }

    [Fact]
    public void AdvancePastBindFilePath_does_not_bump_list_loop_Automate()
    {
        var plan = AgentPlanBL.BuildWorkflowApiListLoopDetailPlan(includeForms: false);
        plan.CurrentStepIndex = 3;
        var after = AgentPlanBL.AdvancePastBindFilePathStep(plan);
        Assert.Equal(3, after.CurrentStepIndex);
    }

    static AppProjectWorkFlowActionExDto[] BuildCompleteListLoopCommands()
    {
        var list = new AppProjectWorkFlowActionExDto
        {
            Id = 10,
            ActionType = 71,
            ActionAttribute = new AppActionAttributeDto { RestApiDbImportSettingId = 101 }
        };
        var loop = new AppProjectWorkFlowActionExDto
        {
            Id = 20,
            ActionType = 200,
            ActionAttribute = new AppActionAttributeDto
            {
                IsBatchCommand = true,
                ChildActionList = new List<ChildTransactionCommandDto>
                {
                    new ChildTransactionCommandDto { CommandId = 30 }
                }
            }
        };
        var detail = new AppProjectWorkFlowActionExDto
        {
            Id = 30,
            ActionType = 71,
            ActionAttribute = new AppActionAttributeDto
            {
                RestApiDbImportSettingId = 202,
                QueryParamMappingList = new List<KeyValuePair<string, int?>>
                {
                    new KeyValuePair<string, int?>("referenceid", -1)
                }
            }
        };
        return new[] { list, loop, detail };
    }
}
