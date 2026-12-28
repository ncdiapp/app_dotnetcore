using App.BL.AIAgent.GenericAgent.Plugins;
using App.BL.AIAgent.GenericAgent.WorkflowConfig;
using APP.Components.EntityDto;
using APP.Framework.Communication;
using System.Reflection;
using Newtonsoft.Json.Linq;

namespace APP.BL.Tests.WorkflowConfig;

public class WorkflowApiLlmSqlPipelineTests
{
    private static AppProjectWorkFlowActionExDto Command(int id, int type) => new()
    {
        Id = id, Name = "task " + id, ActionType = type,
        ActionAttribute = new() { IsWorkflowRootCommand = id == 1,
            ChildActionList = type == 200 ? new() : null }
    };

    private static (List<AppProjectWorkFlowActionExDto> Commands, AppTransactionDataTransferSettingExDto Transfer) Pipeline()
    {
        var commands = new List<AppProjectWorkFlowActionExDto>
        {
            Command(1, 200), Command(2, 59), Command(3, 49), Command(4, 88), Command(5, 49), Command(6, 42)
        };
        foreach (var command in commands.Skip(1)) commands[0].ActionAttribute.ChildActionList.Add(new()
        {
            CommandId = Convert.ToInt32(command.Id), Sort = Convert.ToInt32(command.Id), CommandDisplay = command.Name
        });
        commands[1].DataTransferSettingId = 19;
        commands[3].ActionAttribute.LlmPrompt = new()
        {
            PromptTemplate = "{{Skill.2100.7}}\nReturn SQL only from JSON:\n{{Field.58}}", ResultFieldId = 65
        };
        commands[5].NotificationMessage = "[GlobalTF_65_UserDefinedField1]";
        return (commands, new()
        {
            Id = 19, TransferTypeId = 4,
            AppTransactionSaveAsMappingList = new()
            {
                new() { IsBlankTargetField = true, JsonPropertyPathName = "$", TargetFiledId = 58 }
            }
        });
    }

    private static List<string> Verify(List<AppProjectWorkFlowActionExDto> commands, AppTransactionDataTransferSettingExDto transfer)
        => WorkflowApiLlmSqlPipeline.Verify(commands, transfer, 2, 4, 6, 58, 65, "{{Skill.2100.7}}");

    [Fact]
    public void Real_json_skill_field_and_sql_bindings_pass_without_executing_anything()
    {
        var (commands, transfer) = Pipeline();
        Assert.Empty(Verify(commands, transfer));
        Assert.DoesNotContain(WorkflowValidator.Validate(commands), i => i.Severity == "error");
    }

    [Fact]
    public void Observed_2249_shape_fails_even_though_task_names_and_structure_exist()
    {
        var (commands, _) = Pipeline();
        commands[1].ActionType = 200;
        commands[1].DataTransferSettingId = null;
        commands[1].ActionAttribute.ChildActionList = new();
        commands[3].ActionAttribute.LlmPrompt.PromptTemplate = "Use skill sql-server-entity-table-generator with Description as input. Generate SQL only.";
        commands[5].NotificationMessage = "-- Execute generated CREATE TABLE SQL from UserDefinedField1\nSELECT 1;";
        var errors = Verify(commands, null);
        Assert.Contains(errors, e => e.Contains("Call API Operation (59)"));
        Assert.Contains(errors, e => e.Contains("JSON path '$'"));
        Assert.Contains(errors, e => e.Contains("metadata field token"));
        Assert.Contains(errors, e => e.Contains("required Skill token"));
        Assert.Contains(errors, e => e.Contains("SELECT 1"));
    }

    [Fact]
    public void Partial_json_mapping_and_overwriting_metadata_are_rejected()
    {
        var (commands, transfer) = Pipeline();
        transfer.AppTransactionSaveAsMappingList.First().JsonPropertyPathName = "Name";
        commands[3].ActionAttribute.LlmPrompt.ResultFieldId = 58;
        var errors = Verify(commands, transfer);
        Assert.Contains(errors, e => e.Contains("JSON path '$'"));
        Assert.Contains(errors, e => e.Contains("resultFieldId"));
    }

    [Fact]
    public void Skill_from_another_source_and_plain_field_name_are_not_equivalent_tokens()
    {
        var (commands, transfer) = Pipeline();
        commands[3].ActionAttribute.LlmPrompt.PromptTemplate = "{{Skill.2200.7}} Description";
        var errors = Verify(commands, transfer);
        Assert.Contains(errors, e => e.Contains("required Skill token"));
        Assert.Contains(errors, e => e.Contains("metadata field token"));
        Assert.False(WorkflowApiLlmSqlPipeline.ReferencesField("{{Field.580}}", 58));
        Assert.True(WorkflowApiLlmSqlPipeline.ReferencesField("[TF_58_Description]", 58));
        Assert.False(WorkflowApiLlmSqlPipeline.ReferencesField("[GlobalTF_58_Description]", 58));
    }

    [Fact]
    public void Skipped_save_and_continue_on_error_do_not_pass()
    {
        var (commands, transfer) = Pipeline();
        commands[0].ActionAttribute.ChildActionList[1].IsSkip = true;
        commands[0].ActionAttribute.ChildActionList[2].IsGoToNextCommandWithError = true;
        var errors = Verify(commands, transfer);
        Assert.Contains(errors, e => e.Contains("runnable Save"));
        Assert.Contains(errors, e => e.Contains("continue-on-error"));
    }

    [Theory]
    [InlineData("sql-server-entity-table-generator", "SQL Server Entity Table Generator")]
    [InlineData("SQL_Server_Entity_Table_Generator", "sql-server-entity-table-generator")]
    public void Requested_slug_resolves_saved_skill_display_name(string requested, string saved)
        => Assert.Equal(WorkflowConfigPlugin.NormalizeSkillName(saved), WorkflowConfigPlugin.NormalizeSkillName(requested));

    [Fact]
    public void Approved_scaffold_keeps_real_task_types_and_reports_missing_configuration()
    {
        var root = Command(1, 200);
        var commands = new List<AppProjectWorkFlowActionExDto> { root };
        var ops = WorkflowChangeApplier.ParseOps("""
            [{"op":"add_task","key":"api","name":"Call API","actionType":59},
             {"op":"add_task","key":"llm","name":"Prompt LLM","actionType":88},
             {"op":"add_task","key":"sql","name":"Execute generated SQL","actionType":42}]
            """, out var error);
        Assert.Null(error);
        var result = WorkflowChangeApplier.Apply(commands, ops, new() { AllowTaskScaffolds = true });
        Assert.True(result.Ok, result.Error);
        Assert.Equal(new[] { 59, 88, 42 }, result.NewTasks.Select(t => t.ActionType));
        Assert.All(result.NewTasks, t => Assert.True(t.ConfigurationDeferred));
        var errors = WorkflowValidator.Validate(commands).Where(i => i.Severity == "error").ToList();
        Assert.Equal(3, errors.Count);
        Assert.All(errors, i => Assert.True(WorkflowValidator.IsDeferredTaskScaffoldError(i, result.NewTasks)));
        Assert.False(WorkflowValidator.IsDeferredTaskScaffoldError(new() { Code = "CYCLE", CommandId = result.NewTasks[0].TempId }, result.NewTasks));
    }

    [Fact]
    public void Normal_creation_still_requires_a_real_api_binding_and_scaffold_does_not_accept_fake_ids()
    {
        var ops = WorkflowChangeApplier.ParseOps("""
            [{"op":"add_task","key":"api","name":"Call API","actionType":59}]
            """, out _);
        var result = WorkflowChangeApplier.Apply(new() { Command(1, 200) }, ops);
        Assert.False(result.Ok);
        Assert.Contains("dataTransferSettingId is required", result.Error);
        ops[0].DataTransferSettingId = 999;
        result = WorkflowChangeApplier.Apply(new() { Command(1, 200) }, ops,
            new() { AllowTaskScaffolds = true, DataTransferSettingExists = _ => false });
        Assert.False(result.Ok);
        Assert.Contains("does not exist", result.Error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    public void Unconfigured_api_task_fails_at_runtime_instead_of_silently_succeeding(int? binding)
    {
        var result = new OperationCallResult<TransactionCommandActionResultDto>();
        var command = Command(2, 59);
        command.DataTransferSettingId = binding;
        App.BL.AppTransactionCommandBL.ExecuteCommand_CallApiOperation(result, command);
        Assert.True(result.ValidationResult.HasErrors);
        Assert.Null(result.Object); // No FormData/database access was needed to reject the placeholder.
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void Unconfigured_sql_task_fails_before_accessing_form_or_database(string? sql)
    {
        var result = new OperationCallResult<TransactionCommandActionResultDto>();
        var command = Command(6, 42);
        command.NotificationMessage = sql;
        var execute = typeof(App.BL.AppTransactionCommandBL).GetMethod("ExcusteSqlStatmentActionWithRootValue", BindingFlags.Static | BindingFlags.NonPublic)!;
        execute.Invoke(null, new object?[] { null, command, result, null });
        Assert.True(result.ValidationResult.HasErrors);
    }

    [Fact]
    public void Fresh_fill_turn_is_queued_for_pending_pipeline_but_not_finished_or_specialist_import_plans()
    {
        var (commands, _) = Pipeline();
        Assert.True(WorkflowConfigPlanPlugin.ShouldContinueTypedPipelineAfterScaffold(
            JObject.Parse("{workflowOwnedNext:true}"), commands));
        Assert.False(WorkflowConfigPlanPlugin.ShouldContinueTypedPipelineAfterScaffold(
            JObject.Parse("{workflowOwnedNext:true,agentPlanFinished:true}"), commands));
        Assert.False(WorkflowConfigPlanPlugin.ShouldContinueTypedPipelineAfterScaffold(
            JObject.Parse("{specialistHandoffProposed:true}"), commands));
        Assert.False(WorkflowConfigPlanPlugin.ShouldContinueTypedPipelineAfterScaffold(
            JObject.Parse("{workflowOwnedNext:true}"), new[] { Command(1, 200), Command(2, 71) }));
    }
}
