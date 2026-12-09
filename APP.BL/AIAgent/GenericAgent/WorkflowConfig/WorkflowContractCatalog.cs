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
        public const string ContractRevision = "wf-contract-6";

        public const int CompositionActionType = 200;
        public const int ExecuteSqlActionType = 42;
        public const int ExecuteDataTransferActionType = 43;
        public const int CallApiOperationActionType = 59;
        public const int RestApiImportActionType = 71;
        public const int JsonImportActionType = 66;
        public const int ExcelImportActionType = 67;
        public const int MultiJsonImportActionType = 76;
        public const int MultiExcelImportActionType = 77;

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
                "Iteration (IsBatchCommand): preferred on Workflow shell — each source KEY is passed as RID to External children; legacy peer-DM Iteration still reloads that DM by KEY — see section=iteration.",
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
                "Live API → staging tables via Rest Api Table Import Setting. " +
                "Maps QueryParamMappingList / PathParamMappingList from work-item fields (or Iteration KEY via field id -1). " +
                "Under Iteration Main Loop, map Loop KEY onto a Level-1 field (BatchLoopKeyMapToTransFieldId) then bind that field to the API query param (e.g. referenceid).",
                "ActionAttribute.RestApiDbImportSettingId",
                "ActionAttribute.QueryParamMappingList",
                "ActionAttribute.PathParamMappingList",
                "ActionAttribute.BatchLoopKeyMapToTransFieldId"),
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
            ("workflow_plan_configuration", "implemented", "Server-built, immutable plan for ONE Workflow: create_workflow, add_task (200, 42, 49, 50, 205, 44, 45, 43, 59, 71, 66, 76; 43/59 need dataTransferSettingId; 71 needs restApiDbImportSettingId; 66/76 may omit jsonImportSettingId until Import Setting returns), attach_task, attach_external / detach_external, detach, remove_task, reorder, set_edge, set_sql, rename_task, set_binding (43/59), add_param / set_param / remove_param. Writes nothing."),
            ("workflow_save_as", "implemented", "Save As: copies a SAVED Workflow into a NEW Workflow with a new name (platform confirmation). The source is not changed."),
            ("workflow_get_configuration_plan", "implemented", "Plan status, preview, created ids, stored result."),
            ("workflow_apply_configuration_plan", "implemented", "Apply a plan; the platform asks the user once (the model cannot approve); verifies hash and unchanged revision; resumable; reads back and validates."),
            ("request_workflow_reload", "implemented", "Host tool: after an applied plan, asks the open Workflow editor (Configurator dock) to reload; outside the editor suggests workflow_open."),
            ("workflow_get_one_task_config", "implemented", "Full saved settings of one command of this Workflow (SQL / message text, data transfer binding, actionAttribute)."),
            ("workflow_config_one_task", "implemented", "Configure DETAILS of one Workflow-owned or attach_external peer command. Prefer optionsJson.iteration{enabled,sourceType,dataSetId,keyFieldName|searchId,keyViewFieldId|childUnitId} and batchLoopKeyMapToFieldId/Name over raw IsBatchCommand fields. Never creates / deletes / retypes / reorders; platform shows before-after and confirms."),
            ("workflow_list_runs", "implemented", "Recent batch logs of one Workflow: batch number, status, start, end. No form data, work items, or checkpoints."),
            ("workflow_get_run", "implemented", "One batch log by batch number, or the latest. Status and times only."),
            ("workflow_open", "implemented", "Host tool: open Workflow editor (from Agent Management continues chat in Configurator dock) or monitor/logs. No separate run form. Does not start a run."),
            ("workflow_pick_live_import_source", "implemented", "Host tool: after ask_user source-type=App File MGT, open file picker (appfile:{id}) or guide folderId (appfilefolder:{id}) for Import FilePath."),
            ("workflow_publish_to_main_menu", "implemented", "Same as editor Add To Main Menu: publish Form+Search under left Workflow Automation submenu. Auto after live-import bind+FilePath; idempotent."),
            ("workflow_get_scheduler", "planned", "Scheduler capabilities, status, and trigger match preview. Not built. Creating a schedule is the plan operation upsert_start_trigger."),
            ("workflow_preview_run", "planned", "Sample a run without creating one. Not built."),
            ("workflow_start_run", "planned", "Show scope and impact, then start after confirmation. Not built."),
            ("workflow_list_run_work_items", "planned", "Work items inside one run. Not built."),
            ("workflow_change_run", "planned", "cancel, resume, retry_failed_items, or resolve_unknown on one run. Not built."),
            ("import_cfg_list_api_table_settings", "implemented", "List ApiTableImportSetting rows (Path B)."),
            ("import_cfg_get_api_table_setting", "implemented", "Get one ApiTableImportSetting (tables, parent API, mapping summary)."),
            ("import_cfg_create_from_api", "implemented", "Create ApiTableImportSetting from an API Operation sample + generate staging tables (confirm)."),
            ("import_cfg_ensure_tables", "implemented", "Generate runtime schema + create/alter staging tables for an existing Import Setting (confirm)."),
            ("import_cfg_test_import", "implemented", "Live-test Import Setting (optional query/path overrides; confirm)."),
            ("integration_*", "planned", "Broader pipelines, ID map, resource connectors beyond ApiTableImport."),
            ("model_plan_from_api / model_plan_from_query", "planned", "Schema-to-model planning."),
        };

        public static readonly string[] Sections = { "overview", "types", "type", "edges", "traps", "tools", "iteration", "importPaths" };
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
                    head["hint"] = "Call section=importPaths before choosing API Call vs Import Setting; then traps, tools, iteration; section=type&actionType=N for one operation.";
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
                    head["title"] = "Iteration Main Loop (IsBatchCommand) — configure and runtime (dual path)";
                    head["ui"] = new JObject
                    {
                        ["enable"] = "Iteration Main Loop Setting → Is Iteration Main Loop checkbox",
                        ["sourceType"] = "BatchCommandSourceFromType: 1=DataSet, 2=Search, 3=ChildUnit",
                        ["dataSet"] = "BatchCommandDataSetId + BatchCommandSourceDataSetFieldName (Iteration Loop Key DataSet Field = loop KEY column)",
                        ["search"] = "BatchCommandSearchId + BatchCommandSourceViewFieldId (+ optional DictBatchSearchCrietraIdAndTransFieldId)",
                        ["childUnit"] = "ForeachLoopSourceUnitId",
                        ["childMapping"] = "On a child of an Iteration Main Loop: Iteration Child Mapping → BatchLoopKeyMapToTransFieldId (Level-1 field). Null/root PK = KEY as RID; other field = new record + assign KEY to that field."
                    };
                    head["preferredShellPath"] = new JObject
                    {
                        ["where"] = "IsBatchCommand on a Workflow Composition (the outer shell).",
                        ["loopKey"] = "DataSet/Search column values are KEYs — owned by Workflow.",
                        ["keyAsRecordId"] = "Child BatchLoopKeyMapToTransFieldId null/root PK: KEY → External RID → GetMasterDetailFormData (existing record).",
                        ["keyAsMappedField"] = "Child BatchLoopKeyMapToTransFieldId = non-PK Level-1 field: External RID empty (new record); KEY assigned to that field. No [IterationKey] token.",
                        ["perIteration"] = "ExecuteShellBatchCommandOneInstance keeps Workflow form, sets BatchCommandIterationRecordKey=KEY, re-runs Composition with isForceNotRunAsBatch.",
                        ["children"] = "attach_external Style/Product Assign→Call API→Save (or other peer-DM commands). Those commands process ONE KEY per tick; they must not query the whole KEY list."
                    };
                    head["legacyPeerDmPath"] = new JObject
                    {
                        ["where"] = "IsBatchCommand on the peer Data Model Composition (Style/Product).",
                        ["perIteration"] = "GetMasterDetailFormData(peerTransactionId, KEY) then internal children in that record's DictOneToOneFields. Still supported for older configs.",
                        ["note"] = "Do not migrate existing peer-DM Iteration unless the user asks; both paths are valid."
                    };
                    head["howToConfigurePreferred"] = new JArray(
                        "1) Workflow Composition: Enable Iteration; Source=DataSet/Search; TransactionRId field = KEY column (peer root PK, e.g. StyleNumber or Id).",
                        "2) On the peer Data Model, create the per-record commands (no IsBatchCommand there for this pattern).",
                        "3) Workflow: attach_external those peer commands under the Iteration Composition.",
                        "4) workflow_config_one_task on the Workflow Iteration Composition with optionsJson.iteration={enabled:true, sourceType:'dataset', dataSetId, keyFieldName} (preferred; do not hand-edit IsBatchCommand fields). Peer KEY map: same tool with peer commandId + batchLoopKeyMapToFieldId. Confirm with workflow_get_one_task_config + workflow_validate."
                    );
                    head["configOneTaskConvenience"] = new JObject
                    {
                        ["iteration"] = "optionsJson.iteration={enabled, sourceType:dataset|search|childUnit, dataSetId+keyFieldName | searchId+keyViewFieldId | childUnitId}",
                        ["peerKeyMap"] = "optionsJson.batchLoopKeyMapToFieldId (or batchLoopKeyMapToFieldName) on the attach_external peer Composition; null clears",
                        ["avoid"] = "Do not invent raw actionAttribute.IsBatchCommand / BatchCommand* when the convenience object covers the case."
                    };
                    head["antiPatterns"] = new JArray(
                        "Do not pretend Type 42 SELECT FROM (VALUES (...)) is Iteration.",
                        "Do not put the KEY-list query on a Style command when Workflow shell Iteration is available.",
                        "Do not claim External edges get a record without Iteration KEY (or a set ExternalTransactionRId).",
                        "Blank KEY rows are skipped."
                    );
                    return head;

                case "importpaths":
                    head["title"] = "Import paths — Path A (Call API on Form) vs Path B (ApiTableImport) vs Path C (JSON file Import Setting)";
                    head["decisionGate"] = "Before writing tasks, ask_user which path (or accept an explicit user choice). Recommend using the criteria below; never assume Import.";
                    head["pathA"] = new JObject
                    {
                        ["id"] = "form-callapi-save",
                        ["name"] = "Path A — Call API on a Transaction Form (then optional Save)",
                        ["engine"] = "Peer Transaction commands: Call API Operation (59) + Data Transfer mapping (type 4 DM→API with response IsBlankTargetField) + usually Save (49). Workflow often shell-Iterates and attach_external those peer commands.",
                        ["whatItIs"] = "Use the live Form/Data Model as the working surface. API request params come from Form fields; API response maps back into Form fields; Save persists when the business needs durable rows.",
                        ["notOnlyImport"] = "Path A is NOT limited to 'build tables from one API and dump data'. Any existing Transaction can Call API to enrich, price, validate, or refresh fields.",
                        ["examples"] = new JArray(
                            "Order Form: loop open Orders, Call FX-rate API, write Rate onto each Order, recalculate amounts, Save.",
                            "Style/Product Form: Call PLM getMaterial with ReferenceId from the Form, map response onto Form units, Save (classic import-shaped use of Path A).",
                            "Quote Form: Call tax/shipping API with Form address fields; map fees back; leave Save to the user or automate it.",
                            "Batch refresh: Iteration KEY = existing record PK → External RID loads that record → Call API → Save updates in place."
                        ),
                        ["preferWhen"] = new JArray(
                            "Target is an existing business Transaction/Form (Order, Quote, Style, …), not a greenfield staging dump.",
                            "Need Form formulas, validation, UI edit, or Save semantics after the API call.",
                            "Need curated field mapping (subset) rather than full JSON→table staging.",
                            "API is used to compute/enrich parameters on records that already live in APP."
                        ),
                        ["configure"] = new JArray(
                            "1) Confirm Provider API Operation (api_cfg_*).",
                            "2) Ensure destination Transaction/Form/fields exist (reuse or propose_schema FULL response when creating a warehouse DM).",
                            "3) upsert_data_transfer type 4 on the peer TX: request Name MUST be 'Query Parameter - {param}' (or Path Parameter - …) + sourceFieldId; response rows IsBlankTargetField=true + json path + targetFieldId for ALL Form fields that exist.",
                            "4) Peer Composition on the destination TX: optional Formula → Call API 59 → Save 49 as INTERNAL children (not separate Workflow externals). Set BatchLoopKeyMapToTransFieldId ONCE on this Composition when KEY is not the root PK.",
                            "5) Workflow shell: Iteration Composition + workflow_config_one_task optionsJson.iteration={enabled:true, sourceType:'dataset', dataSetId, keyFieldName} (or search); attach_external the ONE peer Composition; peer KEY map via batchLoopKeyMapToFieldId on that peer commandId.",
                            "6) New tasks default IsLogCommandStartEnd=true and IsLogErrorDetails=true."
                        )
                    };
                    head["pathB"] = new JObject
                    {
                        ["id"] = "api-table-import-setting",
                        ["name"] = "Path B — ApiTableImportSetting (Type 71) — pure IMPORT",
                        ["engine"] = "ApiTableImportSetting (MappingInternalCode=ApiTableImportSetting) + Workflow task Import Rest setting (71). Live API → staging tables via SchemaDataSetMapping. TX/Form optional and view-only.",
                        ["whatItIs"] = "Dedicated import pipeline: design tables from API response nodes, map JSON→columns, Test Import, then loop Type 71 with query/path params (Iteration KEY = field id -1).",
                        ["examples"] = new JArray(
                            "Bulk load PLM material headers into PLM___* staging tables for analytics or later sync.",
                            "Nightly dump of an external catalog API into APP staging with full nested collections."
                        ),
                        ["preferWhen"] = new JArray(
                            "Goal is IMPORT into tables shaped like the API (full or near-full response), not Form business logic.",
                            "Want Import Setting editor Test Import before Workflow.",
                            "Nested JSON → multiple tables; avoid hand-building DT field maps for every property.",
                            "Transaction/Form is only needed later to browse imported rows."
                        ),
                        ["configure"] = new JArray(
                            "1) Confirm Provider API Operation with sample JSON.",
                            "2) import_cfg_create_from_api → Import Setting + staging tables; import_cfg_test_import with one param.",
                            "3) Optional create_transaction_from_table + Form/Search for viewing only.",
                            "4) Workflow: Iteration + Composition + add_task 71 with restApiDbImportSettingId; QueryParamMappingList value -1 = current Iteration KEY (or a Level-1 field id).",
                            "5) workflow_validate; request_workflow_reload."
                        )
                    };
                    head["recommend"] = new JObject
                    {
                        ["defaultImportBulkStaging"] = "pathB",
                        ["defaultEnrichExistingForms"] = "pathA",
                        ["ambiguous"] = "ask_user with both options and one-line pros; do not start building tasks until chosen."
                    };
                    head["pathC"] = new JObject
                    {
                        ["id"] = "json-file-import-setting",
                        ["name"] = "Path C — JSON file Import Setting (Type 66 / 76)",
                        ["engine"] = "JsonFileTableImportSetting + Workflow Type 66 (single file) or 76 (multi JSON from folder). SchemaDataSetMapping → staging tables. Configure via Import Setting Agent (import_cfg_*).",
                        ["whatItIs"] = "Import JSON files from disk/URL/FTP/folder into staging tables shaped by an Import Setting.",
                        ["preferWhen"] = new JArray(
                            "Source is files/folders of JSON, not a live Provider API call per row.",
                            "Already have or will create a JsonFileTableImportSetting (import_cfg_create_from_json_file)."
                        ),
                        ["configure"] = new JArray(
                            "1) import_cfg_pick_json_sample → create_from_json_file(fileId) → propose_mapping → ensure_tables → test_import. Never invent sampleJson.",
                            "2) Workflow add_task 66/76 (jsonImportSettingId optional until Import Setting returns); bind setting id + filePath via workflow_config_one_task.",
                            "3) workflow_validate; request_workflow_reload."
                        )
                    };
                    head["shared"] = new JArray(
                        "Path A/B need a configured Provider API Operation; Path C needs a JsonFileTableImportSetting.",
                        "Path A/B can use Workflow shell Iteration over a KEY list (DataSet/Search).",
                        "Do not fake Iteration with Type 42 VALUES.",
                        "Do not tell users Type 71 only replays sample JSON — it calls the live API.",
                        "Use Import Setting Agent (app-import-configurator) for Setting create/mapping; Workflow only binds setting ids."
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
            "Import Rest setting (71) runs LIVE ApiTableImportSetting (FromAPIToDatabase). Bind ActionAttribute.RestApiDbImportSettingId; map query/path via QueryParamMappingList/PathParamMappingList (field id, or -1 = current Iteration KEY). Do not claim it only replays sample JSON.",
            "API path choice: Path A = Call API (59) on any Transaction Form (enrich/FX/tax/import-shaped Save). Path B = ApiTableImportSetting + Type 71 (pure staging IMPORT). Read section=importPaths; ask_user when ambiguous.",
            "NEVER end with FinalResponse text like 'please confirm below' / 'confirm to continue' without calling ask_user in the SAME turn — the UI only shows option buttons when ask_user runs. After Path A/B is chosen, prefer calling the next tools immediately; if you must pause, ask_user(mode=single_choice, optionsJson [{id,display}]).",
            "Path A design (agent should build this shape): Workflow Iteration Composition (IsBatchCommand + DataSet/Search KEY) → attach_external ONE peer Composition (Call API 59 + Save 49 as its children). Set BatchLoopKeyMapToTransFieldId once on the peer Composition. Leaf-only attach_external can run but is a weaker design — prefer the Composition wrapper when creating. Never leave a named Iteration Loop unchecked/without KEY source.",
            "Iteration config convenience: workflow_config_one_task optionsJson.iteration={enabled:true, sourceType:'dataset', dataSetId, keyFieldName} (or search/childUnit). Peer KEY: batchLoopKeyMapToFieldId on the attach_external peer commandId. Prefer these over raw IsBatchCommand / BatchCommand* actionAttribute fields.",
            "Reusing an existing Iteration task is incomplete while its DataSet is an empty stub (no Data Source/SQL). workflow_validate reports BATCH_DATASET_UNUSABLE; workflow_get_one_task_config returns iterationWarnings. Fix with upsert_dataset + get_dataset_columns, then rebind iteration — do not claim done after attach_task alone.",
            "Path A peer Form must be the business destination (e.g. Material Product via propose_schema FULL response / create_hierarchy_from_tables / existing business TX). " +
            "FORBIDDEN: EntityInfo_* List/Edit from create_transaction_from_table + create_list_edit_form — attach_external, upsert_data_transfer, and Call API/Composition commands on those scaffolds hard-fail (PEER_DM_ENTITYINFO_STUB). Browse/nav only.",
            "Call API Data Transfer (type 4): query/path request rows need Name='Query Parameter - {name}' (runtime prefix) + sourceFieldId; After Publish must cover ALL non-PK Level-1 Form fields. upsert_data_transfer hard-fails CALL_API_RESPONSE_MAPPING_INCOMPLETE on partial maps.",
            "New Workflow/Form commands default both logging flags: IsLogCommandStartEnd=true and IsLogErrorDetails=true.",
            "Composition order is ChildActionList.Sort, not ActionFlowOrder.",
            "Edges with empty CommandDisplay are skipped by the executor.",
            "A Command defined in the workflow but not referenced by any reachable Composition never runs (orphan); do not describe it as a child of the root.",
            "Configuration writes are ONLY workflow_plan_configuration then workflow_apply_configuration_plan. The plan is immutable and bound to planRef, planHash, the user and the Workflow revision; the platform asks the user once at apply time. Never pass or claim a confirmed flag, and never say a change was made before workflow_apply_configuration_plan returned applied=true.",
            "A plan can create tasks of types 200, 42, 49, 50, 205, 44, 45, 43, 59, 71, 66 and 76. Composition (200) and Execute SQL (42) get SQL from the plan; 43/59 need an EXISTING dataTransferSettingId; 71 needs restApiDbImportSettingId (ApiTableImportSetting); 66/76 may omit jsonImportSettingId at add_task (bind later after Import Setting creates from a real sample) and optional filePath. Other defaults are finished with workflow_config_one_task. Parameters: add_param / set_param / remove_param as before. workflow_save_as copies a saved Workflow. create_workflow as first plan op creates a new Workflow under one confirmation.",
            "attach_external {transaction, task} runs a command of ANOTHER Transaction (the command must exist there); it runs in a new-record context with an empty record key. detach_external only removes the edge. reorder is not supported on a parent that has external edges.",
            "remove_task permanently deletes the command. Plans refuse it while another Workflow runs the command through an external Transaction edge (workflow_get_where_used_by_other_workflows shows them) or when that check cannot run; Scheduler tasks and menus are not checked. Prefer detach unless the user asked to delete.",
            "Iteration dual path: (1) PREFERRED shell — IsBatchCommand on Workflow Composition; DataSet/Search yields KEYs; each tick keeps Workflow form context and passes KEY as TransactionRId to External children (BatchCommandIterationRecordKey). Style/Product commands must NOT query the whole KEY list. (2) LEGACY peer-DM — IsBatchCommand on Style/Product Composition still reloads that DM by KEY then runs internal children (unchanged).",
            "Do not tell users that Iteration must live on the peer DM. Prefer Workflow shell Iteration + attach_external peer commands. Peer-DM Iteration remains valid for older configs.",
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
            ["externalTask"] = "External-Transaction edges are references (not copies). Default RID is empty. When the parent Composition is in Workflow shell Iteration, BatchCommandIterationRecordKey (the loop KEY) is passed as the External child's TransactionRId. Optional edge ExternalTransactionRId is used only if set and no shell KEY is present.",
            ["iteration"] = "Dual path. Shell (Workflow owner): KEY list on Workflow; each tick sets BatchCommandIterationRecordKey and re-runs Composition; External children get KEY as RID. Legacy (peer-DM owner): GetMasterDetailFormData(ownerTransactionId, KEY) then internal children in that record context.",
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

