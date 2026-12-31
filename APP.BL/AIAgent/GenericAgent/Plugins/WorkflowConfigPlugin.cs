using System;
using System.Collections.Generic;
using System.Linq;
using App.BL.AIAgent.GenericAgent.ApiProvider;
using App.BL.AIAgent.GenericAgent.WorkflowConfig;
using APP.Components.Dto;
using APP.Components.EntityDto;
using APP.Framework.Plugin;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent.Plugins
{
    /// <summary>
    /// BuiltIn read / validate tools for Workflow Automation (App Workflow Agent, Phase 1 slice).
    /// LibraryKey: platform-workflow-config. All tools here are side-effect free.
    /// Writes live in <see cref="WorkflowConfigPlanPlugin"/> (plan store + one platform confirmation, design §14.2);
    /// see <see cref="WorkflowContractCatalog.ToolInventory"/>.
    /// </summary>
    public partial class WorkflowConfigPlugin
    {
        private const int MaxSqlPreviewChars = 400;

        [AgentTool("workflow_get_module_and_task_config_guide",
            "START HERE. Versioned, SECTIONED guide to the Workflow Automation module and every Operation type (results are size-capped, so read it in parts). " +
            "section: overview (default) | importPaths (Path A Call API on Form vs Path B ApiTableImport vs Path C JSON file Import 66/76 — choose BEFORE building tasks) | traps | " +
            "tools | edges | iteration (shell KEY→External RID preferred; legacy peer-DM reload) | " +
            "types (needs category) | type (needs actionType). Call overview + importPaths before API/JSON import work; then traps, tools, iteration.")]
        public string GetModuleAndTaskConfigGuide(
            AgentToolContext context = null,
            [AgentParam("overview | importPaths | traps | tools | edges | iteration | types | type (default overview).")] string section = null,
            [AgentParam("Required for section=type, e.g. 42.")] int? actionType = null,
            [AgentParam("Required for section=types: composition | data | messaging | api | importFile.")] string category = null)
        {
            _ = context;
            try { return ApiIntegrationConfigBL.Ok(WorkflowContractCatalog.BuildContract(section, actionType, category)); }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("workflow_list_workflows",
            "List Workflow Automation definitions (id, name, application). Filter by applicationId and/or name substring.")]
        public string ListWorkflows(
            AgentToolContext context = null,
            [AgentParam("Application id; omit = all accessible applications.")] int? applicationId = null,
            [AgentParam("Substring match on workflow name.")] string query = null,
            [AgentParam("Max rows (default 50, max 200).")] int take = 50)
        {
            _ = context;
            try
            {
                take = Math.Clamp(take <= 0 ? 50 : take, 1, 200);
                var all = App.BL.AppTransactionBL.RetrieveSaasApplicationWorkflowAutomationList(applicationId)
                    ?? new List<AppTransactionDto>();
                var q = (query ?? "").Trim();
                var rows = all
                    .Where(t => t != null)
                    .Where(t => q.Length == 0 || (t.TransactionName ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                    .OrderBy(t => t.TransactionName, StringComparer.OrdinalIgnoreCase)
                    .Take(take)
                    .Select(t => new
                    {
                        workflowTransactionId = Convert.ToInt32(t.Id),
                        name = t.TransactionName,
                        saasApplicationId = t.SaasApplicationId
                    })
                    .ToList();
                return ApiIntegrationConfigBL.Ok(new { count = rows.Count, take, applicationId, workflows = rows });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("workflow_get_tasks_hierarchy",
            "Read one saved Workflow, size-capped. Returns the real executable task TREE built on the server (root -> children in Sort order, " +
            "with skip / continueOnError / predictValue / emptyDisplay flags, external Transaction owner), the orphan command ids (defined but never " +
            "run - NEVER describe them as children), compact command definitions and compact parameter list. Describe structure ONLY from tree + orphanCommandIds. " +
            "Read-only. May inspect another accessible Workflow to resolve a child root command and its input fields; does not switch this chat's write scope.")]
        public string GetTasksHierarchy(
            AgentToolContext context = null,
            [AgentParam("Workflow TransactionId (configuration id, not a run record id).")] int? workflowTransactionId = null,
            [AgentParam("Include the parameter (root unit field) list. Default false: only the count.")] bool includeParameters = false,
            [AgentParam("Max command definitions returned (default 60, max 200).")] int maxCommands = 60)
        {
            try
            {
                if (!TryResolveWorkflow(context, workflowTransactionId, out var tid, out var dto, out var err, allowExternalRead: true))
                    return ApiIntegrationConfigBL.Fail(err);

                maxCommands = Math.Clamp(maxCommands <= 0 ? 60 : maxCommands, 1, 200);
                var commands = (dto.CommandActionList ?? new List<AppProjectWorkFlowActionExDto>()).ToList();
                var root = commands.FirstOrDefault(c => c.ActionAttribute != null && c.ActionAttribute.IsWorkflowRootCommand);
                var tree = WorkflowTreeBuilder.Build(commands, ResolveExternalCommands);

                IEnumerable<AppTransactionFieldExDto> rootFields =
                    (IEnumerable<AppTransactionFieldExDto>)dto.AppTransactionUnitList?.FirstOrDefault()?.AppTransactionFieldList
                    ?? Array.Empty<AppTransactionFieldExDto>();
                var allParams = rootFields.Where(f => f != null).ToList();
                // Compact "fieldId:dbFieldName" strings, only on request (the default 18-field list costs ~4K chars of the tool-result cap).
                var parameters = (includeParameters ? allParams : new List<AppTransactionFieldExDto>()).Select(f =>
                    $"{Convert.ToInt32(f.Id)}:{f.DataBaseFieldName} \"{f.DisplayName}\"" +
                    (f.IsTempVariable == true ? " [temp]" : "") +
                    (f.IsLogicalDisplay == true ? " [batchLogDesc]" : "") +
                    (string.IsNullOrEmpty(f.DefaultValue) ? "" : " default=" + (f.DefaultValue.Length <= 40 ? f.DefaultValue : f.DefaultValue.Substring(0, 40) + "…"))).ToList();

                var definitions = commands.Take(maxCommands).Select(c =>
                {
                    var attr = c.ActionAttribute;
                    var sql = c.NotificationMessage;
                    return new
                    {
                        commandId = Convert.ToInt32(c.Id),
                        name = c.Name,
                        actionType = c.ActionType,
                        type = WorkflowContractCatalog.NameOf(c.ActionType),
                        support = c.ActionType.HasValue ? WorkflowContractCatalog.SupportStatusOf(c.ActionType.Value) : "unknown",
                        isRoot = attr?.IsWorkflowRootCommand == true ? true : (bool?)null,
                        dataTransferSettingId = c.DataTransferSettingId,
                        isBatch = attr?.IsBatchCommand == true ? true : (bool?)null,
                        batchSourceFromType = attr?.IsBatchCommand == true ? attr.BatchCommandSourceFromType : null,
                        switchConditionFieldId = attr?.ChildCommandsSwitchConditionFieldId,
                        sqlChars = c.ActionType == WorkflowContractCatalog.ExecuteSqlActionType ? (sql?.Length ?? 0) : (int?)null,
                        sqlPreview = c.ActionType == WorkflowContractCatalog.ExecuteSqlActionType && !string.IsNullOrEmpty(sql)
                            ? (sql.Length <= MaxSqlPreviewChars ? sql : sql.Substring(0, MaxSqlPreviewChars) + "…")
                            : null,
                        legacySqlStatementPresent = !string.IsNullOrWhiteSpace(attr?.SqlStatement) ? true : (bool?)null,
                        llmPrompt = c.ActionType == WorkflowContractCatalog.PromptAiLlmActionType && attr?.LlmPrompt != null
                            ? new
                            {
                                resultFieldId = attr.LlmPrompt.ResultFieldId,
                                skills = attr.LlmPrompt.Skills,
                                promptPreview = (attr.LlmPrompt.PromptTemplate ?? "").Length <= 500
                                    ? attr.LlmPrompt.PromptTemplate : attr.LlmPrompt.PromptTemplate.Substring(0, 500) + "…"
                            } : null
                    };
                }).ToList();

                return ApiIntegrationConfigBL.Ok(new
                {
                    workflowTransactionId = tid,
                    name = dto.TransactionName,
                    saasApplicationId = dto.SaasApplicationId,
                    rootCommandId = root != null ? (int?)Convert.ToInt32(root.Id) : null,
                    contractRevision = WorkflowContractCatalog.ContractRevision,
                    revision = WorkflowRevision.Compute(commands),
                    tree = tree.Tree,
                    treeNodeCount = tree.NodeCount,
                    treeTruncated = tree.Truncated,
                    orphanCommandIds = tree.OrphanCommandIds,
                    parameterCount = allParams.Count,
                    parameters = includeParameters ? parameters : null,
                    commandCount = commands.Count,
                    commandsShown = definitions.Count,
                    commands = definitions
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("workflow_validate",
            "Validate one saved Workflow against the real executor contract: root, dangling / cyclic / empty-display edges, unsupported " +
            "ActionTypes, Execute SQL stored in the wrong column, missing Data Transfer binding for Call API / Data Transfer, missing import " +
            "settings, incomplete Batch sources, Type 71 API query/path param maps (incl. required params from parent API), external Transaction references. " +
            "Read-only; run it after any change and report errors honestly.")]
        public string Validate(
            AgentToolContext context = null,
            [AgentParam("Workflow TransactionId (configuration id).")] int? workflowTransactionId = null,
            [AgentParam("For loop -> existing child Workflow, verify this exact target ID and all loop bindings.")] int? expectedChildWorkflowTransactionId = null,
            [AgentParam("Actual non-PK Level-1 field on the child receiving each loop key.")] int? expectedChildInputFieldId = null,
            [AgentParam("Expected DataSet loop key column, e.g. EntityId.")] string expectedLoopKeyField = null,
            [AgentParam("Require the child-call edge to continue on error (only when the user requested skipping failures).")] bool requireContinueOnError = false)
        {
            try
            {
                if (!TryResolveWorkflow(context, workflowTransactionId, out var tid, out var dto, out var err))
                    return ApiIntegrationConfigBL.Fail(err);

                var commands = (dto.CommandActionList ?? new List<AppProjectWorkFlowActionExDto>()).ToList();
                var issues = WorkflowValidator.Validate(commands, ResolveExternalCommands);
                var runtimeMenu = AppTreeListMenuBL.FindWorkflowMainMenuByTransactionId(tid);
                if (runtimeMenu != null)
                {
                    var runtimeError = int.TryParse(runtimeMenu.Link, out var runtimeSearchId)
                        ? WorkflowMenuConfigurationBL.ValidateSavedSearch(tid, runtimeSearchId)
                        : "Workflow menu does not reference a valid runtime Search.";
                    if (runtimeError != null)
                        issues.Add(new WorkflowIssue { Severity = "error", Code = "WORKFLOW_RUNTIME_SEARCH_INVALID",
                            Message = runtimeError, OwnerTransactionId = tid });
                }
                var activePlan = WorkflowBuildApproval.Load(context);
                if (activePlan?.ScaffoldWorkflowTransactionId == tid)
                    issues.AddRange(WorkflowPeerTransactionPlan.Validate(activePlan, commands, ResolveExternalCommands));
                if (expectedChildWorkflowTransactionId.HasValue || expectedChildInputFieldId.HasValue || expectedLoopKeyField != null)
                {
                    var intentErrors = WorkflowLoopChildContract.Verify(commands, expectedChildWorkflowTransactionId ?? 0,
                        expectedChildInputFieldId ?? 0, expectedLoopKeyField, requireContinueOnError, ResolveExternalCommands);
                    var child = expectedChildWorkflowTransactionId > 0
                        ? App.BL.AppTransactionBL.GetHierarchyTranscationFromDatabase(expectedChildWorkflowTransactionId.Value, null) : null;
                    var input = WorkflowParameterModel.RootUnit(child)?.AppTransactionFieldList
                        ?.FirstOrDefault(f => f.Id != null && Convert.ToInt32(f.Id) == expectedChildInputFieldId);
                    if (child?.BusinessScopeId != (int)EmAppTransactionScopeUsage.WorkflowAutomation || input == null || input.IsPrimaryKey == true)
                        intentErrors.Add("Expected child input must be a real non-primary-key Level-1 field on an accessible Workflow.");
                    issues.AddRange(intentErrors.Select(message => new WorkflowIssue
                    {
                        Severity = "error", Code = "LOOP_CHILD_CONTRACT", Message = message, OwnerTransactionId = tid
                    }));
                }
                // DB-backed Iteration DataSet usability (pure validator cannot see empty stub DataSets).
                foreach (var c in commands)
                {
                    if (c?.ActionAttribute?.IsBatchCommand != true) continue;
                    var batchErr = FormConfigCommandDataTransferService.ValidateBatchDataSetUsable(c.ActionAttribute);
                    if (string.IsNullOrEmpty(batchErr)) continue;
                    issues.Add(new WorkflowIssue
                    {
                        Severity = "error",
                        Code = "BATCH_DATASET_UNUSABLE",
                        Message = batchErr,
                        OwnerTransactionId = tid,
                        CommandId = c.Id == null ? (int?)null : Convert.ToInt32(c.Id)
                    });
                }

                // Path B Type 71: required query/path params from Import Setting → parent API Operation.
                AppendRestApiRequiredParamIssues(commands, tid, issues);

                // Path A peer DM: refuse EntityInfo_dbo_* table-scaffold Transactions as the Loop child Form.
                foreach (var c in commands)
                {
                    var edges = c?.ActionAttribute?.ChildActionList;
                    if (edges == null) continue;
                    var parentId = c.Id == null ? (int?)null : Convert.ToInt32(c.Id);
                    foreach (var edge in edges)
                    {
                        if (edge?.ExternalTransactionId == null || edge.ExternalTransactionId.Value <= 0) continue;
                        var extTxId = edge.ExternalTransactionId.Value;
                        string peerName = null;
                        try
                        {
                            var peer = App.BL.AppTransactionBL.GetHierarchyTranscationFromDatabase(extTxId, null);
                            peerName = peer?.TransactionName;
                        }
                        catch { /* ignore */ }
                        if (string.IsNullOrWhiteSpace(peerName)) continue;
                        if (PathAPeerDataModelGuard.IsEntityInfoScaffoldName(peerName))
                        {
                            issues.Add(new WorkflowIssue
                            {
                                Severity = "error",
                                Code = "PEER_DM_ENTITYINFO_STUB",
                                Message = PathAPeerDataModelGuard.RefusePeerMessage(extTxId, peerName, "Workflow peer"),
                                OwnerTransactionId = tid,
                                CommandId = parentId,
                                ParentCommandId = null
                            });
                        }
                    }
                }

                var errors = issues.Count(i => i.Severity == "error");
                var warnings = issues.Count(i => i.Severity == "warning");
                return ApiIntegrationConfigBL.Ok(new
                {
                    workflowTransactionId = tid,
                    contractRevision = WorkflowContractCatalog.ContractRevision,
                    valid = errors == 0,
                    errorCount = errors,
                    warningCount = warnings,
                    infoCount = issues.Count - errors - warnings,
                    issues = issues.Select(i => new
                    {
                        severity = i.Severity,
                        code = i.Code,
                        message = i.Message,
                        ownerTransactionId = i.OwnerTransactionId,
                        commandId = i.CommandId,
                        parentCommandId = i.ParentCommandId
                    }).ToList()
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("workflow_get_where_used_by_other_workflows",
            "Find which OTHER Workflows run a command of this Workflow through an external Transaction edge (so deleting or changing that command would break them). " +
            "Optionally restrict to one commandId. Covers external-edge references only (not Windows Scheduler tasks or menus). Read-only; run it before removing a command.")]
        public string GetWhereUsedByOtherWorkflows(
            AgentToolContext context = null,
            [AgentParam("Workflow TransactionId (configuration id).")] int? workflowTransactionId = null,
            [AgentParam("Only references to this command id; omit = any command of the Workflow.")] int? commandId = null)
        {
            try
            {
                if (!TryResolveWorkflow(context, workflowTransactionId, out var tid, out var dto, out var err))
                    return ApiIntegrationConfigBL.Fail(err);

                var ids = commandId.HasValue ? new[] { commandId.Value } : null;
                var refs = WorkflowUsageFinder.Find(context?.DataSourceId ?? 0, tid, ids, out var scanErr);
                if (refs == null) return ApiIntegrationConfigBL.Fail(scanErr);

                const int cap = 40;
                return ApiIntegrationConfigBL.Ok(new
                {
                    workflowTransactionId = tid,
                    commandId,
                    referenceCount = refs.Count,
                    usedByWorkflowIds = refs.Select(r => r.OwnerTransactionId).Distinct().ToList(),
                    truncated = refs.Count > cap,
                    references = refs.Take(cap).Select(r => new
                    {
                        ownerWorkflowId = r.OwnerTransactionId,
                        ownerWorkflowName = r.OwnerName,
                        ownerCommandId = r.OwnerCommandId,
                        ownerCommandName = r.OwnerCommandName,
                        targetCommandId = r.TargetCommandId,
                        edgeDisplay = r.CommandDisplay
                    }).ToList(),
                    note = refs.Count == 0
                        ? "No other Workflow references this through an external Transaction edge. Scheduler tasks and menus are not checked."
                        : "Other Workflows run these commands; removing them breaks those Workflows. Prefer detach, or change the callers first."
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("workflow_get_one_task_config",
            "Full saved settings of ONE command of the Workflow (type, SQL / message text in notificationMessage, notificationSubject, dataTransferSettingId, messageTemplateId and the whole actionAttribute). " +
            "Read it before workflow_config_one_task so you change only what the user asked. Read-only; the command must belong to this Workflow.")]
        public string GetOneTaskConfig(
            AgentToolContext context = null,
            [AgentParam("Workflow TransactionId; omitted = the Workflow open in the editor.")] int? workflowTransactionId = null,
            [AgentParam("Command id inside this Workflow.", isRequired: true)] int? commandId = null)
        {
            try
            {
                if (!commandId.HasValue || commandId.Value <= 0) return ApiIntegrationConfigBL.Fail("commandId is required.");
                if (!TryResolveWorkflow(context, workflowTransactionId, out var tid, out var dto, out var err))
                    return ApiIntegrationConfigBL.Fail(err);
                var own = (dto.CommandActionList ?? new List<AppProjectWorkFlowActionExDto>())
                    .Any(c => c?.Id != null && Convert.ToInt32(c.Id) == commandId.Value);
                if (!own) return ApiIntegrationConfigBL.Fail($"Command {commandId} is not a command of Workflow {tid}.");
                return FormConfigCommandDataTransferService.GetCommandDetail(tid, commandId.Value);
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("workflow_list_runs",
            "List recent batch logs of ONE saved Workflow (batch number, status, start, end, record id). " +
            "Does not return form data, work items, or incremental checkpoints. Read-only. This is history that already exists; it does not start a run.")]
        public string ListRuns(
            AgentToolContext context = null,
            [AgentParam("Workflow TransactionId; omitted = the Workflow open in the editor.")] int? workflowTransactionId = null,
            [AgentParam("Max rows (default 20, max 50).")] int take = 20)
        {
            try
            {
                if (!TryResolveWorkflow(context, workflowTransactionId, out var tid, out _, out var err))
                    return ApiIntegrationConfigBL.Fail(err);
                take = Math.Clamp(take <= 0 ? 20 : take, 1, 50);
                var rows = App.BL.AppTransactionCommandBL.ListWorkflowBatchLogSummaries(tid, take, null);
                return ApiIntegrationConfigBL.Ok(new { workflowTransactionId = tid, count = rows.Count, take, runs = rows });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("workflow_get_run",
            "Read ONE batch log of a saved Workflow: batch number, status, start, end, record id. " +
            "Omit batchNumber for the latest log. includeLogs=true also returns the command log rows for that batch from AppLogTrack (same rows the monitor shows). " +
            "Does not return form data, work items, or incremental checkpoints. Read-only.")]
        public string GetRun(
            AgentToolContext context = null,
            [AgentParam("Workflow TransactionId; omitted = the Workflow open in the editor.")] int? workflowTransactionId = null,
            [AgentParam("Batch number. Omit for the latest log.")] string batchNumber = null,
            [AgentParam("Also return command log rows for this batch. Default false.")] bool includeLogs = false)
        {
            try
            {
                if (!TryResolveWorkflow(context, workflowTransactionId, out var tid, out _, out var err))
                    return ApiIntegrationConfigBL.Fail(err);
                var batch = (batchNumber ?? "").Trim();
                if (batch.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(batch, "^[A-Za-z0-9_\\-]{1,80}$"))
                    return ApiIntegrationConfigBL.Fail("batchNumber may contain only letters, digits, underscores and hyphens.");
                var rows = App.BL.AppTransactionCommandBL.ListWorkflowBatchLogSummaries(tid, 1, batch.Length == 0 ? null : batch);
                if (rows.Count == 0)
                    return ApiIntegrationConfigBL.Ok(new { workflowTransactionId = tid, found = false, batchNumber = batch.Length == 0 ? null : batch });
                var logs = includeLogs
                    ? App.BL.AppTransactionCommandBL.ListWorkflowCommandLogs(rows[0].BatchNumber, 100)
                    : null;
                return ApiIntegrationConfigBL.Ok(new { workflowTransactionId = tid, found = true, run = rows[0], logs });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        // ── helpers ────────────────────────────────────────────────────────────

        internal static IReadOnlyList<AppProjectWorkFlowActionExDto> ResolveExternalCommands(int transactionId)
        {
            try
            {
                var ext = App.BL.AppTransactionBL.GetHierarchyTranscationFromDatabase(transactionId, null);
                return ext?.CommandActionList;
            }
            catch { return null; }
        }

        internal static bool TryResolveWorkflow(
            AgentToolContext context, int? requested,
            out int tid, out AppTransactionExDto dto, out string error, bool allowExternalRead = false)
        {
            tid = 0; dto = null; error = null;

            var host = ReadHostWorkflowId(context);
            if (!IsWorkflowReadOrWriteInScope(host, requested, allowExternalRead))
            {
                error = $"workflowTransactionId {requested.Value} does not match the Workflow bound to this chat ({host.Value}). " +
                        "Open a new chat for the other workflow instead of crossing scopes.";
                return false;
            }

            var id = (requested.HasValue && requested.Value > 0) ? requested.Value : host ?? 0;
            if (id <= 0)
            {
                error = "workflowTransactionId is required (call workflow_list_workflows to find it).";
                return false;
            }

            dto = App.BL.AppTransactionBL.GetHierarchyTranscationFromDatabase(id, null);
            if (dto == null)
            {
                error = $"Workflow {id} not found or not accessible.";
                return false;
            }
            if (!(dto.BusinessScopeId.HasValue && dto.BusinessScopeId.Value == (int)EmAppTransactionScopeUsage.WorkflowAutomation))
            {
                error = $"Transaction {id} is not a Workflow Automation definition.";
                return false;
            }
            tid = id;
            return true;
        }

        internal static bool IsWorkflowReadOrWriteInScope(int? host, int? requested, bool allowExternalRead)
            => allowExternalRead || !host.HasValue || !requested.HasValue || requested <= 0 || requested == host;

        /// <summary>
        /// True when a Data Transfer setting with that id exists AND belongs to the given Workflow transaction.
        /// A setting is owned by the Transaction that owns the command, so a Workflow command cannot use another Transaction's setting.
        /// </summary>
        internal static bool DataTransferSettingExists(int id, int ownerTransactionId)
        {
            try
            {
                if (ownerTransactionId <= 0) return false;
                var d = App.BL.AppTransactionDataTransferSettingBL.RetrieveOneAppTransactionDataTransferSettingExDto(id);
                return d != null && d.Id != null && Convert.ToInt32(d.Id) == id
                       && d.TransactionId != null && Convert.ToInt32(d.TransactionId) == ownerTransactionId;
            }
            catch { return false; }
        }

        internal static int? DataTransferSettingTransferType(int id)
        {
            try
            {
                var d = App.BL.AppTransactionDataTransferSettingBL.RetrieveOneAppTransactionDataTransferSettingExDto(id);
                if (d?.TransferTypeId == null) return null;
                return Convert.ToInt32(d.TransferTypeId);
            }
            catch { return null; }
        }

        /// <summary>True when SettingParameterId is an ApiTableImportSetting (Path B / Type 71).</summary>
        internal static bool ApiTableImportSettingExists(int settingParameterId)
        {
            try
            {
                if (settingParameterId <= 0) return false;
                var dto = App.BL.AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(settingParameterId);
                if (dto?.Id == null || Convert.ToInt32(dto.Id) != settingParameterId) return false;
                return string.Equals(
                    dto.MappingInternalCode,
                    EmAppIntergrationSettingParameterUsageType.ApiTableImportSetting.ToString(),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>
        /// DB-backed Path B check: parent API Operation QueryParams/PathParams must be mapped on Type 71
        /// (field id or -1). Unmapped required params → REST_API_PARAM_UNMAPPED; detail-shaped task outside
        /// Iteration → REST_IMPORT_DETAIL_WITHOUT_LOOP.
        /// </summary>
        internal static void AppendRestApiRequiredParamIssues(
            IReadOnlyList<AppProjectWorkFlowActionExDto> commands,
            int workflowTransactionId,
            List<WorkflowIssue> issues)
        {
            if (commands == null || issues == null) return;
            foreach (var c in commands)
            {
                if (c?.ActionType != WorkflowContractCatalog.RestApiImportActionType) continue;
                var settingId = c.ActionAttribute?.RestApiDbImportSettingId;
                if (settingId == null || settingId.Value <= 0) continue;
                var cmdId = c.Id == null ? (int?)null : Convert.ToInt32(c.Id);

                IReadOnlyList<string> queryNames;
                IReadOnlyList<string> pathNames;
                try
                {
                    if (!TryGetParentApiParamNames(settingId.Value, out queryNames, out pathNames))
                        continue;
                }
                catch
                {
                    continue;
                }

                var attr = c.ActionAttribute;
                var anyRequired = false;
                var anyUnmapped = false;
                foreach (var name in queryNames)
                {
                    anyRequired = true;
                    if (WorkflowValidator.IsRestApiParamMapped(attr?.QueryParamMappingList, name)) continue;
                    anyUnmapped = true;
                    issues.Add(new WorkflowIssue
                    {
                        Severity = "warning",
                        Code = "REST_API_PARAM_UNMAPPED",
                        Message = $"Command {cmdId} '{c.Name}': query parameter '{name}' is required by the bound API Operation but is (Not mapped). Map to a Level-1 field id, or -1 for Iteration KEY under Iteration Main Loop (list→loop→detail).",
                        OwnerTransactionId = workflowTransactionId,
                        CommandId = cmdId
                    });
                }
                foreach (var name in pathNames)
                {
                    anyRequired = true;
                    if (WorkflowValidator.IsRestApiParamMapped(attr?.PathParamMappingList, name)) continue;
                    anyUnmapped = true;
                    issues.Add(new WorkflowIssue
                    {
                        Severity = "warning",
                        Code = "REST_API_PARAM_UNMAPPED",
                        Message = $"Command {cmdId} '{c.Name}': path parameter '{name}' is required by the bound API Operation but is (Not mapped). Map to a Level-1 field id, or -1 for Iteration KEY under Iteration Main Loop.",
                        OwnerTransactionId = workflowTransactionId,
                        CommandId = cmdId
                    });
                }

                if (anyRequired && anyUnmapped && cmdId.HasValue
                    && !WorkflowValidator.IsUnderIterationMainLoop(commands, cmdId.Value))
                {
                    issues.Add(new WorkflowIssue
                    {
                        Severity = "warning",
                        Code = "REST_IMPORT_DETAIL_WITHOUT_LOOP",
                        Message = $"Command {cmdId} '{c.Name}' needs API params but Iteration Main Loop is not enabled on any ancestor. For list+detail imports: Type 71 list (GetAll IDs) → Iteration KEY → Type 71 detail with queryParamMappingsJson like {{\"referenceid\":-1}}. Do not leave a lone GetDetail task with unmapped params.",
                        OwnerTransactionId = workflowTransactionId,
                        CommandId = cmdId
                    });
                }
            }
        }

        internal static bool TryGetParentApiParamNames(
            int apiTableImportSettingId,
            out IReadOnlyList<string> queryParamNames,
            out IReadOnlyList<string> pathParamNames)
        {
            queryParamNames = Array.Empty<string>();
            pathParamNames = Array.Empty<string>();
            var importDto = App.BL.AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(apiTableImportSettingId);
            if (importDto == null) return false;
            var parentId = importDto.OtherSettingsDto?.ParentOperationId;
            if (parentId == null || parentId.Value <= 0) return false;
            var parent = App.BL.AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(parentId.Value);
            var api = parent?.APIConfigParameters;
            if (api == null) return false;

            queryParamNames = FilterApiParamNames(api.QueryParams);
            pathParamNames = FilterApiParamNames(api.PathParams);
            return queryParamNames.Count > 0 || pathParamNames.Count > 0;
        }

        private static IReadOnlyList<string> FilterApiParamNames(Dictionary<string, string> dict)
        {
            if (dict == null || dict.Count == 0) return Array.Empty<string>();
            var list = new List<string>();
            foreach (var kv in dict)
            {
                var name = (kv.Key ?? "").Trim();
                if (string.IsNullOrEmpty(name)) continue;
                // dataparam=[] style placeholders are still "params" but empty JSON array is often list APIs —
                // still surface them only when the name is a real identifier (always include).
                list.Add(name);
            }
            return list;
        }

        /// <summary>True when SettingParameterId is a JsonFileTableImportSetting (Type 66/76).</summary>
        internal static bool JsonFileTableImportSettingExists(int settingParameterId)
        {
            try
            {
                if (settingParameterId <= 0) return false;
                var dto = App.BL.AppIntergrationSettingBL.RetrieveOneAppIntergrationSettingParameterExDto(settingParameterId);
                if (dto?.Id == null || Convert.ToInt32(dto.Id) != settingParameterId) return false;
                return string.Equals(
                    dto.MappingInternalCode,
                    EmAppIntergrationSettingParameterUsageType.JsonFileTableImportSetting.ToString(),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        internal static int? ReadHostWorkflowId(AgentToolContext context)
        {
            var hostJson = FormHostContextStore.Get(context?.ChatSessionKey);
            if (string.IsNullOrWhiteSpace(hostJson)) return null;
            try
            {
                var root = JObject.Parse(hostJson);
                var t = root["workflowTransactionId"] ?? root["WorkflowTransactionId"];
                if (t == null || t.Type == JTokenType.Null) return null;
                return int.TryParse(t.ToString(), out var v) && v > 0 ? v : null;
            }
            catch { return null; }
        }
    }
}

