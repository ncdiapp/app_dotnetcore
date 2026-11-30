using System.Collections.Generic;
using System.Linq;
using App.BL.AIAgent.GenericAgent.WorkflowConfig;
using APP.Components.Dto;
using APP.Components.EntityDto;
using Xunit;

namespace APP.BL.Tests.WorkflowConfig;

public class WorkflowRemoveParamAndBindingTests
{
    private static List<AppProjectWorkFlowActionExDto> Commands(string sql = "select 1") => new()
    {
        new AppProjectWorkFlowActionExDto
        {
            Id = 102, Name = "WF", ActionType = 200,
            ActionAttribute = new AppActionAttributeDto
            {
                IsWorkflowRootCommand = true,
                ChildActionList = new List<ChildTransactionCommandDto> { new ChildTransactionCommandDto { CommandId = 103, Sort = 1 } }
            }
        },
        new AppProjectWorkFlowActionExDto { Id = 103, Name = "Step", ActionType = 42, NotificationMessage = sql, ActionAttribute = new AppActionAttributeDto() },
        new AppProjectWorkFlowActionExDto { Id = 104, Name = "Transfer", ActionType = 43, DataTransferSettingId = 7, ActionAttribute = new AppActionAttributeDto() }
    };

    private static List<WorkflowParam> Params() => new()
    {
        new WorkflowParam { Id = 10, DisplayName = "Name", DataBaseFieldName = "Name" },
        new WorkflowParam { Id = 11, DisplayName = "Run Date", DataBaseFieldName = "RunDate_11", IsTemp = true, IsRemovable = true },
        new WorkflowParam { Id = 13, DisplayName = "Mine", DataBaseFieldName = "UserDefined_x", IsRemovable = true }
    };

    private static WorkflowChangeResult Run(string json, List<WorkflowParam> ps, List<AppProjectWorkFlowActionExDto> cmds = null, System.Func<int, bool> exists = null, IDictionary<string, int> adopted = null)
    {
        var ops = WorkflowChangeApplier.ParseOps(json, out var err);
        Assert.True(ops != null, err);
        return WorkflowChangeApplier.Apply(cmds ?? Commands(), ops, new WorkflowChangeOptions { Parameters = ps, DataTransferSettingExists = exists, AdoptedKeyToId = adopted });
    }

    [Fact]
    public void Remove_param_removes_an_unused_temp_parameter_and_reports_its_field_id()
    {
        var ps = Params();
        var r = Run(@"[{""op"":""remove_param"",""param"":""11""}]", ps);
        Assert.True(r.Ok, r.Error);
        Assert.Equal(new[] { 11 }, r.RemovedParamIds.ToArray());
        Assert.DoesNotContain(ps, p => p.Id == 11);
    }

    [Fact]
    public void Remove_param_refuses_built_in_columns_and_unknown_parameters()
    {
        Assert.Contains("cannot", Run(@"[{""op"":""remove_param"",""param"":""10""}]", Params()).Error);
        Assert.False(Run(@"[{""op"":""remove_param"",""param"":""999""}]", Params()).Ok);
    }

    [Fact]
    public void Remove_param_is_refused_while_a_command_still_uses_it_and_allowed_after_set_sql()
    {
        var used = Commands("select * from t where d = '[RunDate_11]'");
        var r = Run(@"[{""op"":""remove_param"",""param"":""11""}]", Params(), used);
        Assert.False(r.Ok);
        Assert.Contains("PARAM_REFERENCED", r.Error);
        Assert.Contains("103", r.Error);

        var fixedUp = Run(@"[{""op"":""set_sql"",""task"":""103"",""sql"":""select 1""},{""op"":""remove_param"",""param"":""11""}]", Params(), used);
        Assert.True(fixedUp.Ok, fixedUp.Error);
    }

    [Fact]
    public void Remove_param_of_a_param_created_in_the_same_plan_is_a_noop_for_the_database()
    {
        var r = Run(@"[{""op"":""add_param"",""key"":""tmp"",""name"":""Tmp""},{""op"":""remove_param"",""param"":""tmp""}]", Params());
        Assert.True(r.Ok, r.Error);
        Assert.Empty(r.RemovedParamIds);
    }

    [Fact]
    public void Reference_finder_matches_tokens_and_whole_names_but_not_substrings()
    {
        var p = new WorkflowParam { Id = 11, DisplayName = "Run Date", DataBaseFieldName = "RunDate_11" };
        Assert.Single(WorkflowParameterReferences.Find(Commands("where d = [RunDate_11]"), p));
        Assert.Single(WorkflowParameterReferences.Find(Commands("where d = RunDate_11"), p));
        Assert.Empty(WorkflowParameterReferences.Find(Commands("where d = RunDate_110"), p));
        Assert.Empty(WorkflowParameterReferences.Find(Commands("select 1"), p));
    }

    [Fact]
    public void Add_task_accepts_the_new_types_and_binding_types_need_an_existing_setting()
    {
        var ok = Run(@"[{""op"":""add_task"",""key"":""a"",""name"":""Refresh"",""actionType"":49}]", Params());
        Assert.True(ok.Ok, ok.Error);

        var noId = Run(@"[{""op"":""add_task"",""key"":""a"",""name"":""T"",""actionType"":43}]", Params(), exists: id => true);
        Assert.False(noId.Ok);
        Assert.Contains("dataTransferSettingId", noId.Error);

        var missing = Run(@"[{""op"":""add_task"",""key"":""a"",""name"":""T"",""actionType"":59,""dataTransferSettingId"":99}]", Params(), exists: id => id == 7);
        Assert.False(missing.Ok);

        var good = Run(@"[{""op"":""add_task"",""key"":""a"",""name"":""T"",""actionType"":59,""dataTransferSettingId"":7}]", Params(), exists: id => id == 7);
        Assert.True(good.Ok, good.Error);

        var wrong = Run(@"[{""op"":""add_task"",""key"":""a"",""name"":""R"",""actionType"":49,""dataTransferSettingId"":7}]", Params(), exists: id => true);
        Assert.False(wrong.Ok);

        Assert.False(Run(@"[{""op"":""add_task"",""key"":""a"",""name"":""X"",""actionType"":1}]", Params()).Ok);
    }

    [Fact]
    public void Set_binding_changes_only_binding_commands_and_checks_the_setting_exists()
    {
        var cmds = Commands();
        var r = Run(@"[{""op"":""set_binding"",""task"":""104"",""dataTransferSettingId"":8}]", Params(), cmds, id => id == 8);
        Assert.True(r.Ok, r.Error);

        Assert.False(Run(@"[{""op"":""set_binding"",""task"":""104"",""dataTransferSettingId"":9}]", Params(), Commands(), id => id == 8).Ok);
        Assert.False(Run(@"[{""op"":""set_binding"",""task"":""103"",""dataTransferSettingId"":8}]", Params(), Commands(), id => id == 8).Ok);
        Assert.False(Run(@"[{""op"":""set_binding"",""task"":""104"",""dataTransferSettingId"":8}]", Params(), Commands(), exists: null).Ok);
    }
}