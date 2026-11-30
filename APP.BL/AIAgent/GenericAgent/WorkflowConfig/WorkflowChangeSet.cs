using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using APP.Components.Dto;
using APP.Components.EntityDto;
using Newtonsoft.Json;

namespace App.BL.AIAgent.GenericAgent.WorkflowConfig
{
    /// <summary>
    /// One declarative change to an existing Workflow definition (the "blueprint" unit of a configuration plan).
    /// Task / parent references are either a numeric command id or the stable <see cref="Key"/> of an
    /// <c>add_task</c> earlier in the same plan (new commands have no real id until the plan is applied).
    /// </summary>
    public sealed class WorkflowChangeOp
    {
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
    }

    public sealed class WorkflowChangeStep
    {
        public int Index { get; set; }
        public string Op { get; set; }
        public string Summary { get; set; }
    }

    public sealed class WorkflowChangeOptions
    {
        /// <summary>
        /// key → real command id for add_task commands that were already created by an earlier (interrupted)
        /// apply. Such commands are adopted instead of being created again (idempotent resume).
        /// </summary>
        public IDictionary<string, int> AdoptedKeyToId { get; set; }
        /// <summary>Resolves the command list of another Transaction (null = missing / not accessible). Required for attach_external / detach_external; preview and apply must use the same resolver.</summary>
        public Func<int, IReadOnlyList<AppProjectWorkFlowActionExDto>> ExternalCommands { get; set; }
        /// <summary>Transaction id of the Workflow being changed (0 / null when it does not exist yet); an external edge to itself is refused.</summary>
        public int? WorkflowTransactionId { get; set; }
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
        public bool Ok => Error == null;

        public sealed class NewTask
        {
            public string Key { get; set; }
            public int TempId { get; set; }
            public string Name { get; set; }
            public int ActionType { get; set; }
            public string Description { get; set; }
            public string Sql { get; set; }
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
        public static readonly int[] CreatableActionTypes = { WorkflowContractCatalog.CompositionActionType, WorkflowContractCatalog.ExecuteSqlActionType };

        /// <summary>
        /// Op that makes a plan create a NEW Workflow (default parameters + root Composition). Must be the first and only such op;
        /// the following ops then apply to the new Workflow's root. It does not change the command list itself — the caller
        /// provides the (synthetic or freshly created) root command, so preview and apply run the same remaining ops.
        /// </summary>
        public const string CreateWorkflowOp = "create_workflow";

        private static readonly Regex KeyRegex = new(@"^[a-z][a-z0-9_]{0,39}$", RegexOptions.Compiled);
        private static readonly string[] KnownOps =
            { CreateWorkflowOp, "add_task", "attach_task", "attach_external", "detach", "detach_external", "remove_task", "reorder", "set_edge", "set_sql", "rename_task" };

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
                case "add_task": return AddTask(cmds, op, res, adopted, ref nextTemp, out summary);
                case "attach_task": return AttachTask(cmds, op, res, out summary);
                case "attach_external": return AttachExternal(cmds, op, res, options, out summary);
                case "detach": return Detach(cmds, op, res, out summary);
                case "detach_external": return DetachExternal(cmds, op, res, out summary);
                case "remove_task": return RemoveTask(cmds, op, res, out summary);
                case "reorder": return Reorder(cmds, op, res, out summary);
                case "set_edge": return SetEdge(cmds, op, res, out summary);
                case "set_sql": return SetSql(cmds, op, res, out summary);
                case "rename_task": return RenameTask(cmds, op, res, out summary);
            }
            return "unsupported operation";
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
            IDictionary<string, int> adopted, ref int nextTemp, out string summary)
        {
            summary = null;
            if (string.IsNullOrWhiteSpace(op.Key) || !KeyRegex.IsMatch(op.Key))
                return "key is required and must match [a-z][a-z0-9_]{0,39} (later operations refer to the new task by this key).";
            if (res.KeyToId.ContainsKey(op.Key)) return $"key '{op.Key}' is used twice.";
            if (string.IsNullOrWhiteSpace(op.Name)) return "name is required.";
            if (op.Name.Length > MaxNameChars) return $"name is longer than {MaxNameChars} characters.";
            if (!op.ActionType.HasValue || !CreatableActionTypes.Contains(op.ActionType.Value))
                return $"actionType {op.ActionType?.ToString() ?? "(missing)"} cannot be created by a plan yet. Creatable now: " +
                       string.Join(", ", CreatableActionTypes.Select(t => $"{t} {WorkflowContractCatalog.NameOf(t)}")) +
                       ". Other Operation types need configuration (bindings, settings) these operations cannot express; ask the user to add them in the Workflow editor.";
            if (op.ActionType.Value != WorkflowContractCatalog.ExecuteSqlActionType && op.Sql != null)
                return "sql is only valid for Execute SQL (42).";
            if (op.Sql != null && op.Sql.Length > MaxSqlChars) return $"sql is longer than {MaxSqlChars} characters.";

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
                        IsLogCommandStartEnd = false,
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
            int cid = IdOf(cmd);
            res.KeyToId[op.Key] = cid;
            res.NewTasks.Add(new WorkflowChangeResult.NewTask
            {
                Key = op.Key, TempId = cid, Name = cmd.Name, ActionType = op.ActionType.Value, Description = op.Description, Sql = op.Sql
            });

            var edge = InsertEdge(parent, cmd, op.Position, op);
            cmd.ActionFlowOrder = edge.Sort;
            summary = $"{(created ? "Create" : "Reuse created")} task '{cmd.Name}' ({WorkflowContractCatalog.NameOf(op.ActionType.Value)}, key {op.Key}) under {Describe(parent)} at Sort {edge.Sort}" +
                      FlagText(edge) + (op.Sql != null ? $"; SQL: {SqlPreview(op.Sql)}" : "") + ".";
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
            summary = $"Attach existing {Describe(task)} under {Describe(parent)} at Sort {edge.Sort}" + FlagText(edge) + ".";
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
            summary = $"Attach EXTERNAL command {extCmd} '{ext.Name}' ({WorkflowContractCatalog.NameOf(ext.ActionType ?? 0)}) of Transaction {extTx} under {Describe(parent)} at Sort {edge.Sort}" +
                      FlagText(edge) + ". It runs in a new-record context with an empty record key.";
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
            summary = $"Detach EXTERNAL command {extCmd} of Transaction {op.Transaction.Value} from {Describe(parent)} ({removed} edge{(removed > 1 ? "s" : "")}); nothing in the other Transaction changes.";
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
            summary = $"Detach {Describe(task)} from {Describe(parent)} ({removed} edge{(removed > 1 ? "s" : "")}); the command itself is kept and becomes an unreferenced command unless attached elsewhere.";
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
            summary = $"DELETE command {Describe(task)} and its {edges} edge{(edges == 1 ? "" : "s")} (permanent; other Workflows' external references to it are not checked).";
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
                ? $"Reorder {Describe(parent)}: order unchanged ([{after}])."
                : $"Reorder {Describe(parent)}: [{before}] -> [{after}] (Sort renumbered 1..{ids.Count}).";
            return null;
        }

        private static string SetEdge(List<AppProjectWorkFlowActionExDto> cmds, WorkflowChangeOp op, WorkflowChangeResult res, out string summary)
        {
            summary = null;
            var task = ResolveCommand(cmds, op.Task, res, "task", out var te);
            if (task == null) return te;
            var parent = ResolveComposition(cmds, op.Parent, res, out var pe);
            if (parent == null) return pe;
            if (!op.Skip.HasValue && !op.ContinueOnError.HasValue && !op.PredictValue.HasValue)
                return "provide at least one of skip, continueOnError, predictValue.";
            var edge = OwnEdges(parent).FirstOrDefault(e => e.CommandId == IdOf(task));
            if (edge == null) return $"{Describe(task)} is not attached under {Describe(parent)}.";
            var changes = new List<string>();
            if (op.Skip.HasValue) { edge.IsSkip = op.Skip.Value; changes.Add("skip=" + op.Skip.Value); }
            if (op.ContinueOnError.HasValue) { edge.IsGoToNextCommandWithError = op.ContinueOnError.Value; changes.Add("continueOnError=" + op.ContinueOnError.Value); }
            if (op.PredictValue.HasValue) { edge.PredictValue = op.PredictValue.Value; changes.Add("predictValue=" + op.PredictValue.Value); }
            summary = $"Edge {Describe(parent)} -> {Describe(task)}: {string.Join(", ", changes)}.";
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
            task.NotificationMessage = op.Sql;
            summary = $"Set SQL of {Describe(task)} ({op.Sql.Length} chars, stored in NotificationMessage): {SqlPreview(op.Sql)}";
            return null;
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
            summary = $"Rename command {id} '{old}' -> '{task.Name}' (edge labels updated).";
            return null;
        }

        // ── helpers ────────────────────────────────────────────────────────────

        public static int IdOf(AppProjectWorkFlowActionExDto c) => c?.Id == null ? 0 : Convert.ToInt32(c.Id);
        private static bool IsRoot(AppProjectWorkFlowActionExDto c) => c.ActionAttribute != null && c.ActionAttribute.IsWorkflowRootCommand;
        private static bool IsComposition(AppProjectWorkFlowActionExDto c) => c.ActionType == WorkflowContractCatalog.CompositionActionType;
        /// <summary>Placeholder id of the root command of a Workflow that does not exist yet (create_workflow preview).</summary>
        public const int SyntheticRootId = -1_000_000;

        private static string Describe(AppProjectWorkFlowActionExDto c)
            => IdOf(c) == SyntheticRootId ? $"the new Workflow's root command '{c.Name}'" : $"command {IdOf(c)} '{c.Name}'";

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
