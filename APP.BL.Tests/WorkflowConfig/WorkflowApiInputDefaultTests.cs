using App.BL;
using APP.Components.Dto;
using APP.Components.EntityDto;
using ExchangeBL;
using System.Data;

namespace APP.BL.Tests.WorkflowConfig;

public class WorkflowApiInputDefaultTests
{
    private static AppTransactionUnitExDto Unit() => new()
    {
        Id = 1,
        AppTransactionFieldList = new()
        {
            new() { Id = 73, TransactionUnitId = 1, DataBaseFieldName = "entityId_73",
                IsTempVariable = true, DefaultValue = "4", ControlType = (int)EmAppControlType.TextBox,
                DataType = (int)EmAppDataType.String },
            new() { Id = 58, TransactionUnitId = 1, DataBaseFieldName = "Description",
                DefaultValue = "new record only", DataType = (int)EmAppDataType.String }
        }
    };

    private static string RequestUrl(AppTransactionUnitExDto unit, Dictionary<string, object> values)
    {
        var transaction = new AppTransactionExDto
        {
            AppTransactionUnitList = new() { unit }, DictAllTransactionUnitIdExDto = new() { ["1"] = unit }
        };
        var transfer = new AppTransactionDataTransferSettingExDto
        {
            TargetApiInputParameterList = new() { "Path Parameter - entityId" },
            DataTransferMappingList = new()
            {
                new() { Name = "Path Parameter - entityId", SourceFiledId = 73 }
            }
        };
        var path = new Dictionary<string, string>();
        AppTransactionDataTransferBL.PrepareApiPayloadData_FrommDataTransfer_PrepareApiInputParameters(
            new AppMasterDetailDto { DictOneToOneFields = values }, new(), path, new(), transfer, transaction);
        return Helper.ResolveApiRequestUri("http://localhost",
            Helper.ResolveApiPathParameters("PlmAg/webapi/Metadata/Entity/{{PathParams.entityId}}", path)).AbsoluteUri;
    }

    [Fact]
    public void Temporary_input_default_reaches_actual_api_path_mapping()
    {
        var unit = Unit();
        var values = new Dictionary<string, object> { ["Description"] = null! };
        AppMasterDetailFormDataLoadBL.InitializeMissingFieldValues(unit, values);
        Assert.Equal("http://localhost/PlmAg/webapi/Metadata/Entity/4", RequestUrl(unit, values));
        Assert.Null(values["Description"]);
    }

    [Fact]
    public void Loading_saved_record_restores_temporary_default_and_preserves_stored_null()
    {
        var unit = Unit();
        var table = new DataTable();
        table.Columns.Add("Description", typeof(string));
        var row = table.Rows.Add(DBNull.Value);
        var values = AppMasterDetailFormDataLoadBL.MappingDbFiledToTransField(unit, row);
        Assert.Null(values["Description"]);
        Assert.Equal("http://localhost/PlmAg/webapi/Metadata/Entity/4", RequestUrl(unit, values));
    }

    [Fact]
    public void Supplied_input_overrides_default()
    {
        var unit = Unit();
        var values = new Dictionary<string, object> { ["entityId_73"] = "9" };
        AppMasterDetailFormDataLoadBL.InitializeMissingFieldValues(unit, values);
        Assert.EndsWith("/Entity/9", RequestUrl(unit, values));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Explicit_empty_input_is_preserved_and_fails_before_http(string? value)
    {
        var unit = Unit();
        var values = new Dictionary<string, object> { ["entityId_73"] = value! };
        AppMasterDetailFormDataLoadBL.InitializeMissingFieldValues(unit, values);
        Assert.Equal(value, values["entityId_73"]);
        var error = Assert.Throws<InvalidOperationException>(() => RequestUrl(unit, values));
        Assert.Contains("Required API path parameter 'entityId'", error.Message);
    }

    [Fact]
    public void Missing_or_unresolved_path_value_fails_before_http()
    {
        const string template = "Metadata/Entity/{{PathParams.entityId}}";
        Assert.Throws<InvalidOperationException>(() => Helper.ResolveApiPathParameters(template, new()));
        Assert.Throws<InvalidOperationException>(() => Helper.ResolveApiPathParameters(template,
            new() { ["entityId"] = "{{Env.EntityId}}" }));
        Assert.Equal("Metadata/Entity/4", Helper.ResolveApiPathParameters(template,
            new() { ["entityId"] = "{{Env.EntityId}}" }, new() { ["EntityId"] = "4" }));
    }

    [Fact]
    public void Only_referenced_path_parameters_are_required()
    {
        Assert.Equal("Metadata/Entities", Helper.ResolveApiPathParameters("Metadata/Entities",
            new() { ["unused"] = null! }));
    }

    [Fact]
    public void Missing_temporary_fields_use_their_declared_types()
    {
        var unit = Unit();
        unit.AppTransactionFieldList = new()
        {
            new() { DataBaseFieldName = "count", DefaultValue = "4", ControlType = (int)EmAppControlType.Numeric,
                DataType = (int)EmAppDataType.Integer },
            new() { DataBaseFieldName = "enabled", DefaultValue = "true", ControlType = (int)EmAppControlType.CheckBox },
            new() { DataBaseFieldName = "optional", ControlType = (int)EmAppControlType.TextBox }
        };
        var values = new Dictionary<string, object>();
        AppMasterDetailFormDataLoadBL.InitializeMissingFieldValues(unit, values);
        Assert.Equal(4, values["count"]);
        Assert.Equal(true, values["enabled"]);
        Assert.Null(values["optional"]);
    }
}
