using System.Collections.Generic;
using System.Linq;
using App.BL.AIAgent.GenericAgent.WorkflowConfig;
using APP.Components.Dto;
using APP.Components.EntityDto;
using Xunit;

namespace APP.BL.Tests.WorkflowConfig;

public class WorkflowParameterOpsTests
{
    private static List<AppProjectWorkFlowActionExDto> Commands() => new()
    {
        new AppProjectWorkFlowActionExDto
        {
            Id = 102, Name = "WF", ActionType = 200,
            ActionAttribute = new AppActionAttributeDto { IsWorkflowRootCommand = true, ChildActionList = new List<ChildTransactionCommandDto>() }
        }
    };

    private static List<WorkflowParam> Params() => new()
    {
        new WorkflowParam { Id = 10, DisplayName = "Name", DataBaseFieldName = "Name", IsLogDescription = true },
        new WorkflowParam { Id = 11, DisplayName = "Run Date", DataBaseFieldName = "RunDate_11", IsTemp = true, DefaultValue = "today" },
        new WorkflowParam { Id = 12, DisplayName = "Workflow Id", DataBaseFieldName = "WorkflowAutomationId", IsPrimaryKey = true }
    };

    private static WorkflowChangeResult Run(string json, List<WorkflowParam> ps, IDictionary<string, int> adopted = null)
    {
        var ops = WorkflowChangeApplier.ParseOps(json, out var err);
        Assert.True(ops != null, err);
        return WorkflowChangeApplier.Apply(Commands(), ops, new WorkflowChangeOptions { Parameters = ps, AdoptedKeyToId = adopted });
    }

    [Fact]
    public void Add_param_creates_a_new_temp_parameter_and_set_param_can_use_its_key()
    {
        var ps = Params();
        var r = Run(@"[{""op"":""add_param"",""key"":""batch_size"",""name"":""Batch Size"",""defaultValue"":""500""},
                       {""op"":""set_param"",""param"":""batch_size"",""batchLogDescription"":true}]", ps);
        Assert.True(r.Ok, r.Error);
        var np = Assert.Single(r.NewParams);
        Assert.Equal("Batch Size", np.DisplayName);
        Assert.True(np.IsNew && np.IsTemp && np.IsLogDescription);
        Assert.Equal("500", np.DefaultValue);
        Assert.Equal(4, ps.Count);
    }

    [Fact]
    public void Set_param_marks_only_real_changes_and_does_not_touch_the_database_field_name()
    {
        var ps = Params();
        var r = Run(@"[{""op"":""set_param"",""param"":""11"",""name"":""Business Date"",""defaultValue"":""""},
                       {""op"":""set_param"",""param"":""Name"",""batchLogDescription"":true}]", ps);
        Assert.True(r.Ok, r.Error);
        var date = ps.Single(p => p.Id == 11);
        Assert.Equal("Business Date", date.DisplayName);
        Assert.Equal("RunDate_11", date.DataBaseFieldName);
        Assert.Equal("", date.DefaultValue);
        Assert.True(date.Changed);
        Assert.False(ps.Single(p => p.Id == 10).Changed); // already true -> no change
        Assert.Contains("no change", r.Steps[1].Summary);
        Assert.Contains("token", r.Steps[0].Summary);
    }

    [Fact]
    public void Invalid_parameter_operations_are_refused_with_a_reason()
    {
        string Fail(string json, List<WorkflowParam> ps = null)
        {
            var r = Run(json, ps ?? Params());
            Assert.False(r.Ok);
            return r.Error;
        }
        Assert.Contains("already exists", Fail(@"[{""op"":""add_param"",""key"":""a"",""name"":""run date""}]"));
        Assert.Contains("key is required", Fail(@"[{""op"":""add_param"",""name"":""X""}]"));
        Assert.Contains("name is required", Fail(@"[{""op"":""add_param"",""key"":""a""}]"));
        Assert.Contains("already used", Fail(@"[{""op"":""add_param"",""key"":""a"",""name"":""A""},{""op"":""add_param"",""key"":""a"",""name"":""B""}]"));
        Assert.Contains("does not exist", Fail(@"[{""op"":""set_param"",""param"":""999"",""name"":""Z""}]"));
        Assert.Contains("not found", Fail(@"[{""op"":""set_param"",""param"":""nope"",""name"":""Z""}]"));
        Assert.Contains("primary key", Fail(@"[{""op"":""set_param"",""param"":""12"",""name"":""Z""}]"));
        Assert.Contains("nothing to change", Fail(@"[{""op"":""set_param"",""param"":""10""}]"));
        Assert.Contains("already named", Fail(@"[{""op"":""set_param"",""param"":""10"",""name"":""Run Date""}]"));
        Assert.Contains("longer than", Fail(@"[{""op"":""add_param"",""key"":""a"",""name"":""" + new string('x', 501) + @"""}]"));
    }

    [Fact]
    public void Parameter_operations_are_refused_when_no_parameter_model_is_given()
    {
        var ops = WorkflowChangeApplier.ParseOps(@"[{""op"":""add_param"",""key"":""a"",""name"":""A""}]", out _);
        var r = WorkflowChangeApplier.Apply(Commands(), ops, new WorkflowChangeOptions());
        Assert.False(r.Ok);
        Assert.Contains("second plan", r.Error);
    }

    [Fact]
    public void Resume_adopts_a_parameter_created_by_an_earlier_apply_instead_of_creating_it_again()
    {
        var ps = Params();
        ps.Add(new WorkflowParam { Id = 20, DisplayName = "Batch Size", IsTemp = true, DataBaseFieldName = "BatchSize_20" });
        var r = Run(@"[{""op"":""add_param"",""key"":""batch_size"",""name"":""Batch Size""},
                       {""op"":""set_param"",""param"":""batch_size"",""defaultValue"":""250""}]", ps,
                    new Dictionary<string, int> { [WorkflowChangeApplier.ParamKeyPrefix + "batch_size"] = 20 });
        Assert.True(r.Ok, r.Error);
        Assert.Empty(r.NewParams);
        var p = ps.Single(x => x.Id == 20);
        Assert.Equal("250", p.DefaultValue);
        Assert.True(p.Changed);
    }
}
