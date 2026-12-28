using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using APP.Components.EntityDto;

namespace App.BL.AIAgent.GenericAgent.WorkflowConfig
{
    public sealed class WorkflowIssue
    {
        /// <summary>error | warning | info</summary>
        public string Severity { get; init; }
        public string Code { get; init; }
        public string Message { get; init; }
        /// <summary>Owning transaction of the command (0 = the workflow itself).</summary>
        public int OwnerTransactionId { get; init; }
        public int? CommandId { get; init; }
        public int? ParentCommandId { get; init; }
    }

    /// <summary>
    /// Pure structural validation of a saved Workflow Automation definition (design §14.1, §4.4, §21.2, §21.4).
    /// No DB access: external Transactions are supplied through <c>externalCommands</c> so the rules are unit-testable.
    /// Every rule is grounded in a verified execution path; see <see cref="WorkflowContractCatalog"/>.
    /// </summary>
    public static class WorkflowValidator
    {
        private const int MaxDepth = 32;

        internal static bool IsDeferredTaskScaffoldError(WorkflowIssue issue, IEnumerable<WorkflowChangeResult.NewTask> tasks)
            => issue?.OwnerTransactionId == 0 && issue.CommandId.HasValue && tasks != null && tasks.Any(t =>
                t.ConfigurationDeferred && t.TempId == issue.CommandId &&
                ((t.ActionType == WorkflowContractCatalog.CallApiOperationActionType && issue.Code == "API_BINDING_MISSING")
                 || (t.ActionType == WorkflowContractCatalog.PromptAiLlmActionType && issue.Code == "AI_LLM_CONFIG")
                 || (t.ActionType == WorkflowContractCatalog.ExecuteSqlActionType && issue.Code == "SQL_EMPTY")));

        /// <param name="commands">The Workflow's own CommandActionList.</param>
        /// <param name="externalCommands">Resolver for an external Transaction's commands; null when the transaction does not exist / is not accessible.</param>
        public static List<WorkflowIssue> Validate(
            IReadOnlyList<AppProjectWorkFlowActionExDto> commands,
            Func<int, IReadOnlyList<AppProjectWorkFlowActionExDto>> externalCommands = null)
        {
            var issues = new List<WorkflowIssue>();
            commands ??= Array.Empty<AppProjectWorkFlowActionExDto>();

            var roots = commands.Where(c => c.ActionAttribute != null && c.ActionAttribute.IsWorkflowRootCommand).ToList();
            if (roots.Count == 0)
            {
                issues.Add(Issue("error", "ROOT_MISSING", "No root command (IsWorkflowRootCommand) exists; the workflow cannot run.", 0, null, null));
                // Still lint individual commands below.
            }
            else if (roots.Count > 1)
            {
                issues.Add(Issue("error", "ROOT_AMBIGUOUS",
                    $"{roots.Count} root commands found ({string.Join(", ", roots.Select(r => Id(r)))}); the executor picks the first.",
                    0, null, null));
            }

            var root = roots.FirstOrDefault();
            if (root != null && root.ActionType != WorkflowContractCatalog.CompositionActionType)
            {
                issues.Add(Issue("error", "ROOT_NOT_COMPOSITION",
                    "The root command must be a Composition (ActionType 200).", 0, Id(root), null));
            }

            // Per-command rules for the workflow's own definitions. Collected first so findings on commands that no
            // reachable edge references (they never run) can be downgraded after the graph walk.
            var ownLint = new List<WorkflowIssue>();
            foreach (var c in commands) LintCommand(c, 0, ownLint);

            // Graph walk from the root: dangling edges, empty display, duplicate sort, switch, cycles, externals.
            var reachable = new HashSet<(int owner, int cmd)>();
            var lintedExternal = new HashSet<(int owner, int cmd)>();
            if (root != null)
            {
                var path = new List<(int owner, int cmd)>();
                Walk(root, 0, commands, externalCommands, issues, reachable, lintedExternal, path, 0);
            }

            foreach (var i in ownLint)
            {
                var unreachable = root != null && i.CommandId.HasValue && !reachable.Contains((0, i.CommandId.Value));
                if (unreachable && i.Severity == "error")
                {
                    issues.Add(new WorkflowIssue
                    {
                        Severity = "warning",
                        Code = i.Code,
                        Message = "(unreferenced command, never runs) " + i.Message,
                        OwnerTransactionId = i.OwnerTransactionId,
                        CommandId = i.CommandId,
                        ParentCommandId = i.ParentCommandId
                    });
                }
                else issues.Add(i);
            }

            // Orphans (info): defined but not reachable from the root.
            if (root != null)
            {
                foreach (var c in commands)
                {
                    var id = Id(c);
                    if (id != Id(root) && !reachable.Contains((0, id)))
                    {
                        issues.Add(Issue("info", "ORPHAN_COMMAND",
                            $"Command {id} '{c.Name}' is defined but not referenced by any reachable composition.", 0, id, null));
                    }
                }
            }

            // Path B Type 71: param map / Iteration KEY structural checks (no DB — required API params are
            // enriched by workflow_validate via Import Setting → parent Operation QueryParams/PathParams).
            LintRestApiImportStructure(commands, issues);

            return issues;
        }

        /// <summary>
        /// Structural Path B checks: unmapped Query/Path param rows, and field id -1 (Iteration KEY) without
        /// an ancestor Composition that has Iteration Main Loop enabled.
        /// </summary>
        internal static void LintRestApiImportStructure(
            IReadOnlyList<AppProjectWorkFlowActionExDto> commands,
            List<WorkflowIssue> issues)
        {
            if (commands == null || commands.Count == 0 || issues == null) return;

            var byId = commands
                .Where(c => c != null)
                .GroupBy(Id)
                .ToDictionary(g => g.Key, g => g.First());
            var parentOf = BuildInternalParentMap(commands);

            foreach (var c in commands)
            {
                if (c?.ActionType != WorkflowContractCatalog.RestApiImportActionType) continue;
                var attr = c.ActionAttribute;
                if (attr?.RestApiDbImportSettingId == null) continue;

                var id = Id(c);
                LintParamMapRows(attr.QueryParamMappingList, "query", id, c.Name, issues);
                LintParamMapRows(attr.PathParamMappingList, "path", id, c.Name, issues);

                var usesIterationKey =
                    HasMappedFieldId(attr.QueryParamMappingList, -1)
                    || HasMappedFieldId(attr.PathParamMappingList, -1);
                if (usesIterationKey && !HasIterationAncestor(id, parentOf, byId))
                {
                    issues.Add(Issue("warning", "REST_IMPORT_KEY_WITHOUT_ITERATION",
                        $"Command {id} '{c.Name}' maps an API param to field id -1 (Iteration KEY) but no ancestor Composition has Iteration Main Loop (IsBatchCommand) enabled. Enable Iteration + KEY source, or map the param to a real Level-1 field id.",
                        0, id, null));
                }
            }
        }

        private static Dictionary<int, int> BuildInternalParentMap(IReadOnlyList<AppProjectWorkFlowActionExDto> commands)
        {
            var parentOf = new Dictionary<int, int>();
            foreach (var c in commands)
            {
                var edges = c?.ActionAttribute?.ChildActionList;
                if (edges == null) continue;
                var parentId = Id(c);
                foreach (var edge in edges)
                {
                    if (edge == null || edge.ExternalTransactionId.HasValue) continue;
                    if (!edge.CommandId.HasValue || edge.CommandId.Value <= 0) continue;
                    // First parent wins (duplicate edges already flagged elsewhere).
                    if (!parentOf.ContainsKey(edge.CommandId.Value))
                        parentOf[edge.CommandId.Value] = parentId;
                }
            }
            return parentOf;
        }

        /// <summary>True when <paramref name="commandId"/> has an ancestor Composition with Iteration Main Loop enabled.</summary>
        public static bool IsUnderIterationMainLoop(
            IReadOnlyList<AppProjectWorkFlowActionExDto> commands,
            int commandId)
        {
            if (commands == null || commands.Count == 0 || commandId <= 0) return false;
            var byId = commands
                .Where(c => c != null)
                .GroupBy(Id)
                .ToDictionary(g => g.Key, g => g.First());
            return HasIterationAncestor(commandId, BuildInternalParentMap(commands), byId);
        }

        private static bool HasIterationAncestor(
            int commandId,
            Dictionary<int, int> parentOf,
            Dictionary<int, AppProjectWorkFlowActionExDto> byId)
        {
            var seen = new HashSet<int>();
            var cur = commandId;
            while (parentOf.TryGetValue(cur, out var parentId) && seen.Add(parentId))
            {
                if (byId.TryGetValue(parentId, out var parent)
                    && parent?.ActionAttribute?.IsBatchCommand == true)
                    return true;
                cur = parentId;
            }
            return false;
        }

        /// <summary>True when the named query/path param is mapped to a Level-1 field id or -1 (Iteration KEY).</summary>
        public static bool IsRestApiParamMapped(
            List<KeyValuePair<string, int?>> maps,
            string paramName)
        {
            if (maps == null || maps.Count == 0 || string.IsNullOrWhiteSpace(paramName)) return false;
            foreach (var kv in maps)
            {
                if (!string.Equals((kv.Key ?? "").Trim(), paramName.Trim(), StringComparison.OrdinalIgnoreCase))
                    continue;
                if (kv.Value == null || kv.Value.Value == 0) return false;
                return true; // positive field id or -1
            }
            return false;
        }

        /// <summary>True when any Query/Path param on this Type 71 maps to field id -1 (Iteration KEY).</summary>
        public static bool UsesIterationKeyParam(AppProjectWorkFlowActionExDto command)
        {
            var attr = command?.ActionAttribute;
            if (attr == null) return false;
            return HasMappedFieldId(attr.QueryParamMappingList, -1)
                   || HasMappedFieldId(attr.PathParamMappingList, -1);
        }

        private static bool HasMappedFieldId(List<KeyValuePair<string, int?>> maps, int fieldId)
        {
            if (maps == null || maps.Count == 0) return false;
            foreach (var kv in maps)
            {
                if (kv.Value == fieldId) return true;
            }
            return false;
        }

        private static void LintParamMapRows(
            List<KeyValuePair<string, int?>> maps,
            string kind,
            int commandId,
            string commandName,
            List<WorkflowIssue> issues)
        {
            if (maps == null || maps.Count == 0) return;
            foreach (var kv in maps)
            {
                var name = (kv.Key ?? "").Trim();
                if (string.IsNullOrEmpty(name)) continue;
                // -1 = Iteration KEY (valid). Positive field ids are valid. null/0 = UI "(Not mapped)".
                if (kv.Value == null || kv.Value.Value == 0)
                {
                    issues.Add(Issue("warning", "REST_API_PARAM_UNMAPPED",
                        $"Command {commandId} '{commandName}': {kind} parameter '{name}' is listed but not mapped (field id null/0). Map to a Level-1 field id, or -1 for Iteration KEY under an Iteration Main Loop.",
                        0, commandId, null));
                }
            }
        }

        private static void Walk(
            AppProjectWorkFlowActionExDto composition,
            int owner,
            IReadOnlyList<AppProjectWorkFlowActionExDto> ownerCommands,
            Func<int, IReadOnlyList<AppProjectWorkFlowActionExDto>> externalCommands,
            List<WorkflowIssue> issues,
            HashSet<(int owner, int cmd)> reachable,
            HashSet<(int owner, int cmd)> lintedExternal,
            List<(int owner, int cmd)> path,
            int depth)
        {
            var key = (owner, Id(composition));
            reachable.Add(key);

            if (depth > MaxDepth)
            {
                issues.Add(Issue("error", "TREE_TOO_DEEP", $"Task tree deeper than {MaxDepth}.", owner, Id(composition), null));
                return;
            }

            if (composition.ActionType != WorkflowContractCatalog.CompositionActionType) return;
            var edges = composition.ActionAttribute?.ChildActionList;
            if (edges == null || edges.Count == 0) return;

            path.Add(key);

            // Duplicate Sort among executable edges makes order ambiguous.
            var dupSort = edges.Where(e => e.CommandId.HasValue && !string.IsNullOrEmpty(e.CommandDisplay) && e.Sort.HasValue)
                .GroupBy(e => e.Sort.Value).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            foreach (var s in dupSort)
            {
                issues.Add(Issue("warning", "DUPLICATE_SORT",
                    $"Composition {Id(composition)} has several child edges with Sort={s}; execution order between them is not defined.",
                    owner, Id(composition), null));
            }

            var hasSwitch = composition.ActionAttribute.ChildCommandsSwitchConditionFieldId.HasValue;

            foreach (var edge in edges)
            {
                if (!edge.CommandId.HasValue)
                {
                    issues.Add(Issue("error", "EDGE_NO_COMMAND", "A child edge has no CommandId.", owner, null, Id(composition)));
                    continue;
                }
                var childId = edge.CommandId.Value;

                if (string.IsNullOrEmpty(edge.CommandDisplay))
                {
                    issues.Add(Issue("error", "EDGE_DISPLAY_EMPTY",
                        $"Edge to command {childId} has an empty CommandDisplay; the executor filters it out, so the task never runs.",
                        owner, childId, Id(composition)));
                }

                if (edge.PredictValue.HasValue && !hasSwitch)
                {
                    issues.Add(Issue("warning", "PREDICT_WITHOUT_SWITCH",
                        $"Edge to command {childId} sets PredictValue but composition {Id(composition)} has no ChildCommandsSwitchConditionFieldId; the value is ignored.",
                        owner, childId, Id(composition)));
                }

                AppProjectWorkFlowActionExDto child;
                int childOwner;
                IReadOnlyList<AppProjectWorkFlowActionExDto> childOwnerCommands;

                if (edge.ExternalTransactionId.HasValue)
                {
                    childOwner = edge.ExternalTransactionId.Value;
                    childOwnerCommands = externalCommands?.Invoke(childOwner);
                    if (childOwnerCommands == null)
                    {
                        issues.Add(Issue("error", "EXTERNAL_TRANSACTION_MISSING",
                            $"Edge to command {childId} references external Transaction {childOwner}, which does not exist or is not accessible.",
                            owner, childId, Id(composition)));
                        continue;
                    }
                    child = childOwnerCommands.FirstOrDefault(c => Id(c) == childId);
                    if (child == null)
                    {
                        issues.Add(Issue("error", "EXTERNAL_COMMAND_MISSING",
                            $"Command {childId} is not defined in external Transaction {childOwner}.",
                            owner, childId, Id(composition)));
                        continue;
                    }
                    issues.Add(Issue("info", "EXTERNAL_TASK_CONTEXT",
                        $"Command {childId} runs from external Transaction {childOwner} with an empty record key (new-record context). It will not load an existing record unless a Batch path supplies keys.",
                        owner, childId, Id(composition)));
                    if (lintedExternal.Add((childOwner, childId))) LintCommand(child, childOwner, issues);
                }
                else
                {
                    childOwner = owner;
                    childOwnerCommands = ownerCommands;
                    child = ownerCommands.FirstOrDefault(c => Id(c) == childId);
                    if (child == null)
                    {
                        issues.Add(Issue("error", "EDGE_DANGLING",
                            $"Edge references command {childId}, which is not defined in this workflow.",
                            owner, childId, Id(composition)));
                        continue;
                    }
                }

                var childKey = (childOwner, childId);
                if (path.Contains(childKey))
                {
                    issues.Add(Issue("error", "CYCLE",
                        $"Cycle detected: command {childId} (owner {childOwner}) is already on the execution path. The tree builder would recurse forever.",
                        owner, childId, Id(composition)));
                    continue;
                }

                Walk(child, childOwner, childOwnerCommands, externalCommands, issues, reachable, lintedExternal, path, depth + 1);
            }

            path.RemoveAt(path.Count - 1);
        }

        private static void LintCommand(AppProjectWorkFlowActionExDto c, int owner, List<WorkflowIssue> issues)
        {
            var id = Id(c);
            if (!c.ActionType.HasValue)
            {
                issues.Add(Issue("error", "ACTION_TYPE_MISSING", $"Command {id} '{c.Name}' has no ActionType.", owner, id, null));
                return;
            }

            var at = c.ActionType.Value;
            var support = WorkflowContractCatalog.SupportStatusOf(at);
            if (support == "unsupported")
            {
                issues.Add(Issue("error", "ACTION_TYPE_UNSUPPORTED",
                    $"Command {id} '{c.Name}' uses ActionType {at}, which has no enum value or server execution path.", owner, id, null));
                return;
            }
            if (support == "not_offered_in_workflow")
            {
                issues.Add(Issue("warning", "ACTION_TYPE_NOT_FOR_WORKFLOW",
                    $"Command {id} '{c.Name}' uses ActionType {at} ({WorkflowContractCatalog.NameOf(at)}), which the Workflow editor does not offer and which is not a background workflow operation.",
                    owner, id, null));
                return;
            }

            var attr = c.ActionAttribute;

            switch (at)
            {
                case WorkflowContractCatalog.TableUpsertSqlActionType:
                    var upsertError = attr?.TableUpsertSql?.Validate() ?? (attr?.TableUpsertSql == null ? "Table Upsert SQL settings are required." : null);
                    if (upsertError != null) issues.Add(Issue("error", "TABLE_UPSERT_SQL_CONFIG", upsertError, owner, id, null));
                    break;
                case WorkflowContractCatalog.PromptAiLlmActionType:
                    var llmError = attr?.LlmPrompt == null ? "Prompt AI LLM settings are required." : attr.LlmPrompt.Validate();
                    if (llmError != null) issues.Add(Issue("error", "AI_LLM_CONFIG", llmError, owner, id, null));
                    break;
                case WorkflowContractCatalog.CallAiAgentActionType:
                    var agentError = attr?.AiAgent?.Validate() ?? (attr?.AiAgent == null ? "Call Local AI Agent settings are required." : null);
                    if (agentError != null) issues.Add(Issue("error", "AI_AGENT_CONFIG", agentError, owner, id, null));
                    break;
                case WorkflowContractCatalog.ExecuteSqlActionType:
                    var sql = c.NotificationMessage;
                    var legacySql = attr?.SqlStatement;
                    if (string.IsNullOrWhiteSpace(sql) && !string.IsNullOrWhiteSpace(legacySql))
                    {
                        issues.Add(Issue("error", "SQL_FIELD_MISMATCH",
                            $"Command {id} '{c.Name}': SQL is stored in ActionAttribute.SqlStatement but the executor reads NotificationMessage, so it runs with empty SQL.",
                            owner, id, null));
                    }
                    else if (string.IsNullOrWhiteSpace(sql))
                    {
                        issues.Add(Issue("error", "SQL_EMPTY", $"Command {id} '{c.Name}' (Execute SQL) has no SQL in NotificationMessage.", owner, id, null));
                    }
                    if (!string.IsNullOrWhiteSpace(sql) && Regex.Matches(sql, @"\[(?:GlobalTF|TF)_[^\]]*\]", RegexOptions.IgnoreCase)
                        .Cast<Match>().Any(m => !Regex.IsMatch(m.Value, @"^\[(?:GlobalTF|TF)_[1-9]\d*_[^\]]+\]$", RegexOptions.IgnoreCase)))
                        issues.Add(Issue("error", "SQL_FIELD_TOKEN_UNRESOLVED",
                            $"Command {id} '{c.Name}': SQL contains a field-token placeholder without a real positive field ID. Read the Workflow parameters and insert the actual [GlobalTF_ID_DbName] token.", owner, id, null));
                    break;

                case WorkflowContractCatalog.CallApiOperationActionType:
                    if (!c.DataTransferSettingId.HasValue)
                        issues.Add(Issue("error", "API_BINDING_MISSING",
                            $"Command {id} '{c.Name}' (Call API Operation) has no DataTransferSettingId; the API Operation binding is missing.", owner, id, null));
                    break;

                case WorkflowContractCatalog.ExecuteDataTransferActionType:
                    if (!c.DataTransferSettingId.HasValue)
                        issues.Add(Issue("error", "TRANSFER_BINDING_MISSING",
                            $"Command {id} '{c.Name}' (Execute Data Transfer) has no DataTransferSettingId.", owner, id, null));
                    break;

                case 66:
                    if (attr?.JsonImportSettingId == null)
                        issues.Add(Issue("error", "IMPORT_SETTING_MISSING", $"Command {id} '{c.Name}' (Import JSON) has no JsonImportSettingId.", owner, id, null));
                    if (string.IsNullOrWhiteSpace(attr?.FilePath))
                        issues.Add(Issue("error", "IMPORT_FILEPATH_MISSING",
                            $"Command {id} '{c.Name}' (Import JSON) has no FilePath. Ask the user source type (server folder/file, URL, FTP, App File MGT) then set ActionAttribute.FilePath.",
                            owner, id, null));
                    break;
                case 67:
                    if (attr?.ExcelImportSettingId == null)
                        issues.Add(Issue("error", "IMPORT_SETTING_MISSING", $"Command {id} '{c.Name}' (Import Excel) has no ExcelImportSettingId.", owner, id, null));
                    if (string.IsNullOrWhiteSpace(attr?.FilePath))
                        issues.Add(Issue("error", "IMPORT_FILEPATH_MISSING",
                            $"Command {id} '{c.Name}' (Import Excel) has no FilePath. Ask the user source type then set ActionAttribute.FilePath.",
                            owner, id, null));
                    break;
                case 76:
                case 77:
                    if (string.IsNullOrWhiteSpace(attr?.FilePath))
                        issues.Add(Issue("error", "IMPORT_FILEPATH_MISSING",
                            $"Command {id} '{c.Name}' (multi-file Import) has no folder FilePath. Ask the user for server/FTP/App File MGT folder then set ActionAttribute.FilePath.",
                            owner, id, null));
                    break;
                case WorkflowContractCatalog.RestApiImportActionType:
                    if (attr?.RestApiDbImportSettingId == null)
                        issues.Add(Issue("error", "IMPORT_SETTING_MISSING", $"Command {id} '{c.Name}' (Import Rest setting) has no RestApiDbImportSettingId.", owner, id, null));
                    break;
                case 72:
                    if (attr?.DbToDbImportSettingId == null)
                        issues.Add(Issue("error", "IMPORT_SETTING_MISSING", $"Command {id} '{c.Name}' (Import DB-To-DB) has no DbToDbImportSettingId.", owner, id, null));
                    break;
                case WorkflowContractCatalog.CompositionActionType:
                    break;
            }

            // Batch source completeness (only when the command is flagged as batch).
            if (attr != null && attr.IsBatchCommand)
            {
                switch (attr.BatchCommandSourceFromType)
                {
                    case 1: // DataSet
                        if (!attr.BatchCommandDataSetId.HasValue || string.IsNullOrWhiteSpace(attr.BatchCommandSourceDataSetFieldName))
                            issues.Add(Issue("error", "BATCH_DATASET_INCOMPLETE",
                                $"Command {id} '{c.Name}': DataSet batch needs BatchCommandDataSetId and BatchCommandSourceDataSetFieldName (a real record-id column).", owner, id, null));
                        break;
                    case 2: // Search
                        if (!attr.BatchCommandSearchId.HasValue || !attr.BatchCommandSourceViewFieldId.HasValue)
                            issues.Add(Issue("error", "BATCH_SEARCH_INCOMPLETE",
                                $"Command {id} '{c.Name}': Search batch needs BatchCommandSearchId and BatchCommandSourceViewFieldId.", owner, id, null));
                        break;
                    case 3: // ChildUnit
                        if (!attr.ForeachLoopSourceUnitId.HasValue)
                            issues.Add(Issue("error", "BATCH_CHILDUNIT_INCOMPLETE",
                                $"Command {id} '{c.Name}': Child Unit batch needs ForeachLoopSourceUnitId.", owner, id, null));
                        break;
                    default:
                        issues.Add(Issue("error", "BATCH_SOURCE_MISSING",
                            $"Command {id} '{c.Name}' is flagged as batch but BatchCommandSourceFromType is not 1 (DataSet), 2 (Search) or 3 (ChildUnit).", owner, id, null));
                        break;
                }
            }

            // Path A shape: a Composition named like an Iteration Loop must actually enable Iteration + source.
            if (c.ActionType == WorkflowContractCatalog.CompositionActionType
                && attr != null
                && !attr.IsBatchCommand
                && LooksLikeIterationLoopName(c.Name))
            {
                issues.Add(Issue("warning", "ITERATION_LOOP_NOT_CONFIGURED",
                    $"Command {id} '{c.Name}' looks like an Iteration Loop but IsBatchCommand is false and no DataSet/Search KEY source is set. Enable Iteration Main Loop and set the KEY source (workflow_config_one_task).",
                    owner, id, null));
            }

        }

        private static bool LooksLikeIterationLoopName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            var n = name.Trim();
            return n.IndexOf("Iteration", StringComparison.OrdinalIgnoreCase) >= 0
                   || n.IndexOf("Iterat", StringComparison.OrdinalIgnoreCase) >= 0
                   || (n.IndexOf("Loop", StringComparison.OrdinalIgnoreCase) >= 0
                       && (n.IndexOf("Import", StringComparison.OrdinalIgnoreCase) >= 0
                           || n.IndexOf("Batch", StringComparison.OrdinalIgnoreCase) >= 0
                           || n.IndexOf("Process", StringComparison.OrdinalIgnoreCase) >= 0));
        }

        private static int Id(AppProjectWorkFlowActionExDto c) => Convert.ToInt32(c.Id);

        private static WorkflowIssue Issue(string severity, string code, string message, int owner, int? cmd, int? parent)
            => new WorkflowIssue
            {
                Severity = severity,
                Code = code,
                Message = message,
                OwnerTransactionId = owner,
                CommandId = cmd,
                ParentCommandId = parent
            };

        /// <summary>
        /// Import tasks may be scaffolded without setting id / FilePath (shell-first):
        /// 66/67/76/77 file imports and 71 Rest API import. Live-import binds them after
        /// Import/API Setting return via workflow_config_one_task.
        /// </summary>
        public static bool IsLiveImportDeferredBindActionType(int actionType)
            => actionType == WorkflowContractCatalog.JsonImportActionType
               || actionType == WorkflowContractCatalog.ExcelImportActionType
               || actionType == WorkflowContractCatalog.MultiJsonImportActionType
               || actionType == WorkflowContractCatalog.MultiExcelImportActionType
               || actionType == WorkflowContractCatalog.RestApiImportActionType;

        /// <summary>
        /// Plan preview must not treat deferred Import bind gaps on NEW scaffold tasks as PLAN_WOULD_BREAK_WORKFLOW.
        /// Clearing bind on an existing Import task still introduces a blocking error.
        /// </summary>
        public static bool IsDeferredImportScaffoldError(WorkflowIssue issue, ISet<int> newImportCommandIds)
        {
            if (issue == null || newImportCommandIds == null || newImportCommandIds.Count == 0)
                return false;
            if (!issue.CommandId.HasValue || !newImportCommandIds.Contains(issue.CommandId.Value))
                return false;
            return string.Equals(issue.Code, "IMPORT_SETTING_MISSING", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(issue.Code, "IMPORT_FILEPATH_MISSING", StringComparison.OrdinalIgnoreCase);
        }
    }
}
