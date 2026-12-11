using System.Collections.Generic;
using System.Linq;
using App.BL;
using App.BL.AIAgent.GenericAgent.ConfigPlan;
using App.BL.AIAgent.GenericAgent.WorkflowConfig;
using APP.Components.Dto;
using APP.Components.EntityDto;
using Xunit;

namespace APP.BL.Tests.WorkflowConfig;

public class WorkflowChangeSetTests
{
    private static AppProjectWorkFlowActionExDto Cmd(int id, int type, string name = null, bool root = false, string sql = null)
        => new AppProjectWorkFlowActionExDto
        {
            Id = id, Name = name ?? ("c" + id), ActionType = type, NotificationMessage = sql,
            ActionAttribute = new AppActionAttributeDto
            {
                IsWorkflowRootCommand = root,
                ChildActionList = type == 200 ? new List<ChildTransactionCommandDto>() : null
            }
        };

    private static ChildTransactionCommandDto Edge(int commandId, int sort, string display = "x")
        => new ChildTransactionCommandDto { CommandId = commandId, Sort = sort, CommandDisplay = display };

    /// <summary>root 102 -> [104 composition (Sort 1)]; 103 is an unreferenced SQL command (mirrors the real dev workflow).</summary>
    private static List<AppProjectWorkFlowActionExDto> Sample()
    {
        var root = Cmd(102, 200, "WF", root: true);
        var comp = Cmd(104, 200, "Create Forms");
        var sql = Cmd(103, 42, "_ChildCommand1");
        root.ActionAttribute.ChildActionList.Add(Edge(104, 1, "Create Forms"));
        return new List<AppProjectWorkFlowActionExDto> { root, sql, comp };
    }

    private static List<WorkflowChangeOp> Ops(string json)
    {
        var ops = WorkflowChangeApplier.ParseOps(json, out var err);
        Assert.True(ops != null, err);
        return ops;
    }

    private static List<ChildTransactionCommandDto> Edges(List<AppProjectWorkFlowActionExDto> cmds, int parentId)
        => cmds.First(c => WorkflowChangeApplier.IdOf(c) == parentId).ActionAttribute.ChildActionList.OrderBy(e => e.Sort).ToList();

    [Fact]
    public void Attach_orphan_command_under_root_fixes_the_real_orphan_case()
    {
        var cmds = Sample();
        var r = WorkflowChangeApplier.Apply(cmds, Ops(@"[{""op"":""attach_task"",""task"":""103""}]"));
        Assert.True(r.Ok, r.Error);
        var e = Edges(cmds, 102);
        Assert.Equal(new int?[] { 104, 103 }, e.Select(x => x.CommandId).ToArray());
        Assert.Equal(new int?[] { 1, 2 }, e.Select(x => x.Sort).ToArray());
        Assert.Equal("_ChildCommand1", e[1].CommandDisplay);
        Assert.Empty(WorkflowTreeBuilder.Build(cmds).OrphanCommandIds);
    }

    [Fact]
    public void Add_task_appends_with_temp_id_and_key_can_be_used_later()
    {
        var cmds = Sample();
        var r = WorkflowChangeApplier.Apply(cmds, Ops(@"[
            {""op"":""add_task"",""key"":""stage"",""name"":""Stage"",""actionType"":200},
            {""op"":""add_task"",""key"":""load"",""name"":""Load"",""actionType"":42,""sql"":""SELECT 1"",""parent"":""stage""}]"));
        Assert.True(r.Ok, r.Error);
        Assert.Equal(2, r.NewTasks.Count);
        Assert.All(r.NewTasks, t => Assert.True(t.TempId < 0));
        Assert.Equal(new int?[] { 104, r.KeyToId["stage"] }, Edges(cmds, 102).Select(x => x.CommandId).ToArray());
        var stage = cmds.First(c => WorkflowChangeApplier.IdOf(c) == r.KeyToId["stage"]);
        Assert.Single(stage.ActionAttribute.ChildActionList);
        var load = cmds.First(c => WorkflowChangeApplier.IdOf(c) == r.KeyToId["load"]);
        Assert.Equal("SELECT 1", load.NotificationMessage);   // SQL lives in NotificationMessage, not ActionAttribute.SqlStatement
        Assert.True(string.IsNullOrEmpty(load.ActionAttribute.SqlStatement));
    }

    [Fact]
    public void Add_task_with_position_inserts_and_renumbers()
    {
        var cmds = Sample();
        var r = WorkflowChangeApplier.Apply(cmds, Ops(@"[{""op"":""add_task"",""key"":""a"",""name"":""A"",""actionType"":42,""sql"":""x"",""position"":1}]"));
        Assert.True(r.Ok, r.Error);
        var e = Edges(cmds, 102);
        Assert.Equal(r.KeyToId["a"], e[0].CommandId);
        Assert.Equal(new int?[] { 1, 2 }, e.Select(x => x.Sort).ToArray());
        Assert.Equal(104, e[1].CommandId);
    }

    [Theory]
    [InlineData(@"[{""op"":""add_task"",""key"":""a"",""name"":""A"",""actionType"":1}]", "cannot be created")]
    [InlineData(@"[{""op"":""add_task"",""key"":""A b"",""name"":""A"",""actionType"":42}]", "key is required")]
    [InlineData(@"[{""op"":""add_task"",""key"":""a"",""actionType"":42}]", "name is required")]
    [InlineData(@"[{""op"":""add_task"",""key"":""a"",""name"":""A"",""actionType"":200,""sql"":""x""}]", "sql is only valid")]
    [InlineData(@"[{""op"":""add_task"",""key"":""a"",""name"":""A"",""actionType"":42,""parent"":""103""}]", "not a Composition")]
    [InlineData(@"[{""op"":""set_sql"",""task"":""104"",""sql"":""x""}]", "not an Execute SQL")]
    [InlineData(@"[{""op"":""attach_task"",""task"":""999""}]", "not a command of this Workflow")]
    [InlineData(@"[{""op"":""attach_task"",""task"":""104""}]", "already attached")]
    [InlineData(@"[{""op"":""attach_task"",""task"":""102"",""parent"":""104""}]", "root command cannot be attached")]
    [InlineData(@"[{""op"":""rename_task"",""task"":""102"",""name"":""x""}]", "cannot be renamed")]
    [InlineData(@"[{""op"":""remove_task"",""task"":""102""}]", "root command cannot be removed")]
    [InlineData(@"[{""op"":""set_edge"",""task"":""104""}]", "at least one of")]
    [InlineData(@"[{""op"":""detach"",""task"":""103""}]", "not attached")]
    public void Invalid_operations_are_rejected_with_reason(string json, string expectedFragment)
    {
        var r = WorkflowChangeApplier.Apply(Sample(), Ops(json));
        Assert.False(r.Ok);
        Assert.Contains(expectedFragment, r.Error);
        Assert.Equal(1, r.ErrorIndex);
    }

    [Fact]
    public void Duplicate_key_and_unknown_key_are_rejected()
    {
        var dup = WorkflowChangeApplier.Apply(Sample(), Ops(@"[
            {""op"":""add_task"",""key"":""a"",""name"":""A"",""actionType"":200},
            {""op"":""add_task"",""key"":""a"",""name"":""B"",""actionType"":200}]"));
        Assert.Contains("used twice", dup.Error);
        var unknown = WorkflowChangeApplier.Apply(Sample(), Ops(@"[{""op"":""detach"",""task"":""nope""}]"));
        Assert.Contains("no earlier add_task defines that key", unknown.Error);
    }

    [Fact]
    public void Attach_that_would_create_a_cycle_is_rejected()
    {
        var cmds = Sample();
        // 104 -> 105 (composition); attaching 104 under 105 would loop.
        var c105 = Cmd(105, 200, "Inner");
        cmds.Add(c105);
        cmds.First(c => WorkflowChangeApplier.IdOf(c) == 104).ActionAttribute.ChildActionList.Add(Edge(105, 1));
        var r = WorkflowChangeApplier.Apply(cmds, Ops(@"[{""op"":""attach_task"",""task"":""104"",""parent"":""105""}]"));
        Assert.False(r.Ok);
        Assert.Contains("cycle", r.Error);
    }

    [Fact]
    public void Detach_keeps_command_remove_deletes_it()
    {
        var cmds = Sample();
        var r1 = WorkflowChangeApplier.Apply(cmds, Ops(@"[{""op"":""detach"",""task"":""104""}]"));
        Assert.True(r1.Ok, r1.Error);
        Assert.Empty(Edges(cmds, 102));
        Assert.Contains(cmds, c => WorkflowChangeApplier.IdOf(c) == 104);
        Assert.Equal(new[] { 104, 103 }.OrderBy(x => x), WorkflowTreeBuilder.Build(cmds).OrphanCommandIds.OrderBy(x => x));

        var cmds2 = Sample();
        var r2 = WorkflowChangeApplier.Apply(cmds2, Ops(@"[{""op"":""remove_task"",""task"":""104""}]"));
        Assert.True(r2.Ok, r2.Error);
        Assert.DoesNotContain(cmds2, c => WorkflowChangeApplier.IdOf(c) == 104);
        Assert.Empty(Edges(cmds2, 102));
        Assert.Equal(new[] { 104 }, r2.RemovedCommandIds);
    }

    [Fact]
    public void Remove_composition_with_children_requires_children_removed_first()
    {
        var cmds = Sample();
        cmds.First(c => WorkflowChangeApplier.IdOf(c) == 104).ActionAttribute.ChildActionList.Add(Edge(103, 1));
        var bad = WorkflowChangeApplier.Apply(cmds, Ops(@"[{""op"":""remove_task"",""task"":""104""}]"));
        Assert.Contains("still has child edges", bad.Error);

        var ok = WorkflowChangeApplier.Apply(cmds, Ops(@"[{""op"":""remove_task"",""task"":""103""},{""op"":""remove_task"",""task"":""104""}]"));
        Assert.True(ok.Ok, ok.Error);
        Assert.Equal(new[] { 103, 104 }, ok.RemovedCommandIds.OrderBy(x => x));
    }

    [Fact]
    public void Reorder_requires_a_complete_permutation_and_renumbers_sort()
    {
        var cmds = Sample();
        WorkflowChangeApplier.Apply(cmds, Ops(@"[{""op"":""attach_task"",""task"":""103""}]"));
        var partial = WorkflowChangeApplier.Apply(cmds, Ops(@"[{""op"":""reorder"",""order"":[""103""]}]"));
        Assert.Contains("every current task", partial.Error);

        var ok = WorkflowChangeApplier.Apply(cmds, Ops(@"[{""op"":""reorder"",""order"":[""103"",""104""]}]"));
        Assert.True(ok.Ok, ok.Error);
        var e = Edges(cmds, 102);
        Assert.Equal(new int?[] { 103, 104 }, e.Select(x => x.CommandId).ToArray());
        Assert.Equal(new int?[] { 1, 2 }, e.Select(x => x.Sort).ToArray());
    }

    [Fact]
    public void Reorder_refuses_parents_with_external_edges()
    {
        var cmds = Sample();
        cmds[0].ActionAttribute.ChildActionList.Add(new ChildTransactionCommandDto { CommandId = 7, ExternalTransactionId = 99, Sort = 2, CommandDisplay = "External: t" });
        var r = WorkflowChangeApplier.Apply(cmds, Ops(@"[{""op"":""reorder"",""order"":[""104""]}]"));
        Assert.Contains("external Transaction edges", r.Error);
    }

    [Fact]
    public void Set_edge_sql_and_rename_update_the_right_fields()
    {
        var cmds = Sample();
        var r = WorkflowChangeApplier.Apply(cmds, Ops(@"[
            {""op"":""set_edge"",""task"":""104"",""skip"":true,""continueOnError"":true,""predictValue"":2},
            {""op"":""set_sql"",""task"":""103"",""sql"":""UPDATE t SET a=1""},
            {""op"":""rename_task"",""task"":""104"",""name"":""Renamed""}]"));
        Assert.True(r.Ok, r.Error);
        var edge = Edges(cmds, 102).Single();
        Assert.True(edge.IsSkip);
        Assert.True(edge.IsGoToNextCommandWithError);
        Assert.Equal(2, edge.PredictValue);
        Assert.Equal("Renamed", edge.CommandDisplay);
        Assert.Equal("UPDATE t SET a=1", cmds.First(c => WorkflowChangeApplier.IdOf(c) == 103).NotificationMessage);
        Assert.Equal("Renamed", cmds.First(c => WorkflowChangeApplier.IdOf(c) == 104).Name);
    }

    [Fact]
    public void Resume_adopts_commands_created_by_an_interrupted_apply()
    {
        // Phase 1 of an earlier attempt created command 500 for key "a"; the real reloaded list already contains it.
        var cmds = Sample();
        cmds.Add(Cmd(500, 42, "stale-name", sql: ""));
        var r = WorkflowChangeApplier.Apply(cmds,
            Ops(@"[{""op"":""add_task"",""key"":""a"",""name"":""A"",""actionType"":42,""sql"":""SELECT 1""}]"),
            new WorkflowChangeOptions { AdoptedKeyToId = new Dictionary<string, int> { ["a"] = 500 } });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(500, r.KeyToId["a"]);
        Assert.Equal(4, cmds.Count);                       // nothing new added to the list
        Assert.Equal("A", cmds.Last().Name);
        Assert.Equal(500, Edges(cmds, 102).Last().CommandId);
    }

    [Fact]
    public void Resume_with_missing_adopted_command_fails_clearly()
    {
        var r = WorkflowChangeApplier.Apply(Sample(),
            Ops(@"[{""op"":""add_task"",""key"":""a"",""name"":""A"",""actionType"":200}]"),
            new WorkflowChangeOptions { AdoptedKeyToId = new Dictionary<string, int> { ["a"] = 777 } });
        Assert.Contains("no longer exists", r.Error);
    }

    [Fact]
    public void Clone_isolates_preview_from_the_original()
    {
        var original = Sample();
        var before = WorkflowRevision.Compute(original);
        var clone = WorkflowChangeApplier.Clone(original);
        var r = WorkflowChangeApplier.Apply(clone, Ops(@"[{""op"":""attach_task"",""task"":""103""},{""op"":""add_task"",""key"":""n"",""name"":""N"",""actionType"":200}]"));
        Assert.True(r.Ok, r.Error);
        Assert.Equal(before, WorkflowRevision.Compute(original));
        Assert.NotEqual(before, WorkflowRevision.Compute(clone));
        Assert.Single(original[0].ActionAttribute.ChildActionList);
    }

    [Fact]
    public void Revision_is_stable_order_independent_and_sensitive_to_content()
    {
        var a = Sample();
        var b = Sample(); b.Reverse();
        Assert.Equal(WorkflowRevision.Compute(a), WorkflowRevision.Compute(b));

        var c = Sample();
        c.First(x => WorkflowChangeApplier.IdOf(x) == 103).NotificationMessage = "SELECT 2";
        Assert.NotEqual(WorkflowRevision.Compute(a), WorkflowRevision.Compute(c));

        // Excluding commands created by an interrupted apply restores the original base revision.
        var d = Sample(); d.Add(Cmd(500, 200));
        Assert.Equal(WorkflowRevision.Compute(a), WorkflowRevision.Compute(d, new HashSet<int> { 500 }));
    }

    [Fact]
    public void Preview_validation_reports_new_errors_for_empty_sql_task()
    {
        var cmds = Sample();
        var before = WorkflowValidator.Validate(cmds);
        var sim = WorkflowChangeApplier.Clone(cmds);
        WorkflowChangeApplier.Apply(sim, Ops(@"[{""op"":""add_task"",""key"":""s"",""name"":""S"",""actionType"":42,""sql"":""""}]"));
        var after = WorkflowValidator.Validate(sim);
        Assert.DoesNotContain(before, i => i.Severity == "error" && i.Code == "SQL_EMPTY");
        Assert.Contains(after, i => i.Severity == "error" && i.Code == "SQL_EMPTY");
    }

    [Fact]
    public void Plan_hash_binds_identity_object_revision_and_operations()
    {
        var ops = @"[{""op"":""attach_task"",""task"":""103""}]";
        var h = AgentConfigPlanStore.ComputeHash("plan-1", "app-workflow-configurator", 14802, "workflow", 2380, "rev1", ops);
        Assert.Equal(h, AgentConfigPlanStore.ComputeHash("plan-1", "app-workflow-configurator", 14802, "workflow", 2380, "rev1", ops));
        Assert.NotEqual(h, AgentConfigPlanStore.ComputeHash("plan-2", "app-workflow-configurator", 14802, "workflow", 2380, "rev1", ops));
        Assert.NotEqual(h, AgentConfigPlanStore.ComputeHash("plan-1", "app-workflow-configurator", 1, "workflow", 2380, "rev1", ops));
        Assert.NotEqual(h, AgentConfigPlanStore.ComputeHash("plan-1", "app-workflow-configurator", 14802, "workflow", 1, "rev1", ops));
        Assert.NotEqual(h, AgentConfigPlanStore.ComputeHash("plan-1", "app-workflow-configurator", 14802, "workflow", 2380, "rev2", ops));
        Assert.NotEqual(h, AgentConfigPlanStore.ComputeHash("plan-1", "app-workflow-configurator", 14802, "workflow", 2380, "rev1", ops.Replace("103", "104")));
    }

    [Fact]
    public void ParseOps_validates_shape_and_size()
    {
        Assert.Null(WorkflowChangeApplier.ParseOps("", out var e1)); Assert.Contains("required", e1);
        Assert.Null(WorkflowChangeApplier.ParseOps("not json", out var e2)); Assert.Contains("not valid", e2);
        Assert.Null(WorkflowChangeApplier.ParseOps("[]", out var e3)); Assert.Contains("at least one", e3);
        Assert.Null(WorkflowChangeApplier.ParseOps(@"[{""op"":""drop_database""}]", out var e4)); Assert.Contains("unknown op", e4);
        var many = "[" + string.Join(",", Enumerable.Repeat(@"{""op"":""detach"",""task"":""1""}", WorkflowChangeApplier.MaxOps + 1)) + "]";
        Assert.Null(WorkflowChangeApplier.ParseOps(many, out var e5)); Assert.Contains("At most", e5);
        var ok = WorkflowChangeApplier.ParseOps(@"[{""op"":"" Attach_Task "",""task"":""1""}]", out _);
        Assert.Equal("attach_task", ok![0].Op);
    }

    [Fact]
    public void Step_summaries_show_the_sql_so_the_user_sees_what_they_approve()
    {
        var cmds = Sample();
        var r = WorkflowChangeApplier.Apply(cmds, Ops(@"[{""op"":""set_sql"",""task"":""103"",""sql"":""SELECT   GETDATE()\n AS CurrentDateTime;""},
            {""op"":""add_task"",""key"":""a"",""name"":""A"",""actionType"":42,""sql"":""UPDATE t SET x = 1""}]"));
        Assert.True(r.Ok, r.Error);
        Assert.Contains("SELECT GETDATE() AS CurrentDateTime;", r.Steps[0].Summary);   // whitespace collapsed to one line
        Assert.Contains("UPDATE t SET x = 1", r.Steps[1].Summary);
        Assert.EndsWith("…", WorkflowChangeApplier.SqlPreview(new string('x', 500)));
    }

    [Fact]
    public void Missing_op_field_gets_a_specific_message()
    {
        // Real chat: the model sent [{"task":103,"parent":102}] without "op".
        Assert.Null(WorkflowChangeApplier.ParseOps(@"[{""task"":103,""parent"":102}]", out var err));
        Assert.Contains("\"op\" field is missing", err);
    }

    [Fact]
    public void Contract_marks_plan_tools_implemented_and_unbuilt_tools_planned()
    {
        string Status(string tool) => WorkflowContractCatalog.ToolInventory.First(t => t.Tool == tool).Status;
        Assert.Equal("implemented", Status("workflow_plan_configuration"));
        Assert.Equal("implemented", Status("workflow_apply_configuration_plan"));
        Assert.Equal("implemented", Status("workflow_get_configuration_plan"));
        Assert.DoesNotContain(WorkflowContractCatalog.ToolInventory, t => t.Tool == "workflow_create_workflow");   // creation is an op of the plan, not a separate tool
        Assert.Equal("implemented", Status("workflow_config_one_task"));
        Assert.Equal("implemented", Status("workflow_get_scheduler"));
        Assert.Equal("implemented", Status("workflow_setup_scheduler"));
        Assert.Equal("implemented", Status("workflow_set_scheduler_status"));
        Assert.Equal("implemented", Status("workflow_run_scheduler_now"));
    }

    // ── create_workflow ────────────────────────────────────────────────────

    private static List<AppProjectWorkFlowActionExDto> SyntheticNewWorkflow()
    {
        var root = WorkflowDefinitionFactory.NewRootCommand("Nightly load");
        root.Id = -1_000_000;
        return new List<AppProjectWorkFlowActionExDto> { root };
    }

    [Fact]
    public void New_root_command_matches_the_editors_default_root()
    {
        var root = WorkflowDefinitionFactory.NewRootCommand("  Nightly load ");
        Assert.Equal("Nightly load", root.Name);
        Assert.Equal(200, root.ActionType);
        Assert.Null(root.Id);   // null = insert (Id 0 would be treated as an update and never persist)
        Assert.True(root.ActionAttribute.IsWorkflowRootCommand);
        Assert.True(root.ActionAttribute.LinkToUI);
        Assert.True(root.ActionAttribute.IsShowOnTopMenu);
        Assert.Empty(root.ActionAttribute.ChildActionList);
        Assert.NotEqual(System.Guid.Empty, root.ActionGuid);
        Assert.Equal("RootCommand", WorkflowDefinitionFactory.NewRootCommand(" ").Name);
    }

    [Fact]
    public void Create_workflow_then_add_tasks_previews_on_the_synthetic_root()
    {
        var cmds = SyntheticNewWorkflow();
        var r = WorkflowChangeApplier.Apply(cmds, Ops(@"[
            {""op"":""create_workflow"",""name"":""Nightly load"",""applicationId"":7},
            {""op"":""add_task"",""key"":""load"",""name"":""Load"",""actionType"":42,""sql"":""SELECT 1""}]"));
        Assert.True(r.Ok, r.Error);
        Assert.Equal(2, r.Steps.Count);
        Assert.Contains("Create new Workflow 'Nightly load' in Application 7", r.Steps[0].Summary);
        Assert.Single(r.NewTasks);
        Assert.Single(Edges(cmds, -1_000_000));
        Assert.Contains("top-level task 'Load'", r.Steps[1].Summary);
        Assert.Contains("Tasks list", r.Steps[1].Summary);
        Assert.DoesNotContain("-1000000", r.Steps[1].Summary);
        Assert.DoesNotContain("under command", r.Steps[1].Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Attach_under_root_summary_reads_as_add_top_level_task()
    {
        var cmds = Sample();
        var r = WorkflowChangeApplier.Apply(cmds, Ops(@"[{""op"":""attach_task"",""task"":""103""}]"));
        Assert.True(r.Ok, r.Error);
        Assert.Contains("Add top-level task '_ChildCommand1' to the Tasks list", r.Steps[0].Summary);
        Assert.DoesNotContain("Attach existing", r.Steps[0].Summary);
        Assert.DoesNotContain("command 102", r.Steps[0].Summary);
        Assert.DoesNotContain("at Sort", r.Steps[0].Summary);
    }

    [Fact]
    public void Create_workflow_must_be_first_named_and_use_a_valid_application()
    {
        var cmds = SyntheticNewWorkflow();
        var notFirst = WorkflowChangeApplier.Apply(cmds, Ops(@"[{""op"":""add_task"",""key"":""a"",""name"":""A"",""actionType"":200},{""op"":""create_workflow"",""name"":""X""}]"));
        Assert.False(notFirst.Ok);
        Assert.Contains("first operation", notFirst.Error);

        Assert.False(WorkflowChangeApplier.Apply(SyntheticNewWorkflow(), Ops(@"[{""op"":""create_workflow""}]")).Ok);
        Assert.False(WorkflowChangeApplier.Apply(SyntheticNewWorkflow(), Ops(@"[{""op"":""create_workflow"",""name"":""X"",""applicationId"":0}]")).Ok);
        var twice = WorkflowChangeApplier.Apply(SyntheticNewWorkflow(), Ops(@"[{""op"":""create_workflow"",""name"":""X""},{""op"":""create_workflow"",""name"":""Y""}]"));
        Assert.False(twice.Ok);
    }

    [Fact]
    public void Create_workflow_without_application_says_so()
    {
        var r = WorkflowChangeApplier.Apply(SyntheticNewWorkflow(), Ops(@"[{""op"":""create_workflow"",""name"":""X""}]"));
        Assert.True(r.Ok, r.Error);
        Assert.Contains("no Application", r.Steps[0].Summary);
    }

    // ── external Transaction tasks ─────────────────────────────────────────

    private static WorkflowChangeOptions ExternalWorld(int? self = 2380)
        => new WorkflowChangeOptions
        {
            WorkflowTransactionId = self,
            ExternalCommands = tx => tx == 555
                ? new List<AppProjectWorkFlowActionExDto> { Cmd(7, 42, "Refresh stock", sql: "SELECT 1") }
                : null
        };

    [Fact]
    public void Attach_external_adds_the_editors_edge_shape()
    {
        var cmds = Sample();
        var r = WorkflowChangeApplier.Apply(cmds, Ops(@"[{""op"":""attach_external"",""transaction"":555,""task"":""7""}]"), ExternalWorld());
        Assert.True(r.Ok, r.Error);
        Assert.Equal(1, r.ExternalEdgesAdded);
        var e = Edges(cmds, 102).Last();
        Assert.Equal((555, 7, 2, "External: Refresh stock"), (e.ExternalTransactionId, e.CommandId, e.Sort, e.CommandDisplay));
        Assert.Contains("linked peer task 'Refresh stock'", r.Steps[0].Summary);
        Assert.Contains("Form 555", r.Steps[0].Summary);
        // an external edge is not a local child: the local tree walk and local detach/rename never touch it
        Assert.Single(Edges(cmds, 102).Where(x => x.ExternalTransactionId == null));
    }

    [Fact]
    public void Attach_external_rejects_bad_targets_and_duplicates()
    {
        string Fail(string json, WorkflowChangeOptions o = null)
        {
            var r = WorkflowChangeApplier.Apply(Sample(), Ops(json), o ?? ExternalWorld());
            Assert.False(r.Ok);
            return r.Error;
        }
        Assert.Contains("does not exist", Fail(@"[{""op"":""attach_external"",""transaction"":999,""task"":""7""}]"));
        Assert.Contains("not defined in Transaction 555", Fail(@"[{""op"":""attach_external"",""transaction"":555,""task"":""8""}]"));
        Assert.Contains("itself", Fail(@"[{""op"":""attach_external"",""transaction"":2380,""task"":""7""}]"));
        Assert.Contains("transaction is required", Fail(@"[{""op"":""attach_external"",""task"":""7""}]"));
        Assert.Contains("cannot be resolved", Fail(@"[{""op"":""attach_external"",""transaction"":555,""task"":""7""}]", new WorkflowChangeOptions()));
        Assert.Contains("already attached", Fail(@"[{""op"":""attach_external"",""transaction"":555,""task"":""7""},{""op"":""attach_external"",""transaction"":555,""task"":""7""}]"));
    }

    [Fact]
    public void Detach_external_removes_only_the_matching_external_edge()
    {
        var cmds = Sample();
        var r = WorkflowChangeApplier.Apply(cmds, Ops(@"[{""op"":""attach_external"",""transaction"":555,""task"":""7""},{""op"":""detach_external"",""transaction"":555,""task"":""7""}]"), ExternalWorld());
        Assert.True(r.Ok, r.Error);
        Assert.Equal(new int?[] { 104 }, Edges(cmds, 102).Select(x => x.CommandId).ToArray());

        var none = WorkflowChangeApplier.Apply(Sample(), Ops(@"[{""op"":""detach_external"",""transaction"":555,""task"":""7""}]"), ExternalWorld());
        Assert.False(none.Ok);
        Assert.Contains("not attached", none.Error);
    }

    [Fact]
    public void Publish_to_menu_previews_the_menu_and_refuses_moving_application()
    {
        var cmds = Sample();
        var ok = WorkflowChangeApplier.Apply(cmds, Ops(@"[{""op"":""publish_to_menu"",""applicationId"":3}]"), new WorkflowChangeOptions { CurrentApplicationId = 3 });
        Assert.True(ok.Ok, ok.Error);
        Assert.Equal(3, cmds.Count);
        Assert.Contains("navigation menu", ok.Steps[0].Summary);

        var moved = WorkflowChangeApplier.Apply(Sample(), Ops(@"[{""op"":""publish_to_menu"",""applicationId"":9}]"), new WorkflowChangeOptions { CurrentApplicationId = 3 });
        Assert.False(moved.Ok);
        Assert.Contains("belongs to Application 3", moved.Error);
    }

    [Fact]
    public void Start_trigger_accepts_a_safe_schedule_and_rejects_an_unsafe_name()
    {
        var ok = WorkflowChangeApplier.Apply(Sample(), Ops(@"[{""op"":""upsert_start_trigger"",""name"":""Nightly Import"",""scheduleType"":""daily"",""startTime"":""09:00"",""repeatEvery"":""1""}]"));
        Assert.True(ok.Ok, ok.Error);
        Assert.Contains("Nightly Import", ok.Steps[0].Summary);

        var bad = WorkflowChangeApplier.Apply(Sample(), Ops(@"[{""op"":""upsert_start_trigger"",""name"":""a&b"",""scheduleType"":""DAILY"",""startTime"":""09:00""}]"));
        Assert.False(bad.Ok);
    }

    [Fact]
    public void Add_task_71_binds_RestApiDbImportSetting_and_Iteration_KEY_param_maps()
    {
        var opts = new WorkflowChangeOptions { ApiTableImportSettingExists = id => id == 57 };
        var r = WorkflowChangeApplier.Apply(Sample(), Ops(@"[{""op"":""add_task"",""key"":""imp"",""name"":""execute import setting"",""actionType"":71,""restApiDbImportSettingId"":57,""queryParamMappingsJson"":""{\""referenceid\"":-1}""}]"), opts);
        Assert.True(r.Ok, r.Error);
        var cmd = r.Commands.First(c => WorkflowChangeApplier.IdOf(c) == r.KeyToId["imp"]);
        Assert.Equal(71, cmd.ActionType);
        Assert.Equal(57, cmd.ActionAttribute.RestApiDbImportSettingId);
        Assert.Single(cmd.ActionAttribute.QueryParamMappingList);
        Assert.Equal("referenceid", cmd.ActionAttribute.QueryParamMappingList[0].Key);
        Assert.Equal(-1, cmd.ActionAttribute.QueryParamMappingList[0].Value);
        Assert.Contains("Import Setting 57", r.Steps[0].Summary);
    }

    [Fact]
    public void Add_task_71_refuses_missing_or_non_import_setting()
    {
        var missing = WorkflowChangeApplier.Apply(Sample(), Ops(@"[{""op"":""add_task"",""key"":""imp"",""name"":""x"",""actionType"":71}]"),
            new WorkflowChangeOptions { ApiTableImportSettingExists = _ => true });
        Assert.False(missing.Ok);
        Assert.Contains("restApiDbImportSettingId", missing.Error);

        var bad = WorkflowChangeApplier.Apply(Sample(), Ops(@"[{""op"":""add_task"",""key"":""imp"",""name"":""x"",""actionType"":71,""restApiDbImportSettingId"":99}]"),
            new WorkflowChangeOptions { ApiTableImportSettingExists = id => false });
        Assert.False(bad.Ok);
        Assert.Contains("ApiTableImportSetting", bad.Error);
    }

    [Fact]
    public void Add_task_66_allows_scaffold_without_jsonImportSettingId_or_filePath()
    {
        var r = WorkflowChangeApplier.Apply(Sample(), Ops(
            @"[{""op"":""add_task"",""key"":""import_json_task"",""name"":""Import JSON Data"",""actionType"":66}]"));
        Assert.True(r.Ok, r.Error);
        var cmd = r.Commands.First(c => WorkflowChangeApplier.IdOf(c) == r.KeyToId["import_json_task"]);
        Assert.Equal(66, cmd.ActionType);
        Assert.Null(cmd.ActionAttribute.JsonImportSettingId);
        Assert.True(string.IsNullOrWhiteSpace(cmd.ActionAttribute.FilePath));
        Assert.Contains(r.NewTasks, t => t.Key == "import_json_task" && t.ActionType == 66);
    }

    [Fact]
    public void Add_task_66_binds_jsonImportSettingId_and_filePath_when_provided()
    {
        var opts = new WorkflowChangeOptions { JsonFileTableImportSettingExists = id => id == 12 };
        var r = WorkflowChangeApplier.Apply(Sample(), Ops(
            @"[{""op"":""add_task"",""key"":""imp"",""name"":""Import"",""actionType"":66,""jsonImportSettingId"":12,""filePath"":""C:\\data\\a.json""}]"), opts);
        Assert.True(r.Ok, r.Error);
        var cmd = r.Commands.First(c => WorkflowChangeApplier.IdOf(c) == r.KeyToId["imp"]);
        Assert.Equal(12, cmd.ActionAttribute.JsonImportSettingId);
        Assert.Equal(@"C:\data\a.json", cmd.ActionAttribute.FilePath);
    }
}
