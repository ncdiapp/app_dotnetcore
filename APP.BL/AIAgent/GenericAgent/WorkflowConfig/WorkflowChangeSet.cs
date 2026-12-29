using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using APP.Components.Dto;
using APP.Components.EntityDto;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent.WorkflowConfig
{
    /// <summary>
    /// One declarative change to an existing Workflow definition (the "blueprint" unit of a configuration plan).
    /// Task / parent references are either a numeric command id or the stable <see cref="Key"/> of an
    /// <c>add_task</c> earlier in the same plan (new commands have no real id until the plan is applied).
    /// </summary>
    public sealed class WorkflowChangeOp
    {
        [JsonExtensionData] public IDictionary<string, JToken> UnknownOptions { get; set; }
        /// <summary>create_workflow | add_task | attach_task | attach_external | detach | detach_external | remove_task | reorder | set_edge | set_sql | rename_task</summary>
        [JsonProperty("op")] public string Op { get; set; }
        /// <summary>add_task only: stable key ([a-z][a-z0-9_]{0,39}) used by later ops of the same plan.</summary>
        [JsonProperty("key", NullValueHandling = NullValueHandling.Ignore)] public string Key { get; set; }
        [JsonProperty("name", NullValueHandling = NullValueHandling.Ignore)] public string Name { get; set; }
        [JsonProperty("actionType", NullValueHandling = NullValueHandling.Ignore)] public int? ActionType { get; set; }
        /// <summary>Composition command id or key; omitted = the root command.</summary>
        [JsonProperty("parent", NullValueHandling = NullValueHandling.Ignore)] public string Parent { get; set; }
        [JsonProperty("task", NullValueHandling = NullValueHandling.Ignore)] public string Task { get; set; }
        /// <summary>1-based position among the parent's edges; omitted = append.</summary>
        [JsonProperty("position", NullValueHandling = NullValueHandling.Ignore)] public int? Position { get; set; }
        [JsonProperty("sql", NullValueHandling = NullValueHandling.Ignore)] public string Sql { get; set; }
        [JsonProperty("description", NullValueHandling = NullValueHandling.Ignore)] public string Description { get; set; }
        [JsonProperty("skip", NullValueHandling = NullValueHandling.Ignore)] public bool? Skip { get; set; }
        [JsonProperty("continueOnError", NullValueHandling = NullValueHandling.Ignore)] public bool? ContinueOnError { get; set; }
        [JsonProperty("predictValue", NullValueHandling = NullValueHandling.Ignore)] public int? PredictValue { get; set; }
        /// <summary>reorder only: complete new order of the parent's edges.</summary>
        [JsonProperty("order", NullValueHandling = NullValueHandling.Ignore)] public List<string> Order { get; set; }
        /// <summary>create_workflow only: Application the new Workflow belongs to (optional).</summary>
        [JsonProperty("applicationId", NullValueHandling = NullValueHandling.Ignore)] public int? ApplicationId { get; set; }
        /// <summary>attach_external / detach_external: the OTHER Transaction (Workflow) that owns the command given in "task".</summary>
        [JsonProperty("transaction", NullValueHandling = NullValueHandling.Ignore)] public int? Transaction { get; set; }
        /// <summary>set_param: parameter field id, the key of an earlier add_param, or its exact current name.</summary>
        [JsonProperty("param", NullValueHandling = NullValueHandling.Ignore)] public string Param { get; set; }
        /// <summary>add_param / set_param: the parameter's default value ("" clears it).</summary>
        [JsonProperty("defaultValue", NullValueHandling = NullValueHandling.Ignore)] public string DefaultValue { get; set; }
        /// <summary>add_task type 87: invocation-local entry agent, prompt and execution settings.</summary>
        [JsonProperty("aiAgent", NullValueHandling = NullValueHandling.Ignore)] public CommandAgentSettingDto AiAgent { get; set; }
        [JsonProperty("llmPrompt", NullValueHandling = NullValueHandling.Ignore)] public CommandLlmPromptSettingDto LlmPrompt { get; set; }
        [JsonProperty("tableUpsertSql", NullValueHandling = NullValueHandling.Ignore)] public CommandTableUpsertSqlSettingDto TableUpsertSql { get; set; }
        /// <summary>add_task (types 43 / 59) and set_binding: the Data Transfer setting the command executes.</summary>
        [JsonProperty("dataTransferSettingId", NullValueHandling = NullValueHandling.Ignore)] public int? DataTransferSettingId { get; set; }
        /// <summary>add_task type 71: ApiTableImportSetting SettingParameterId (RestApiDbImportSettingId).</summary>
        [JsonProperty("restApiDbImportSettingId", NullValueHandling = NullValueHandling.Ignore)] public int? RestApiDbImportSettingId { get; set; }
        /// <summary>add_task type 71 optional: JSON object of API query param name → transaction field id (or -1 = Iteration KEY).</summary>
        [JsonProperty("queryParamMappingsJson", NullValueHandling = NullValueHandling.Ignore)] public string QueryParamMappingsJson { get; set; }
        /// <summary>add_task type 71 optional: JSON object of API path param name → transaction field id (or -1 = Iteration KEY).</summary>
        [JsonProperty("pathParamMappingsJson", NullValueHandling = NullValueHandling.Ignore)] public string PathParamMappingsJson { get; set; }
        /// <summary>add_task type 66/76: JsonFileTableImportSetting SettingParameterId.</summary>
        [JsonProperty("jsonImportSettingId", NullValueHandling = NullValueHandling.Ignore)] public int? JsonImportSettingId { get; set; }
        /// <summary>add_task type 66 optional: file/URL/FTP path for Import JSON.</summary>
        [JsonProperty("filePath", NullValueHandling = NullValueHandling.Ignore)] public string FilePath { get; set; }
        /// <summary>add_param / set_param: "Mapping To Batch Log Description" (the value is part of the batch description).</summary>
        [JsonProperty("batchLogDescription", NullValueHandling = NullValueHandling.Ignore)] public bool? BatchLogDescription { get; set; }
        /// <summary>upsert_start_trigger: HH:mm. Creates a backend AppWorkflowScheduleJob; prefer workflow_setup_scheduler for full control.</summary>
        [JsonProperty("startTime", NullValueHandling = NullValueHandling.Ignore)] public string StartTime { get; set; }
        /// <summary>upsert_start_trigger: MINUTE | HOURLY | DAILY | WEEKLY | MONTHLY | ONCE.</summary>
        [JsonProperty("scheduleType", NullValueHandling = NullValueHandling.Ignore)] public string ScheduleType { get; set; }
        /// <summary>upsert_start_trigger: repeat interval for the schedule type (digits only).</summary>
        [JsonProperty("repeatEvery", NullValueHandling = NullValueHandling.Ignore)] public string RepeatEvery { get; set; }
    }

    public sealed class WorkflowChangeStep    {
        public int Index { get; set; }
        public string Op { get; set; }
        public string Summary { get; set; }
    }

    public sealed class WorkflowChangeOptions
    {
        /// <summary>Only the approved shell phase may save unconfigured tasks of their real operation type.</summary>
        public bool AllowTaskScaffolds { get; set; }
        /// <summary>
        /// key → real command id for add_task commands that were already created by an earlier (interrupted)
        /// apply. Such commands are adopted instead of being created again (idempotent resume).
        /// </summary>
        public IDictionary<string, int> AdoptedKeyToId { get; set; }
        /// <summary>Resolves the command list of another Transaction (null = missing / not accessible). Required for attach_external / detach_external; preview and apply must use the same resolver.</summary>
        public Func<int, IReadOnlyList<AppProjectWorkFlowActionExDto>> ExternalCommands { get; set; }
        /// <summary>Transaction id of the Workflow being changed (0 / null when it does not exist yet); an external edge to itself is refused.</summary>
        public int? WorkflowTransactionId { get; set; }
        /// <summary>
        /// The Workflow's current parameters (root-unit fields), MODIFIED IN PLACE by add_param / set_param.
        /// Pass a clone for a preview. Null = parameter operations are refused (e.g. a plan that creates the Workflow).
        /// </summary>
        public List<WorkflowParam> Parameters { get; set; }
        /// <summary>True when a Data Transfer setting with that id exists (required for add_task 43 / 59 and set_binding; preview and apply use the same resolver).</summary>
        public Func<int, bool> DataTransferSettingExists { get; set; }
        /// <summary>Optional: return TransferTypeId of a Data Transfer setting (for Call API vs Api→DM checks).</summary>
        public Func<int, int?> DataTransferSettingTransferType { get; set; }
        /// <summary>True when SettingParameterId is an ApiTableImportSetting (required for add_task 71).</summary>
        public Func<int, bool> ApiTableImportSettingExists { get; set; }
        /// <summary>True when SettingParameterId is a JsonFileTableImportSetting (required for add_task 66/76).</summary>
        public Func<int, bool> JsonFileTableImportSettingExists { get; set; }
        /// <summary>Application the Workflow already belongs to. publish_to_menu cannot move it to a different one.</summary>
        public int? CurrentApplicationId { get; set; }
    }
    public sealed class WorkflowChangeResult
    {
        public List<AppProjectWorkFlowActionExDto> Commands { get; set; }
        public List<WorkflowChangeStep> Steps { get; } = new();
        public string Error { get; set; }
        public int? ErrorIndex { get; set; }
        /// <summary>key → command id (negative temporary id until the command is created).</summary>
        public Dictionary<string, int> KeyToId { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Keys of add_task ops in plan order, with the command type; the apply phase creates these first.</summary>
        public List<NewTask> NewTasks { get; } = new();
        public List<int> RemovedCommandIds { get; } = new();
        /// <summary>Number of external Transaction edges added by attach_external.</summary>
        public int ExternalEdgesAdded { get; set; }
        /// <summary>Parameters that add_param introduces (not yet created); the apply phase creates them before the Workflow is saved.</summary>
        public List<WorkflowParam> NewParams { get; } = new();
        /// <summary>Real field ids of parameters that remove_param deletes (the apply phase deletes them after the Workflow was saved).</summary>
        public List<int> RemovedParamIds { get; } = new();
        /// <summary>add_param key → parameter (also for parameters adopted from an earlier interrupted apply).</summary>
        public Dictionary<string, WorkflowParam> ParamKeys { get; } = new(StringComparer.OrdinalIgnoreCase);        public bool Ok => Error == null;

        public sealed class NewTask
        {
            public bool ConfigurationDeferred { get; set; }
            public string Key { get; set; }
            public int TempId { get; set; }
            public string Name { get; set; }
            public int ActionType { get; set; }
            public string Description { get; set; }
            public CommandAgentSettingDto AiAgent { get; set; }
            public CommandLlmPromptSettingDto LlmPrompt { get; set; }
            public CommandTableUpsertSqlSettingDto TableUpsertSql { get; set; }
            public string Sql { get; set; }
            public int? DataTransferSettingId { get; set; }
            public int? RestApiDbImportSettingId { get; set; }
            public string QueryParamMappingsJson { get; set; }
            public string PathParamMappingsJson { get; set; }
            public int? JsonImportSettingId { get; set; }
            public string FilePath { get; set; }
        }
    }

    /// <summary>
    /// Pure, side-effect-free application of <see cref="WorkflowChangeOp"/>s to a command list.
    /// The same code runs for the plan preview (on a clone) and for the real apply (on the freshly loaded list),
    /// so the preview cannot drift from what is written.
    /// Edge model: only the root-or-Composition command's ChildActionList (Sort / CommandId / CommandDisplay /
    /// IsSkip / IsGoToNextCommandWithError / PredictValue) is touched; ExternalTransaction edges are never altered.
    /// </summary>
    public static class WorkflowChangeApplier
    {
        public const int MaxOps = 30;
        public const int MaxSqlChars = 100_000;
        public const int MaxNameChars = 200;

        /// <summary>Operation types a plan can currently create (config fully expressible by the ops).</summary>
        public static readonly int[] CreatableActionTypes =
        {
            WorkflowContractCatalog.CompositionActionType, WorkflowContractCatalog.ExecuteSqlActionType, WorkflowContractCatalog.CallAiAgentActionType, WorkflowContractCatalog.PromptAiLlmActionType,
            WorkflowContractCatalog.TableUpsertSqlActionType,
            // no configuration of their own (they act on the Workflow's own data / model settings)
            49, 50, 205, 44, 45,
            // need a Data Transfer setting (dataTransferSettingId)
            WorkflowContractCatalog.ExecuteDataTransferActionType, WorkflowContractCatalog.CallApiOperationActionType,
            // need RestApiDbImportSettingId (ApiTableImportSetting)
            WorkflowContractCatalog.RestApiImportActionType,
            // need JsonImportSettingId (JsonFileTableImportSetting)
            WorkflowContractCatalog.JsonImportActionType, WorkflowContractCatalog.MultiJsonImportActionType
        };

        /// <summary>Types that run a Data Transfer setting and therefore need dataTransferSettingId.</summary>
        public static readonly int[] BindingActionTypes = { WorkflowContractCatalog.ExecuteDataTransferActionType, WorkflowContractCatalog.CallApiOperationActionType };

        /// <summary>
        /// Op that makes a plan create a NEW Workflow (default parameters + root Composition). Must be the first and only such op;
        /// the following ops then apply to the new Workflow's root. It does not change the command list itself — the caller
        /// provides the (synthetic or freshly created) root command, so preview and apply run the same remaining ops.
        /// </summary>
        public const string CreateWorkflowOp = "create_workflow";

        private static readonly Regex KeyRegex = new(@"^[a-z][a-z0-9_]{0,39}$", RegexOptions.Compiled);
        private static readonly string[] KnownOps =
            { CreateWorkflowOp, "add_task", "attach_task", "attach_external", "detach", "detach_external", "remove_task", "reorder", "set_edge", "set_sql", "rename_task", "add_param", "set_param", "remove_param", "set_binding", "publish_to_menu", "upsert_start_trigger" };

        public static List<WorkflowChangeOp> ParseOps(string changesJson, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(changesJson)) { error = "changesJson is required (a JSON array of operations)."; return null; }
            try
            {
                var ops = JsonConvert.DeserializeObject<List<WorkflowChangeOp>>(changesJson);
                if (ops == null || ops.Count == 0) { error = "changesJson must contain at least one operation."; return null; }
                if (ops.Count > MaxOps) { error = $"At most {MaxOps} operations per plan (got {ops.Count}). Split the work into several plans."; return null; }
                for (int i = 0; i < ops.Count; i++)
                {
                    var o = ops[i];
                    if (o == null || string.IsNullOrWhiteSpace(o.Op) || !KnownOps.Contains(o.Op.Trim().ToLowerInvariant()))
                    {
                        error = string.IsNullOrWhiteSpace(o?.Op)
                            ? $"Operation #{i + 1}: the \"op\" field is missing. Every operation needs op, for example {{\"op\":\"attach_task\",\"task\":103}}. Supported: {string.Join(", ", KnownOps)}."
                            : $"Operation #{i + 1}: unknown op '{o.Op}'. Supported: {string.Join(", ", KnownOps)}.";
                        return null;
                    }
                    o.Op = o.Op.Trim().ToLowerInvariant();
                    if (o.UnknownOptions?.Count > 0)
                    {
                        error = $"Operation #{i + 1}: unsupported option(s): {string.Join(", ", o.UnknownOptions.Keys)}. "
                            + "For edge failure handling use continueOnError (not isContinueOnError); external set_edge also needs transaction.";
                        return null;
                    }
                }
                return ops;
            }
            catch (Exception ex) { error = "changesJson is not valid: " + ex.Message; return null; }
        }

        /// <summary>Deep copy through JSON so a preview never mutates objects that may be shared with caches.</summary>
        public static List<AppProjectWorkFlowActionExDto> Clone(IEnumerable<AppProjectWorkFlowActionExDto> commands)
        {
            var json = JsonConvert.SerializeObject(commands.ToList());
            return JsonConvert.DeserializeObject<List<AppProjectWorkFlowActionExDto>>(json) ?? new List<AppProjectWorkFlowActionExDto>();
        }

        /// <summary>Applies <paramref name="ops"/> to <paramref name="commands"/> IN PLACE (the list and its DTOs are modified).</summary>
        public static WorkflowChangeResult Apply(List<AppProjectWorkFlowActionExDto> commands, IReadOnlyList<WorkflowChangeOp> ops, WorkflowChangeOptions options = null)
        {
            var res = new WorkflowChangeResult { Commands = commands };
            var adopted = options?.AdoptedKeyToId;
            int nextTemp = -1;

            for (int i = 0; i < ops.Count; i++)
            {
                var op = ops[i];
                if (op.Op == CreateWorkflowOp && i != 0)
                {
                    res.Error = $"Operation #{i + 1} ({op.Op}): create_workflow must be the first operation of a plan (and used once).";
                    res.ErrorIndex = i + 1;
                    return res;
                }
                string summary;
                string err = Run(commands, op, res, adopted, options, ref nextTemp, out summary);
                if (err != null)
                {
                    res.Error = $"Operation #{i + 1} ({op.Op}): {err}";
                    res.ErrorIndex = i + 1;
                    return res;
                }
                res.Steps.Add(new WorkflowChangeStep { Index = i + 1, Op = op.Op, Summary = summary });
            }
            return res;
        }

        // ── operations ─────────────────────────────────────────────────────────

        private static string Run(List<AppProjectWorkFlowActionExDto> cmds, WorkflowChangeOp op, WorkflowChangeResult res,
            IDictionary<string, int> adopted, WorkflowChangeOptions options, ref int nextTemp, out string summary)
        {
            summary = null;
            switch (op.Op)
            {
                case CreateWorkflowOp: return CreateWorkflow(op, out summary);
                case "add_task": return AddTask(cmds, op, res, adopted, options, ref nextTemp, out summary);
                case "attach_task": return AttachTask(cmds, op, res, out summary);
                case "attach_external": return AttachExternal(cmds, op, res, options, out summary);
                case "detach": return Detach(cmds, op, res, out summary);
                case "detach_external": return DetachExternal(cmds, op, res, out summary);
                case "remove_task": return RemoveTask(cmds, op, res, out summary);
                case "reorder": return Reorder(cmds, op, res, out summary);
                case "set_edge": return SetEdge(cmds, op, res, out summary);
                case "set_sql": return SetSql(cmds, op, res, out summary);
                case "rename_task": return RenameTask(cmds, op, res, out summary);
                case "add_param": return AddParam(op, res, options, out summary);
                case "set_param": return SetParam(op, res, options, out summary);
                case "remove_param": return RemoveParam(cmds, op, res, options, out summary);
                case "set_binding": return SetBinding(cmds, op, res, options, out summary);
                case "publish_to_menu": return PublishToMenu(op, options, out summary);
                case "upsert_start_trigger": return UpsertStartTrigger(op, out summary);
            }
            return "unsupported operation";
        }

        private static readonly string[] ScheduleTypes = { "MINUTE", "HOURLY", "DAILY", "WEEKLY", "MONTHLY", "ONCE" };
        private static readonly Regex TaskNameRegex = new Regex("^[A-Za-z0-9][A-Za-z0-9 _\\-]{0,79}$", RegexOptions.Compiled);
        private static readonly Regex TimeRegex = new Regex("^([01][0-9]|2[0-3]):[0-5][0-9]$", RegexOptions.Compiled);

        private static string PublishToMenu(WorkflowChangeOp op, WorkflowChangeOptions options, out string summary)
        {
            summary = null;
            // Same as editor "Add To Main Menu": Form+Search under Workflow Automation sidebar (not Application package).
            // applicationId optional when Workflow already has SaasApplicationId (Search/DataSet ownership).
            if (op.ApplicationId.HasValue && op.ApplicationId.Value > 0
                && options?.CurrentApplicationId.HasValue == true
                && options.CurrentApplicationId.Value != op.ApplicationId.Value)
                return $"this Workflow belongs to Application {options.CurrentApplicationId.Value}. publish_to_menu cannot move it to Application {op.ApplicationId.Value}.";
            if ((!op.ApplicationId.HasValue || op.ApplicationId.Value <= 0)
                && !(options?.CurrentApplicationId.HasValue == true && options.CurrentApplicationId.Value > 0))
                return "applicationId is required when the Workflow has no SaasApplicationId yet (Search/DataSet ownership).";
            var app = op.ApplicationId ?? options.CurrentApplicationId;
            summary = $"Publish this Workflow under Workflow Automation main menu (same as editor Add To Main Menu; Application {app} owns Form/Search).";
            return null;
        }

        private static string UpsertStartTrigger(WorkflowChangeOp op, out string summary)
        {
            summary = null;
            var name = (op.Name ?? "").Trim();
            if (!TaskNameRegex.IsMatch(name))
                return "name is required and may contain only letters, digits, spaces, hyphens and underscores (max 80).";
            var schedule = (op.ScheduleType ?? "").Trim().ToUpperInvariant();
            if (!ScheduleTypes.Contains(schedule))
                return "scheduleType must be MINUTE, HOURLY, DAILY, WEEKLY, MONTHLY or ONCE.";
            if (string.IsNullOrWhiteSpace(op.StartTime) || !TimeRegex.IsMatch(op.StartTime.Trim()))
                return "startTime is required as HH:mm (24-hour).";
            if (!string.IsNullOrWhiteSpace(op.RepeatEvery) && !Regex.IsMatch(op.RepeatEvery.Trim(), "^[1-9][0-9]{0,3}$"))
                return "repeatEvery must be a positive integer up to 9999, or omitted.";
            summary = $"Create/update a backend schedule job '{name}' ({schedule} at {op.StartTime.Trim()}" +
                      (string.IsNullOrWhiteSpace(op.RepeatEvery) ? "" : $", every {op.RepeatEvery.Trim()}") +
                      "). Prefer workflow_setup_scheduler for full date/time zone control. Does not Run Now.";
            return null;
        }

        private static string CreateWorkflow(WorkflowChangeOp op, out string summary)
        {
            summary = null;
            if (string.IsNullOrWhiteSpace(op.Name)) return "name is required (the new Workflow's name).";
            if (op.Name.Trim().Length > MaxNameChars) return $"name is longer than {MaxNameChars} characters.";
            if (op.ApplicationId.HasValue && op.ApplicationId.Value <= 0) return "applicationId must be a positive Application id (or omitted).";
            summary = $"Create new Workflow '{op.Name.Trim()}'" +
                      (op.ApplicationId.HasValue ? $" in Application {op.ApplicationId}" : " (no Application)") +
                      " with the default parameters and a root Composition";
            return null;
        }

        private static string AddTask(List<AppProjectWorkFlowActionExDto> cmds, WorkflowChangeOp op, WorkflowChangeResult res,
            IDictionary<string, int> adopted, WorkflowChangeOptions options, ref int nextTemp, out string summary)
        {
            summary = null;
            if (string.IsNullOrWhiteSpace(op.Key) || !KeyRegex.IsMatch(op.Key ?? ""))
            {
                // Agents often omit key — derive a stable slug from name so the plan does not fail mid-Path A.
                var slug = SlugifyTaskKey(op.Name);
                if (string.IsNullOrWhiteSpace(slug) || !KeyRegex.IsMatch(slug))
                    return "key is required and must match [a-z][a-z0-9_]{0,39} (later operations refer to the new task by this key). Or pass a valid name so key can be auto-derived.";
                var candidate = slug;
                var n = 2;
                while (res.KeyToId.ContainsKey(candidate) || (adopted != null && adopted.ContainsKey(candidate)))
                {
                    var suffix = n.ToString();
                    candidate = slug.Length + suffix.Length > 40
                        ? slug.Substring(0, Math.Max(1, 40 - suffix.Length)) + suffix
                        : slug + suffix;
                    n++;
                }
                op.Key = candidate;
            }
            if (res.KeyToId.ContainsKey(op.Key)) return $"key '{op.Key}' is used twice.";
            if (string.IsNullOrWhiteSpace(op.Name)) return "name is required.";
            if (op.Name.Length > MaxNameChars) return $"name is longer than {MaxNameChars} characters.";
            if (!op.ActionType.HasValue || !CreatableActionTypes.Contains(op.ActionType.Value))
                return $"actionType {op.ActionType?.ToString() ?? "(missing)"} cannot be created by a plan yet. Creatable now: " +
                       string.Join(", ", CreatableActionTypes.Select(t => $"{t} {WorkflowContractCatalog.NameOf(t)}")) +
                       ". Other Operation types (messaging, imports, plugin / external calls, formulas, Matrix) need configuration these operations cannot express; ask the user to add them in the Workflow editor.";
            if (op.ActionType.Value != WorkflowContractCatalog.ExecuteSqlActionType && op.Sql != null)
                return "sql is only valid for Execute SQL (42).";
            if (op.Sql != null && op.Sql.Length > MaxSqlChars) return $"sql is longer than {MaxSqlChars} characters.";
            var placeholderError = CheckExecuteSqlPlaceholders(op.Sql);
            if (placeholderError != null) return placeholderError;
            if (op.ActionType == WorkflowContractCatalog.CallAiAgentActionType)
            {
                var agentError = op.AiAgent?.Validate() ?? (op.AiAgent == null ? "aiAgent settings are required for Call Local AI Agent." : null);
                if (agentError != null) return agentError;
            }
            if (op.ActionType == WorkflowContractCatalog.PromptAiLlmActionType)
            {
                var llmError = op.LlmPrompt == null ? "llmPrompt settings are required for Prompt AI LLM." : op.LlmPrompt.Validate();
                if (llmError != null && !(options?.AllowTaskScaffolds == true && op.LlmPrompt == null)) return llmError;
            }
            else if (op.LlmPrompt != null) return "llmPrompt options require Prompt AI LLM (88).";
            if (op.ActionType == WorkflowContractCatalog.TableUpsertSqlActionType)
            {
                var upsertError = op.TableUpsertSql?.Validate() ?? (op.TableUpsertSql == null ? "tableUpsertSql settings are required." : null);
                if (upsertError != null) return upsertError;
            }
            else if (op.TableUpsertSql != null) return "tableUpsertSql options require ActionType 89.";
            var isBinding = BindingActionTypes.Contains(op.ActionType.Value);
            var isRestImport = op.ActionType.Value == WorkflowContractCatalog.RestApiImportActionType;
            var isJsonImport = op.ActionType.Value == WorkflowContractCatalog.JsonImportActionType
                || op.ActionType.Value == WorkflowContractCatalog.MultiJsonImportActionType;
            if (isBinding)
            {
                var deferApi = options?.AllowTaskScaffolds == true
                    && op.ActionType == WorkflowContractCatalog.CallApiOperationActionType
                    && op.DataTransferSettingId == null;
                var bindErr = deferApi ? null : CheckBinding(op.DataTransferSettingId, options, op.ActionType);
                if (bindErr != null) return bindErr;
            }
            else if (op.DataTransferSettingId.HasValue)
                return "dataTransferSettingId is only valid for Execute Data Transfer (43) and Call API Operation (59).";
            if (isRestImport)
            {
                var importErr = CheckRestApiImportBinding(op.RestApiDbImportSettingId, options);
                if (importErr != null) return importErr;
            }
            else if (op.RestApiDbImportSettingId.HasValue
                     || !string.IsNullOrWhiteSpace(op.QueryParamMappingsJson)
                     || !string.IsNullOrWhiteSpace(op.PathParamMappingsJson))
                return "restApiDbImportSettingId / queryParamMappingsJson / pathParamMappingsJson are only valid for Import Rest setting (71).";
            if (isJsonImport)
            {
                var jsonErr = CheckJsonImportBinding(op.JsonImportSettingId, options);
                if (jsonErr != null) return jsonErr;
            }
            else if (op.JsonImportSettingId.HasValue)
                return "jsonImportSettingId is only valid for Import JSON (66) and Import Multi JSON (76).";
            else if (!string.IsNullOrWhiteSpace(op.FilePath))
                return "filePath on add_task is only valid for Import JSON (66) / Import Multi JSON (76).";

            List<KeyValuePair<string, int?>> queryMaps = null;
            List<KeyValuePair<string, int?>> pathMaps = null;
            if (isRestImport)
            {
                if (!TryParseParamMappings(op.QueryParamMappingsJson, "queryParamMappingsJson", out queryMaps, out var qErr))
                    return qErr;
                if (!TryParseParamMappings(op.PathParamMappingsJson, "pathParamMappingsJson", out pathMaps, out var pErr))
                    return pErr;
            }

            var parent = ResolveComposition(cmds, op.Parent, res, out var parentErr);
            if (parent == null) return parentErr;

            AppProjectWorkFlowActionExDto cmd;
            bool created;
            if (adopted != null && adopted.TryGetValue(op.Key, out var realId))
            {
                cmd = cmds.FirstOrDefault(c => IdOf(c) == realId);
                if (cmd == null) return $"command {realId} created for key '{op.Key}' by an earlier attempt no longer exists; rebuild the plan.";
                created = false;
            }
            else
            {
                cmd = new AppProjectWorkFlowActionExDto
                {
                    Id = nextTemp--,
                    ActionAttribute = new AppActionAttributeDto
                    {
                        LinkToUI = false,
                        IsLogCommandStartEnd = true,
                        IsLogErrorDetails = true,
                        ChildActionList = op.ActionType == WorkflowContractCatalog.CompositionActionType ? new List<ChildTransactionCommandDto>() : null
                    }
                };
                cmds.Add(cmd);
                created = true;
            }

            cmd.Name = op.Name.Trim();
            cmd.ActionType = op.ActionType;
            cmd.Description = op.Description;
            if (op.ActionType == WorkflowContractCatalog.ExecuteSqlActionType) cmd.NotificationMessage = op.Sql ?? "";
            if (isBinding) cmd.DataTransferSettingId = op.DataTransferSettingId;
            cmd.ActionAttribute ??= new AppActionAttributeDto();
            if (op.ActionType == WorkflowContractCatalog.TableUpsertSqlActionType)
                cmd.ActionAttribute.TableUpsertSql = JsonConvert.DeserializeObject<CommandTableUpsertSqlSettingDto>(JsonConvert.SerializeObject(op.TableUpsertSql));
            if (op.ActionType == WorkflowContractCatalog.CallAiAgentActionType)
                cmd.ActionAttribute.AiAgent = JsonConvert.DeserializeObject<CommandAgentSettingDto>(JsonConvert.SerializeObject(op.AiAgent));
            if (op.ActionType == WorkflowContractCatalog.PromptAiLlmActionType)
                cmd.ActionAttribute.LlmPrompt = JsonConvert.DeserializeObject<CommandLlmPromptSettingDto>(JsonConvert.SerializeObject(op.LlmPrompt));
            if (isRestImport)
            {
                cmd.ActionAttribute.RestApiDbImportSettingId = op.RestApiDbImportSettingId;
                if (queryMaps != null) cmd.ActionAttribute.QueryParamMappingList = queryMaps;
                if (pathMaps != null) cmd.ActionAttribute.PathParamMappingList = pathMaps;
            }
            if (isJsonImport)
            {
                cmd.ActionAttribute.JsonImportSettingId = op.JsonImportSettingId;
                if (!string.IsNullOrWhiteSpace(op.FilePath))
                    cmd.ActionAttribute.FilePath = op.FilePath.Trim();
                if (op.ActionType.Value == WorkflowContractCatalog.MultiJsonImportActionType)
                    cmd.ActionAttribute.IsImportMultiFilesFromOneFolder = true;
            }
            int cid = IdOf(cmd);
            res.KeyToId[op.Key] = cid;
            res.NewTasks.Add(new WorkflowChangeResult.NewTask
            {
                ConfigurationDeferred = options?.AllowTaskScaffolds == true &&
                    ((op.ActionType == WorkflowContractCatalog.CallApiOperationActionType && op.DataTransferSettingId == null)
                     || (op.ActionType == WorkflowContractCatalog.PromptAiLlmActionType && op.LlmPrompt == null)
                     || (op.ActionType == WorkflowContractCatalog.ExecuteSqlActionType && string.IsNullOrWhiteSpace(op.Sql))),
                Key = op.Key, TempId = cid, Name = cmd.Name, ActionType = op.ActionType.Value, Description = op.Description, Sql = op.Sql,
                AiAgent = cmd.ActionAttribute.AiAgent,
                LlmPrompt = cmd.ActionAttribute.LlmPrompt,
                TableUpsertSql = cmd.ActionAttribute.TableUpsertSql,
                DataTransferSettingId = isBinding ? op.DataTransferSettingId : null,
                RestApiDbImportSettingId = isRestImport ? op.RestApiDbImportSettingId : null,
                QueryParamMappingsJson = isRestImport ? op.QueryParamMappingsJson : null,
                PathParamMappingsJson = isRestImport ? op.PathParamMappingsJson : null,
                JsonImportSettingId = isJsonImport ? op.JsonImportSettingId : null,
                FilePath = isJsonImport ? op.FilePath : null
            });

            var edge = InsertEdge(parent, cmd, op.Position, op);
            cmd.ActionFlowOrder = edge.Sort;
            var typeName = WorkflowContractCatalog.NameOf(op.ActionType.Value);
            var place = UiPlaceUnder(parent);
            summary = (created ? "Add" : "Reuse") + " " + (IsTopLevelParent(parent) ? "top-level task " : "task ")
                      + TaskLabel(cmd) + " (" + typeName + ")" + place
                      + FlagText(edge)
                      + (op.Sql != null ? $"; SQL: {SqlPreview(op.Sql)}" : "")
                      + (isBinding ? $"; uses Data Transfer setting {op.DataTransferSettingId}" : "")
                      + (isRestImport ? $"; Import Setting {op.RestApiDbImportSettingId}" : "")
                      + ".";
            return null;
        }

        /// <summary>Single-line SQL excerpt shown to the user in the plan preview and confirmation prompt (they must see what they approve).</summary>
        public static string SqlPreview(string sql, int max = 160)
        {
            var one = Regex.Replace(sql ?? "", @"\s+", " ").Trim();
            return one.Length <= max ? one : one.Substring(0, max) + "…";
        }

        private static string AttachTask(List<AppProjectWorkFlowActionExDto> cmds, WorkflowChangeOp op, WorkflowChangeResult res, out string summary)
        {
            summary = null;
            var task = ResolveCommand(cmds, op.Task, res, "task", out var te);
            if (task == null) return te;
            var parent = ResolveComposition(cmds, op.Parent, res, out var pe);
            if (parent == null) return pe;
            if (IsRoot(task)) return "the root command cannot be attached under another command.";
            if (IdOf(task) == IdOf(parent)) return "a command cannot be attached under itself.";
            if (OwnEdges(parent).Any(e => e.CommandId == IdOf(task))) return $"{Describe(task)} is already attached under {Describe(parent)}.";
            if (IsComposition(task) && IsDescendantOrSelf(cmds, task, IdOf(parent)))
                return $"attaching {Describe(task)} under {Describe(parent)} would create a cycle.";

            var edge = InsertEdge(parent, task, op.Position, op);
            // UI: Workflow root children show as top-level Tasks rows — not "attach under command 1".
            summary = IsTopLevelParent(parent)
                ? $"Add top-level task {TaskLabel(task)} to the Tasks list" + FlagText(edge) + "."
                : $"Add task {TaskLabel(task)} under {TaskLabel(parent)}" + FlagText(edge) + ".";
            return null;
        }

        /// <summary>
        /// Adds an edge that runs a command of ANOTHER Transaction (same shape the editor creates: ExternalTransactionId + CommandId,
        /// display "External: name"). The external command is resolved through <see cref="WorkflowChangeOptions.ExternalCommands"/>.
        /// </summary>
        private static string AttachExternal(List<AppProjectWorkFlowActionExDto> cmds, WorkflowChangeOp op, WorkflowChangeResult res,
            WorkflowChangeOptions options, out string summary)
        {
            summary = null;
            var ext = ResolveExternal(op, options, out var extTx, out var extCmd, out var extErr);
            if (ext == null) return extErr;
            if (PathAPeerDataModelGuard.IsEntityInfoScaffoldTransaction(extTx, out var peerTxName))
                return PathAPeerDataModelGuard.RefusePeerMessage(extTx, peerTxName, "attach_external");
            var parent = ResolveComposition(cmds, op.Parent, res, out var pe);
            if (parent == null) return pe;
            if (OwnAndExternalEdges(parent).Any(e => e.ExternalTransactionId == extTx && e.CommandId == extCmd))
                return $"command {extCmd} of Transaction {extTx} is already attached under {Describe(parent)}.";

            var edge = InsertEdge(parent, new ChildTransactionCommandDto
            {
                ExternalTransactionId = extTx,
                CommandId = extCmd,
                CommandDisplay = "External: " + (ext.Name ?? ""),
                IsSkip = op.Skip ?? false,
                IsGoToNextCommandWithError = op.ContinueOnError,
                PredictValue = op.PredictValue
            }, op.Position);
            res.ExternalEdgesAdded++;
            var peerName = string.IsNullOrWhiteSpace(ext.Name) ? ("task " + extCmd) : ("'" + ext.Name.Trim() + "'");
            var typeName = WorkflowContractCatalog.NameOf(ext.ActionType ?? 0);
            summary = IsTopLevelParent(parent)
                ? $"Add linked peer task {peerName} ({typeName}) from Form {extTx} as a top-level task" + FlagText(edge) + "."
                : $"Under {TaskLabel(parent)}, run linked peer task {peerName} ({typeName}) from Form {extTx}" + FlagText(edge) + ".";
            return null;
        }

        private static string DetachExternal(List<AppProjectWorkFlowActionExDto> cmds, WorkflowChangeOp op, WorkflowChangeResult res, out string summary)
        {
            summary = null;
            if (!op.Transaction.HasValue || op.Transaction.Value <= 0) return "transaction is required (the external Transaction id).";
            if (!int.TryParse((op.Task ?? "").Trim(), out var extCmd) || extCmd <= 0) return "task must be the numeric command id inside the external Transaction.";
            var parent = ResolveComposition(cmds, op.Parent, res, out var pe);
            if (parent == null) return pe;
            int removed = parent.ActionAttribute.ChildActionList.RemoveAll(e => e.ExternalTransactionId == op.Transaction.Value && e.CommandId == extCmd);
            if (removed == 0) return $"command {extCmd} of Transaction {op.Transaction.Value} is not attached under {Describe(parent)}.";
            summary = IsTopLevelParent(parent)
                ? $"Remove linked peer task {extCmd} (Form {op.Transaction.Value}) from the Tasks list; the peer Form itself is unchanged."
                : $"Remove linked peer task {extCmd} (Form {op.Transaction.Value}) from under {TaskLabel(parent)}; the peer Form itself is unchanged.";
            return null;
        }

        private static AppProjectWorkFlowActionExDto ResolveExternal(WorkflowChangeOp op, WorkflowChangeOptions options,
            out int extTx, out int extCmd, out string error)
        {
            error = null; extTx = 0; extCmd = 0;
            if (!op.Transaction.HasValue || op.Transaction.Value <= 0) { error = "transaction is required (the external Transaction id)."; return null; }
            if (!int.TryParse((op.Task ?? "").Trim(), out extCmd) || extCmd <= 0) { error = "task must be the numeric command id inside the external Transaction."; return null; }
            extTx = op.Transaction.Value;
            if (options?.WorkflowTransactionId > 0 && options.WorkflowTransactionId == extTx)
            { error = "an external edge cannot point at this Workflow itself; attach the command as a normal task instead."; return null; }
            if (options?.ExternalCommands == null) { error = "external Transactions cannot be resolved in this context."; return null; }
            var list = options.ExternalCommands(extTx);
            if (list == null) { error = $"Transaction {extTx} does not exist or is not accessible."; return null; }
            var wanted = extCmd;
            var cmd = list.FirstOrDefault(c => IdOf(c) == wanted);
            if (cmd == null) { error = $"command {extCmd} is not defined in Transaction {extTx}."; return null; }
            return cmd;
        }

        private static IEnumerable<ChildTransactionCommandDto> OwnAndExternalEdges(AppProjectWorkFlowActionExDto c)
            => c.ActionAttribute?.ChildActionList ?? new List<ChildTransactionCommandDto>();

        private static string Detach(List<AppProjectWorkFlowActionExDto> cmds, WorkflowChangeOp op, WorkflowChangeResult res, out string summary)
        {
            summary = null;
            var task = ResolveCommand(cmds, op.Task, res, "task", out var te);
            if (task == null) return te;
            var parent = ResolveComposition(cmds, op.Parent, res, out var pe);
            if (parent == null) return pe;
            var list = parent.ActionAttribute.ChildActionList;
            int removed = list.RemoveAll(e => e.ExternalTransactionId == null && e.CommandId == IdOf(task));
            if (removed == 0) return $"{Describe(task)} is not attached under {Describe(parent)}.";
            summary = IsTopLevelParent(parent)
                ? $"Remove task {TaskLabel(task)} from the Tasks list (task definition kept; it becomes unused until placed again)."
                : $"Remove task {TaskLabel(task)} from under {TaskLabel(parent)} (task definition kept; it becomes unused until placed again).";
            return null;
        }

        private static string RemoveTask(List<AppProjectWorkFlowActionExDto> cmds, WorkflowChangeOp op, WorkflowChangeResult res, out string summary)
        {
            summary = null;
            var task = ResolveCommand(cmds, op.Task, res, "task", out var te);
            if (task == null) return te;
            if (IsRoot(task)) return "the root command cannot be removed.";
            if (IsComposition(task) && (task.ActionAttribute?.ChildActionList?.Count ?? 0) > 0)
                return $"{Describe(task)} still has child edges. Detach or remove its children first (earlier in the same plan).";

            int id = IdOf(task);
            int edges = 0;
            foreach (var c in cmds)
                if (c.ActionAttribute?.ChildActionList != null)
                    edges += c.ActionAttribute.ChildActionList.RemoveAll(e => e.ExternalTransactionId == null && e.CommandId == id);
            cmds.Remove(task);
            if (id > 0) res.RemovedCommandIds.Add(id);
            summary = $"Delete task {TaskLabel(task)} permanently from this Workflow" +
                      (edges > 0 ? $" (and {edges} child link{(edges == 1 ? "" : "s")})" : "") + ".";
            return null;
        }

        private static string Reorder(List<AppProjectWorkFlowActionExDto> cmds, WorkflowChangeOp op, WorkflowChangeResult res, out string summary)
        {
            summary = null;
            var parent = ResolveComposition(cmds, op.Parent, res, out var pe);
            if (parent == null) return pe;
            var edges = parent.ActionAttribute.ChildActionList;
            if (edges.Any(e => e.ExternalTransactionId != null))
                return $"{Describe(parent)} has external Transaction edges; reordering such a parent is not supported yet.";
            if (op.Order == null || op.Order.Count == 0) return "order is required (the complete new order of the parent's tasks).";

            var ids = new List<int>();
            foreach (var r in op.Order)
            {
                var c = ResolveCommand(cmds, r, res, "order item", out var oe);
                if (c == null) return oe;
                ids.Add(IdOf(c));
            }
            var current = edges.Select(e => e.CommandId ?? 0).ToList();
            if (current.Distinct().Count() != current.Count)
                return $"{Describe(parent)} contains the same command on several edges; reordering by command id is ambiguous.";
            if (ids.Distinct().Count() != ids.Count || ids.Count != current.Count || ids.Except(current).Any())
                return $"order must list every current task of {Describe(parent)} exactly once. Current tasks: [{string.Join(", ", edges.OrderBy(e => e.Sort ?? 0).Select(e => e.CommandId))}].";

            var before = string.Join(",", edges.OrderBy(e => e.Sort ?? 0).Select(e => e.CommandId));
            for (int i = 0; i < ids.Count; i++)
                edges.First(e => e.CommandId == ids[i]).Sort = i + 1;
            parent.ActionAttribute.ChildActionList = edges.OrderBy(e => e.Sort ?? 0).ToList();
            var after = string.Join(",", ids);
            summary = before == after
                ? $"Reorder tasks under {TaskLabel(parent)}: order unchanged."
                : $"Reorder tasks under {TaskLabel(parent)}: [{before}] → [{after}].";
            return null;
        }

        private static string SetEdge(List<AppProjectWorkFlowActionExDto> cmds, WorkflowChangeOp op, WorkflowChangeResult res, out string summary)
        {
            summary = null;
            var parent = ResolveComposition(cmds, op.Parent, res, out var pe);
            if (parent == null) return pe;
            if (!op.Skip.HasValue && !op.ContinueOnError.HasValue && !op.PredictValue.HasValue)
                return "provide at least one of skip, continueOnError, predictValue.";
            AppProjectWorkFlowActionExDto task = null;
            ChildTransactionCommandDto edge;
            if (op.Transaction.HasValue)
            {
                if (op.Transaction <= 0 || !int.TryParse(op.Task, out var externalCommandId) || externalCommandId <= 0)
                    return "External set_edge requires a positive transaction and the actual child command id in task.";
                edge = parent.ActionAttribute?.ChildActionList?.FirstOrDefault(e =>
                    e.ExternalTransactionId == op.Transaction && e.CommandId == externalCommandId);
                if (edge == null) return $"External command {externalCommandId} of Transaction {op.Transaction} is not attached under {Describe(parent)}.";
            }
            else
            {
                task = ResolveCommand(cmds, op.Task, res, "task", out var te);
                if (task == null) return te + " For an external edge, include transaction:<child Workflow id>.";
                edge = OwnEdges(parent).FirstOrDefault(e => e.CommandId == IdOf(task));
                if (edge == null) return $"{Describe(task)} is not attached under {Describe(parent)}.";
            }
            var changes = new List<string>();
            if (op.Skip.HasValue) { edge.IsSkip = op.Skip.Value; changes.Add("skip=" + op.Skip.Value); }
            if (op.ContinueOnError.HasValue) { edge.IsGoToNextCommandWithError = op.ContinueOnError.Value; changes.Add("continueOnError=" + op.ContinueOnError.Value); }
            if (op.PredictValue.HasValue) { edge.PredictValue = op.PredictValue.Value; changes.Add("predictValue=" + op.PredictValue.Value); }
            summary = $"Update link {TaskLabel(parent)} → {(op.Transaction.HasValue ? "external command " + op.Task + " (Transaction " + op.Transaction + ")" : TaskLabel(task))}: {string.Join(", ", changes)}.";
            return null;
        }

        private static string SetSql(List<AppProjectWorkFlowActionExDto> cmds, WorkflowChangeOp op, WorkflowChangeResult res, out string summary)
        {
            summary = null;
            var task = ResolveCommand(cmds, op.Task, res, "task", out var te);
            if (task == null) return te;
            if (task.ActionType != WorkflowContractCatalog.ExecuteSqlActionType)
                return $"{Describe(task)} is not an Execute SQL (42) command.";
            if (string.IsNullOrWhiteSpace(op.Sql)) return "sql is required (non-empty).";
            if (op.Sql.Length > MaxSqlChars) return $"sql is longer than {MaxSqlChars} characters.";
            var placeholderError = CheckExecuteSqlPlaceholders(op.Sql);
            if (placeholderError != null) return placeholderError;
            task.NotificationMessage = op.Sql;
            summary = $"Set SQL on task {TaskLabel(task)}: {SqlPreview(op.Sql)}";
            return null;
        }

        /// <summary>Execute SQL runtime only expands [TF_…] / [GlobalTF_…]; {{…}} reaches SQL Server verbatim.</summary>
        internal static string CheckExecuteSqlPlaceholders(string sql)
        {
            if (string.IsNullOrEmpty(sql)) return null;
            var m = System.Text.RegularExpressions.Regex.Match(sql, @"\{\{\s*([A-Za-z_][\w\.]*)\s*\}\}");
            if (!m.Success) return null;
            return $"sql contains '{m.Value}', which Execute SQL (42) never replaces. Use [TF_{{fieldId}}_{{dbName}}] / [GlobalTF_…] tokens of a field on the Transaction that OWNS the command. " +
                   $"If '{m.Groups[1].Value}' is a column of a business table (not a field of this Workflow), the command belongs on a Transaction built on that table: " +
                   "hand off App Builder (create_hierarchy_from_tables / create_transaction_from_table) if none exists, then upsert_command(transactionId=<that TX>, actionType=42, notificationMessage=[TF_…]) " +
                   "and attach_external it under the Iteration Composition (KEY → that TX root PK loads each record).";
        }

        private static string RenameTask(List<AppProjectWorkFlowActionExDto> cmds, WorkflowChangeOp op, WorkflowChangeResult res, out string summary)
        {
            summary = null;
            var task = ResolveCommand(cmds, op.Task, res, "task", out var te);
            if (task == null) return te;
            if (IsRoot(task)) return "the root command takes the Workflow name and cannot be renamed here.";
            if (string.IsNullOrWhiteSpace(op.Name)) return "name is required.";
            if (op.Name.Length > MaxNameChars) return $"name is longer than {MaxNameChars} characters.";
            var old = task.Name;
            task.Name = op.Name.Trim();
            int id = IdOf(task);
            foreach (var c in cmds)
                if (c.ActionAttribute?.ChildActionList != null)
                    foreach (var e in c.ActionAttribute.ChildActionList.Where(e => e.ExternalTransactionId == null && e.CommandId == id))
                        e.CommandDisplay = task.Name;
            summary = $"Rename task '{old}' → '{task.Name}'.";
            return null;
        }

        // ── helpers ────────────────────────────────────────────────────────────

        /// <summary>Prefix of the plan-progress keys under which add_param results (real field ids) are stored, so they never collide with task keys.</summary>
        public const string ParamKeyPrefix = "param:";

        private const string ParamsUnavailable =
            "parameter operations are not available in this plan (a plan that creates the Workflow cannot change its parameters yet): create the Workflow first, then add parameters in a second plan.";

        private static string AddParam(WorkflowChangeOp op, WorkflowChangeResult res, WorkflowChangeOptions options, out string summary)
        {
            summary = null;
            var ps = options?.Parameters;
            if (ps == null) return ParamsUnavailable;
            if (string.IsNullOrWhiteSpace(op.Key) || !KeyRegex.IsMatch(op.Key.Trim()))
                return "key is required: a short stable identifier like 'run_date' (lowercase letters, digits, underscore) that later operations can use to refer to this parameter.";
            var key = op.Key.Trim();
            if (res.ParamKeys.ContainsKey(key)) return $"key '{key}' is already used by an earlier add_param in this plan.";
            var name = op.Name?.Trim();
            if (string.IsNullOrWhiteSpace(name)) return "name is required (the parameter's display name).";
            if (name.Length > WorkflowParameterModel.MaxTextChars) return $"name is longer than {WorkflowParameterModel.MaxTextChars} characters.";
            if (op.DefaultValue != null && op.DefaultValue.Length > WorkflowParameterModel.MaxTextChars) return $"defaultValue is longer than {WorkflowParameterModel.MaxTextChars} characters.";

            // Resume after an interrupted apply: the field was already created, adopt it instead of creating it twice.
            if (options.AdoptedKeyToId != null && options.AdoptedKeyToId.TryGetValue(ParamKeyPrefix + key, out var adoptedId))
            {
                var existing = ps.FirstOrDefault(p => p.Id == adoptedId);
                if (existing == null) return $"parameter '{key}' was created by an earlier attempt (field {adoptedId}) but no longer exists; build a new plan.";
                res.ParamKeys[key] = existing;
                summary = $"Add temp parameter '{existing.DisplayName}' (already created, field {adoptedId})";
                return null;
            }
            if (ps.Any(p => string.Equals(p.DisplayName, name, StringComparison.OrdinalIgnoreCase)))
                return $"a parameter named '{name}' already exists. Use set_param to change it, or choose another name.";

            var np = new WorkflowParam
            {
                Key = key, DisplayName = name, DefaultValue = op.DefaultValue, IsLogDescription = op.BatchLogDescription == true,
                IsTemp = true, IsRemovable = true, IsNew = true
            };
            ps.Add(np);
            res.NewParams.Add(np);
            res.ParamKeys[key] = np;
            summary = $"Add temp parameter '{name}' (text, no database column)" +
                      (string.IsNullOrEmpty(op.DefaultValue) ? "" : $", default '{Trunc(op.DefaultValue, 60)}'") +
                      (op.BatchLogDescription == true ? ", part of the batch log description" : "");
            return null;
        }

        private static string SetParam(WorkflowChangeOp op, WorkflowChangeResult res, WorkflowChangeOptions options, out string summary)
        {
            summary = null;
            var ps = options?.Parameters;
            if (ps == null) return ParamsUnavailable;
            if (string.IsNullOrWhiteSpace(op.Param)) return "param is required: the parameter's field id (from workflow_get_tasks_hierarchy includeParameters=true), the key of an earlier add_param, or its exact name.";
            if (op.Name == null && op.DefaultValue == null && op.BatchLogDescription == null)
                return "nothing to change: give at least one of name, defaultValue, batchLogDescription.";
            var p = ResolveParam(ps, res, op.Param.Trim(), out var err);
            if (p == null) return err;
            if (p.IsPrimaryKey) return $"parameter '{p.DisplayName}' is a primary key and cannot be edited by a plan.";

            var parts = new List<string>();
            if (op.Name != null)
            {
                var name = op.Name.Trim();
                if (name.Length == 0) return "name cannot be empty.";
                if (name.Length > WorkflowParameterModel.MaxTextChars) return $"name is longer than {WorkflowParameterModel.MaxTextChars} characters.";
                if (ps.Any(o => !ReferenceEquals(o, p) && string.Equals(o.DisplayName, name, StringComparison.OrdinalIgnoreCase)))
                    return $"another parameter is already named '{name}'.";
                if (!string.Equals(p.DisplayName, name, StringComparison.Ordinal))
                {
                    parts.Add($"name '{p.DisplayName}' -> '{name}' (the field token used in formulas / SQL does not change)");
                    p.DisplayName = name; p.Changed = true;
                }
            }
            if (op.DefaultValue != null)
            {
                if (op.DefaultValue.Length > WorkflowParameterModel.MaxTextChars) return $"defaultValue is longer than {WorkflowParameterModel.MaxTextChars} characters.";
                if (!string.Equals(p.DefaultValue ?? "", op.DefaultValue, StringComparison.Ordinal))
                {
                    parts.Add(op.DefaultValue.Length == 0 ? "default cleared" : $"default -> '{Trunc(op.DefaultValue, 60)}'");
                    p.DefaultValue = op.DefaultValue; p.Changed = true;
                }
            }
            if (op.BatchLogDescription.HasValue && p.IsLogDescription != op.BatchLogDescription.Value)
            {
                parts.Add(op.BatchLogDescription.Value ? "now part of the batch log description" : "no longer part of the batch log description");
                p.IsLogDescription = op.BatchLogDescription.Value; p.Changed = true;
            }
            summary = $"Parameter '{p.DisplayName}'" + (p.Id > 0 ? $" (field {p.Id})" : "") + ": " + (parts.Count == 0 ? "no change (already as requested)" : string.Join("; ", parts));
            return null;
        }

        private static WorkflowParam ResolveParam(List<WorkflowParam> ps, WorkflowChangeResult res, string reference, out string error)
        {
            error = null;
            if (res.ParamKeys.TryGetValue(reference, out var byKey)) return byKey;
            if (int.TryParse(reference, out var id))
            {
                var byId = ps.FirstOrDefault(p => p.Id == id && id > 0);
                if (byId != null) return byId;
                error = $"parameter field id {id} does not exist in this Workflow.";
                return null;
            }
            var byName = ps.Where(p => string.Equals(p.DisplayName, reference, StringComparison.OrdinalIgnoreCase)).ToList();
            if (byName.Count == 1) return byName[0];
            error = byName.Count > 1
                ? $"more than one parameter is named '{reference}'; use its field id."
                : $"parameter '{reference}' was not found (use the field id from workflow_get_tasks_hierarchy includeParameters=true, or the key of an earlier add_param).";
            return null;
        }

        private static string CheckBinding(int? dataTransferSettingId, WorkflowChangeOptions options, int? actionType = null)
        {
            if (!dataTransferSettingId.HasValue || dataTransferSettingId.Value <= 0)
                return "dataTransferSettingId is required for Execute Data Transfer (43) and Call API Operation (59): create or update the setting with upsert_data_transfer on the command-owner Transaction first, then pass its id here.";
            if (options?.DataTransferSettingExists == null)
                return "the Data Transfer setting cannot be verified in this context.";
            if (!options.DataTransferSettingExists(dataTransferSettingId.Value))
                return $"Data Transfer setting {dataTransferSettingId.Value} does not exist for this Workflow (a setting belongs to the Transaction that owns the command; settings of other Transactions cannot be used here).";
            if (actionType == WorkflowContractCatalog.CallApiOperationActionType
                && options.DataTransferSettingTransferType != null)
            {
                var tt = options.DataTransferSettingTransferType(dataTransferSettingId.Value);
                if (tt != (int)EmAppTransactionDataTransferType.FromDataModelToApi)
                    return $"Call API Operation (59) requires Data Transfer transferTypeId=4 (DataModel→Api / After Publish = response→current form). Setting {dataTransferSettingId.Value} is transferTypeId={tt?.ToString() ?? "unknown"}. Type 3 Api→DM cannot be bound to Call API (empty mapping UI).";
            }
            return null;
        }

        private static string CheckRestApiImportBinding(int? restApiDbImportSettingId, WorkflowChangeOptions options)
        {
            // Optional at add_task time (shell-first): Workflow can scaffold Import Rest (71) tasks,
            // then hand off Import/API Setting, then bind restApiDbImportSettingId on return —
            // same pattern as JSON 66/76 omitting jsonImportSettingId.
            if (!restApiDbImportSettingId.HasValue || restApiDbImportSettingId.Value <= 0)
                return null;
            if (options?.ApiTableImportSettingExists == null)
                return "the ApiTableImportSetting cannot be verified in this context.";
            if (!options.ApiTableImportSettingExists(restApiDbImportSettingId.Value))
                return $"SettingParameterId {restApiDbImportSettingId.Value} is not an ApiTableImportSetting (MappingInternalCode=ApiTableImportSetting). Use import_cfg_list_api_table_settings / import_cfg_create_from_api.";
            return null;
        }

        private static string CheckJsonImportBinding(int? jsonImportSettingId, WorkflowChangeOptions options)
        {
            // Optional at add_task time: live-import trunk adds Import task first, then hands off to
            // Import Setting for sample→mapping, then binds jsonImportSettingId on return.
            // Requiring the id here forced agents to invent empty Import Settings before a real sample existed.
            if (!jsonImportSettingId.HasValue || jsonImportSettingId.Value <= 0)
                return null;
            if (options?.JsonFileTableImportSettingExists == null)
                return "the JsonFileTableImportSetting cannot be verified in this context.";
            if (!options.JsonFileTableImportSettingExists(jsonImportSettingId.Value))
                return $"SettingParameterId {jsonImportSettingId.Value} is not a JsonFileTableImportSetting. Use import_cfg_list_settings kind=json / import_cfg_create_from_json_file.";
            return null;
        }

        /// <summary>
        /// Parses {"referenceid":-1,"tab":4375} into Query/Path param mappings.
        /// Field id -1 = current Iteration KEY (AppTransactionCommandBL.IterationLoopKeyMappingFieldId).
        /// </summary>
        internal static bool TryParseParamMappings(string json, string fieldName, out List<KeyValuePair<string, int?>> maps, out string error)
        {
            maps = null;
            error = null;
            if (string.IsNullOrWhiteSpace(json)) return true;
            try
            {
                var jo = Newtonsoft.Json.Linq.JObject.Parse(json);
                maps = new List<KeyValuePair<string, int?>>();
                foreach (var p in jo.Properties())
                {
                    if (string.IsNullOrWhiteSpace(p.Name)) continue;
                    if (p.Value == null || p.Value.Type == Newtonsoft.Json.Linq.JTokenType.Null)
                    {
                        maps.Add(new KeyValuePair<string, int?>(p.Name, null));
                        continue;
                    }
                    if (!int.TryParse(p.Value.ToString(), out var fid))
                    {
                        error = $"{fieldName}.{p.Name} must be an integer field id (or -1 for Iteration KEY).";
                        maps = null;
                        return false;
                    }
                    maps.Add(new KeyValuePair<string, int?>(p.Name, fid));
                }
                return true;
            }
            catch (Exception ex)
            {
                error = $"{fieldName} must be a JSON object of paramName→fieldId: " + ex.Message;
                maps = null;
                return false;
            }
        }

        private static string SetBinding(List<AppProjectWorkFlowActionExDto> cmds, WorkflowChangeOp op, WorkflowChangeResult res, WorkflowChangeOptions options, out string summary)
        {
            summary = null;
            var task = ResolveCommand(cmds, op.Task, res, "task", out var te);
            if (task == null) return te;
            if (!task.ActionType.HasValue || !BindingActionTypes.Contains(task.ActionType.Value))
                return $"{Describe(task)} is not an Execute Data Transfer (43) or Call API Operation (59) command.";
            var err = CheckBinding(op.DataTransferSettingId, options, task.ActionType);
            if (err != null) return err;
            var before = task.DataTransferSettingId;
            task.DataTransferSettingId = op.DataTransferSettingId;
            summary = $"Bind task {TaskLabel(task)} to Data Transfer setting {op.DataTransferSettingId}" + (before.HasValue ? $" (was {before})" : " (was none)") + ".";
            return null;
        }

        /// <summary>Prefix of the plan-progress keys that record a parameter already deleted by an earlier (interrupted) apply.</summary>
        public const string RemovedParamKeyPrefix = "removed:";

        private static string RemoveParam(List<AppProjectWorkFlowActionExDto> cmds, WorkflowChangeOp op, WorkflowChangeResult res, WorkflowChangeOptions options, out string summary)
        {
            summary = null;
            var ps = options?.Parameters;
            if (ps == null) return ParamsUnavailable;
            if (string.IsNullOrWhiteSpace(op.Param)) return "param is required: the parameter's field id, the key of an earlier add_param, or its exact name.";
            var reference = op.Param.Trim();

            // Resume after an interrupted apply that already deleted the field.
            if (int.TryParse(reference, out var rid) && options.AdoptedKeyToId != null
                && options.AdoptedKeyToId.ContainsKey(RemovedParamKeyPrefix + rid) && !ps.Any(p => p.Id == rid))
            {
                summary = $"Remove parameter (field {rid}): already removed by an earlier attempt.";
                return null;
            }

            var p = ResolveParam(ps, res, reference, out var err);
            if (p == null) return err;
            if (!p.IsRemovable)
                return $"parameter '{p.DisplayName}' is a built-in parameter and cannot be removed. Only temp parameters (and fields named UserDefined*) can be removed, like in the editor.";

            var refs = WorkflowParameterReferences.Find(cmds, p);
            if (refs.Count > 0)
                return $"PARAM_REFERENCED: parameter '{p.DisplayName}' is still used by {string.Join("; ", refs.Take(5))}. Change or remove those first (earlier in the same plan), then remove the parameter.";

            ps.Remove(p);
            if (p.IsNew)
            {
                res.NewParams.Remove(p);
                if (p.Key != null) res.ParamKeys.Remove(p.Key);
                summary = $"Remove parameter '{p.DisplayName}' (it was only added earlier in this plan: nothing is created).";
                return null;
            }
            res.RemovedParamIds.Add(p.Id);
            summary = $"DELETE parameter '{p.DisplayName}' (field {p.Id}, token [{p.DataBaseFieldName}]); its form layout item and Data Transfer mapping rows go with it. Not checked: use in other Workflows, Data Transfer / API mappings and Windows Scheduler settings.";
            return null;
        }

        private static string Trunc(string s, int max) => string.IsNullOrEmpty(s) || s.Length <= max ? s : s.Substring(0, max) + "…";

        /// <summary>Derive add_task key from display name when the agent omits key.</summary>
        internal static string SlugifyTaskKey(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            var sb = new StringBuilder();
            foreach (var ch in name.Trim().ToLowerInvariant())
            {
                if (ch >= 'a' && ch <= 'z' || ch >= '0' && ch <= '9') sb.Append(ch);
                else if (ch == ' ' || ch == '-' || ch == '_')
                {
                    if (sb.Length > 0 && sb[sb.Length - 1] != '_') sb.Append('_');
                }
            }
            while (sb.Length > 0 && sb[0] >= '0' && sb[0] <= '9') sb.Remove(0, 1);
            if (sb.Length == 0) return "task";
            if (sb.Length > 40) sb.Length = 40;
            while (sb.Length > 0 && sb[sb.Length - 1] == '_') sb.Length--;
            return sb.Length == 0 ? "task" : sb.ToString();
        }

        public static int IdOf(AppProjectWorkFlowActionExDto c) => c?.Id == null ? 0 : Convert.ToInt32(c.Id);
        private static bool IsRoot(AppProjectWorkFlowActionExDto c) => c.ActionAttribute != null && c.ActionAttribute.IsWorkflowRootCommand;
        private static bool IsComposition(AppProjectWorkFlowActionExDto c) => c.ActionType == WorkflowContractCatalog.CompositionActionType;
        /// <summary>Placeholder id of the root command of a Workflow that does not exist yet (create_workflow preview).</summary>
        public const int SyntheticRootId = -1_000_000;

        private static string Describe(AppProjectWorkFlowActionExDto c)
            => IdOf(c) == SyntheticRootId ? $"the new Workflow's root command '{c.Name}'" : $"command {IdOf(c)} '{c.Name}'";

        /// <summary>User-facing task name for confirm cards (UI Tasks list), without storage ids.</summary>
        private static string TaskLabel(AppProjectWorkFlowActionExDto c)
        {
            if (c == null) return "a task";
            if (IsRoot(c) || IdOf(c) == SyntheticRootId)
                return "the Workflow root";
            var name = (c.Name ?? "").Trim();
            return string.IsNullOrEmpty(name) ? ("task " + IdOf(c)) : ("'" + name + "'");
        }

        /// <summary>True when the parent is the hidden Workflow root — its children are top-level Tasks rows.</summary>
        private static bool IsTopLevelParent(AppProjectWorkFlowActionExDto parent)
            => parent != null && (IsRoot(parent) || IdOf(parent) == SyntheticRootId);

        /// <summary>" as a top-level task…" / " under 'Parent'…" for confirm wording.</summary>
        private static string UiPlaceUnder(AppProjectWorkFlowActionExDto parent)
            => IsTopLevelParent(parent) ? " to the Tasks list" : (" under " + TaskLabel(parent));

        private static IEnumerable<ChildTransactionCommandDto> OwnEdges(AppProjectWorkFlowActionExDto c)
            => (c.ActionAttribute?.ChildActionList ?? new List<ChildTransactionCommandDto>()).Where(e => e.ExternalTransactionId == null);

        private static AppProjectWorkFlowActionExDto ResolveCommand(List<AppProjectWorkFlowActionExDto> cmds, string reference,
            WorkflowChangeResult res, string what, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(reference)) { error = $"{what} is required (command id or key)."; return null; }
            var r = reference.Trim();
            int id;
            if (!int.TryParse(r, out id))
            {
                if (!res.KeyToId.TryGetValue(r, out id)) { error = $"{what} '{r}' is not a command id and no earlier add_task defines that key."; return null; }
            }
            var c = cmds.FirstOrDefault(x => IdOf(x) == id);
            if (c == null) { error = $"{what} {id} is not a command of this Workflow (external or deleted commands cannot be used)."; return null; }
            return c;
        }

        private static AppProjectWorkFlowActionExDto ResolveComposition(List<AppProjectWorkFlowActionExDto> cmds, string reference,
            WorkflowChangeResult res, out string error)
        {
            error = null;
            AppProjectWorkFlowActionExDto parent;
            if (string.IsNullOrWhiteSpace(reference))
            {
                parent = cmds.FirstOrDefault(IsRoot);
                if (parent == null) { error = "the Workflow has no root command."; return null; }
            }
            else
            {
                parent = ResolveCommand(cmds, reference, res, "parent", out error);
                if (parent == null) return null;
            }
            if (!IsComposition(parent)) { error = $"{Describe(parent)} is not a Composition (200); only a Composition can have child tasks."; return null; }
            if (parent.ActionAttribute == null) parent.ActionAttribute = new AppActionAttributeDto();
            if (parent.ActionAttribute.ChildActionList == null) parent.ActionAttribute.ChildActionList = new List<ChildTransactionCommandDto>();
            return parent;
        }

        private static ChildTransactionCommandDto InsertEdge(AppProjectWorkFlowActionExDto parent, AppProjectWorkFlowActionExDto child,
            int? position, WorkflowChangeOp op)
            => InsertEdge(parent, new ChildTransactionCommandDto
            {
                CommandId = IdOf(child),
                CommandDisplay = child.Name,
                IsSkip = op.Skip ?? false,
                IsGoToNextCommandWithError = op.ContinueOnError,
                PredictValue = op.PredictValue
            }, position);

        private static ChildTransactionCommandDto InsertEdge(AppProjectWorkFlowActionExDto parent, ChildTransactionCommandDto edge, int? position)
        {
            var list = parent.ActionAttribute.ChildActionList;
            var ordered = list.OrderBy(e => e.Sort ?? 0).ToList();
            if (position.HasValue && position.Value >= 1 && position.Value <= ordered.Count)
            {
                ordered.Insert(position.Value - 1, edge);
                for (int i = 0; i < ordered.Count; i++) ordered[i].Sort = i + 1;
            }
            else
            {
                edge.Sort = (ordered.Count == 0 ? 0 : ordered.Max(e => e.Sort ?? 0)) + 1;
                ordered.Add(edge);
            }
            parent.ActionAttribute.ChildActionList = ordered;
            return edge;
        }

        private static string FlagText(ChildTransactionCommandDto e)
        {
            var f = new List<string>();
            if (e.IsSkip) f.Add("skip");
            if (e.IsGoToNextCommandWithError == true) f.Add("continueOnError");
            if (e.PredictValue.HasValue) f.Add("predictValue=" + e.PredictValue.Value);
            return f.Count == 0 ? "" : " [" + string.Join(", ", f) + "]";
        }

        /// <summary>True when <paramref name="targetId"/> equals <paramref name="from"/> or is reachable through its own edges.</summary>
        private static bool IsDescendantOrSelf(List<AppProjectWorkFlowActionExDto> cmds, AppProjectWorkFlowActionExDto from, int targetId)
        {
            var seen = new HashSet<int>();
            var stack = new Stack<AppProjectWorkFlowActionExDto>();
            stack.Push(from);
            while (stack.Count > 0)
            {
                var c = stack.Pop();
                int id = IdOf(c);
                if (id == targetId) return true;
                if (!seen.Add(id)) continue;
                foreach (var e in OwnEdges(c))
                {
                    var child = cmds.FirstOrDefault(x => IdOf(x) == (e.CommandId ?? 0));
                    if (child != null) stack.Push(child);
                }
            }
            return false;
        }
    }

    /// <summary>Content hashes for optimistic concurrency and immutable plans.</summary>
    public static class WorkflowRevision
    {
        /// <summary>Short stable fingerprint of the Workflow's command definitions and edges (changes whenever any of them changes).</summary>
        public static string Compute(IEnumerable<AppProjectWorkFlowActionExDto> commands, ISet<int> excludeCommandIds = null)
        {
            var sb = new StringBuilder();
            foreach (var c in (commands ?? Enumerable.Empty<AppProjectWorkFlowActionExDto>())
                         .Where(c => c != null && (excludeCommandIds == null || !excludeCommandIds.Contains(WorkflowChangeApplier.IdOf(c))))
                         .OrderBy(WorkflowChangeApplier.IdOf))
            {
                sb.Append(WorkflowChangeApplier.IdOf(c)).Append('|')
                  .Append(c.ActionType).Append('|')
                  .Append(c.Name).Append('|')
                  .Append(c.NotificationMessage).Append('|')
                  .Append(c.Description).Append('|')
                  .Append(c.DataTransferSettingId).Append('|')
                  .Append(c.ActionAttribute == null ? "" : JsonConvert.SerializeObject(c.ActionAttribute))
                  .Append('\n');
            }
            return Sha256Hex(sb.ToString()).Substring(0, 16);
        }

        public static string Sha256Hex(string text)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? ""))).Replace("-", "").ToLowerInvariant();
        }
    }
}
