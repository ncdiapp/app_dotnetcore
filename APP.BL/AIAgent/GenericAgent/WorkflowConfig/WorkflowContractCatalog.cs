using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent.WorkflowConfig
{
    /// <summary>
    /// Versioned, code-derived contract for the Workflow Automation module as seen by the App Workflow Agent.
    /// Source of truth cross-checked against:
    ///   - AppReact transactionCommandTypeTaxonomy.ts (workflowEmbedded picker: 27 types)
    ///   - EmAppTransactionCommandType (server enum)
    ///   - AppActionAttributeDto / ChildTransactionCommandDto
    ///   - AppTransactionCommandBL (execution paths)
    /// Never list a type as supported unless the editor offers it AND a server execution path exists.
    /// Design §21.4 / §8.2 (workflow_get_module_and_task_config_guide).
    /// </summary>
    public static class WorkflowContractCatalog
    {
        public const int SchemaVersion = 1;

        /// <summary>Bump when the catalog changes so the Agent / UI / tests see a new revision.</summary>
        public const string ContractRevision = "wf-contract-2";

        public const int CompositionActionType = 200;
        public const int ExecuteSqlActionType = 42;
        public const int ExecuteDataTransferActionType = 43;
        public const int CallApiOperationActionType = 59;
        public const int RestApiImportActionType = 71;

        public sealed class OperationTypeInfo
        {
            public int ActionType { get; init; }
            public string Name { get; init; }
            public string Category { get; init; }
            /// <summary>Where the meaningful configuration lives (AppActionAttributeDto path / entity column).</summary>
            public string[] ConfigFields { get; init; } = Array.Empty<string>();
            /// <summary>Behaviour the Agent must not get wrong.</summary>
            public string Note { get; init; }
        }

        private static OperationTypeInfo T(int id, string name, string cat, string note, params string[] fields)
            => new OperationTypeInfo { ActionType = id, Name = name, Category = cat, Note = note, ConfigFields = fields };

        /// <summary>The 27 types offered by the workflowEmbedded editor (audit 2026-11-30).</summary>
        public static readonly IReadOnlyList<OperationTypeInfo> WorkflowEmbeddedTypes = new List<OperationTypeInfo>
        {
            T(200, "Composition", "composition",
                "Runs child references in ChildActionList by Sort. Edge conditions (switch value / root-field-changed / child-grid-changed) combine with OR; no conditions = allowed. Edge CommandDisplay must be non-empty or the child is filtered out and never runs. " +
                "Iteration (IsBatchCommand): each source row supplies a TransactionRId (root PK of THIS command's Transaction), reloads that record, then runs children once in that form context — see section=iteration.",
                "ActionAttribute.ChildActionList", "ActionAttribute.ChildCommandsSwitchConditionFieldId",
                "ActionAttribute.IsBatchCommand", "ActionAttribute.BatchCommandSourceFromType",
                "ActionAttribute.BatchCommandDataSetId", "ActionAttribute.BatchCommandSourceDataSetFieldName",
                "ActionAttribute.BatchCommandSearchId", "ActionAttribute.BatchCommandSourceViewFieldId",
                "ActionAttribute.ForeachLoopSourceUnitId"),
            T(49, "Save", "data", "Saves the current form data; Refresh may overwrite unsaved values."),
            T(50, "Refresh", "data", "Reloads the record; can discard unsaved in-memory values."),
            T(205, "Validate Required Fields", "data", "Validates required fields on the current form data."),
            T(44, "Exec DataModel All Formula", "data", "Runs all model formulas; the formulas themselves must be configured on the model."),
            T(57, "Execute Command Formula", "data",
                "Executes the command formula; assignment targets are inside the formula. Persisting still needs a Save step.",
                "ActionAttribute.ExecutionFormula", "ActionAttribute.ExecutionFormulaUI"),
            T(45, "Execute All DataLoad", "data", "Executes configured DataLoad definitions into the transaction; DataLoad config is separate from the command."),
            T(46, "Generate Matrix", "data", "Needs a configured Matrix; setting only the ActionType does nothing useful."),
            T(42, "Execute SQL Statement", "data",
                "SQL text is read from the command's NotificationMessage column (NOT ActionAttribute.SqlStatement). Scalar result can be assigned via AssignSqlResultToFiledId.",
                "NotificationMessage", "ActionAttribute.AssignSqlResultToFiledId"),
            T(43, "Execute Data Transfer", "data",
                "Requires DataTransferSettingId. Runs a Data Transfer setting by itself (typical: Data Model ↔ Data Model). " +
                "Not a second step after Call API: live API call + payload/response mapping is Call API Operation (59), whose setting already holds that mapping.",
                "DataTransferSettingId"),
            T(60, "Send Message (user id field)", "messaging", "Message to the user referenced by a transaction field."),
            T(61, "Send Email", "messaging", "Email to the address held in a transaction field.",
                "ActionAttribute.NotificationDestinationEmailAddressTransactionFiledId", "ActionAttribute.ToEmailAddress"),
            T(62, "Send Message (partner)", "messaging", "Message to a partner referenced by a transaction field.",
                "ActionAttribute.NotificationDestinationPartnerIdTransactionFiledId"),
            T(63, "Send SMS (phone field)", "messaging", "SMS to the phone number in a transaction field.",
                "ActionAttribute.SmsMessageToPhoneNumberFiledId"),
            T(59, "Call API Operation", "api",
                "One Workflow task: calls a Provider API Operation and maps request/response through the Data Transfer setting bound on this command (DataTransferSettingId). " +
                "Creating/editing that setting (upsert_data_transfer) is configuring THIS Call API task, not a separate Workflow step and not Type 43. " +
                "Read back the binding after saving. HTTP 200 is not business success.",
                "DataTransferSettingId", "ActionAttribute.IsLogApiResponse"),
            T(40, "Call Plugin Web API", "api", "Calls a registered plugin web API, not a generic Provider API.",
                "ActionAttribute.WebApiMethodName", "ActionAttribute.PathParamMappingList", "ActionAttribute.QueryParamMappingList"),
            T(38, "External Method (MasterDetail)", "api", "Uses a registered external method id; never accept a model-invented class name.",
                "ActionAttribute.ExternalMethodRegisterId"),
            T(68, "Execute External Exe Process", "api", "Server-side process; only approved programs. Not an arbitrary shell.",
                "ActionAttribute.FilePath", "ActionAttribute.Arguments"),
            T(66, "Import JSON", "importFile", "Needs an Import Setting; credentials by reference.",
                "ActionAttribute.JsonImportSettingId", "ActionAttribute.FilePath"),
            T(67, "Import Excel", "importFile", "Needs an Import Setting; credentials by reference.",
                "ActionAttribute.ExcelImportSettingId", "ActionAttribute.FilePath"),
            T(71, "Import Rest setting", "importFile",
                "LEGACY SEMANTICS: consumes the saved JsonSampleData of the setting, not a live API response. Do not use as a live Call API replacement.",
                "ActionAttribute.RestApiDbImportSettingId"),
            T(72, "Import DB-To-DB", "importFile", "Needs a DB-to-DB Import Setting (source/target data sources, mappings).",
                "ActionAttribute.DbToDbImportSettingId"),
            T(76, "Import Multi JSON", "importFile", "Folder + extension filter, one Import Setting per file shape.",
                "ActionAttribute.IsImportMultiFilesFromOneFolder", "ActionAttribute.FileExtensionFilter", "ActionAttribute.JsonImportSettingId"),
            T(77, "Import Multi Excel", "importFile", "Folder + extension filter, one Import Setting per file shape.",
                "ActionAttribute.IsImportMultiFilesFromOneFolder", "ActionAttribute.FileExtensionFilter", "ActionAttribute.ExcelImportSettingId"),
            T(73, "Download File", "importFile", "Downloads to a server folder; this does not create an AppFile business record.",
                "ActionAttribute.FilePath", "ActionAttribute.DistinationFilePath"),
            T(81, "XML to JSON", "importFile", "Source/target paths. Note historical spelling DistinationFilePath.",
                "ActionAttribute.FilePath", "ActionAttribute.DistinationFilePath"),
            T(82, "JSON to XML", "importFile", "Source/target paths. Note historical spelling DistinationFilePath.",
                "ActionAttribute.FilePath", "ActionAttribute.DistinationFilePath"),
        };

        private static readonly Dictionary<int, OperationTypeInfo> ById =
            WorkflowEmbeddedTypes.ToDictionary(t => t.ActionType);

        /// <summary>Server enum values the Workflow editor does NOT offer (UI windows, print, legacy). Existing rows may carry them.</summary>
        private static readonly Dictionary<int, string> NotOfferedInWorkflow = new Dictionary<int, string>
        {
            { 47, "UI: Save As (window action)" },
            { 48, "UI: Print (window action)" },
            { 51, "UI: Open Form Creation Window (excluded from pickers)" },
            { 52, "Call External Dll Method (editor remnant)" },
            { 53, "UI: Open Linked Search" },
            { 54, "UI: Close Form Window" },
            { 55, "UI: Open Form Edit Window (excluded from pickers)" },
            { 58, "Call Api Default Publish (not in editor)" },
            { 64, "Send SMS to partner (not in editor)" },
            { 65, "Integration Web Api Call (not in editor)" },
            { 70, "Quick Create User (excluded from pickers)" },
            { 74, "UI: Print From Message Template" },
            { 101, "Start Project (not in editor)" },
        };

        public static bool IsWorkflowEmbeddedType(int actionType) => ById.ContainsKey(actionType);

        public static OperationTypeInfo Find(int actionType) => ById.TryGetValue(actionType, out var t) ? t : null;

        public static string NameOf(int? actionType)
        {
            if (!actionType.HasValue) return "(none)";
            if (ById.TryGetValue(actionType.Value, out var t)) return t.Name;
            if (NotOfferedInWorkflow.TryGetValue(actionType.Value, out var n)) return n;
            return "Unknown ActionType " + actionType.Value;
        }

        /// <summary>supported | not_offered_in_workflow | unsupported</summary>
        public static string SupportStatusOf(int actionType)
        {
            if (ById.ContainsKey(actionType)) return "supported";
            if (NotOfferedInWorkflow.ContainsKey(actionType)) return "not_offered_in_workflow";
            return "unsupported";
        }

        /// <summary>
        /// Honest tool inventory. Status values: implemented | planned. The Agent prompt must not claim
        /// planned tools exist (design §4.4, §8.2, §21.10).
        /// </summary>
        public static readonly IReadOnlyList<(string Tool, string Status, string Purpose)> ToolInventory = new List<(string, string, string)>
        {
            ("workflow_get_module_and_task_config_guide", "implemented", "This contract."),
            ("workflow_list_workflows", "implemented", "List Workflow Automation definitions."),
            ("workflow_get_tasks_hierarchy", "implemented", "Full task tree, edges, parameters of one Workflow."),
            ("workflow_validate", "implemented", "Structural / binding validation of one saved Workflow."),
            ("workflow_get_where_used_by_other_workflows", "implemented", "Which OTHER Workflows run a command of this Workflow through an external Transaction edge (checked automatically before remove_task)."),
            ("workflow_plan_configuration", "implemented", "Server-built, immutable plan (planRef + planHash + base revision) for ONE Workflow (existing, or a NEW one when the first op is create_workflow): create_workflow, add_task (types 200, 42, 49, 50, 205, 44, 45, 43, 59; 43/59 need dataTransferSettingId — create it first with upsert_data_transfer on the command-owner Transaction), attach_task, attach_external / detach_external (run a command of ANOTHER Transaction), detach, remove_task, reorder, set_edge, set_sql, rename_task, set_binding (existing 43/59 command to an existing Data Transfer setting), add_param / set_param / remove_param (temp parameters; remove refused while this Workflow's commands use it). Writes nothing."),
            ("workflow_save_as", "implemented", "Save As: copies a SAVED Workflow into a NEW Workflow with a new name (platform confirmation). The source is not changed."),
            ("workflow_get_configuration_plan", "implemented", "Plan status, preview, created ids, stored result."),
            ("workflow_apply_configuration_plan", "implemented", "Apply a plan; the platform asks the user once (the model cannot approve); verifies hash and unchanged revision; resumable; reads back and validates."),
            ("request_workflow_reload", "implemented", "Host tool: after an applied plan, asks the open Workflow editor (Configurator dock) to reload; errors harmlessly outside the editor."),
            ("workflow_get_one_task_config", "implemented", "Full saved settings of one command of this Workflow (SQL / message text, data transfer binding, actionAttribute)."),
            ("workflow_config_one_task", "implemented", "Configure the DETAILS of one existing command with the Operation editor option rules (SQL, formula, data transfer / API binding, messages, flags). Never creates / deletes / retypes / reorders; platform shows before-after and confirms."),
            ("workflow_list_runs", "implemented", "Recent batch logs of one Workflow: batch number, status, start, end. No form data, work items, or checkpoints."),
            ("workflow_get_run", "implemented", "One batch log by batch number, or the latest. Status and times only."),
            ("workflow_open", "implemented", "Host tool: editor, or the execution monitor for monitor and logs. No separate run form. Does not start a run."),
            ("workflow_get_scheduler", "planned", "Scheduler capabilities, status, and trigger match preview. Not built. Creating a schedule is the plan operation upsert_start_trigger."),
            ("workflow_preview_run", "planned", "Sample a run without creating one. Not built."),
            ("workflow_start_run", "planned", "Show scope and impact, then start after confirmation. Not built."),
            ("workflow_list_run_work_items", "planned", "Work items inside one run. Not built."),
            ("workflow_change_run", "planned", "cancel, resume, retry_failed_items, or resolve_unknown on one run. Not built."),
            ("integration_*", "planned", "Pipelines, mapping, ID map, resource import."),
            ("model_plan_from_api / model_plan_from_query", "planned", "Schema-to-model planning."),
        };

        public static readonly string[] Sections = { "overview", "types", "type", "edges", "traps", "tools", "iteration" };
        public static readonly string[] Categories = { "composition", "data", "messaging", "api", "importFile" };

        /// <summary>
        /// Sectioned contract. Agent tool results are capped (MaxToolResultChars, 8000 on the default agent), so the
        /// full contract must never be returned in one call: every section stays well under that cap
        /// (enforced by a unit test). Default section = overview.
        /// </summary>
        public static JObject BuildContract(string section = null, int? actionType = null, string category = null)
        {
            section = string.IsNullOrWhiteSpace(section) ? "overview" : section.Trim();
            var head = new JObject
            {
                ["schemaVersion"] = SchemaVersion,
                ["contractRevision"] = ContractRevision,
                ["section"] = section
            };

            switch (section.ToLowerInvariant())
            {
                case "overview":
                    head["scope"] = "Workflow Automation (BusinessScopeId = WorkflowAutomation) configuration, inspection and validation.";
                    head["sections"] = new JArray(Sections);
                    head["categories"] = new JArray(Categories);
                    head["supportedActionTypes"] = new JArray(WorkflowEmbeddedTypes.Select(t => $"{t.ActionType}:{t.Name} [{t.Category}]"));
                    head["notOfferedInWorkflow"] = new JArray(NotOfferedInWorkflow.OrderBy(k => k.Key).Select(k => k.Key));
                    head["unsupported"] = UnsupportedNote;
                    head["implementedTools"] = new JArray(ToolInventory.Where(t => t.Status == "implemented").Select(t => t.Tool));
                    head["hint"] = "Call section=traps, section=tools, and section=iteration before advising on loops; section=type&actionType=N for one operation; section=types&category=... for a group.";
                    return head;

                case "types":
                    {
                        var cat = (category ?? "").Trim();
                        var list = WorkflowEmbeddedTypes
                            .Where(t => cat.Length == 0 || string.Equals(t.Category, cat, StringComparison.OrdinalIgnoreCase))
                            .ToList();
                        if (cat.Length == 0 || list.Count == 0)
                        {
                            head["error"] = cat.Length == 0
                                ? "category is required for section=types."
                                : $"Unknown category '{cat}'.";
                            head["categories"] = new JArray(Categories);
                            return head;
                        }
                        head["category"] = cat;
                        head["types"] = new JArray(list.Select(TypeToJson));
                        return head;
                    }

                case "type":
                    {
                        if (!actionType.HasValue)
                        {
                            head["error"] = "actionType is required for section=type.";
                            return head;
                        }
                        head["actionType"] = actionType.Value;
                        head["support"] = SupportStatusOf(actionType.Value);
                        var info = Find(actionType.Value);
                        if (info != null) head["type"] = TypeToJson(info);
                        else head["name"] = NameOf(actionType.Value);
                        return head;
                    }

                case "edges":
                    head["edges"] = EdgesJson();
                    head["identifiers"] = IdentifiersJson();
                    return head;

                case "traps":
                    head["knownContractTraps"] = new JArray(Traps);
                    return head;

                case "tools":
                    head["toolInventory"] = new JArray(ToolInventory.Select(t => new JObject
                    {
                        ["tool"] = t.Tool,
                        ["status"] = t.Status,
                        ["purpose"] = t.Purpose
                    }));
                    return head;

                case "iteration":
                    head["title"] = "Iteration Task (IsBatchCommand) — configure and runtime";
                    head["ui"] = new JObject
                    {
                        ["enable"] = "Iteration Task Setting → Is Iteration Task = Enable",
                        ["sourceType"] = "BatchCommandSourceFromType: 1=DataSet, 2=Search, 3=ChildUnit",
                        ["dataSet"] = "BatchCommandDataSetId + BatchCommandSourceDataSetFieldName (UI: Iteration Task TransactionRId DataSet Field)",
                        ["search"] = "BatchCommandSearchId + BatchCommandSourceViewFieldId (+ optional DictBatchSearchCrietraIdAndTransFieldId)",
                        ["childUnit"] = "ForeachLoopSourceUnitId"
                    };
                    head["runtimeContract"] = new JObject
                    {
                        ["loopKey"] = "The configured DataSet column / Search view field / ChildUnit row key is TransactionRId (root primary key), NOT a free-named loop variable passed to children.",
                        ["perIteration"] = "ExecuteBatchCommand_LoopOnDataSetOrSearch reads each source row → targetPkValue → ExecuteBatchCommandOneInstance(transactionId=aformData.TransactionId, targetPkValue) → GetMasterDetailFormData(transactionId, targetPkValue) → re-execute the same command with isForceNotRunAsBatch=true.",
                        ["childrenUse"] = "Children run against that loaded record: RootPrimaryKeyValue and DictOneToOneFields. SQL/formula/API mapping tokens must reference fields of that Data Model.",
                        ["emptyKeySkipped"] = "Blank targetPkValue rows are skipped (no child run)."
                    };
                    head["howToConfigure"] = new JArray(
                        "1) Decide which Data Model owns the records you loop (e.g. Style/Product). Iteration IsBatchCommand must live on a Composition/command OF THAT Transaction (Workflow uses attach_external to those children).",
                        "2) DataSet SQL returns one row per item; include the ROOT PK column of that Transaction.",
                        "3) Set BatchCommandSourceDataSetFieldName to that PK column name (StyleNumber only if StyleNumber IS the root PK; otherwise Id).",
                        "4) Put Assign / Call API / Save / SQL children under that Iteration Composition so each iteration runs them once in the reloaded form context.",
                        "5) workflow_config_one_task optionsJson.actionAttribute: { IsBatchCommand:true, BatchCommandSourceFromType:1, BatchCommandDataSetId:N, BatchCommandSourceDataSetFieldName:\"ColName\" }. Confirm with workflow_get_one_task_config + workflow_validate."
                    );
                    head["antiPatterns"] = new JArray(
                        "Do not put IsBatchCommand on the Workflow root/Composition while feeding peer-DM business keys — TransactionId stays the Workflow and GetMasterDetailFormData will not load Style A1.",
                        "Do not pretend Type 42 SELECT FROM (VALUES (...)) is Iteration.",
                        "Do not tell the user children receive a 'current StyleNumber' parameter; they receive the full loaded record.",
                        "Do not claim ExternalTransactionRId alone loads a record; only Iteration/Batch supplies real keys for peer-DM commands."
                    );
                    return head;

                default:
                    head["error"] = $"Unknown section '{section}'.";
                    head["sections"] = new JArray(Sections);
                    return head;
            }
        }

        private const string UnsupportedNote =
            "Any other value, including 83-86 (Shopify / Google Sheets / Netsuite / REST) from older prompts: no enum value and no server execution path. Never create them; call third-party APIs with Call API Operation (59) bound to a Data Transfer setting that references the Provider API Operation (mapping lives on that setting).";

        private static readonly string[] Traps =
        {
            "Execute SQL (42) reads NotificationMessage; the legacy builder wrote ActionAttribute.SqlStatement, so such tasks run with empty SQL.",
            "Call API (59) needs DataTransferSettingId: that setting is the API payload/response mapping for the same task. Execute Data Transfer (43) is a different task type (run a setting alone, often DM↔DM). Do not add Type 43 after Type 59 for the same API import. Read bindings back after any save.",
            "Import Rest setting (71) runs on saved sample JSON, not live data.",
            "Composition order is ChildActionList.Sort, not ActionFlowOrder.",
            "Edges with empty CommandDisplay are skipped by the executor.",
            "A Command defined in the workflow but not referenced by any reachable Composition never runs (orphan); do not describe it as a child of the root.",
            "Configuration writes are ONLY workflow_plan_configuration then workflow_apply_configuration_plan. The plan is immutable and bound to planRef, planHash, the user and the Workflow revision; the platform asks the user once at apply time. Never pass or claim a confirmed flag, and never say a change was made before workflow_apply_configuration_plan returned applied=true.",
            "A plan can create tasks of types 200, 42, 49, 50, 205, 44, 45, 43 and 59, but only Composition (200) and Execute SQL (42) are configured by the plan (SQL); types 43 (Execute Data Transfer) and 59 (Call API Operation) additionally need an EXISTING dataTransferSettingId (add_task or set_binding); every other type is created with defaults, and its detailed settings are then set with workflow_config_one_task (one confirmed change per command, option rules as in the Operation editor); anything workflow_config_one_task cannot express must be completed by the user in the Workflow editor. Parameters: add_param (new temp text parameter), set_param (display name, default value, batch log description) and remove_param (temp or UserDefined* parameters only; refused while this Workflow's own commands still use it; other Workflows, Data Transfer mappings and Scheduler are not checked) are supported on an existing Workflow; changing types and adding built-in columns are not. workflow_save_as copies a saved Workflow to a new name. A NEW Workflow is created by a plan whose FIRST op is create_workflow {name, applicationId?} (workflowTransactionId omitted); the same plan can then add tasks under its root. Creating needs the same single platform confirmation and is refused when a Workflow with that name already exists or the chat is bound to an open Workflow.",
            "attach_external {transaction, task} runs a command of ANOTHER Transaction (the command must exist there); it runs in a new-record context with an empty record key. detach_external only removes the edge. reorder is not supported on a parent that has external edges.",
            "remove_task permanently deletes the command. Plans refuse it while another Workflow runs the command through an external Transaction edge (workflow_get_where_used_by_other_workflows shows them) or when that check cannot run; Scheduler tasks and menus are not checked. Prefer detach unless the user asked to delete.",
            "Iteration (IsBatchCommand) does NOT inject a free loop variable into children. Each DataSet/Search row's configured id column becomes TransactionRId; the executor reloads GetMasterDetailFormData(commandOwnerTransactionId, thatId) and re-runs the composition once. Children see that record's DictOneToOneFields / RootPrimaryKeyValue. The id column must be the ROOT PRIMARY KEY of the Transaction that owns the Iteration command (StyleNumber only if StyleNumber IS that root PK; otherwise use Id).",
            "Putting Iteration on the Workflow Composition while looping peer-DM keys (e.g. Style A1/A2/A3) is wrong: TransactionId stays the Workflow. Put Iteration on the peer Data Model Composition (or enable IsBatchCommand there) and attach_external Assign→Call API→Save under that Iteration parent.",
            "Run state, retries, durable queues and triggers beyond Windows Scheduler Create Task do not exist yet; do not promise them."
        };

        private static JObject TypeToJson(OperationTypeInfo t) => new JObject
        {
            ["actionType"] = t.ActionType,
            ["name"] = t.Name,
            ["category"] = t.Category,
            ["configFields"] = new JArray(t.ConfigFields),
            ["note"] = t.Note
        };

        private static JObject EdgesJson() => new JObject
        {
            ["definitionVsEdge"] = "A Command definition (CommandActionList) is distinct from an edge in a Composition's ChildActionList. The same CommandId can appear on several edges; identify a tree node by parentCommandId + Sort + commandId, never CommandId alone.",
            ["edgeFields"] = new JArray("Sort", "ExternalTransactionId", "CommandId", "CommandDisplay", "IsSkip", "IsGoToNextCommandWithError", "PredictValue", "ChangeTriggerRootLevelFieldId", "ChangeTriggerChildGridUnitId"),
            ["conditionSemantics"] = "Parent Composition owns ChildCommandsSwitchConditionFieldId; edge PredictValue is compared per child. switch hit / root field changed / child grid changed are combined with OR. Command-level CommandConditionTransactionFieldId is a separate layer.",
            ["externalTask"] = "External-Transaction edges are references (not copies). The composition runner passes an empty record key for them; ExternalTransactionRId is NOT consumed. Do not claim an external task runs against an existing record unless a Batch/Iteration path supplies real record keys on the OWNER Transaction of that command.",
            ["iteration"] = "IsBatchCommand on a Composition/command: for each source row, BatchCommandSourceDataSetFieldName (or Search view field / ChildUnit row PK) is TransactionRId. Runtime: ExecuteBatchCommand_LoopOnDataSetOrSearch → ExecuteBatchCommandOneInstance(transactionId=aformData.TransactionId, targetPkValue) → GetMasterDetailFormData + re-run with isForceNotRunAsBatch. Children do not receive a separate 'loop item' parameter.",
            ["removeSemantics"] = "Remove deletes the edge only; the Command definition and external Transaction are untouched."
        };

        private static JObject IdentifiersJson() => new JObject
        {
            ["workflowTransactionId"] = "TransactionId of the Workflow configuration (what the editor edits).",
            ["workflowRecordId"] = "Primary key of one run-parameter record in dbo.AppWorkflowAutomation; NOT the configuration id.",
            ["BatchNumber"] = "Execution-log key; the UI derives it as {workflowTransactionId}_{recordId}. Do not assume it for other cases.",
            ["TreeNodeLogicId"] = "Position of a task in one run's tree."
        };

        /// <summary>The complete contract in one object. For tests / offline docs only — too large for an agent tool result.</summary>
        public static JObject BuildFullContract() => new JObject
        {
            ["schemaVersion"] = SchemaVersion,
            ["contractRevision"] = ContractRevision,
            ["operationTypes"] = new JArray(WorkflowEmbeddedTypes.Select(TypeToJson)),
            ["notOfferedInWorkflow"] = new JArray(NotOfferedInWorkflow.OrderBy(k => k.Key).Select(k => k.Key)),
            ["unsupported"] = UnsupportedNote,
            ["edges"] = EdgesJson(),
            ["identifiers"] = IdentifiersJson(),
            ["knownContractTraps"] = new JArray(Traps),
            ["toolInventory"] = new JArray(ToolInventory.Select(t => new JObject
            {
                ["tool"] = t.Tool,
                ["status"] = t.Status,
                ["purpose"] = t.Purpose
            }))
        };
    }
}

