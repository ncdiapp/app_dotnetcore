using App.BL.AIAgent.GenericAgent.WorkflowConfig;
using APP.Components.EntityDto;

namespace APP.BL.Tests.WorkflowConfig;

public class WorkflowValidatorTests
{
    private static AppProjectWorkFlowActionExDto Cmd(int id, int actionType, string name = "c", bool root = false)
        => new AppProjectWorkFlowActionExDto
        {
            Id = id,
            Name = name,
            ActionType = actionType,
            ActionAttribute = new AppActionAttributeDto
            {
                IsWorkflowRootCommand = root,
                ChildActionList = actionType == 200 ? new List<ChildTransactionCommandDto>() : null
            }
        };

    private static ChildTransactionCommandDto Edge(int commandId, int sort, string display = "x", int? external = null)
        => new ChildTransactionCommandDto { CommandId = commandId, Sort = sort, CommandDisplay = display, ExternalTransactionId = external };

    private static string[] Codes(IEnumerable<WorkflowIssue> issues, string severity = "error")
        => issues.Where(i => i.Severity == severity).Select(i => i.Code).OrderBy(c => c).ToArray();

    [Fact]
    public void Empty_workflow_reports_missing_root()
    {
        var issues = WorkflowValidator.Validate(new List<AppProjectWorkFlowActionExDto>());
        Assert.Contains("ROOT_MISSING", Codes(issues));
    }

    [Fact]
    public void Valid_simple_tree_has_no_errors()
    {
        var root = Cmd(1, 200, "root", root: true);
        var sql = Cmd(2, 42, "sql");
        sql.NotificationMessage = "UPDATE t SET a = 1";
        root.ActionAttribute.ChildActionList.Add(Edge(2, 1));
        var issues = WorkflowValidator.Validate(new[] { root, sql });
        Assert.Empty(Codes(issues));
    }

    [Fact]
    public void Sql_stored_in_legacy_attribute_is_flagged()
    {
        var root = Cmd(1, 200, root: true);
        var sql = Cmd(2, 42);
        sql.ActionAttribute.SqlStatement = "SELECT 1";
        root.ActionAttribute.ChildActionList.Add(Edge(2, 1));
        var issues = WorkflowValidator.Validate(new[] { root, sql });
        Assert.Contains("SQL_FIELD_MISMATCH", Codes(issues));
    }

    [Fact]
    public void Call_api_without_data_transfer_binding_is_flagged()
    {
        var root = Cmd(1, 200, root: true);
        var api = Cmd(2, 59);
        root.ActionAttribute.ChildActionList.Add(Edge(2, 1));
        var issues = WorkflowValidator.Validate(new[] { root, api });
        Assert.Contains("API_BINDING_MISSING", Codes(issues));

        api.DataTransferSettingId = 77;
        Assert.DoesNotContain("API_BINDING_MISSING", Codes(WorkflowValidator.Validate(new[] { root, api })));
    }

    [Fact]
    public void Unsupported_action_type_is_an_error_and_ui_types_a_warning()
    {
        var root = Cmd(1, 200, root: true);
        var shopify = Cmd(2, 83);
        var uiWindow = Cmd(3, 51);
        root.ActionAttribute.ChildActionList.Add(Edge(2, 1));
        root.ActionAttribute.ChildActionList.Add(Edge(3, 2));
        var issues = WorkflowValidator.Validate(new[] { root, shopify, uiWindow });
        Assert.Contains("ACTION_TYPE_UNSUPPORTED", Codes(issues));
        Assert.Contains("ACTION_TYPE_NOT_FOR_WORKFLOW", Codes(issues, "warning"));
    }

    [Fact]
    public void Dangling_and_empty_display_edges_are_flagged()
    {
        var root = Cmd(1, 200, root: true);
        root.ActionAttribute.ChildActionList.Add(Edge(99, 1));
        var ok = Cmd(2, 49);
        root.ActionAttribute.ChildActionList.Add(Edge(2, 2, display: ""));
        var codes = Codes(WorkflowValidator.Validate(new[] { root, ok }));
        Assert.Contains("EDGE_DANGLING", codes);
        Assert.Contains("EDGE_DISPLAY_EMPTY", codes);
    }

    [Fact]
    public void Cycle_is_detected_without_infinite_recursion()
    {
        var root = Cmd(1, 200, root: true);
        var a = Cmd(2, 200);
        root.ActionAttribute.ChildActionList.Add(Edge(2, 1));
        a.ActionAttribute.ChildActionList.Add(Edge(1, 1));
        var issues = WorkflowValidator.Validate(new[] { root, a });
        Assert.Contains("CYCLE", Codes(issues));
    }

    [Fact]
    public void Same_command_on_two_edges_is_not_a_cycle()
    {
        var root = Cmd(1, 200, root: true);
        var save = Cmd(2, 49);
        root.ActionAttribute.ChildActionList.Add(Edge(2, 1));
        root.ActionAttribute.ChildActionList.Add(Edge(2, 2));
        Assert.Empty(Codes(WorkflowValidator.Validate(new[] { root, save })));
    }

    [Fact]
    public void Duplicate_sort_and_predict_without_switch_are_warnings()
    {
        var root = Cmd(1, 200, root: true);
        var a = Cmd(2, 49);
        var b = Cmd(3, 50);
        root.ActionAttribute.ChildActionList.Add(Edge(2, 1));
        var e2 = Edge(3, 1);
        e2.PredictValue = 5;
        root.ActionAttribute.ChildActionList.Add(e2);
        var warnings = Codes(WorkflowValidator.Validate(new[] { root, a, b }), "warning");
        Assert.Contains("DUPLICATE_SORT", warnings);
        Assert.Contains("PREDICT_WITHOUT_SWITCH", warnings);
    }

    [Fact]
    public void External_edges_resolve_through_resolver_and_report_missing()
    {
        var root = Cmd(1, 200, root: true);
        root.ActionAttribute.ChildActionList.Add(Edge(10, 1, external: 500));
        root.ActionAttribute.ChildActionList.Add(Edge(11, 2, external: 501));
        root.ActionAttribute.ChildActionList.Add(Edge(12, 3, external: 500));

        var ext = Cmd(10, 49, "ext-save");
        IReadOnlyList<AppProjectWorkFlowActionExDto>? Resolve(int tid)
            => tid == 500 ? new[] { ext } : null;

        var issues = WorkflowValidator.Validate(new[] { root }, Resolve);
        var codes = Codes(issues);
        Assert.Contains("EXTERNAL_TRANSACTION_MISSING", codes); // 501
        Assert.Contains("EXTERNAL_COMMAND_MISSING", codes);     // 12 not in 500
        Assert.Contains("EXTERNAL_TASK_CONTEXT", Codes(issues, "info"));
    }

    [Theory]
    [InlineData(1, "BATCH_DATASET_INCOMPLETE")]
    [InlineData(2, "BATCH_SEARCH_INCOMPLETE")]
    [InlineData(3, "BATCH_CHILDUNIT_INCOMPLETE")]
    [InlineData(null, "BATCH_SOURCE_MISSING")]
    public void Incomplete_batch_sources_are_flagged(int? source, string expected)
    {
        var root = Cmd(1, 200, root: true);
        var b = Cmd(2, 49);
        b.ActionAttribute.IsBatchCommand = true;
        b.ActionAttribute.BatchCommandSourceFromType = source;
        root.ActionAttribute.ChildActionList.Add(Edge(2, 1));
        Assert.Contains(expected, Codes(WorkflowValidator.Validate(new[] { root, b })));
    }

    [Fact]
    public void Rest_import_with_setting_id_is_valid_and_does_not_claim_sample_only()
    {
        var root = Cmd(1, 200, root: true);
        var imp = Cmd(2, 71);
        imp.ActionAttribute.RestApiDbImportSettingId = 9;
        root.ActionAttribute.ChildActionList.Add(Edge(2, 1));
        var issues = WorkflowValidator.Validate(new[] { root, imp });
        Assert.Empty(Codes(issues));
        Assert.DoesNotContain("REST_IMPORT_USES_SAMPLE", Codes(issues, "warning"));
        Assert.DoesNotContain("REST_IMPORT_USES_SAMPLE", Codes(issues, "info"));
        // Empty QueryParamMappingList alone is not a pure-validator warning (required params need DB).
        Assert.DoesNotContain("REST_API_PARAM_UNMAPPED", Codes(issues, "warning"));
    }

    [Fact]
    public void Rest_import_unmapped_query_param_row_is_a_warning()
    {
        var root = Cmd(1, 200, root: true);
        var imp = Cmd(2, 71);
        imp.ActionAttribute.RestApiDbImportSettingId = 9;
        imp.ActionAttribute.QueryParamMappingList = new List<KeyValuePair<string, int?>>
        {
            new("referenceid", null)
        };
        root.ActionAttribute.ChildActionList.Add(Edge(2, 1));
        var issues = WorkflowValidator.Validate(new[] { root, imp });
        Assert.Empty(Codes(issues));
        Assert.Contains("REST_API_PARAM_UNMAPPED", Codes(issues, "warning"));
    }

    [Fact]
    public void Rest_import_iteration_key_without_loop_is_a_warning()
    {
        var root = Cmd(1, 200, root: true);
        var imp = Cmd(2, 71);
        imp.ActionAttribute.RestApiDbImportSettingId = 9;
        imp.ActionAttribute.QueryParamMappingList = new List<KeyValuePair<string, int?>>
        {
            new("referenceid", -1)
        };
        root.ActionAttribute.ChildActionList.Add(Edge(2, 1));
        var issues = WorkflowValidator.Validate(new[] { root, imp });
        Assert.Contains("REST_IMPORT_KEY_WITHOUT_ITERATION", Codes(issues, "warning"));
        Assert.False(WorkflowValidator.IsUnderIterationMainLoop(new[] { root, imp }, 2));
    }

    [Fact]
    public void Rest_import_iteration_key_under_loop_is_ok()
    {
        var root = Cmd(1, 200, root: true);
        root.ActionAttribute.IsBatchCommand = true;
        root.ActionAttribute.BatchCommandSourceFromType = 1;
        root.ActionAttribute.BatchCommandDataSetId = 10;
        root.ActionAttribute.BatchCommandSourceDataSetFieldName = "ReferenceId";
        var imp = Cmd(2, 71);
        imp.ActionAttribute.RestApiDbImportSettingId = 9;
        imp.ActionAttribute.QueryParamMappingList = new List<KeyValuePair<string, int?>>
        {
            new("referenceid", -1)
        };
        root.ActionAttribute.ChildActionList.Add(Edge(2, 1));
        var issues = WorkflowValidator.Validate(new[] { root, imp });
        Assert.Empty(Codes(issues));
        Assert.DoesNotContain("REST_IMPORT_KEY_WITHOUT_ITERATION", Codes(issues, "warning"));
        Assert.DoesNotContain("REST_API_PARAM_UNMAPPED", Codes(issues, "warning"));
        Assert.True(WorkflowValidator.IsUnderIterationMainLoop(new[] { root, imp }, 2));
        Assert.True(WorkflowValidator.IsRestApiParamMapped(imp.ActionAttribute.QueryParamMappingList, "referenceid"));
    }

    [Fact]
    public void Rest_import_without_setting_id_is_an_error()
    {
        var root = Cmd(1, 200, root: true);
        var imp = Cmd(2, 71);
        root.ActionAttribute.ChildActionList.Add(Edge(2, 1));
        Assert.Contains("IMPORT_SETTING_MISSING", Codes(WorkflowValidator.Validate(new[] { root, imp })));
    }

    [Fact]
    public void Json_import_without_setting_or_path_is_an_error_but_deferred_for_new_scaffold_temp_ids()
    {
        var root = Cmd(1, 200, root: true);
        var imp = Cmd(-5, 66, "Import JSON Data");
        root.ActionAttribute.ChildActionList.Add(Edge(-5, 1));
        var issues = WorkflowValidator.Validate(new[] { root, imp });
        Assert.Contains("IMPORT_SETTING_MISSING", Codes(issues));
        Assert.Contains("IMPORT_FILEPATH_MISSING", Codes(issues));

        var newImportIds = new HashSet<int> { -5 };
        Assert.All(
            issues.Where(i => i.Severity == "error"
                && (i.Code == "IMPORT_SETTING_MISSING" || i.Code == "IMPORT_FILEPATH_MISSING")),
            i => Assert.True(WorkflowValidator.IsDeferredImportScaffoldError(i, newImportIds)));

        // Existing saved Import command (positive id) is NOT deferred — clearing bind still blocks the plan.
        var existingIssue = issues.First(i => i.Code == "IMPORT_SETTING_MISSING");
        Assert.False(WorkflowValidator.IsDeferredImportScaffoldError(
            new WorkflowIssue
            {
                Severity = "error",
                Code = existingIssue.Code,
                Message = existingIssue.Message,
                CommandId = 66,
                OwnerTransactionId = 0
            },
            newImportIds));
    }

    [Fact]
    public void Orphans_are_info_only()
    {
        var root = Cmd(1, 200, root: true);
        var lone = Cmd(2, 49);
        var issues = WorkflowValidator.Validate(new[] { root, lone });
        Assert.Empty(Codes(issues));
        Assert.Contains("ORPHAN_COMMAND", Codes(issues, "info"));
    }
}

public class WorkflowContractCatalogTests
{
    [Fact]
    public void Workflow_embedded_catalog_has_the_30_audited_types_without_duplicates()
    {
        var ids = WorkflowContractCatalog.WorkflowEmbeddedTypes.Select(t => t.ActionType).ToList();
        Assert.Equal(30, ids.Count);
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Theory]
    [InlineData(200, "supported")]
    [InlineData(42, "supported")]
    [InlineData(51, "not_offered_in_workflow")]
    [InlineData(83, "unsupported")]
    [InlineData(86, "unsupported")]
    public void Support_status_matches_audit(int actionType, string expected)
        => Assert.Equal(expected, WorkflowContractCatalog.SupportStatusOf(actionType));

    [Fact]
    public void Catalog_types_are_all_real_server_enum_values()
    {
        foreach (var t in WorkflowContractCatalog.WorkflowEmbeddedTypes)
            Assert.True(Enum.IsDefined(typeof(APP.Components.Dto.EmAppTransactionCommandType), t.ActionType),
                $"ActionType {t.ActionType} is not in EmAppTransactionCommandType");
    }

    [Fact]
    public void Contract_never_lists_planned_tools_as_implemented()
    {
        var jo = WorkflowContractCatalog.BuildFullContract();
        var tools = (Newtonsoft.Json.Linq.JArray)jo["toolInventory"]!;
        var implemented = tools.Where(t => (string?)t["status"] == "implemented").Select(t => (string)t["tool"]!).ToList();
        // Workflow_* / request_workflow_* implemented tools must match WorkflowConfig* plugins.
        // import_cfg_* are on ApiTableImportConfigPlugin (separate library) — checked below.
        var workflowImplemented = implemented
            .Where(t => t.StartsWith("workflow_", StringComparison.OrdinalIgnoreCase)
                        || t.StartsWith("request_workflow_", StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x).ToArray();
        var registered = new[]
            {
                typeof(App.BL.AIAgent.GenericAgent.Plugins.WorkflowConfigPlugin),
                typeof(App.BL.AIAgent.GenericAgent.Plugins.WorkflowConfigPlanPlugin),
                typeof(App.BL.AIAgent.GenericAgent.Plugins.WorkflowSchedulerPlugin)
            }
            .SelectMany(t => t.GetMethods())
            .SelectMany(m => m.GetCustomAttributes(typeof(APP.Framework.Plugin.AgentToolAttribute), false).Cast<APP.Framework.Plugin.AgentToolAttribute>())
            .Select(a => a.Name)
            .OrderBy(x => x).ToArray();
        Assert.Equal(registered, workflowImplemented);
        Assert.Equal(21, registered.Length);

        var importRegistered = typeof(App.BL.AIAgent.GenericAgent.Plugins.ApiTableImportConfigPlugin)
            .GetMethods()
            .SelectMany(m => m.GetCustomAttributes(typeof(APP.Framework.Plugin.AgentToolAttribute), false).Cast<APP.Framework.Plugin.AgentToolAttribute>())
            .Select(a => a.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var importImplemented = implemented
            .Where(t => t.StartsWith("import_cfg_", StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x).ToArray();
        // Catalog may list a subset; every "implemented" import tool must exist on the plugin.
        Assert.All(importImplemented, t => Assert.Contains(t, importRegistered));
        Assert.Equal(5, importImplemented.Length);
    }
    [Fact]
    public void Every_agent_visible_section_fits_the_tool_result_cap()
    {
        const int cap = 6000; // default agent MaxToolResultChars is 8000; keep headroom for the Ok() envelope
        var calls = new List<Newtonsoft.Json.Linq.JObject>
        {
            WorkflowContractCatalog.BuildContract(),
            WorkflowContractCatalog.BuildContract("traps"),
            WorkflowContractCatalog.BuildContract("tools"),
            WorkflowContractCatalog.BuildContract("edges"),
            WorkflowContractCatalog.BuildContract("iteration"),
            WorkflowContractCatalog.BuildContract("importPaths"),
        };
        foreach (var cat in WorkflowContractCatalog.Categories)
            calls.Add(WorkflowContractCatalog.BuildContract("types", null, cat));
        foreach (var t in WorkflowContractCatalog.WorkflowEmbeddedTypes)
            calls.Add(WorkflowContractCatalog.BuildContract("type", t.ActionType));

        foreach (var c in calls)
            Assert.True(c.ToString().Length < cap, $"section {c["section"]} is {c.ToString().Length} chars");
        // The full contract is what overflowed in the real chat; it must stay larger than the cap to justify sectioning.
        Assert.True(WorkflowContractCatalog.BuildFullContract().ToString().Length > cap);
    }

    [Fact]
    public void Sections_report_errors_instead_of_dumping_everything()
    {
        Assert.NotNull(WorkflowContractCatalog.BuildContract("types")["error"]);
        Assert.NotNull(WorkflowContractCatalog.BuildContract("type")["error"]);
        Assert.NotNull(WorkflowContractCatalog.BuildContract("nope")["error"]);
        Assert.Equal("unsupported", (string)WorkflowContractCatalog.BuildContract("type", 83)["support"]!);
    }

    [Fact]
    public void Traps_mention_orphans_and_overview_lists_all_30_types()
    {
        var traps = WorkflowContractCatalog.BuildContract("traps")["knownContractTraps"]!.ToString();
        Assert.Contains("orphan", traps);
        Assert.Contains("Iteration", traps);
        Assert.Equal(30, ((Newtonsoft.Json.Linq.JArray)WorkflowContractCatalog.BuildContract()["supportedActionTypes"]!).Count);
    }

    [Fact]
    public void Iteration_section_documents_TransactionRId_runtime_contract()
    {
        var iter = WorkflowContractCatalog.BuildContract("iteration");
        Assert.Equal("iteration", (string)iter["section"]!);
        var text = iter.ToString();
        Assert.Contains("TransactionRId", text);
        Assert.Contains("BatchCommandSourceDataSetFieldName", text);
        Assert.Contains("preferredShellPath", text);
        Assert.Contains("ExecuteShellBatchCommandOneInstance", text);
        Assert.Contains("legacyPeerDmPath", text);
        Assert.Contains("GetMasterDetailFormData", text);
    }

    [Fact]
    public void ImportPaths_section_distinguishes_PathA_form_enrichment_from_PathB_pure_import()
    {
        var paths = WorkflowContractCatalog.BuildContract("importPaths");
        Assert.Equal("importPaths", (string)paths["section"]!);
        var text = paths.ToString();
        Assert.Contains("form-callapi-save", text);
        Assert.Contains("api-table-import-setting", text);
        Assert.Contains("Order Form", text);
        Assert.Contains("pure IMPORT", text);
        Assert.Contains("ask_user", text);
        Assert.Contains("listThenLoopDetail", text);
        Assert.Contains("list-then-loop-detail", text);
        Assert.Contains("ONE PATH B BUILD PLAN", text);
        Assert.True(text.Length < 6000, $"importPaths is {text.Length} chars");
        var trapsJo = WorkflowContractCatalog.BuildContract("traps");
        var traps = trapsJo["knownContractTraps"]!.ToString();
        Assert.True(trapsJo.ToString().Length < 6000, $"traps is {trapsJo.ToString().Length} chars");
        Assert.DoesNotContain("runs on saved sample JSON, not live data", traps);
        Assert.Contains("LIVE ApiTableImportSetting", traps);
        Assert.Contains("List-then-loop-detail", traps);
        Assert.Equal("wf-contract-12", (string)paths["contractRevision"]!);
    }
}

public class WorkflowTreeBuilderTests
{
    private static AppProjectWorkFlowActionExDto Cmd(int id, int type, bool root = false)
        => new AppProjectWorkFlowActionExDto
        {
            Id = id, Name = "c" + id, ActionType = type,
            ActionAttribute = new AppActionAttributeDto
            {
                IsWorkflowRootCommand = root,
                ChildActionList = type == 200 ? new List<ChildTransactionCommandDto>() : null
            }
        };

    /// <summary>Mirrors the real chat: root -> empty composition 104; command 103 (empty SQL) is unreferenced.</summary>
    [Fact]
    public void Unreferenced_command_is_an_orphan_not_a_child()
    {
        var root = Cmd(102, 200, root: true);
        var comp = Cmd(104, 200);
        var sql = Cmd(103, 42);
        root.ActionAttribute.ChildActionList.Add(new ChildTransactionCommandDto { CommandId = 104, Sort = 1, CommandDisplay = "User Defined: x" });

        var r = WorkflowTreeBuilder.Build(new[] { root, sql, comp });
        var kids = (Newtonsoft.Json.Linq.JArray)r.Tree["children"]!;
        Assert.Single(kids);
        Assert.Equal(104, (int)kids[0]["commandId"]!);
        Assert.Equal(new[] { 103 }, r.OrphanCommandIds.ToArray());

        // validator: the empty SQL of an unreferenced command is only a warning, never an error
        var issues = WorkflowValidator.Validate(new[] { root, sql, comp });
        Assert.DoesNotContain(issues, i => i.Severity == "error");
        Assert.Contains(issues, i => i.Code == "SQL_EMPTY" && i.Severity == "warning");
        Assert.Contains(issues, i => i.Code == "ORPHAN_COMMAND" && i.CommandId == 103);
    }

    [Fact]
    public void Children_follow_sort_order_and_mark_empty_display_and_flags()
    {
        var root = Cmd(1, 200, root: true);
        var a = Cmd(2, 49);
        var b = Cmd(3, 50);
        root.ActionAttribute.ChildActionList.Add(new ChildTransactionCommandDto { CommandId = 3, Sort = 2, CommandDisplay = "b", IsSkip = true });
        root.ActionAttribute.ChildActionList.Add(new ChildTransactionCommandDto { CommandId = 2, Sort = 1, CommandDisplay = "" });

        var kids = (Newtonsoft.Json.Linq.JArray)WorkflowTreeBuilder.Build(new[] { root, a, b }).Tree["children"]!;
        Assert.Equal(new[] { 2, 3 }, kids.Select(k => (int)k["commandId"]!).ToArray());
        Assert.True((bool)kids[0]["emptyDisplay"]!);
        Assert.True((bool)kids[1]["skip"]!);
    }

    [Fact]
    public void Cycles_terminate_and_are_marked()
    {
        var root = Cmd(1, 200, root: true);
        var a = Cmd(2, 200);
        root.ActionAttribute.ChildActionList.Add(new ChildTransactionCommandDto { CommandId = 2, Sort = 1, CommandDisplay = "a" });
        a.ActionAttribute.ChildActionList.Add(new ChildTransactionCommandDto { CommandId = 1, Sort = 1, CommandDisplay = "r" });
        var r = WorkflowTreeBuilder.Build(new[] { root, a });
        var inner = (Newtonsoft.Json.Linq.JArray)((Newtonsoft.Json.Linq.JArray)r.Tree["children"]!)[0]["children"]!;
        Assert.True((bool)inner[0]["cycle"]!);
    }

    [Fact]
    public void No_root_means_no_tree_and_no_orphan_claims()
    {
        var r = WorkflowTreeBuilder.Build(new[] { Cmd(1, 49) });
        Assert.Null(r.Tree);
        Assert.Empty(r.OrphanCommandIds);
    }
}
