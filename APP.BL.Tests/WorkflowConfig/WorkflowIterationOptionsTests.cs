using App.BL.AIAgent.GenericAgent.WorkflowConfig;
using APP.Components.Dto;
using APP.Components.EntityDto;
using Newtonsoft.Json.Linq;

namespace APP.BL.Tests.WorkflowConfig;

public class WorkflowIterationOptionsTests
{
    private static AppProjectWorkFlowActionExDto Composition(int txId = 100) => new()
    {
        Id = 4,
        Name = "Iteration Loop",
        ActionType = WorkflowContractCatalog.CompositionActionType,
        CommandTransactionId = txId,
        ActionAttribute = new AppActionAttributeDto()
    };

    [Fact]
    public void Dataset_iteration_sets_batch_fields_and_logging()
    {
        var cmd = Composition();
        var jo = JObject.Parse(@"{
            ""iteration"": {
                ""enabled"": true,
                ""sourceType"": ""dataset"",
                ""dataSetId"": 55,
                ""keyFieldName"": ""ReferenceId""
            }
        }");

        var err = WorkflowIterationOptions.Apply(cmd, jo);
        Assert.Null(err);
        Assert.True(cmd.ActionAttribute.IsBatchCommand);
        Assert.Equal((int)EmAppBatchCommandSourceFrom.DataSet, cmd.ActionAttribute.BatchCommandSourceFromType);
        Assert.Equal(55, cmd.ActionAttribute.BatchCommandDataSetId);
        Assert.Equal("ReferenceId", cmd.ActionAttribute.BatchCommandSourceDataSetFieldName);
        Assert.Null(cmd.ActionAttribute.BatchCommandSearchId);
        Assert.True(cmd.ActionAttribute.IsLogCommandStartEnd);
        Assert.True(cmd.ActionAttribute.IsLogErrorDetails);
    }

    [Fact]
    public void Search_and_childUnit_source_types_map_correctly()
    {
        var searchCmd = Composition();
        Assert.Null(WorkflowIterationOptions.Apply(searchCmd, JObject.Parse(
            @"{""iteration"":{""enabled"":true,""sourceType"":""search"",""searchId"":9,""keyViewFieldId"":21}}")));
        Assert.Equal((int)EmAppBatchCommandSourceFrom.Search, searchCmd.ActionAttribute.BatchCommandSourceFromType);
        Assert.Equal(9, searchCmd.ActionAttribute.BatchCommandSearchId);
        Assert.Equal(21, searchCmd.ActionAttribute.BatchCommandSourceViewFieldId);

        var childCmd = Composition();
        Assert.Null(WorkflowIterationOptions.Apply(childCmd, JObject.Parse(
            @"{""iteration"":{""enabled"":true,""sourceType"":""childUnit"",""childUnitId"":3}}")));
        Assert.Equal((int)EmAppBatchCommandSourceFrom.ChildUnit, childCmd.ActionAttribute.BatchCommandSourceFromType);
        Assert.Equal(3, childCmd.ActionAttribute.ForeachLoopSourceUnitId);
    }

    [Fact]
    public void Enabled_false_disables_without_clearing_source()
    {
        var cmd = Composition();
        Assert.Null(WorkflowIterationOptions.Apply(cmd, JObject.Parse(
            @"{""iteration"":{""enabled"":true,""sourceType"":""dataset"",""dataSetId"":1,""keyFieldName"":""K""}}")));
        Assert.Null(WorkflowIterationOptions.Apply(cmd, JObject.Parse(@"{""iteration"":{""enabled"":false}}")));
        Assert.False(cmd.ActionAttribute.IsBatchCommand);
        Assert.Equal(1, cmd.ActionAttribute.BatchCommandDataSetId);
        Assert.Equal("K", cmd.ActionAttribute.BatchCommandSourceDataSetFieldName);
    }

    [Fact]
    public void Non_composition_rejects_iteration_object()
    {
        var cmd = new AppProjectWorkFlowActionExDto
        {
            ActionType = 59,
            ActionAttribute = new AppActionAttributeDto()
        };
        var err = WorkflowIterationOptions.Apply(cmd, JObject.Parse(
            @"{""iteration"":{""enabled"":true,""sourceType"":""dataset"",""dataSetId"":1,""keyFieldName"":""K""}}"));
        Assert.Contains("Composition", err);
    }

    [Fact]
    public void Dataset_requires_dataSetId_and_keyFieldName()
    {
        var cmd = Composition();
        Assert.Contains("dataSetId", WorkflowIterationOptions.Apply(cmd, JObject.Parse(
            @"{""iteration"":{""enabled"":true,""sourceType"":""dataset"",""keyFieldName"":""K""}}")));
        Assert.Contains("keyFieldName", WorkflowIterationOptions.Apply(Composition(), JObject.Parse(
            @"{""iteration"":{""enabled"":true,""sourceType"":""dataset"",""dataSetId"":1}}")));
    }

    [Fact]
    public void Batch_loop_key_map_id_and_clear()
    {
        var cmd = Composition(2247);
        Assert.Null(WorkflowIterationOptions.Apply(cmd, JObject.Parse(@"{""batchLoopKeyMapToFieldId"":21}")));
        Assert.Equal(21, cmd.ActionAttribute.BatchLoopKeyMapToTransFieldId);

        Assert.Null(WorkflowIterationOptions.Apply(cmd, JObject.Parse(@"{""batchLoopKeyMapToFieldId"":null}")));
        Assert.Null(cmd.ActionAttribute.BatchLoopKeyMapToTransFieldId);
    }

    [Fact]
    public void Batch_loop_key_map_by_name_uses_resolver()
    {
        var cmd = Composition(2247);
        Assert.Null(WorkflowIterationOptions.Apply(
            cmd,
            JObject.Parse(@"{""batchLoopKeyMapToFieldName"":""ProductReferenceId""}"),
            (txId, name) => txId == 2247 && name == "ProductReferenceId" ? 21 : null));
        Assert.Equal(21, cmd.ActionAttribute.BatchLoopKeyMapToTransFieldId);

        var missing = WorkflowIterationOptions.Apply(
            Composition(2247),
            JObject.Parse(@"{""batchLoopKeyMapToFieldName"":""NoSuchField""}"),
            (_, _) => null);
        Assert.Contains("NoSuchField", missing);
    }

    [Fact]
    public void Numeric_sourceType_1_2_3_accepted()
    {
        var cmd = Composition();
        Assert.Null(WorkflowIterationOptions.Apply(cmd, JObject.Parse(
            @"{""iteration"":{""enabled"":true,""sourceType"":1,""dataSetId"":8,""keyFieldName"":""Id""}}")));
        Assert.Equal(1, cmd.ActionAttribute.BatchCommandSourceFromType);
        Assert.Equal(8, cmd.ActionAttribute.BatchCommandDataSetId);
    }
}
