using App.BL;
using App.BL.AIAgent.GenericAgent.Plugins;
using App.BL.AIAgent.GenericAgent.WorkflowConfig;
using APP.Components.EntityDto;
using APP.Framework.Collections;

namespace APP.BL.Tests.WorkflowConfig;

public class WorkflowMenuConfigurationTests
{
    private const string RuntimeSql = "SELECT * FROM dbo.AppWorkflowAutomation WHERE WorkflowTransactionId=2257";
    private const string IterationSql = "select * from Plm_TabList___PLM_GetAllTabs\nwhere PlmTabMetaData is null or PlmTabMetaData = ''";

    private static AppDataSetExDto RuntimeDataSet() => new()
    {
        Id = 2076, Name = "11.4 Import All PLM Tab MetaData", QueryType = 1,
        DataSourceFrom = 2111, QueryText = RuntimeSql
    };

    [Fact]
    public void Iteration_cannot_overwrite_the_menu_dataset_even_when_it_uses_the_same_name()
    {
        var original = RuntimeDataSet();
        var proposed = RuntimeDataSet();
        proposed.QueryText = IterationSql;
        var error = WorkflowMenuConfigurationBL.ValidateDataSetUpdate(original, proposed, id =>
        {
            Assert.Equal(2076, id);
            return 2257;
        });
        Assert.Contains("platform-managed runtime Search", error);
        Assert.Contains("omitting dataSetId", error);
        Assert.Equal(RuntimeSql, original.QueryText);
    }

    [Fact]
    public void A_business_dataset_can_be_updated_and_runtime_display_metadata_can_be_renamed()
    {
        var original = RuntimeDataSet();
        var proposed = RuntimeDataSet();
        proposed.QueryText = IterationSql;
        Assert.Null(WorkflowMenuConfigurationBL.ValidateDataSetUpdate(original, proposed, _ => null));
        proposed.QueryText = RuntimeSql;
        proposed.Name = "Renamed workflow";
        proposed.Description = "Updated display description";
        Assert.Null(WorkflowMenuConfigurationBL.ValidateDataSetUpdate(original, proposed,
            _ => throw new Exception("Metadata-only changes must not resolve dataset ownership.")));
    }

    [Theory]
    [InlineData("source")]
    [InlineData("type")]
    [InlineData("base")]
    [InlineData("table")]
    [InlineData("api")]
    public void Runtime_query_cannot_be_redirected_through_another_source_setting(string setting)
    {
        var proposed = RuntimeDataSet();
        switch (setting)
        {
            case "source": proposed.DataSourceFrom = 2112; break;
            case "type": proposed.QueryType = 2; break;
            case "base": proposed.BaseDataSetId = 2077; break;
            case "table": proposed.BaseTableName = "Plm_TabList___PLM_GetAllTabs"; break;
            case "api": proposed.WebApiConfigId = 7; break;
        }
        Assert.NotNull(WorkflowMenuConfigurationBL.ValidateDataSetUpdate(RuntimeDataSet(), proposed, _ => 2257));
    }

    private static AppSearchDto Search() => new() { Id = 11, DataSetId = 2076, SearchViewId = 2078 };
    private static AppSearchViewExDto View() => new()
    {
        Id = 2078, DataSetId = 2076,
        AppSearchViewFieldList = new ObservableSet<AppSearchViewFieldExDto>
        {
            new() { SysTableFiledPath = "WorkflowAutomationId" },
            new() { SysTableFiledPath = "StartTime" },
            new() { SysTableFiledPath = "CalculatedDisplay", IsCalulationField = true }
        }
    };

    [Fact]
    public void Published_menu_with_business_rows_is_invalid_even_when_iteration_key_exists()
    {
        var dataSet = RuntimeDataSet();
        dataSet.QueryText = IterationSql;
        var error = WorkflowMenuConfigurationBL.ValidateSearch(2111, Search(), View(), dataSet,
            new[] { "InternalKeyId", "TabID", "PlmTabMetaData" });
        Assert.Contains("not business Iteration rows", error);
    }

    [Fact]
    public void Repeated_publication_checks_view_columns_and_dataset_binding()
    {
        var columns = new[] { "workflowautomationid", "WorkflowTransactionId", "StartTime" };
        Assert.Null(WorkflowMenuConfigurationBL.ValidateSearch(2111, Search(), View(), RuntimeDataSet(), columns));
        Assert.Contains("StartTime", WorkflowMenuConfigurationBL.ValidateSearch(2111, Search(), View(),
            RuntimeDataSet(), columns.Take(2)));
        var view = View();
        view.DataSetId = 2077;
        Assert.Contains("same runtime DataSet", WorkflowMenuConfigurationBL.ValidateSearch(2111, Search(), view,
            RuntimeDataSet(), columns));
        Assert.Contains("data source", WorkflowMenuConfigurationBL.ValidateSearch(2112, Search(), View(),
            RuntimeDataSet(), columns));
    }

    [Fact]
    public void Initial_iteration_scaffold_waits_for_configuration_before_menu_publication()
    {
        var issues = WorkflowValidator.Validate(new List<AppProjectWorkFlowActionExDto>
        {
            new() { Id = 32, Name = "Root", ActionType = 200, ActionAttribute = new()
            {
                IsWorkflowRootCommand = true, ChildActionList = new() { new() { CommandId = 33, CommandDisplay = "Iteration Loop", Sort = 1 } }
            } },
            new() { Id = 33, Name = "Iteration Loop", ActionType = 200, ActionAttribute = new() }
        });
        Assert.True(WorkflowConfigPlanPlugin.ShouldDeferMenuPublication(issues, false));
        Assert.True(WorkflowConfigPlanPlugin.ShouldDeferMenuPublication(Array.Empty<WorkflowIssue>(), true));
        Assert.False(WorkflowConfigPlanPlugin.ShouldDeferMenuPublication(Array.Empty<WorkflowIssue>(), false));
    }
}
