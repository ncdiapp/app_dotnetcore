using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent.WorkflowConfig
{
    /// <summary>
    /// Versioned, code-derived contract for the Workflow Automation module as seen by the App Workflow Agent.
    /// Source of truth cross-checked against:
    ///   - AppReact transactionCommandTypeTaxonomy.ts (workflowEmbedded picker)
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
        public const string ContractRevision = "wf-contract-15";

        public const int CallAiAgentActionType = 87;
        public const int PromptAiLlmActionType = 88;
        public const int TableUpsertSqlActionType = 89;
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

        /// <summary>Types offered by the workflowEmbedded editor.</summary>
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
            T(89, "Generate Table Upsert SQL From Json Array", "data",
                "Generate SQL only using physical local table metadata. ActionAttribute.TableUpsertSql contains tableNameInput and jsonArrayInput " +
                "(source: constant/value, field/fieldId, iterationKey) and resultFieldId (editable Level-1 text). " +
                "Updates supplied fields, inserts missing keys. Missing fields preserve existing values; explicit null clears. Physical PK required. Save persists output; Execute SQL runs it.",
                "ActionAttribute.TableUpsertSql"),
            T(42, "Execute SQL Statement", "data",
                "SQL text is read from the command's NotificationMessage column (NOT ActionAttribute.SqlStatement). To execute generated SQL held in a field, set NotificationMessage to [GlobalTF_ID_DbName] alone; the executor unwraps that field value as SQL. SELECT 1 and comments are not a generated-SQL binding. Scalar result can be assigned via AssignSqlResultToFiledId.",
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
            T(88, "Prompt AI LLM", "ai",
                "One tool-free request using tenant Provider/Model. ActionAttribute.LlmPrompt: promptTemplate, resultFieldId (required text field), timeoutSeconds (default 120), skills:[{dataSourceId,skillId,name?}] (optional ordered skill references). " +
                "Expands current field/LoopKey tokens once. {{Skill.DataSourceId.SkillId}} inserts skill name, description and content from Skill Management as text; Workflow captures all referenced skills before iteration and logs hashes; inserted text is not re-expanded. Assigns complete raw reply without JSON parsing; Save persists it. Errors/timeouts/empty reply preserve the field. add_task accepts llmPrompt. " +
                "Common pipeline with Call API (59) + Execute SQL (42): Call API dumps response JSON text to field A → Prompt AI LLM promptTemplate references [TF_{A}_…] (and {{Skill.x.y}}) with resultFieldId=B → Execute SQL NotificationMessage=[GlobalTF_{B}_…]. Wire B explicitly; never leave Execute SQL on an empty Description.",
                "ActionAttribute.LlmPrompt"),
            T(87, "Call Local AI Agent", "ai",
                "Runs a selected entry agent server-side; prompt tokens [LOOPKEY], {{Loop.Key}}, {{Field.ID}}, [TF_ID_Name], {{Input.Name}} are expanded from current values. " +
                "ActionAttribute.AiAgent: entryAgentSkillKey, promptTemplate, decisionInstructions, timeoutSeconds, maxSteps, maxHandoffDepth, inputFieldMappings (name?field id), resultFieldId. " +
                "Handoffs and questions are resolved automatically for this invocation; final status/result JSON is returned. Save result fields explicitly. add_task accepts aiAgent with these settings.",
                "ActionAttribute.AiAgent"),
            T(59, "Call API Operation", "api",
                "One Workflow task: calls a Provider API Operation and maps request/response through the Data Transfer setting bound on this command (DataTransferSettingId). " +
                "Creating/editing that setting (upsert_data_transfer) is configuring THIS Call API task, not a separate Workflow step and not Type 43. " +
                "Whole-response JSON -> current Workflow Description: use type-4 setting owned by this Workflow, response isBlankTargetField=true,jsonPropertyPathName='$',targetFieldId=Description; disable autoCompleteResponseMappings. Request path Name='Path Parameter - entityId' maps from the input field. " +
                "Approved shell phase may save an unbound type-59 placeholder; configure it during fill. Never replace it with Composition. Read back the binding after saving. HTTP 200 is not business success.",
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
            ("workflow_validate", "implemented", "Saved Workflow validation; expectedChildWorkflowTransactionId + expectedChildInputFieldId + expectedLoopKeyField verify loop-child intent; requireContinueOnError checks requested skip policy."),
            ("workflow_find_prompt_skills", "implemented", "Find real saved Skill IDs and prompt tokens."),
            ("workflow_verify_api_llm_sql_pipeline", "implemented", "Verify saved API JSON, Skill/field and generated SQL bindings; no execution."),
            ("workflow_get_where_used_by_other_workflows", "implemented", "Other Workflows that reference this Workflow via external edges."),
            ("workflow_plan_configuration", "implemented", "Immutable plan ops (create/add/attach/remove/params/menu/…). Writes nothing."),
            ("workflow_save_as", "implemented", "Copy a saved Workflow to a new name (platform confirm)."),
            ("workflow_get_configuration_plan", "implemented", "Plan status, preview, created ids, result."),
            ("workflow_apply_configuration_plan", "implemented", "Apply plan after platform confirm; hash/revision checked."),
            ("request_workflow_reload", "implemented", "Reload open Workflow editor after apply."),
            ("workflow_get_one_task_config", "implemented", "Full saved settings of one command."),
            ("workflow_config_one_task", "implemented", "Configure one command details (iteration convenience). Confirm before write."),
            ("workflow_list_runs", "implemented", "Recent batch logs (batch#, status, times)."),
            ("workflow_get_run", "implemented", "One batch log by number or latest."),
            ("workflow_open", "implemented", "Open editor/monitor/logs host window. Does not start a run."),
            ("workflow_pick_live_import_source", "implemented", "App File MGT picker for Import FilePath."),
            ("workflow_publish_to_main_menu", "implemented", "Publish Form+Search under Workflow Automation menu."),
            ("workflow_get_scheduler", "implemented", "Jobs/job/preview/runs for AppWorkflowScheduleJob. Read-only."),
            ("workflow_setup_scheduler", "implemented", "Create/update schedule (type, start, TZ, activateNow). Preview→confirm. Not Run Now."),
            ("workflow_set_scheduler_status", "implemented", "Auto-run On/Off (Active/Paused). Preview→confirm."),
            ("workflow_run_scheduler_now", "implemented", "On-demand Run Now; returns RunId. Preview→confirm."),
            ("workflow_preview_run", "planned", "Sample run without creating one."),
            ("workflow_start_run", "planned", "Generic start; use workflow_run_scheduler_now for jobs."),
            ("workflow_list_run_work_items", "planned", "Work items inside one run."),
            ("workflow_change_run", "planned", "cancel/resume/retry_failed_items/resolve_unknown."),
            ("import_cfg_list_api_table_settings", "implemented", "List ApiTableImportSetting rows (Path B)."),
            ("import_cfg_get_api_table_setting", "implemented", "Get one ApiTableImportSetting."),
            ("import_cfg_create_from_api", "implemented", "Create ApiTableImportSetting from API sample (confirm)."),
            ("import_cfg_ensure_tables", "implemented", "Create/alter staging tables (confirm)."),
            ("import_cfg_test_import", "implemented", "Live-test Import Setting (confirm)."),
            ("integration_*", "planned", "Broader pipelines beyond ApiTableImport."),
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
                    head["decisionGate"] = "If platform Agent Plan Steps UI was already Approved for list→loop→detail / live import: do NOT ask_user Style 1 vs 2 or Path A/B again — continue tools (capture_sample → create_from_api → plan/apply). Only when Steps were NOT shown: ask_user which STYLE in plain language first (business forms vs bulk table import). Never invent API response JSON — api_cfg_capture_sample required.";
                    head["pathA"] = new JObject
                    {
                        ["id"] = "form-callapi-save",
                        ["name"] = "Path A — Call API on a Transaction Form (then optional Save)",
                        ["engine"] = "Peer TX: Call API 59 + DT type 4 (response IsBlankTargetField) + usually Save 49; Workflow Iteration + attach_external.",
                        ["whatItIs"] = "Form/DM is the working surface: request params from Form fields; response maps back; Save when durable.",
                        ["notOnlyImport"] = "Not only staging dump — also enrich/price/validate existing Forms (FX, tax, PLM getMaterial→Save).",
                        ["examples"] = new JArray(
                            "Order Form FX refresh via Iteration KEY → Call rate API → Save.",
                            "Style/Product: Call getMaterial with Form ReferenceId → map → Save.",
                            "Quote tax/shipping from Form address fields."
                        ),
                        ["preferWhen"] = new JArray(
                            "Existing business Form; need formulas/UI/Save; curated field subset; enrich APP records."
                        ),
                        ["configure"] = new JArray(
                            "1) Provider API (api_cfg_*).",
                            "2) Destination Form/fields (reuse or propose_schema FULL response).",
                            "3) upsert_data_transfer type 4: request Name='Query Parameter - {param}' + sourceFieldId; response IsBlankTargetField=true.",
                            "4) Peer Composition: Formula? → 59 → 49; BatchLoopKeyMapToTransFieldId once if KEY≠root PK.",
                            "5) Workflow Iteration + attach_external peer Composition; optionsJson.iteration={enabled:true,...}.",
                            "6) Default logging flags on new tasks."
                        )
                    };
                    head["pathB"] = new JObject
                    {
                        ["id"] = "api-table-import-setting",
                        ["name"] = "Path B — ApiTableImportSetting (Type 71) — pure IMPORT",
                        ["engine"] = "ApiTableImportSetting + Type 71 live API→staging. TX/Form optional/view-only. Param map field id or -1=Iteration KEY.",
                        ["whatItIs"] = "Staging import shaped like API JSON; Test Import before Workflow.",
                        ["examples"] = new JArray(
                            "Bulk PLM___* staging dump.",
                            "List IDs then loop GetDetail — see listThenLoopDetail (never lone GetDetail + unmapped referenceid)."
                        ),
                        ["preferWhen"] = new JArray(
                            "Bulk staging like API JSON; Test Import first; nested JSON→many tables; Form only to browse later."
                        ),
                        ["configure"] = new JArray(
                            "1) Provider + API sample(s).",
                            "2) import_cfg_create_from_api → ensure_tables → test_import (each API if list+detail).",
                            "3) If list+detail: ask_user ONE PATH B BUILD PLAN (listThenLoopDetail) before plan.",
                            "4) Else: Iteration + add_task 71 + restApiDbImportSettingId; queryParamMappingsJson e.g. {\"referenceid\":-1}.",
                            "5) workflow_validate (no REST_API_PARAM_UNMAPPED / REST_IMPORT_*); reload."
                        )
                    };
                    head["listThenLoopDetail"] = new JObject
                    {
                        ["id"] = "list-then-loop-detail",
                        ["when"] = "List/all-IDs API + get-one-by-id API (e.g. Material_GetAllR + getMaterial?referenceid=).",
                        ["forbidden"] = "Lone Type71 GetDetail; Iteration off; param (Not mapped); abandon list Import after sync error.",
                        ["steps"] = new JArray(
                            "Both APIs + Import Settings (fix list sync; do not drop it)",
                            "ask_user ONE PATH B BUILD PLAN (Approve/Revise)",
                            "Type71 list → Iteration KEY → Type71 detail {\"param\":-1}",
                            "Optional Form/Search after import validates"
                        )
                    };
                    head["recommend"] = new JObject
                    {
                        ["defaultImportBulkStaging"] = "pathB",
                        ["defaultEnrichExistingForms"] = "pathA",
                        ["ambiguous"] = "ask_user with plain Displays: 'Bulk import into database tables' vs 'Save through business forms'; do not title the card 'Path B' alone."
                    };
                    head["pathC"] = new JObject
                    {
                        ["id"] = "json-file-import-setting",
                        ["name"] = "Path C — JSON file Import Setting (Type 66 / 76)",
                        ["engine"] = "JsonFileTableImportSetting + Type 66/76. import_cfg_* then Workflow bind.",
                        ["whatItIs"] = "Import JSON files/folders into staging tables.",
                        ["preferWhen"] = new JArray(
                            "Source is files/folders of JSON, not live per-row API."
                        ),
                        ["configure"] = new JArray(
                            "1) pick_json_sample → create_from_json_file(fileId) → mapping → ensure_tables → test_import.",
                            "2) add_task 66/76; bind setting + filePath via workflow_config_one_task.",
                            "3) workflow_validate; reload."
                        )
                    };
                    head["shared"] = new JArray(
                        "Path A/B need Provider API; Path C needs JsonFileTableImportSetting.",
                        "Never fake Iteration with Type 42 VALUES; Type 71 is live API.",
                        "List+detail: follow listThenLoopDetail — style choice alone is NOT the full plan.",
                        "Staging tables: per-API TablePrefix/wrap from ActionCode — never shared PLM___RootObject for every array API.",
                        "User-facing plans: business sentences; no Type 71 / Setting # dumps as the main text."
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
            "Execute SQL (42) reads NotificationMessage, not ActionAttribute.SqlStatement. Generated SQL: use [GlobalTF_ID_DbName] alone; a comment or SELECT 1 is not a field binding.",
            "Call API (59) uses one type-4 Data Transfer setting for request/response mapping. Type 43 runs a setting separately; do not add it after 59 for the same call. Read bindings back.",
            "Import Rest (71) = LIVE ApiTableImportSetting; bind RestApiDbImportSettingId and query/path fields (-1=Iteration KEY). List-then-loop-detail requires Type71 list -> Iteration KEY -> Type71 detail, mapped parameters and an enabled loop. Fix list Import sync errors before continuing.",
            "API paths: A=Call API 59 on Form; B=ApiTableImport+71; C=JSON 66/76. Read importPaths; ask_user if ambiguous. Parameterized/list+detail Path B needs ONE PATH B BUILD PLAN before tools.",
            "Never FinalResponse 'please confirm below' without ask_user in that turn. Pause using ask_user(single_choice); otherwise call the next tool.",
            "Path A loop: Workflow Iteration Composition with DataSet/Search KEY -> attach_external business peer Composition containing Call API 59 + Save 49. Map KEY via batchLoopKeyMapToFieldId on that peer; prefer one wrapper over leaf-only attachments.",
            "Iteration: workflow_config_one_task optionsJson.iteration={enabled:true,sourceType:'dataset',dataSetId,keyFieldName}; also supports search/childUnit. Read section=iteration for shell/peer runtime rules.",
            "A command on a Data Model for table X belongs to that peer Transaction. Resolve via get_existing_transactions; if absent, hand off app-builder to create_hierarchy_from_tables with the real PK. upsert_command on the peer, then attach_external under the Workflow loop. Never use {{Column}} as SQL.",
            "User-supplied Iteration SQL: upsert_dataset CREATE with exactly that query, get_dataset_columns, bind the NEW id. Do not reuse a similar DataSet or invent API/import work for a table loop.",
            "An empty DataSet stub is incomplete: workflow_validate reports BATCH_DATASET_UNUSABLE and task details expose iterationWarnings. Configure SQL/source, read columns and rebind; attach_task alone is insufficient.",
            "Path A business peer must not be EntityInfo_* scaffolds from create_transaction_from_table/create_list_edit_form. attach_external, upsert_data_transfer and peer command writes reject PEER_DM_ENTITYINFO_STUB; create a business Data Model instead.",
            "Type-4 request maps need Name='Path Parameter - name' or 'Query Parameter - name' plus sourceFieldId. Whole JSON response: isBlankTargetField=true,jsonPropertyPathName='$',targetFieldId=text field,autoCompleteResponseMappings=false. Field-by-field response still needs Level-1 coverage.",
            "API JSON -> LLM -> SQL: find the saved skill using workflow_find_prompt_skills, insert its actual {{Skill.source.id}} and the input {{Field.ID}} into the prompt, store SQL via resultFieldId, execute that field token. Verify with workflow_verify_api_llm_sql_pipeline. Skill/field names in prose do not bind values.",
            "Approved scaffold supports unconfigured REAL 59/88/42 tasks; omit mapping/LLM/SQL settings until fill. Never substitute empty Composition or SELECT 1. Validation errors remain until configured; saved skeleton is not completion.",
            "New commands default IsLogCommandStartEnd=true and IsLogErrorDetails=true. Composition order is ChildActionList.Sort, not ActionFlowOrder; empty CommandDisplay edges never run. Unreachable definitions are orphan commands, not root children.",
            "Structure writes use workflow_plan_configuration -> workflow_apply_configuration_plan; task details use workflow_config_one_task after reading workflow_get_one_task_config. Plans bind planRef/hash/user/revision; platform confirms once. Do not claim applied until applied=true.",
            "Plans create 200,42,49,50,205,44,45,43,59,71,66,76,87,88,89. Type89 requires tableUpsertSql and only generates SQL. Type87 needs aiAgent; 88 needs llmPrompt. Outside scaffold, 43/59 require a verified existing binding. Imports may defer settings until fill; see section=type.",
            "Removing a task is blocked while other Workflows reference it; use workflow_get_where_used_by_other_workflows. Detach removes only an edge. publish_to_menu publishes within the existing Application; it cannot move the Workflow.",
            "Iteration -> child Workflow: create an independent Iteration Loop Composition (200) under the Workflow root; attach_external the child root under that loop, not directly under the Workflow root. Keep Iteration off on the Workflow root. Resolve real child root/input IDs with read-only hierarchy; map KEY to the non-PK input field (not record RID). Missing child is a blocker; empty Composition is not a call. Keep child API/LLM/SQL stop-on-error, set the loop's child-call continueOnError only if requested; enable logs for per-key Iteration Result outcomes. Verify expected child/input/key via workflow_validate.",
            "Distinguish saved configuration from execution. Use workflow_list_runs/get_run for actual history; never invent successful HTTP, LLM or SQL execution from a valid task tree."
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

