using App.BL.AIAgent.GenericAgent;
using App.BL.AIAgent.GenericAgent.Plugins;
using App.BL.AIAgent.GenericAgent.WorkflowConfig;
using APP.Components.EntityDto;
using Newtonsoft.Json.Linq;

namespace APP.BL.Tests.WorkflowConfig;

public class WorkflowApiUpdateRecoveryTests
{
    private static AgentPlan Plan() => new()
    {
        TemplateKey = AgentPlanBL.TemplateWorkflowLedConstruction, ScaffoldWorkflowTransactionId = 2251,
        CurrentStepIndex = 1, Steps = new()
        {
            new() { Title = "Create Automation + placeholder tasks", OwnerSkillKey = AgentPlanBL.WorkflowSkillKey },
            new() { Title = "Configure DataCollection API", OwnerSkillKey = AgentPlanBL.WorkflowSkillKey },
            new() { Title = "Done", Kind = "finish" }
        }
    };

    [Fact]
    public void Failed_capture_is_not_reported_as_success_even_in_a_partially_successful_batch()
    {
        var result = JObject.Parse(ApiIntegrationConfigPlugin.FormatCaptureResults(new object[]
        {
            new { settingParameterId = 7, ok = false, error = "Required API path parameter 'entityId' is empty or unresolved." }
        }));
        Assert.False(result.Value<bool>("ok"));
        Assert.False(result.Value<bool>("IsSuccess"));
        Assert.Equal(0, result.Value<int>("capturedCount"));
        Assert.Equal(1, result.Value<int>("failedCount"));
        Assert.Contains("entityId", result["results"]![0]!.Value<string>("error"));
        result = JObject.Parse(ApiIntegrationConfigPlugin.FormatCaptureResults(new object[]
        {
            new { ok = true }, new { ok = false }
        }));
        Assert.False(result.Value<bool>("ok"));
        Assert.Equal(1, result.Value<int>("capturedCount"));
        Assert.Equal(1, result.Value<int>("failedCount"));
        Assert.True(JObject.Parse(ApiIntegrationConfigPlugin.FormatCaptureResults(new object[] { new { ok = true } }))
            .Value<bool>("ok"));
    }

    [Fact]
    public void Empty_reply_is_retried_once_without_crossing_a_user_interaction_or_completed_plan()
    {
        var plan = Plan();
        Assert.True(WorkflowTurnRecovery.ShouldRetry(plan, "", false, false, 0));
        Assert.False(WorkflowTurnRecovery.ShouldRetry(plan, "", false, false, 1));
        Assert.False(WorkflowTurnRecovery.ShouldRetry(plan, "", true, false, 0));
        Assert.False(WorkflowTurnRecovery.ShouldRetry(plan, "", false, true, 0));
        Assert.False(WorkflowTurnRecovery.ShouldRetry(plan, "Need the missing input", false, false, 0));
        plan.CurrentStepIndex = 2;
        Assert.False(WorkflowTurnRecovery.ShouldRetry(plan, "", false, false, 0));
        Assert.False(WorkflowTurnRecovery.ShouldRetry(null!, "", false, false, 0));
    }

    [Theory]
    [InlineData("[GlobalTF_UserDefinedField2_DbName]", true)]
    [InlineData("[GlobalTF_ID_UserDefinedField2]", true)]
    [InlineData("[TF_0_UserDefinedField2]", true)]
    [InlineData("[GlobalTF_103_UserDefinedField2]", false)]
    [InlineData("[TF_103_UserDefinedField2]", false)]
    public void Update_sql_requires_real_field_tokens(string token, bool invalid)
    {
        var root = new AppProjectWorkFlowActionExDto { Id = 15, ActionType = 200, ActionAttribute = new()
        {
            IsWorkflowRootCommand = true, ChildActionList = new()
            {
                new() { CommandId = 16, Sort = 1, CommandDisplay = "Call API" },
                new() { CommandId = 17, Sort = 2, CommandDisplay = "Update Table" }
            }
        }};
        var api = new AppProjectWorkFlowActionExDto { Id = 16, ActionType = 59, ActionAttribute = new() };
        var sql = new AppProjectWorkFlowActionExDto { Id = 17, ActionType = 42, ActionAttribute = new(),
            NotificationMessage = "UPDATE dbo.PlmImportQuery_EntityTable SET EntityDataCollection = " + token
                + " WHERE EntityId = [GlobalTF_102_UserDefinedField1]" };
        var commands = new[] { root, api, sql };
        var issues = WorkflowValidator.Validate(commands);
        Assert.Equal(invalid, issues.Any(i => i.Code == "SQL_FIELD_TOKEN_UNRESOLVED"));
        Assert.Contains(issues, i => i.Code == "API_BINDING_MISSING");
        Assert.True(WorkflowConfigPlanPlugin.ShouldContinueWorkflowAfterScaffold(
            JObject.Parse("{workflowOwnedNext:true}"), commands));
    }
}
