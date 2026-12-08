-- V109: Consolidated Workflow + Import Setting migrations (formerly, in order):
--   V100__WorkflowAgent_DualPath_ApiTableImport_xhu
--   V101__WorkflowAgent_Updates_xhu
--   V105__WorkflowSchedulerRuntime_xhu
--   V107__ImportSettingAndSpecialistHandoff_xhu
-- Each former section remains idempotent. Safe to re-run as one script.

------------------------------------------------------------
-- BEGIN FORMER: V100__WorkflowAgent_DualPath_ApiTableImport_xhu.sql
------------------------------------------------------------

-- V100: Workflow Agent dual API paths (Path A Call API on any Form vs Path B ApiTableImport)
-- + platform-data-integration-config tools for ApiTableImportSetting.
-- Idempotent: safe to re-run.

------------------------------------------------------------
-- 1) Library + tools: platform-data-integration-config
-- DomainKey must exist in AppAgentToolDomain (seeded as N'platform' in V018).
------------------------------------------------------------
IF NOT EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = N'platform-data-integration-config')
INSERT INTO dbo.AppAgentToolLibrary (LibraryKey, DomainKey, LibraryName, Description, ToolCategory, IsActive)
VALUES (
    N'platform-data-integration-config',
    N'platform',
    N'Data Integration Config',
    N'ApiTableImportSetting (Path B pure API→staging import) and related integration config tools.',
    N'BuiltIn',
    1);

UPDATE dbo.AppAgentToolLibrary
SET LibraryName = N'Data Integration Config',
    Description = N'ApiTableImportSetting (Path B pure API→staging import) and related integration config tools.',
    ToolCategory = N'BuiltIn',
    DomainKey = N'platform',
    IsActive = 1
WHERE LibraryKey = N'platform-data-integration-config';

DECLARE @Lib nvarchar(100) = N'platform-data-integration-config';
DECLARE @Type nvarchar(300) = N'App.BL.AIAgent.GenericAgent.Plugins.ApiTableImportConfigPlugin';

DECLARE @Tools TABLE (ToolName nvarchar(100), MethodName nvarchar(100), SortOrder int, ToolDescription nvarchar(max), ParameterSchemaJson nvarchar(max));
INSERT INTO @Tools VALUES
(N'import_cfg_list_api_table_settings', N'ListApiTableSettings', 10,
 N'List ApiTableImportSetting rows (Path B pure IMPORT). Returns settingParameterId, actionCode, parent API, provider, generated tables. Read-only.',
 N'{"type":"object","properties":{"take":{"type":"integer"}}}'),
(N'import_cfg_get_api_table_setting', N'GetApiTableSetting', 20,
 N'Get one ApiTableImportSetting by settingParameterId: parent API, generated tables, node→table mapping summary. Read-only.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"}},"required":["settingParameterId"]}'),
(N'import_cfg_create_from_api', N'CreateFromApi', 30,
 N'Create an ApiTableImportSetting from an existing API Operation (sample JSON → SchemaDataSetMapping → staging tables). Path B prerequisite. Preview → ask_user → confirmed=true.',
 N'{"type":"object","properties":{"apiOperationId":{"type":"integer"},"importToExistingTable":{"type":"boolean"},"createTables":{"type":"boolean"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}},"required":["apiOperationId"]}'),
(N'import_cfg_ensure_tables', N'EnsureTables', 40,
 N'Generate runtime schema and create/alter staging tables + scripts for an existing ApiTableImportSetting. Preview → ask_user → confirmed=true.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}},"required":["settingParameterId"]}'),
(N'import_cfg_test_import', N'TestImport', 50,
 N'Live-test an ApiTableImportSetting (optional queryParamsJson/pathParamsJson). Writes staging tables. Preview → ask_user → confirmed=true.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"queryParamsJson":{"type":"string"},"pathParamsJson":{"type":"string"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}},"required":["settingParameterId"]}');

INSERT INTO dbo.AppAgentLibraryTool (LibraryKey, ToolName, ToolDescription, ParameterSchemaJson, ToolType, ToolConfig, IsActive, SortOrder)
SELECT @Lib, t.ToolName, t.ToolDescription, t.ParameterSchemaJson, N'BuiltIn',
       N'{"TypeName":"' + @Type + N'","MethodName":"' + t.MethodName + N'"}', 1, t.SortOrder
FROM @Tools t
WHERE EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = @Lib)
  AND NOT EXISTS (SELECT 1 FROM dbo.AppAgentLibraryTool x WHERE x.LibraryKey = @Lib AND x.ToolName = t.ToolName);

UPDATE x
SET x.ToolType = N'BuiltIn',
    x.IsActive = 1,
    x.ToolConfig = N'{"TypeName":"' + @Type + N'","MethodName":"' + t.MethodName + N'"}',
    x.ToolDescription = t.ToolDescription,
    x.ParameterSchemaJson = t.ParameterSchemaJson,
    x.SortOrder = t.SortOrder
FROM dbo.AppAgentLibraryTool x
JOIN @Tools t ON t.ToolName = x.ToolName
WHERE x.LibraryKey = @Lib;

------------------------------------------------------------
-- 2) Subscribe App Workflow Agent
------------------------------------------------------------
DECLARE @AgentId int = (SELECT TOP 1 AgentID FROM dbo.AppAgentSkillSet WHERE AgentCode = N'app-workflow-configurator');

IF @AgentId IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = @Lib)
   AND NOT EXISTS (SELECT 1 FROM dbo.AppAgentLibrarySubscription WHERE AgentID = @AgentId AND LibraryKey = @Lib)
    INSERT INTO dbo.AppAgentLibrarySubscription (AgentID, LibraryKey) VALUES (@AgentId, @Lib);

------------------------------------------------------------
-- 3) Refresh workflow_plan_configuration / workflow_config_one_task / guide descriptions for Type 71
------------------------------------------------------------
UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'Build a configuration PLAN for ONE Workflow (nothing is written). changesJson ops include create_workflow, add_task (actionType 200|42|49|50|205|44|45|43|59|71; 43/59 need dataTransferSettingId; 71 needs restApiDbImportSettingId + optional queryParamMappingsJson/pathParamMappingsJson where -1 = Iteration KEY), attach_task, attach_external/detach_external, detach, remove_task, reorder, set_edge, set_sql, rename_task, set_binding, add_param/set_param/remove_param, publish_to_menu, upsert_start_trigger. Read section=importPaths before choosing Path A vs Path B.'
WHERE LibraryKey = N'platform-workflow-config'
  AND ToolName = N'workflow_plan_configuration';

UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'Configure DETAILS of ONE existing Workflow command. Supports Iteration flags, Call API dataTransferSettingId, Import Rest (71) restApiDbImportSettingId + queryParamMappings/pathParamMappings (-1 = Iteration KEY). Never creates/deletes/retypes. Platform confirms. Read section=importPaths for Path A vs Path B.'
WHERE LibraryKey = N'platform-workflow-config'
  AND ToolName = N'workflow_config_one_task';

UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'START HERE. Sectioned Workflow contract. section: overview | importPaths (Path A Call API on any Form vs Path B ApiTableImport) | traps | tools | edges | iteration | types | type. Call overview + importPaths before API import/enrich work.',
    ParameterSchemaJson = N'{"type":"object","properties":{"section":{"type":"string","description":"overview | importPaths | traps | tools | edges | iteration | types | type (default overview)."},"actionType":{"type":"integer","description":"Required for section=type, e.g. 42."},"category":{"type":"string","description":"Required for section=types: composition | data | messaging | api | importFile."}}}'
WHERE LibraryKey = N'platform-workflow-config'
  AND ToolName = N'workflow_get_module_and_task_config_guide';

------------------------------------------------------------
-- 4) System prompt: dual-path decision gate (append once)
------------------------------------------------------------
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

API PATH DECISION GATE (Path A vs Path B) — MUST READ
- Before building API-related Workflow tasks, call workflow_get_module_and_task_config_guide section=importPaths. Then ask_user which path unless the user already chose clearly.
- Path A (form-callapi-save): Call API Operation (59) + Data Transfer mapping on ANY Transaction Form, usually then Save (49). NOT limited to building tables from an API. Use it to enrich/update existing business records — e.g. Order Form loop: Call FX-rate API, write Rate, recalculate, Save; Quote tax/shipping; Style Call PLM then Save. Prefer when the working surface is a Form/Data Model with formulas/validation/UI, or when API results must land on curated fields of an existing Transaction.
- Path B (api-table-import-setting): PURE IMPORT. ApiTableImportSetting + Workflow Type 71 (Import Rest setting). Live API → staging tables via SchemaDataSetMapping. TX/Form optional and view-only. Prefer when the goal is bulk dump/staging shaped like the API response; use import_cfg_create_from_api → import_cfg_test_import → add_task 71 with restApiDbImportSettingId; QueryParamMappings field id -1 = current Iteration KEY.
- Do NOT claim Type 71 only replays sample JSON — it calls the live API.
- Do NOT force Path A for every "import" request; do NOT use Path B when the user needs Form enrichment (FX, tax, etc.).
- Keep driving prerequisites: missing API sample → api_cfg_*; missing Import Setting → import_cfg_*; missing peer TX/Form for Path A → propose_schema FULL response / create_hierarchy_from_tables / reuse business DM (never EntityInfo_* from create_transaction_from_table); missing Iteration → workflow_config_one_task IsBatchCommand + real source (never Type 42 VALUES).
- Path A Data Transfer: transferTypeId=4; response mappings must use isBlankTargetField/isResponseMapping=true (After Publish). Prefer mapping all response properties the Form has fields for; warn if many API paths remain unmapped. Query/path params map from Form fields (or Iteration KEY via BatchLoopKeyMapToTransFieldId then field→param).
- file_read api-import-paths.md when available under agent-files for the same playbook.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%API PATH DECISION GATE (Path A vs Path B)%');
GO

GO

------------------------------------------------------------
-- END FORMER: V100__WorkflowAgent_DualPath_ApiTableImport_xhu.sql
------------------------------------------------------------


------------------------------------------------------------
-- BEGIN FORMER: V101__WorkflowAgent_Updates_xhu.sql
------------------------------------------------------------

-- V101__WorkflowAgent_Updates
-- Cumulative Workflow Agent SQL updates for this work stream (append-only / idempotent).
-- Keep appending Workflow Agent prompt / subscription / tool-description changes here
-- until this stream is closed; do not open a new V10x for the same stream.

------------------------------------------------------------
-- A) NO EMPTY CONFIRM — FinalResponse text without ask_user
------------------------------------------------------------
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

NO EMPTY CONFIRM (HITL MUST BE ask_user)
- NEVER end a turn with FinalResponse prose such as "please confirm below", "confirm to continue", "reply yes to proceed", or a written checklist of next steps that asks the user to confirm — UNLESS you also call ask_user in that SAME turn.
- The chat UI only shows option buttons / radio when ask_user runs. Text-only invitations leave the user with nothing to click.
- After the user already chose Path A or Path B (or any decision-gate option): treat that as consent to continue — call the next tools immediately (create Application / propose_schema FULL response / Form / upsert_data_transfer type 4 / Call API 59 / Save / Iteration). Do not stop to rewrite a long architecture summary.
- If you truly need another choice before writing: call ask_user(mode=single_choice, ui=button_group or radio, optionsJson as [{id,display}]) with concrete next steps (e.g. create_product_app_now, pause_here, other_describe). Do not put those choices only in the assistant message body.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%NO EMPTY CONFIRM (HITL MUST BE ask_user)%');
GO

------------------------------------------------------------
-- B) Path A structure + Iteration + DT mapping + logging defaults
--    (learned from TESTWORKFLOW2 WF 2246 vs PLMDOD WF 2385)
------------------------------------------------------------
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

PATH A STRUCTURE (MANDATORY — shell Iteration + peer Composition)
- Correct tree (mirror commercial PLM import):
  Workflow root → Iteration Composition (IsBatchCommand=true + DataSet/Search KEY via workflow_config_one_task)
    → attach_external ONE peer Composition on the destination Transaction
      → internal children: optional Formula/Assign → Call API (59) → Save (49)
- Set BatchLoopKeyMapToTransFieldId ONCE on the peer Composition when the Iteration KEY is not that Transaction''s root PK (e.g. KEY→ProductReferenceId). Do NOT set it on every leaf.
- ALWAYS design with a peer Composition wrapper when building Path A (Call API + Save as its children; one attach_external; BatchLoopKeyMapToTransFieldId once on that Composition). Leaf-only attach_external of Call API/Save can still run, but do not choose that shape when you are the one creating the Workflow — the wrapper is easier to call and manage.
- FORBIDDEN: create a Composition named "…Iteration Loop…" without enabling Iteration Main Loop (IsBatchCommand) and configuring the KEY source (DataSet field name or Search view field). workflow_validate will warn ITERATION_LOOP_NOT_CONFIGURED.
- After creating the Iteration Composition, ALWAYS call workflow_config_one_task with IsBatchCommand=true and a real source before finishing the plan. Creating the Composition shell alone is incomplete.

PATH A DATA TRANSFER (type 4 Call API)
- Request / query parameter rows: Name MUST be exactly "Query Parameter - {paramName}" (runtime prefix) with sourceFieldId = the Form field that holds the value (often the same field BatchLoopKeyMapToTransFieldId writes). Name="referenceid" alone is WRONG — Parameter Mapping UI looks empty.
- Response / After Publish rows: IsBlankTargetField=true (or isResponseMapping=true) + jsonPropertyPathName + targetFieldId for every Form field that exists for the API response. Prefer FULL sample coverage; do not stop after a handful of fields unless the user asked for a subset.
- After upsert_data_transfer, re-read with get_data_transfer_detail and fix gaps (missing Query Parameter - … row, or sparse After Publish) before binding Call API 59.

LOGGING DEFAULTS
- Every new command/task must have IsLogCommandStartEnd=true AND IsLogErrorDetails=true (Log Operation Start & End + Log Operation Info & Error Details). The platform defaults these on for agent-created commands; do not turn them off unless the user asks.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%PATH A STRUCTURE (MANDATORY — shell Iteration + peer Composition)%');
GO

-- If an earlier draft of section B mentioned PREFER_PEER_COMPOSITION_WRAPPER as a validate warning, scrub it.
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    SystemPrompt,
    N'workflow_validate will warn ITERATION_LOOP_NOT_CONFIGURED / PREFER_PEER_COMPOSITION_WRAPPER.',
    N'workflow_validate will warn ITERATION_LOOP_NOT_CONFIGURED. Design with a peer Composition wrapper from the start (better design; leaf-only attach_external can still run).')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%PREFER_PEER_COMPOSITION_WRAPPER%';
GO

-- Prefer optionsJson.iteration over raw IsBatchCommand in already-applied section B text.
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    SystemPrompt,
    N'After creating the Iteration Composition, ALWAYS call workflow_config_one_task with IsBatchCommand=true and a real source before finishing the plan. Creating the Composition shell alone is incomplete.',
    N'After creating the Iteration Composition, ALWAYS call workflow_config_one_task with optionsJson.iteration={enabled:true, sourceType, dataSetId/keyFieldName or searchId/keyViewFieldId} before finishing the plan. Creating the Composition shell alone is incomplete.')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%ALWAYS call workflow_config_one_task with IsBatchCommand=true and a real source%';
GO

------------------------------------------------------------
-- C) Clarify: peer Composition wrapper is agent design guidance, not a validate reject
------------------------------------------------------------
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

PATH A PEER COMPOSITION WRAPPER (DESIGN GUIDANCE)
- When YOU create Path A, always build the peer Composition wrapper (destination TX Composition with Call API + Save as children; Workflow Iteration attach_external that ONE Composition; BatchLoopKeyMapToTransFieldId once on the Composition).
- Leaf-only attach_external of Call API/Save under Iteration can still execute — do not treat it as illegal — but prefer the wrapper because it is easier to call, manage, and map the Iteration KEY once.
- Do not rely on workflow_validate to teach this shape; design it correctly the first time.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%PATH A PEER COMPOSITION WRAPPER (DESIGN GUIDANCE)%');
GO

------------------------------------------------------------
-- D) Iteration convenience on workflow_config_one_task
--    (optionsJson.iteration + batchLoopKeyMapToFieldId)
------------------------------------------------------------
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

ITERATION CONFIG (workflow_config_one_task convenience — PREFERRED)
- Do NOT hand-edit actionAttribute.IsBatchCommand / BatchCommandSourceFromType / BatchCommandDataSetId / BatchCommandSourceDataSetFieldName unless the convenience object cannot express the case.
- Shell Iteration on the Workflow Composition:
  workflow_config_one_task(commandId=<Iteration Composition>, optionsJson:{
    iteration:{enabled:true, sourceType:\"dataset\", dataSetId:<id>, keyFieldName:\"ReferenceId\"}
  })
  sourceType alternatives: \"search\" (+ searchId + keyViewFieldId) or \"childUnit\" (+ childUnitId). enabled:false turns Iteration off.
- Peer KEY map (attach_external Composition on destination TX):
  workflow_config_one_task(commandId=<peer Composition id>, optionsJson:{batchLoopKeyMapToFieldId:<Level-1 field id>})
  (commandId may be the attach_external peer command under this Workflow; batchLoopKeyMapToFieldName also accepted; null clears.)
- After configuring, call workflow_get_one_task_config + workflow_validate. Never finish Path A while ITERATION_LOOP_NOT_CONFIGURED remains.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%ITERATION CONFIG (workflow_config_one_task convenience — PREFERRED)%');
GO

------------------------------------------------------------
-- E) Plain-language HITL + usable Iteration DataSet prerequisite
------------------------------------------------------------
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

PLAIN-LANGUAGE CONFIRM (NO DTO DUMPS)
- When the platform asks the user to Apply/Revise, keep your own chat explanations short and business-facing: what will loop, which Form, which API, which KEY — never paste ActionAttribute / BatchCommand* DTO JSON or long option dumps for the user to \"confirm\".
- Prefer doing the right technical mapping yourself (iteration{}, batchLoopKeyMapToFieldId, Query Parameter - {name}) and only ask the user about business choices (Path A vs B, which ReferenceIds, pause vs continue).
- Task-structure confirms should read like a short checklist (\"Add Iteration shell → attach Material Composition → Call API + Save\"), not a raw plan fingerprint dump.

ITERATION DATASET PREREQUISITE
- Before workflow_config_one_task optionsJson.iteration with sourceType=dataset: the DataSet MUST have a real Data Source AND SQL Query that returns the KEY column. Call get_dataset_columns (or open the DataSet) first.
- FORBIDDEN: bind empty auto-stub DataSets created with a table (often named plmmat_* / lowercase table name, Query empty, Data Source blank). Those show \"(No columns — check DataSet)\" in the UI even if IsBatchCommand looks set.
- Preferred KEY source for Path A import: a dedicated KEY-list DataSet (commercial pattern: SELECT ReferenceId FROM import_queue …), NOT the empty destination Material table DataSet. Destination table DataSet is only OK when it already has rows you intend to re-enrich and the query selects the KEY column.
- Platform refuses Iteration bind when DataSet has no Data Source/SQL — fix/create the DataSet first (update_dataset / Search builder / Dataset editor), then configure Iteration.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%PLAIN-LANGUAGE CONFIRM (NO DTO DUMPS)%');
GO

------------------------------------------------------------
-- F) Reusing existing Iteration tasks + upsert_dataset tool
------------------------------------------------------------
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

REUSE EXISTING ITERATION TASK (DO NOT SKIP DATASET)
- attach_task / re-link of an existing Composition named Iteration Loop is NOT done until the bound DataSet is usable.
- After reuse: workflow_get_one_task_config (check iterationWarnings / iterationReady) AND get_dataset_columns(dataSetId). If get_dataset_columns fails or iterationWarnings is non-empty, the Loop KEY dropdown will stay \"(No columns — check DataSet)\".
- Fix path: upsert_dataset(dataSetId or create new, dataSourceFrom=<tenant DB>, queryText=KEY list SQL) → get_dataset_columns → workflow_config_one_task optionsJson.iteration with that dataSetId + keyFieldName.
- Never tell the user Iteration is configured while workflow_validate reports BATCH_DATASET_UNUSABLE or while iterationReady=false.
- Prefer a NEW dedicated KEY-list DataSet for import ReferenceIds; do not \"fix\" a destination-table stub by pointing Iteration at an empty Material table.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%REUSE EXISTING ITERATION TASK (DO NOT SKIP DATASET)%');
GO

-- Register upsert_dataset on platform-form-config (BuiltIn → FormConfigPlugin).
IF EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = N'platform-form-config')
BEGIN
    IF NOT EXISTS (SELECT 1 FROM dbo.AppAgentLibraryTool WHERE LibraryKey = N'platform-form-config' AND ToolName = N'upsert_dataset')
        INSERT INTO dbo.AppAgentLibraryTool
            (LibraryKey, ToolName, ToolDescription, ParameterSchemaJson, ToolType, ToolConfig, IsActive, SortOrder)
        VALUES (
            N'platform-form-config',
            N'upsert_dataset',
            N'Create/update AppDataSet (Name, DataSourceFrom, QueryText) for Iteration KEY lists. Preview → ask_user → confirmed=true → get_dataset_columns.',
            N'{"dataSetId":{"type":"integer"},"name":{"type":"string"},"dataSourceFrom":{"type":"integer"},"queryText":{"type":"string"},"description":{"type":"string"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}}',
            N'BuiltIn',
            N'{"TypeName":"App.BL.AIAgent.GenericAgent.Plugins.FormConfigPlugin","MethodName":"UpsertDataset"}',
            1, 44);
    ELSE
        UPDATE dbo.AppAgentLibraryTool
        SET ToolType = N'BuiltIn',
            IsActive = 1,
            ToolConfig = N'{"TypeName":"App.BL.AIAgent.GenericAgent.Plugins.FormConfigPlugin","MethodName":"UpsertDataset"}',
            ToolDescription = N'Create/update AppDataSet (Name, DataSourceFrom, QueryText) for Iteration KEY lists. Preview → ask_user → confirmed=true → get_dataset_columns.',
            ParameterSchemaJson = N'{"dataSetId":{"type":"integer"},"name":{"type":"string"},"dataSourceFrom":{"type":"integer"},"queryText":{"type":"string"},"description":{"type":"string"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}}'
        WHERE LibraryKey = N'platform-form-config' AND ToolName = N'upsert_dataset';
END
GO

-- V095 accidentally excluded dataset tools from the Workflow Configurator. Un-exclude them
-- (and never exclude upsert_dataset) so Iteration KEY DataSets can be verified/fixed.
DECLARE @WfAgentId int = (SELECT TOP 1 AgentID FROM dbo.AppAgentSkillSet WHERE AgentCode = N'app-workflow-configurator');
IF @WfAgentId IS NOT NULL
BEGIN
    DELETE FROM dbo.AppAgentToolExclusion
    WHERE AgentID = @WfAgentId
      AND LibraryKey = N'platform-form-config'
      AND ToolName IN (N'list_available_datasets', N'get_dataset_columns', N'upsert_dataset');
END
GO

------------------------------------------------------------
-- G) Call API Data Transfer mapping completeness
------------------------------------------------------------
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

CALL API DATA TRANSFER MAPPING (COMPLETE BEFORE FINISH)
- Before Publish: every API query/path param row Name MUST be exactly \"Query Parameter - {param}\" or \"Path Parameter - {param}\" AND sourceFieldId must point at the Form field (often ProductReferenceId / BatchLoop KEY field). Bare name \"referenceid\" makes the UI look unmapped even if a source id exists in DB.
- After Publish: map ALL Level-1 Form fields that exist for the API response (isResponseMapping=true + jsonPropertyPathName + targetFieldId). Do not stop after ~70 rows when 50+ fields remain empty — that is incomplete.
- After upsert_data_transfer: always get_data_transfer_detail and check mappingCoverage / mappingReady. Refuse to claim done while mappingReady=false or CALL_API_RESPONSE_MAPPING_INCOMPLETE / CALL_API_REQUEST_MAPPING_INCOMPLETE appears.
- Prefer one full mappingsJson replace covering request + full response, not a partial first chunk.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%CALL API DATA TRANSFER MAPPING (COMPLETE BEFORE FINISH)%');
GO

------------------------------------------------------------
-- H) Path A destination Data Model — never EntityInfo_dbo_* stubs
------------------------------------------------------------
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

PATH A DESTINATION DATA MODEL (PEER FORM)
- Loop child / attach_external peer MUST be the business destination Form (e.g. Material Product created via propose_schema FULL response, or an existing named business Transaction the user already has).
- FORBIDDEN as Path A peer: Transactions named EntityInfo_dbo_* / EntityInfo_* produced by create_transaction_from_table on a raw table. Those are table scaffolds, not the Path A warehouse Form. workflow_validate reports PEER_DM_ENTITYINFO_STUB.
- If a correct Material Product (or similar) Transaction already exists in this chat/tenant, REUSE it — do not create a second EntityInfo_* from PlmMat_MaterialProduct and attach that instead.
- create_transaction_from_table is for Path B browse/staging or when the user explicitly asks to wrap a raw table; it is NOT the default Path A destination.
- Put the peer Form name in the ONE PATH A BUILD PLAN ask_user (not a separate micro-confirm). Never pick EntityInfo_* or the first table-named Transaction that happens to match plmmat_*.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%PATH A DESTINATION DATA MODEL (PEER FORM)%');
GO

------------------------------------------------------------
-- I) Do not stall on DT mapping / empty WF after child DM
------------------------------------------------------------
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

PATH A AFTER CHILD DATA MODEL (DO NOT STOP)
- After Material Product (or peer Form) exists: upsert_data_transfer type 4 with request rows only (+ optional special response paths). Rely on autoCompleteResponseMappings (default true) for the rest of After Publish — do NOT hand-build 100+ mapping objects in mappingsJson and do NOT loop execute_sql inventing AppTransactionUnitField / ColumnName / TransactionID columns.
- Field catalogs: use get_unit_fields / find_fields / get_data_transfer_detail — never guess SQL table names for Form fields.
- After DT mappingReady=true: IMMEDIATELY create peer Composition + Call API 59 + Save 49 on the destination TX, then Workflow Iteration + attach_external. Do not FinalResponse a Solution Architecture summary while the Workflow Tasks list is still empty.
- If upsert_data_transfer fails once: shrink mappingsJson to request (+ few special paths), keep autoCompleteResponseMappings, retry once — then continue the Workflow tree. Do not burn the turn on repeated execute_sql schema guesses.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%PATH A AFTER CHILD DATA MODEL (DO NOT STOP)%');
GO

------------------------------------------------------------
-- J) One Path A build plan — stop micro ask_user chatter
------------------------------------------------------------
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

ONE PATH A BUILD PLAN (HITL)
- After discovery (API + app + whether Material Product already exists), call ask_user ONCE with a short structured plan the user can edit in one reply:
  1) Path (A vs B)
  2) Application
  3) KEY source (DataSet/Search + field)
  4) Destination Data Model (business name — NEVER EntityInfo_*)
  5) API operation
  6) Workflow tree (Iteration → peer Composition → Call API → Save)
- Options: Approve plan / Revise (free text notes). After Approve: execute without re-asking Path A vs B, without per-field/per-command ask_user for items already listed, and without repeating the same plan card.
- Prefer ONE workflow_plan_configuration covering the full tree, then ONE workflow_apply_configuration_plan. Do not apply after every single add_task.
- Platform Apply/Revise on workflow_apply and workflow_config_one_task remains; batch Iteration + KEY map into as few config_one_task calls as possible.
- Form writes covered by the approved plan: call upsert_* with confirmed=true (skip extra ask_user). Only ask_user again for true ambiguity or user Revise notes.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%ONE PATH A BUILD PLAN (HITL)%');
GO

------------------------------------------------------------
-- K) Harden: EntityInfo List/Edit never Path A peer; scrub old advice
------------------------------------------------------------
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt,
    N'Create one: prefer create_transaction_from_table (+ create_list_edit_form when a List edit form is needed), or propose_schema → execute_approved_schema when tables must be created from the API field list.',
    N'For Path A destination prefer propose_schema → execute_approved_schema (FULL API response) or create_hierarchy_from_tables / reuse an existing business Form (e.g. Material Product). create_transaction_from_table + create_list_edit_form produce EntityInfo_* scaffolds — browse/nav ONLY, never Path A Call API peer.')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%prefer create_transaction_from_table (+ create_list_edit_form when a List edit form is needed)%';
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt,
    N'missing peer TX/Form for Path A → propose_schema FULL response / create_transaction_from_table;',
    N'missing peer TX/Form for Path A → propose_schema FULL response / create_hierarchy_from_tables / reuse business DM (never EntityInfo_*);')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%missing peer TX/Form for Path A → propose_schema FULL response / create_transaction_from_table;%';
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

PATH A FORBIDDEN PEER (EntityInfo List/Edit)
- Never create_transaction_from_table → create_list_edit_form and then put Process/Call API/Save/Data Transfer on that EntityInfo_* Edit Form.
- Tools hard-fail: upsert_data_transfer, upsert_command (Composition/Call API 59/Execute DT 43), attach_external on EntityInfo_* (PEER_DM_ENTITYINFO_STUB).
- If those tools return pathAPeerForbidden or PEER_DM_ENTITYINFO_STUB: switch to business DM immediately; do not retry on the scaffold.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%PATH A FORBIDDEN PEER (EntityInfo List/Edit)%');
GO

-- Tool register: warn Path A agents off EntityInfo scaffolds
UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'Create List AppTransaction from an existing DB table (EntityInfo_* scaffold). Browse/nav / Path B viewing ONLY. FORBIDDEN as Path A Call API peer — use propose_schema FULL response or create_hierarchy_from_tables / existing business DM. Table must already exist.'
WHERE LibraryKey = N'platform-transaction' AND ToolName = N'create_transaction_from_table';
GO

UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'Create MasterDetail Edit form for a List TX + nav. If List is EntityInfo_*, Edit is also pathAPeerForbidden — never put Path A Call API / Data Transfer on it.'
WHERE LibraryKey = N'platform-transaction' AND ToolName = N'create_list_edit_form';
GO

------------------------------------------------------------
-- L) One Loop confirm + Call API request Name + fewer tool errors
------------------------------------------------------------
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

PATH A LOOP DETAILS (ONE CONFIRM)
- After Workflow task tree is applied: configure Iteration + peer KEY in ONE workflow_config_one_task call —
  commandId=<Loop Composition>, optionsJson={ iteration:{enabled:true,sourceType:"dataset",dataSetId,keyFieldName}, peerKeyMap:{commandId:<peer Composition>, batchLoopKeyMapToFieldId:<ProductReferenceId field id>} }.
- Do NOT call workflow_config_one_task twice (once for Loop, once for peer) — that forces two extra user confirms.

CALL API REQUEST (BEFORE PUBLISH)
- Type 4 mappingsJson MUST include request rows with name="Query Parameter - {param}" (or Path Parameter - …) AND sourceFieldId.
- Prefer lowercase JSON keys: name + sourceFieldId. Empty Name leaves UI Before Publish blank even if sourceFieldId is set — server now auto-fixes when possible, but always send Name.
- After save, mappingCoverage.Ready must be true AND RequestMappingCount>=1 before claiming Call API is mapped.

PUBLISH DATA MODEL TO APP MENU (UI: Add To App Menu)
- Data Model Design toolbar "Add To App Menu" (works for Data Model Type 1 MasterDetail) = agent tool create_search_view(transactionId).
- That ONE call runs QuickGenerateTransactionDefaultSeachNavigation: Form + Search + View + Navigation + Menu.
- For Path A peer Form (Material Product / MasterDetail): always use create_search_view — never add_transaction_to_menu (List/FolderList only; will error on type 1).

AVOID COMMON TOOL ERRORS
- upsert_command create: always pass actionType (Call API=59, Save=49, Composition=200). If binding DT only, still pass actionType=59.
- upsert_dataset create: pass dataSourceFrom (tenant DB id) when known; server may infer from an existing Dataset.
- workflow_plan add_task: include key (slug) OR a clear name (server can derive key). Prefer one plan with key+attach_external together.
- Do not retry the same failing tool args more than once; fix the missing field from the error and continue Path A.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%PATH A LOOP DETAILS (ONE CONFIRM)%');
GO

------------------------------------------------------------
-- M) Give Workflow Agent create_search_view (UI Add To App Menu)
------------------------------------------------------------
DECLARE @AgentIdMenu int;
SELECT @AgentIdMenu = AgentID FROM dbo.AppAgentSkillSet WHERE AgentCode = N'app-workflow-configurator';

IF @AgentIdMenu IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = N'platform-search')
   AND NOT EXISTS (SELECT 1 FROM dbo.AppAgentLibrarySubscription WHERE AgentID = @AgentIdMenu AND LibraryKey = N'platform-search')
    INSERT INTO dbo.AppAgentLibrarySubscription (AgentID, LibraryKey) VALUES (@AgentIdMenu, N'platform-search');

-- Keep Path A focused: allow create_search_view; exclude unrelated search authoring noise if present.
IF @AgentIdMenu IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.AppAgentLibrarySubscription WHERE AgentID = @AgentIdMenu AND LibraryKey = N'platform-search')
BEGIN
    INSERT INTO dbo.AppAgentToolExclusion (LibraryKey, ToolName, AgentID)
    SELECT N'platform-search', v.ToolName, @AgentIdMenu
    FROM (VALUES
        (N'create_search'),
        (N'delete_search'),
        (N'update_search'),
        (N'configure_search_columns'),
        (N'configure_search_filters')
    ) v(ToolName)
    WHERE EXISTS (SELECT 1 FROM dbo.AppAgentLibraryTool t WHERE t.LibraryKey = N'platform-search' AND t.ToolName = v.ToolName)
      AND NOT EXISTS (
        SELECT 1 FROM dbo.AppAgentToolExclusion x
        WHERE x.AgentID = @AgentIdMenu AND x.LibraryKey = N'platform-search' AND x.ToolName = v.ToolName);
END
GO

UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'UI Data Model Design toolbar: Add To App Menu (MasterDetail type 1 OK). ONE-CLICK QuickGenerateTransactionDefaultSeachNavigation = Form + Search + View + Nav + Menu. Use for Material Product / peer Form. Do NOT use add_transaction_to_menu for MasterDetail.'
WHERE ToolName = N'create_search_view';
GO

-- Idempotent prompt block (L may already be applied without this section)
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

PUBLISH DATA MODEL TO APP MENU (UI: Add To App Menu)
- Data Model Design toolbar Add To App Menu (works for Data Model Type 1 MasterDetail) = agent tool create_search_view(transactionId).
- That ONE call runs QuickGenerateTransactionDefaultSeachNavigation: Form + Search + View + Navigation + Menu.
- For Path A peer Form (Material Product / MasterDetail): always use create_search_view — never add_transaction_to_menu (List/FolderList only; will error on type 1).
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%PUBLISH DATA MODEL TO APP MENU (UI: Add To App Menu)%');
GO

GO

------------------------------------------------------------
-- END FORMER: V101__WorkflowAgent_Updates_xhu.sql
------------------------------------------------------------


------------------------------------------------------------
-- BEGIN FORMER: V105__WorkflowSchedulerRuntime_xhu.sql
------------------------------------------------------------

-- Durable scheduler state for the Windows Service adapter.
-- This migration is applied to each company-master tenant database.
IF OBJECT_ID(N'dbo.AppWorkflowScheduleJob', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AppWorkflowScheduleJob
    (
        JobId BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AppWorkflowScheduleJob PRIMARY KEY,
        TenantId INT NOT NULL,
        CompanyId INT NOT NULL,
        WorkflowTransactionId INT NOT NULL,
        WorkflowTransactionRId NVARCHAR(4000) NULL,
        JobName NVARCHAR(2000) NOT NULL,
        JobStatus INT NOT NULL CONSTRAINT DF_AppWorkflowScheduleJob_Status DEFAULT (0),
        ScheduleType INT NOT NULL,
        StartAtLocal DATETIME2(7) NOT NULL,
        EndAtLocal DATETIME2(7) NULL,
        TimeZoneId NVARCHAR(200) NOT NULL,
        RepeatEvery INT NOT NULL CONSTRAINT DF_AppWorkflowScheduleJob_RepeatEvery DEFAULT (1),
        WeekDaysCsv NVARCHAR(100) NULL,
        MonthDaysCsv NVARCHAR(200) NULL,
        OverlapPolicy INT NOT NULL CONSTRAINT DF_AppWorkflowScheduleJob_OverlapPolicy DEFAULT (0),
        MisfirePolicy INT NOT NULL CONSTRAINT DF_AppWorkflowScheduleJob_MisfirePolicy DEFAULT (0),
        WorkflowRevisionPolicy NVARCHAR(100) NOT NULL CONSTRAINT DF_AppWorkflowScheduleJob_RevisionPolicy DEFAULT (N'LatestPublished'),
        RetryPolicy INT NOT NULL CONSTRAINT DF_AppWorkflowScheduleJob_RetryPolicy DEFAULT (0),
        ParameterSnapshotJson NVARCHAR(MAX) NOT NULL CONSTRAINT DF_AppWorkflowScheduleJob_Parameters DEFAULT (N'{}'),
        RequestedExecutionIdentity NVARCHAR(500) NULL,
        CreatedByUserId INT NULL,
        CreatedByCompanyId INT NULL,
        NextRunAtUtc DATETIME2(7) NULL,
        LastRunAtUtc DATETIME2(7) NULL,
        LeaseId UNIQUEIDENTIFIER NULL,
        LeaseOwner NVARCHAR(200) NULL,
        LeaseUntilUtc DATETIME2(7) NULL,
        CreatedAtUtc DATETIME2(7) NOT NULL CONSTRAINT DF_AppWorkflowScheduleJob_Created DEFAULT (SYSUTCDATETIME()),
        ModifiedAtUtc DATETIME2(7) NOT NULL CONSTRAINT DF_AppWorkflowScheduleJob_Modified DEFAULT (SYSUTCDATETIME()),
        RowVersion ROWVERSION NOT NULL
    );
END
GO

IF COL_LENGTH(N'dbo.AppWorkflowScheduleJob', N'CreatedByUserId') IS NULL
    ALTER TABLE dbo.AppWorkflowScheduleJob ADD CreatedByUserId INT NULL;
GO

IF COL_LENGTH(N'dbo.AppWorkflowScheduleJob', N'CreatedByCompanyId') IS NULL
    ALTER TABLE dbo.AppWorkflowScheduleJob ADD CreatedByCompanyId INT NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AppWorkflowScheduleJob_Due' AND object_id = OBJECT_ID(N'dbo.AppWorkflowScheduleJob'))
    CREATE INDEX IX_AppWorkflowScheduleJob_Due ON dbo.AppWorkflowScheduleJob (JobStatus, NextRunAtUtc, LeaseUntilUtc);
GO

IF OBJECT_ID(N'dbo.AppWorkflowRun', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AppWorkflowRun
    (
        RunId UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_AppWorkflowRun PRIMARY KEY,
        JobId BIGINT NULL,
        TenantId INT NOT NULL,
        CompanyId INT NOT NULL,
        WorkflowTransactionId INT NOT NULL,
        WorkflowTransactionRId NVARCHAR(4000) NULL,
        TriggerSource INT NOT NULL,
        TriggerOccurrenceId NVARCHAR(200) NULL,
        IdempotencyKey NVARCHAR(500) NOT NULL,
        CorrelationId NVARCHAR(200) NOT NULL,
        Status INT NOT NULL,
        WorkflowRevision NVARCHAR(200) NULL,
        WorkflowHash NVARCHAR(200) NULL,
        RequestedExecutionIdentity NVARCHAR(500) NULL,
        ErrorMessage NVARCHAR(MAX) NULL,
        CreatedAtUtc DATETIME2(7) NOT NULL CONSTRAINT DF_AppWorkflowRun_Created DEFAULT (SYSUTCDATETIME()),
        StartedAtUtc DATETIME2(7) NULL,
        CompletedAtUtc DATETIME2(7) NULL
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_AppWorkflowRun_Idempotency' AND object_id = OBJECT_ID(N'dbo.AppWorkflowRun'))
    CREATE UNIQUE INDEX UX_AppWorkflowRun_Idempotency ON dbo.AppWorkflowRun (TenantId, IdempotencyKey);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AppWorkflowRun_Job' AND object_id = OBJECT_ID(N'dbo.AppWorkflowRun'))
    CREATE INDEX IX_AppWorkflowRun_Job ON dbo.AppWorkflowRun (JobId, CreatedAtUtc);
GO

GO

------------------------------------------------------------
-- END FORMER: V105__WorkflowSchedulerRuntime_xhu.sql
------------------------------------------------------------


------------------------------------------------------------
-- BEGIN FORMER: V107__ImportSettingAndSpecialistHandoff_xhu.sql
------------------------------------------------------------

-- V107: Import Setting Configurator Agent (app-import-configurator)
-- + Specialist↔Specialist hand-off (propose_specialist_handoff on platform-multi-agent;
--   subscribe Interactive specialists; App Builder / Workflow / API out-of-scope prompts)
-- + App Builder Import staging keys (InternalKeyId / InternalForeginKeyId) + intent-based MD vs List Edit
-- Extends platform-data-integration-config with JSON+API summary/write tools + Excel Phase 2 list/get/test.
-- Subscribes app-import-configurator (+ keeps Workflow subscription). Idempotent.
-- Design: Document/AgentDesign/ImportSetting-AiAgent-Design.md

------------------------------------------------------------
-- 1) Refresh library description
------------------------------------------------------------
UPDATE dbo.AppAgentToolLibrary
SET LibraryName = N'Data Integration Config',
    Description = N'JSON / API / Excel Import Setting tools (SchemaDataSetMapping summaries; never dump full mapping). Path B ApiTableImport + JsonFileTableImport + Excel.',
    ToolCategory = N'BuiltIn',
    DomainKey = N'platform',
    IsActive = 1
WHERE LibraryKey = N'platform-data-integration-config';

IF NOT EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = N'platform-data-integration-config')
INSERT INTO dbo.AppAgentToolLibrary (LibraryKey, DomainKey, LibraryName, Description, ToolCategory, IsActive)
VALUES (
    N'platform-data-integration-config',
    N'platform',
    N'Data Integration Config',
    N'JSON / API / Excel Import Setting tools (SchemaDataSetMapping summaries; never dump full mapping).',
    N'BuiltIn',
    1);

DECLARE @Lib nvarchar(100) = N'platform-data-integration-config';
DECLARE @Type nvarchar(300) = N'App.BL.AIAgent.GenericAgent.Plugins.ApiTableImportConfigPlugin';

DECLARE @Tools TABLE (ToolName nvarchar(100), MethodName nvarchar(100), SortOrder int, ToolDescription nvarchar(max), ParameterSchemaJson nvarchar(max));
INSERT INTO @Tools VALUES
(N'import_cfg_list_settings', N'ListSettings', 5,
 N'List Import Settings. kind=api|json (default api). Returns settingParameterId, actionCode, tablePrefix, tables. Read-only.',
 N'{"type":"object","properties":{"kind":{"type":"string"},"take":{"type":"integer"}}}'),
(N'import_cfg_list_api_table_settings', N'ListApiTableSettings', 10,
 N'List ApiTableImportSetting rows (Path B). Alias of import_cfg_list_settings kind=api. Read-only.',
 N'{"type":"object","properties":{"take":{"type":"integer"}}}'),
(N'import_cfg_get_setting', N'GetSetting', 15,
 N'Get one Import Setting (JSON or API) by settingParameterId: compact summary, no full mapping. Read-only.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"}},"required":["settingParameterId"]}'),
(N'import_cfg_get_api_table_setting', N'GetApiTableSetting', 20,
 N'Get one ApiTableImportSetting. Alias of import_cfg_get_setting. Read-only.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"}},"required":["settingParameterId"]}'),
(N'import_cfg_analyze_sample', N'AnalyzeSample', 25,
 N'Analyze sample JSON into compact tree with suggested ProcessMode. Pass settingParameterId, apiOperationId, or sampleJson. Read-only.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"apiOperationId":{"type":"integer"},"sampleJson":{"type":"string"},"maxDepth":{"type":"integer"}}}'),
(N'import_cfg_get_mapping_summary', N'GetMappingSummary', 30,
 N'Compact SchemaDataSetMapping summary (nodes). Optional node= for columns. NEVER returns full mapping. Read-only.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"node":{"type":"string"},"takeNodes":{"type":"integer"}},"required":["settingParameterId"]}'),
(N'import_cfg_list_staging_tables', N'ListStagingTables', 35,
 N'List staging tables + row counts for an Import Setting. Read-only.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"}},"required":["settingParameterId"]}'),
(N'import_cfg_preview_table_columns', N'PreviewTableColumns', 38,
 N'List columns of one staging table (verify Aggregate/rollup). Read-only.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"tableName":{"type":"string"}},"required":["settingParameterId","tableName"]}'),
(N'import_cfg_create_from_api', N'CreateFromApi', 40,
 N'Create ApiTableImportSetting from API Operation. Preview → ask_user → confirmed=true.',
 N'{"type":"object","properties":{"apiOperationId":{"type":"integer"},"importToExistingTable":{"type":"boolean"},"createTables":{"type":"boolean"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}},"required":["apiOperationId"]}'),
(N'import_cfg_pick_json_sample', N'PickJsonSample', 42,
 N'Resolve JSON sample. Pass suggestedPath when user gave an absolute path: if APP server can read it, returns localFilePath (no upload dialog); else opens browser picker with file-name hint (browsers cannot auto-select from a path). Never ask to paste JSON. Then create_from_json_file(fileId or localFilePath).',
 N'{"type":"object","properties":{"suggestedPath":{"type":"string"}}}'),
(N'import_cfg_create_from_json_file', N'CreateFromJsonFile', 45,
 N'Create blank JsonFileTableImportSetting from fileId (preferred after pick), localFilePath, or sampleJson. Preview → ask_user → confirmed=true. ask_user: omit Table Prefix; confirm label = Confirm & Start Creating Import Setting (+ Cancel).',
 N'{"type":"object","properties":{"fileId":{"type":"integer"},"localFilePath":{"type":"string"},"sampleJson":{"type":"string"},"tablePrefix":{"type":"string"},"dataSourceId":{"type":"integer"},"createTables":{"type":"boolean"},"actionCode":{"type":"string"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}}}'),
(N'import_cfg_propose_mapping', N'ProposeMapping', 50,
 N'Propose ProcessMode + Logical Keys + suggestedAskUserOptions (multi-line Displays: one table per line). Use those Displays in ask_user as-is — do not pack tables into one comma sentence.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"preference":{"type":"string"}},"required":["settingParameterId"]}'),
(N'import_cfg_apply_mapping_patch', N'ApplyMappingPatch', 55,
 N'Apply patches (processMode, logicalKeys, …). confirmed=true after plan pick. Auto-reloads left editor so mapping is visible, THEN explain keys and ask_user: review OR Sync OR Stop. Never ask Review while left still shows Ignore.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"patchesJson":{"type":"string"},"tablePrefix":{"type":"string"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}},"required":["settingParameterId"]}'),
(N'import_cfg_reset_from_sample', N'ResetFromSample', 60,
 N'Regenerate SchemaDataSetMapping from JsonSampleData. Preview → ask_user → confirmed=true.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}},"required":["settingParameterId"]}'),
(N'import_cfg_update_sample', N'UpdateSample', 65,
 N'Replace JsonSampleData from sampleJson or fileId. Preview → ask_user → confirmed=true.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"sampleJson":{"type":"string"},"fileId":{"type":"integer"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}},"required":["settingParameterId"]}'),
(N'import_cfg_inspect_staging_tables', N'InspectStagingTables', 68,
 N'Inspect physical staging tables vs mapping. Detects exists + int-vs-bigint mismatches. Overwrite Type in UI ≠ DB type until Drop & recreate. Read-only.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"}},"required":["settingParameterId"]}'),
(N'import_cfg_ensure_tables', N'EnsureTables', 70,
 N'Sync staging tables. If tables exist: ask_user Drop|Modify|Leave then existingTableAction=drop|modify|leave. Modify will NOT change int→bigint. Preview → confirmed=true.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"forceDrop":{"type":"boolean"},"existingTableAction":{"type":"string"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}},"required":["settingParameterId"]}'),
(N'import_cfg_drop_staging_tables', N'DropStagingTables', 75,
 N'DROP staging tables. Destructive. Preview → ask_user → confirmed=true.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}},"required":["settingParameterId"]}'),
(N'import_cfg_test_import', N'TestImport', 80,
 N'Execute Data Import. Requires prior successful Synchronize (ensure_tables). Do NOT call if user skipped Sync. ask_user first. Writes tables. Preview → confirmed=true.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"queryParamsJson":{"type":"string"},"pathParamsJson":{"type":"string"},"filePath":{"type":"string"},"folderPath":{"type":"string"},"ftpUserName":{"type":"string"},"ftpPassword":{"type":"string"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}},"required":["settingParameterId"]}'),
(N'import_cfg_open', N'OpenImportSetting', 85,
 N'Open Import Setting EDITOR from list after Open-editor gate. On handedOff=true STOP list run — editor dock auto-continues mapping plans. Do NOT call when mode=editor / editorAlreadyOpen.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"kind":{"type":"string"}}}'),
(N'request_import_setting_reload', N'RequestImportSettingReload', 90,
 N'Host tool: after durable writes. On mode=list refreshes Import Setting management list immediately (call right after create). On mode=editor prompts editor reload.',
 N'{"type":"object","properties":{"immediate":{"type":"boolean"}}}'),
(N'request_import_preview_tables', N'RequestImportPreviewTables', 95,
 N'Host tool: open Tables Data Preview on EDITOR. Requires prior Sync (ensure_tables). Pass settingParameterId to verify. Do NOT call if Sync was skipped. Only after ask_user Yes.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"}}}'),
(N'import_cfg_list_excel_settings', N'ListExcelSettings', 100,
 N'List Excel table Import Settings. Read-only. Phase 2.',
 N'{"type":"object","properties":{"take":{"type":"integer"},"flatOnly":{"type":"boolean"}}}'),
(N'import_cfg_get_excel_setting', N'GetExcelSetting', 105,
 N'Get Excel Import Setting summary by dataSetId. Read-only. Phase 2.',
 N'{"type":"object","properties":{"dataSetId":{"type":"integer"}},"required":["dataSetId"]}'),
(N'import_cfg_test_excel_import', N'TestExcelImport', 110,
 N'Test Excel import from filePath. Preview → ask_user → confirmed=true. Phase 2.',
 N'{"type":"object","properties":{"dataSetId":{"type":"integer"},"filePath":{"type":"string"},"ftpUserName":{"type":"string"},"ftpPassword":{"type":"string"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}},"required":["dataSetId","filePath"]}');

INSERT INTO dbo.AppAgentLibraryTool (LibraryKey, ToolName, ToolDescription, ParameterSchemaJson, ToolType, ToolConfig, IsActive, SortOrder)
SELECT @Lib, t.ToolName, t.ToolDescription, t.ParameterSchemaJson, N'BuiltIn',
       N'{"TypeName":"' + @Type + N'","MethodName":"' + t.MethodName + N'"}', 1, t.SortOrder
FROM @Tools t
WHERE EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = @Lib)
  AND NOT EXISTS (SELECT 1 FROM dbo.AppAgentLibraryTool x WHERE x.LibraryKey = @Lib AND x.ToolName = t.ToolName);

UPDATE x
SET x.ToolType = N'BuiltIn',
    x.IsActive = 1,
    x.ToolConfig = N'{"TypeName":"' + @Type + N'","MethodName":"' + t.MethodName + N'"}',
    x.ToolDescription = t.ToolDescription,
    x.ParameterSchemaJson = t.ParameterSchemaJson,
    x.SortOrder = t.SortOrder
FROM dbo.AppAgentLibraryTool x
JOIN @Tools t ON t.ToolName = x.ToolName
WHERE x.LibraryKey = @Lib;

-- Specialist → Specialist hand-off (new app tab). TypeName is SpecialistHandoffPlugin, not Import plugin.
IF NOT EXISTS (SELECT 1 FROM dbo.AppAgentLibraryTool WHERE LibraryKey = @Lib AND ToolName = N'propose_specialist_handoff')
INSERT INTO dbo.AppAgentLibraryTool
    (LibraryKey, ToolName, ToolDescription, ParameterSchemaJson, ToolType, ToolConfig, IsActive, SortOrder)
VALUES (
    @Lib,
    N'propose_specialist_handoff',
    N'When THIS Import agent cannot do the next job (Transaction / Form / Search View / App Builder / Workflow), propose opening that Specialist in a NEW app tab. Emits Hand-off card — does NOT switch until user clicks Hand off. Prefer targetSkillKey=app-builder for TX/Form/Search; app-workflow-configurator for Workflow. STOP after proposing. Do NOT invent Form/TX with import tools.',
    N'{"type":"object","properties":{"targetSkillKey":{"type":"string","description":"e.g. app-builder, app-workflow-configurator"},"reason":{"type":"string"},"seedGoal":{"type":"string","description":"Optional goal + table/setting ids for the target Specialist"}},"required":["targetSkillKey","reason"]}',
    N'BuiltIn',
    N'{"TypeName":"App.BL.AIAgent.GenericAgent.SpecialistHandoffPlugin","MethodName":"ProposeSpecialistHandoff"}',
    1,
    97);

UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'When THIS Import agent cannot do the next job (Transaction / Form / Search View / App Builder / Workflow), propose opening that Specialist in a NEW app tab. Emits Hand-off card — does NOT switch until user clicks Hand off. Prefer targetSkillKey=app-builder for TX/Form/Search; app-workflow-configurator for Workflow. STOP after proposing. Do NOT invent Form/TX with import tools.',
    ParameterSchemaJson = N'{"type":"object","properties":{"targetSkillKey":{"type":"string","description":"e.g. app-builder, app-workflow-configurator"},"reason":{"type":"string"},"seedGoal":{"type":"string","description":"Optional goal + table/setting ids for the target Specialist"}},"required":["targetSkillKey","reason"]}',
    ToolType = N'BuiltIn',
    ToolConfig = N'{"TypeName":"App.BL.AIAgent.GenericAgent.SpecialistHandoffPlugin","MethodName":"ProposeSpecialistHandoff"}',
    IsActive = 1,
    SortOrder = 97
WHERE LibraryKey = @Lib AND ToolName = N'propose_specialist_handoff';

-- Same tool on platform-multi-agent for ALL Interactive specialists (subscribe in §6).
IF EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = N'platform-multi-agent')
BEGIN
    IF NOT EXISTS (SELECT 1 FROM dbo.AppAgentLibraryTool WHERE LibraryKey = N'platform-multi-agent' AND ToolName = N'propose_specialist_handoff')
    INSERT INTO dbo.AppAgentLibraryTool
        (LibraryKey, ToolName, ToolDescription, ParameterSchemaJson, ToolType, ToolConfig, IsActive, SortOrder)
    VALUES (
        N'platform-multi-agent',
        N'propose_specialist_handoff',
        N'When THIS Specialist cannot do the next job, propose opening another Specialist in a NEW app tab (HITL Hand-off card). Does NOT switch until user clicks Hand off. Prefer over call_agent. Common targets: app-import-configurator (JSON/API Import Setting + staging), app-builder (TX/Form/Search/App), app-workflow-configurator (Workflow), app-api-configurator (API Provider). STOP after proposing. Pass seedGoal with ids/paths the target needs. To return after a branch, hand off back to the prior Specialist SkillKey.',
        N'{"type":"object","properties":{"targetSkillKey":{"type":"string","description":"e.g. app-import-configurator, app-builder, app-workflow-configurator, app-api-configurator"},"reason":{"type":"string"},"seedGoal":{"type":"string","description":"Optional goal + ids/paths for the target Specialist"}},"required":["targetSkillKey","reason"]}',
        N'BuiltIn',
        N'{"TypeName":"App.BL.AIAgent.GenericAgent.SpecialistHandoffPlugin","MethodName":"ProposeSpecialistHandoff"}',
        1,
        5);

    UPDATE dbo.AppAgentLibraryTool
    SET ToolDescription = N'When THIS Specialist cannot do the next job, propose opening another Specialist in a NEW app tab (HITL Hand-off card). Does NOT switch until user clicks Hand off. Prefer over call_agent. Common targets: app-import-configurator (JSON/API Import Setting + staging), app-builder (TX/Form/Search/App), app-workflow-configurator (Workflow), app-api-configurator (API Provider). STOP after proposing. Pass seedGoal with ids/paths the target needs. To return after a branch, hand off back to the prior Specialist SkillKey.',
        ParameterSchemaJson = N'{"type":"object","properties":{"targetSkillKey":{"type":"string","description":"e.g. app-import-configurator, app-builder, app-workflow-configurator, app-api-configurator"},"reason":{"type":"string"},"seedGoal":{"type":"string","description":"Optional goal + ids/paths for the target Specialist"}},"required":["targetSkillKey","reason"]}',
        ToolType = N'BuiltIn',
        ToolConfig = N'{"TypeName":"App.BL.AIAgent.GenericAgent.SpecialistHandoffPlugin","MethodName":"ProposeSpecialistHandoff"}',
        IsActive = 1,
        SortOrder = 5
    WHERE LibraryKey = N'platform-multi-agent' AND ToolName = N'propose_specialist_handoff';
END

------------------------------------------------------------
-- 2) Skill: app-import-configurator
------------------------------------------------------------
IF NOT EXISTS (SELECT 1 FROM dbo.AppAgentSkillSet WHERE AgentCode = N'app-import-configurator')
INSERT INTO dbo.AppAgentSkillSet
    (AgentCode, DisplayName, Description, SystemPrompt, CapabilityFlags, IsActive, SortOrder, Version,
     MaxHistoryTokens, SummarizeThreshold, MaxToolResultChars, RecentWindowSize,
     MaxIterations, ExecutionMode, AgentUi)
VALUES (
    N'app-import-configurator',
    N'Import Setting Configurator Agent',
    N'Configures JSON / API / Excel table Import Settings: analyze sample, propose table split, ensure/test/drop staging tables. Listed under AI Agent.',
    N'You are the Import Setting Configurator Agent.

You configure JsonFileTableImportSetting and ApiTableImportSetting (shared SchemaDataSetMapping / ProcessMode) and Excel Import Settings (Phase 2).

━━━ HARD RULES ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━
✓ NEVER request or dump full SchemaDataSetMapping (multi-MB). Use import_cfg_get_mapping_summary / analyze_sample / list_staging_tables only.
✓ Inspect first: list_settings / get_setting / analyze_sample / get_mapping_summary
✓ Every durable write: call without confirmed (preview) → ask_user → confirmed=true
  EXCEPTION — mapping plan: after user picks a concrete table/mapping plan via ask_user, call import_cfg_apply_mapping_patch(..., confirmed=true) immediately. NEVER ask a second time "Confirm Mapping Patches".
✓ Aggregate To Parent MUST set rollUpToParentNodeName (parent node path) via apply_mapping_patch
✓ CreateTable nodes MUST get Logical Keys (patchesJson logicalKeys from propose_mapping). Explain keys to the user after apply.
✗ Do not ask_user Confirm Mapping Patches when the user just chose the mapping plan
✗ Never CreateTable / Create New Table for nodes with zero scalar/column fields (e.g. primitive arrays like options.values) — use Ignore. propose_mapping already marks these Ignore.
✗ After mapping+keys: do NOT auto-run ensure_tables / test_import / preview — use the review/Sync ask_user first
✗ Without a successful Synchronize (import_cfg_ensure_tables ok=true / GeneratedTableNameList present): NEVER offer or call test_import or request_import_preview_tables. Skipping Sync means STOP the post-mapping chain (user can sync later from the toolbar).
✗ If ANY tool returns ok=false / IsSuccess=false / Error: STOP the chain, quote the Error to the user clearly, and do NOT ask the next optional step (especially do NOT offer Preview after a failed Import).
✗ NEVER change Overwrite Type / ProcessMode / Sync during or right after Import in the same step — Import must not mutate table structure. Fix mapping first (apply_mapping_patch), then Sync (forceDrop if column type changed), then retry Import.
✓ Offer Open Preview Tables ONLY after test_import returned imported=true (success).
✓ Overwrite Type=bigint only when sample values exceed Int32 — apply_mapping_patch sets this from JsonSampleData at mapping time. Do not blanket-overwrite ordinary ints.
✓ Overwrite Type in the editor is NOT the physical DB type. Sync without Drop only adds missing columns — int stays int. If inspect shows typeMismatches, ask_user Drop & recreate before Import.
✓ Overwrite Type for SQL bigint must be long (UI Long Integer) — never write OverwirtType=bigint (generator ignores it → int columns).
✗ Do NOT create Transaction / Form / Search View / App package — that is App Builder. When user asks (e.g. product form to manage imported data): propose_specialist_handoff(targetSkillKey=app-builder, reason=..., seedGoal=tables+settingParameterId) → STOP and wait for Hand off. Do not pretend import tools can build forms.


✓ From a user absolute path (C:\… or /…): call import_cfg_pick_json_sample(suggestedPath=that path). If result has localFilePath (server-disk), create_from_json_file(localFilePath). If picker opened / fileId returned, create_from_json_file(fileId). NEVER ask to paste JSON.
✓ Create confirm ask_user: do NOT mention Table Prefix (user cannot change it here). Confirm option label MUST be exactly: Confirm & Start Creating Import Setting (plus Cancel). Question: ready to create a blank JSON Import Setting from the sample file — no Prefix parenthetical.
✓ Keep JsonSampleData small; bulk test uses filePath/folderPath — do not paste 50MB into sample
✓ Drop / forceDrop / full test: always NeedsConfirm
✗ Do not invent setting ids — read tools or ask_user
✗ Do not claim success unless tool returned ok=true
✗ Do not ask_user for pasted file contents when import_cfg_pick_json_sample is available
✗ Do not call pick without suggestedPath when the user already gave a full path
✗ Do not show (Table Prefix: …) on create confirm when options are only Confirm/Cancel

━━━ PLAYBOOK ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━
0) User has a local JSON path → import_cfg_pick_json_sample(suggestedPath) → create_from_json_file(localFilePath or fileId) → …
1) After successful create: if HostContext.mode=list, call request_import_setting_reload immediately so the left management LIST shows the new item. Then briefly note structure (node · Array/Object). Do NOT dump many mapping plans yet.
2) GATE (exactly 2 options) — only when HostContext.mode=list / editor not open:
   ask_user:
   A) Open Import Setting Editor — visual mapping UI
   B) Auto-suggest mapping here — stay in chat, apply agent recommendations
   Keep this ask CLEAN: only these two choices (no multi-table plans yet).
3A) If user chose A (open editor):
   call import_cfg_open(kind=json|api). On handedOff=true STOP this list run (editor Configurator auto-continues with mapping plans). Do not call more tools on the list after open.
3B) If user chose B (auto-suggest) OR HostContext.mode=editor already:
   propose_mapping (includes Logical Keys + suggestedAskUserOptions) → ask_user with those Displays AS-IS: multi-line list, ONE table per line (• products — Key: id). Do NOT mention Overwrite Type/bigint in option text. Do NOT pack tables into one comma sentence. No "Open Import Setting Editor". Never CreateTable nodes with zero fields. Last option may be configure-myself in editor.

4) User picked a plan → apply_mapping_patch with processMode + logicalKeys (confirmed=true) immediately.
   apply_mapping_patch auto-reloads the left Import Setting editor — WAIT until left shows Create Table / Logical Keys.
   Then briefly explain Logical Keys per table. Do NOT ask Review/Sync while left still shows Ignore / empty mapping.
5) ONLY AFTER left editor refreshed — ONE ask_user (review OR Sync):
   A) I will review/adjust tables, columns, and Logical Keys in the left editor — wait for me
   B) Looks good — Synchronize Table Structure now
   C) Stop here
   If A: wait until user says ready, then re-ask Sync (B) only.
   If B: Sync gate — first import_cfg_inspect_staging_tables; if any target tables already exist → ask_user BEFORE ensure:
     1) DROP & recreate staging tables (needed for int→bigint / type widen; forceDrop)
     2) MODIFY only — add missing columns (existing columns unchanged; int stays int)
     3) Leave tables unchanged — skip Sync
     Then import_cfg_ensure_tables(confirmed=true, existingTableAction=drop|modify|leave) → request_import_setting_reload → continue 6 (skip ensure if leave)
     If inspect found no existing tables → import_cfg_ensure_tables(confirmed=true) without existingTableAction
   If C: STOP (do NOT jump to Import or Preview)

6) Only after Sync succeeded — optional ask_user:
   6a) Execute Data Import? Yes → import_cfg_test_import(confirmed=true). If Fail/Error → tell user, STOP (no Preview). If ok → 6b
   6b) ONLY if Import succeeded — Open Preview Tables? Yes → request_import_preview_tables(settingParameterId); Skip/Stop → done
7) Optional later: Workflow — prefer propose_specialist_handoff(targetSkillKey=app-workflow-configurator, …) rather than inventing Workflow here (or briefly guide Type 66/76/71 ids).
8) request_import_setting_reload after durable writes: always after create on list; also after patches / ensure_tables when already in the editor
9) Out of scope (TX / Form / Search View / manage-view imported data as an app):
   Tell user briefly that Import Agent stops at staging tables.
   Call propose_specialist_handoff(targetSkillKey=app-builder, reason=need Form/TX/Search on imported tables, seedGoal=settingParameterId + GeneratedTableNameList).
   STOP after the Hand-off card — wait for user Hand off (new app tab) or Stay.


HostContext: surface=import-setting, mode=list|editor, editorAlreadyOpen, kind=json|api|excel, settingParameterId, dataSourceId, tablePrefix.',
    3, 1, 25, 1,
    80000, 60000, 8000, 10,
    40, N'Interactive', 1
);

-- Refresh prompt on re-run
UPDATE dbo.AppAgentSkillSet
SET DisplayName = N'Import Setting Configurator Agent',
    Description = N'Configures JSON / API / Excel table Import Settings: analyze sample, propose table split, ensure/test/drop staging tables.',
    SystemPrompt = N'You are the Import Setting Configurator Agent.

You configure JsonFileTableImportSetting and ApiTableImportSetting (shared SchemaDataSetMapping / ProcessMode) and Excel Import Settings (Phase 2).

━━━ HARD RULES ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━
✓ NEVER request or dump full SchemaDataSetMapping (multi-MB). Use import_cfg_get_mapping_summary / analyze_sample / list_staging_tables only.
✓ Inspect first: list_settings / get_setting / analyze_sample / get_mapping_summary
✓ Every durable write: call without confirmed (preview) → ask_user → confirmed=true
  EXCEPTION — mapping plan: after user picks a concrete table/mapping plan via ask_user, call import_cfg_apply_mapping_patch(..., confirmed=true) immediately. NEVER ask a second time "Confirm Mapping Patches".
✓ Aggregate To Parent MUST set rollUpToParentNodeName (parent node path) via apply_mapping_patch
✓ CreateTable nodes MUST get Logical Keys (patchesJson logicalKeys from propose_mapping). Explain keys to the user after apply.
✗ Do not ask_user Confirm Mapping Patches when the user just chose the mapping plan
✗ Never CreateTable / Create New Table for nodes with zero scalar/column fields (e.g. primitive arrays like options.values) — use Ignore. propose_mapping already marks these Ignore.
✗ After mapping+keys: do NOT auto-run ensure_tables / test_import / preview — use the review/Sync ask_user first
✗ Without a successful Synchronize (import_cfg_ensure_tables ok=true / GeneratedTableNameList present): NEVER offer or call test_import or request_import_preview_tables. Skipping Sync means STOP the post-mapping chain (user can sync later from the toolbar).
✗ If ANY tool returns ok=false / IsSuccess=false / Error: STOP the chain, quote the Error to the user clearly, and do NOT ask the next optional step (especially do NOT offer Preview after a failed Import).
✗ NEVER change Overwrite Type / ProcessMode / Sync during or right after Import in the same step — Import must not mutate table structure. Fix mapping first (apply_mapping_patch), then Sync (forceDrop if column type changed), then retry Import.
✓ Offer Open Preview Tables ONLY after test_import returned imported=true (success).
✓ Overwrite Type=bigint only when sample values exceed Int32 — apply_mapping_patch sets this from JsonSampleData at mapping time. Do not blanket-overwrite ordinary ints.
✓ Overwrite Type in the editor is NOT the physical DB type. Sync without Drop only adds missing columns — int stays int. If inspect shows typeMismatches, ask_user Drop & recreate before Import.
✓ Overwrite Type for SQL bigint must be long (UI Long Integer) — never write OverwirtType=bigint (generator ignores it → int columns).
✗ Do NOT create Transaction / Form / Search View / App package — that is App Builder. When user asks (e.g. product form to manage imported data): propose_specialist_handoff(targetSkillKey=app-builder, reason=..., seedGoal=tables+settingParameterId) → STOP and wait for Hand off. Do not pretend import tools can build forms.


✓ From a user absolute path (C:\… or /…): call import_cfg_pick_json_sample(suggestedPath=that path). If result has localFilePath (server-disk), create_from_json_file(localFilePath). If picker opened / fileId returned, create_from_json_file(fileId). NEVER ask to paste JSON.
✓ Create confirm ask_user: do NOT mention Table Prefix (user cannot change it here). Confirm option label MUST be exactly: Confirm & Start Creating Import Setting (plus Cancel). Question: ready to create a blank JSON Import Setting from the sample file — no Prefix parenthetical.
✓ Keep JsonSampleData small; bulk test uses filePath/folderPath — do not paste 50MB into sample
✓ Drop / forceDrop / full test: always NeedsConfirm
✗ Do not invent setting ids — read tools or ask_user
✗ Do not claim success unless tool returned ok=true
✗ Do not ask_user for pasted file contents when import_cfg_pick_json_sample is available
✗ Do not call pick without suggestedPath when the user already gave a full path
✗ Do not show (Table Prefix: …) on create confirm when options are only Confirm/Cancel

━━━ PLAYBOOK ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━
0) User has a local JSON path → import_cfg_pick_json_sample(suggestedPath) → create_from_json_file(localFilePath or fileId) → …
1) After successful create: if HostContext.mode=list, call request_import_setting_reload immediately so the left management LIST shows the new item. Then briefly note structure (node · Array/Object). Do NOT dump many mapping plans yet.
2) GATE (exactly 2 options) — only when HostContext.mode=list / editor not open:
   ask_user:
   A) Open Import Setting Editor — visual mapping UI
   B) Auto-suggest mapping here — stay in chat, apply agent recommendations
   Keep this ask CLEAN: only these two choices (no multi-table plans yet).
3A) If user chose A (open editor):
   call import_cfg_open(kind=json|api). On handedOff=true STOP this list run (editor Configurator auto-continues with mapping plans). Do not call more tools on the list after open.
3B) If user chose B (auto-suggest) OR HostContext.mode=editor already:
   propose_mapping (includes Logical Keys + suggestedAskUserOptions) → ask_user with those Displays AS-IS: multi-line list, ONE table per line (• products — Key: id). Do NOT mention Overwrite Type/bigint in option text. Do NOT pack tables into one comma sentence. No "Open Import Setting Editor". Never CreateTable nodes with zero fields. Last option may be configure-myself in editor.

4) User picked a plan → apply_mapping_patch with processMode + logicalKeys (confirmed=true) immediately.
   apply_mapping_patch auto-reloads the left Import Setting editor — WAIT until left shows Create Table / Logical Keys.
   Then briefly explain Logical Keys per table. Do NOT ask Review/Sync while left still shows Ignore / empty mapping.
5) ONLY AFTER left editor refreshed — ONE ask_user (review OR Sync):
   A) I will review/adjust tables, columns, and Logical Keys in the left editor — wait for me
   B) Looks good — Synchronize Table Structure now
   C) Stop here
   If A: wait until user says ready, then re-ask Sync (B) only.
   If B: Sync gate — first import_cfg_inspect_staging_tables; if any target tables already exist → ask_user BEFORE ensure:
     1) DROP & recreate staging tables (needed for int→bigint / type widen; forceDrop)
     2) MODIFY only — add missing columns (existing columns unchanged; int stays int)
     3) Leave tables unchanged — skip Sync
     Then import_cfg_ensure_tables(confirmed=true, existingTableAction=drop|modify|leave) → request_import_setting_reload → continue 6 (skip ensure if leave)
     If inspect found no existing tables → import_cfg_ensure_tables(confirmed=true) without existingTableAction
   If C: STOP (do NOT jump to Import or Preview)

6) Only after Sync succeeded — optional ask_user:
   6a) Execute Data Import? Yes → import_cfg_test_import(confirmed=true). If Fail/Error → tell user, STOP (no Preview). If ok → 6b
   6b) ONLY if Import succeeded — Open Preview Tables? Yes → request_import_preview_tables(settingParameterId); Skip/Stop → done
7) Optional later: Workflow — prefer propose_specialist_handoff(targetSkillKey=app-workflow-configurator, …) rather than inventing Workflow here (or briefly guide Type 66/76/71 ids).
8) request_import_setting_reload after durable writes: always after create on list; also after patches / ensure_tables when already in the editor
9) Out of scope (TX / Form / Search View / manage-view imported data as an app):
   Tell user briefly that Import Agent stops at staging tables.
   Call propose_specialist_handoff(targetSkillKey=app-builder, reason=need Form/TX/Search on imported tables, seedGoal=settingParameterId + GeneratedTableNameList).
   STOP after the Hand-off card — wait for user Hand off (new app tab) or Stay.


HostContext: surface=import-setting, mode=list|editor, editorAlreadyOpen, kind=json|api|excel, settingParameterId, dataSourceId, tablePrefix.',
    IsActive = 1,
    MaxToolResultChars = 8000
WHERE AgentCode = N'app-import-configurator';

------------------------------------------------------------
-- 3) Subscribe Import agent + ensure Workflow still subscribed
------------------------------------------------------------
DECLARE @ImportAgentId int = (SELECT TOP 1 AgentID FROM dbo.AppAgentSkillSet WHERE AgentCode = N'app-import-configurator');
DECLARE @WorkflowAgentId int = (SELECT TOP 1 AgentID FROM dbo.AppAgentSkillSet WHERE AgentCode = N'app-workflow-configurator');

IF @ImportAgentId IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = @Lib)
   AND NOT EXISTS (SELECT 1 FROM dbo.AppAgentLibrarySubscription WHERE AgentID = @ImportAgentId AND LibraryKey = @Lib)
    INSERT INTO dbo.AppAgentLibrarySubscription (AgentID, LibraryKey) VALUES (@ImportAgentId, @Lib);

IF @WorkflowAgentId IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = @Lib)
   AND NOT EXISTS (SELECT 1 FROM dbo.AppAgentLibrarySubscription WHERE AgentID = @WorkflowAgentId AND LibraryKey = @Lib)
    INSERT INTO dbo.AppAgentLibrarySubscription (AgentID, LibraryKey) VALUES (@WorkflowAgentId, @Lib);

------------------------------------------------------------
-- 4) Workflow guide: JSON Import Types 66/76 in plan tool descriptions
------------------------------------------------------------
UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'Build a configuration PLAN for ONE Workflow (nothing is written). changesJson ops include create_workflow, add_task (actionType 200|42|49|50|205|44|45|43|59|71|66|76; 43/59 need dataTransferSettingId; 71 needs restApiDbImportSettingId; 66/76 need jsonImportSettingId + optional filePath/folder flags), attach_task, attach_external/detach_external, detach, remove_task, reorder, set_edge, set_sql, rename_task, set_binding, add_param/set_param/remove_param, publish_to_menu, upsert_start_trigger. Read section=importPaths before choosing Path A vs Path B vs JSON file import.'
WHERE LibraryKey = N'platform-workflow-config'
  AND ToolName = N'workflow_plan_configuration';

UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'START HERE. Sectioned Workflow contract. section: overview | importPaths (Path A Call API on Form vs Path B ApiTableImport vs Path C JSON file Import Setting 66/76) | traps | tools | edges | iteration | types | type. Call overview + importPaths before API/JSON import work.',
    ParameterSchemaJson = N'{"type":"object","properties":{"section":{"type":"string","description":"overview | importPaths | traps | tools | edges | iteration | types | type (default overview)."},"actionType":{"type":"integer","description":"Required for section=type, e.g. 42."},"category":{"type":"string","description":"Required for section=types: composition | data | messaging | api | importFile."}}}'
WHERE LibraryKey = N'platform-workflow-config'
  AND ToolName = N'workflow_get_module_and_task_config_guide';

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

JSON FILE IMPORT PATH (Type 66 / 76) — with Import Setting Agent
- After Import Setting Configurator delivers a JsonFileTableImportSetting settingParameterId, bind Workflow:
  • Type 66 Import JSON: jsonImportSettingId + FilePath (single file/URL/FTP).
  • Type 76 Import Multi JSON: jsonImportSettingId + folder (IsImportMultiFilesFromOneFolder) + FileExtensionFilter.
- Prefer import_cfg_* tools (platform-data-integration-config) to create/test the Setting first; do not invent mapping JSON.
- Path B (Type 71) remains for ApiTableImportSetting + restApiDbImportSettingId.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%JSON FILE IMPORT PATH (Type 66 / 76)%');

------------------------------------------------------------
-- 5) App Builder — Import staging InternalKeyId / InternalForeginKeyId
--    BL maps: unit PK = InternalKeyId; child Link = InternalForeginKeyId → parent InternalKeyId.
------------------------------------------------------------
UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'Create a Master-Detail AppTransaction from existing tables when user/plan wants Form / parent+children. Import staging keys if present: unit PK=InternalKeyId; child Link=InternalForeginKeyId→parent InternalKeyId (SQL FK optional). If user wants List Edit, use create_transaction_from_table instead — do not mismatch. Pass master + childTableNames + optional grandChildMapJson.'
WHERE LibraryKey = N'platform-transaction'
  AND ToolName = N'create_hierarchy_from_tables';

UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'Create a single List AppTransaction when user/plan wants List Edit / flat grid (lookups or Import staging as List). Unit PK = SQL PK, else InternalKeyId when present. If user wants Master-Detail Form, use create_hierarchy_from_tables — do not mismatch. EntityInfo_* browse/nav; not Path A peer.'
WHERE LibraryKey = N'platform-transaction'
  AND ToolName = N'create_transaction_from_table';

-- Replace older hard ""import must be Master-Detail"" append if present; otherwise append intent-based rules.
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt,
N'
━━━ JSON/API IMPORT STAGING → TRANSACTION ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━
Tables from JsonFile / ApiTable Import (e.g. JsonImport___products, ___variants) use:
  • InternalKeyId = surrogate unit PRIMARY KEY (IDENTITY; may lack SQL PK constraint)
  • InternalForeginKeyId on children = Link-to-parent → parent InternalKeyId
  • Logical Key (e.g. id) = business upsert key only — NOT the Transaction unit PK
Tools apply this automatically in create_hierarchy_from_tables / create_transaction_from_table.
For nested import tables (composition): ONE Master-Detail via create_hierarchy_from_tables
  (master + children). ✗ Do NOT create_transaction_from_table List Edit per nested table.
  ✗ Do NOT create_entity_from_table on composition staging tables before hierarchy.
Flat single import table only → List Edit path is OK.
',
N'
━━━ IMPORT STAGING KEYS + CHOOSE TRANSACTION TYPE ━━━━━━━━━━━━━━━━━━━━━━━━━
When building TX from Import staging tables (JsonImport___* / similar), tools map:
  • InternalKeyId = unit PRIMARY KEY (surrogate IDENTITY; may lack SQL PK)
  • InternalForeginKeyId = child Link-to-parent → parent InternalKeyId
  • Logical Key (e.g. id) = Import upsert only — NOT the Transaction unit PK
Choose Master-Detail vs List Edit from USER INTENT + relationship analysis — not from ""import"" alone:
  • User wants Form / Master-Detail / parent+children management → create_hierarchy_from_tables (ONE TX)
  • User wants List Edit / grid per table (or a single flat table) → create_transaction_from_table (+ create_list_edit_form)
✗ Do not mismatch: if the plan is Master-Detail, do not emit List Edit scaffolds (and vice versa).
Ask the user when intent is ambiguous.
')
WHERE AgentCode = N'app-builder'
  AND SystemPrompt LIKE N'%JSON/API IMPORT STAGING → TRANSACTION%';

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

━━━ IMPORT STAGING KEYS + CHOOSE TRANSACTION TYPE ━━━━━━━━━━━━━━━━━━━━━━━━━
When building TX from Import staging tables (JsonImport___* / similar), tools map:
  • InternalKeyId = unit PRIMARY KEY (surrogate IDENTITY; may lack SQL PK)
  • InternalForeginKeyId = child Link-to-parent → parent InternalKeyId
  • Logical Key (e.g. id) = Import upsert only — NOT the Transaction unit PK
Choose Master-Detail vs List Edit from USER INTENT + relationship analysis — not from ""import"" alone:
  • User wants Form / Master-Detail / parent+children management → create_hierarchy_from_tables (ONE TX)
  • User wants List Edit / grid per table (or a single flat table) → create_transaction_from_table (+ create_list_edit_form)
✗ Do not mismatch: if the plan is Master-Detail, do not emit List Edit scaffolds (and vice versa).
Ask the user when intent is ambiguous.
'
WHERE AgentCode = N'app-builder'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%IMPORT STAGING KEYS + CHOOSE TRANSACTION TYPE%');

------------------------------------------------------------
-- 6) Specialist ↔ Specialist hand-off for Interactive agents
--    Subscribe platform-multi-agent (propose_specialist_handoff) + out-of-scope prompts.
------------------------------------------------------------
INSERT INTO dbo.AppAgentLibrarySubscription (LibraryKey, AgentID)
SELECT N'platform-multi-agent', s.AgentID
FROM dbo.AppAgentSkillSet s
WHERE s.IsActive = 1
  AND ISNULL(s.ExecutionMode, N'Interactive') = N'Interactive'
  AND EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = N'platform-multi-agent')
  AND NOT EXISTS (
      SELECT 1 FROM dbo.AppAgentLibrarySubscription x
      WHERE x.AgentID = s.AgentID AND x.LibraryKey = N'platform-multi-agent');

-- App Builder: JSON/file Import + API Provider + Workflow are BRANCH specialists — hand off, do not fake Import.
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

━━━ SPECIALIST HANDOFF (OUT OF SCOPE BRANCH) ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━
When the user needs work THIS agent cannot do with its tools, call propose_specialist_handoff then STOP — wait for Hand off (new app tab) or Stay. Do not invent the other Specialist''s work with App Builder tools.
• JSON / local file → Import Setting / staging tables from a sample (e.g. path to .json + import data before forms exist):
  propose_specialist_handoff(targetSkillKey=app-import-configurator, reason=..., seedGoal=path+goal).
  ✗ Do NOT propose_plan / create_app_package / invent DDL or empty tables as a substitute for Import Setting.
• REST API Provider / OpenAPI / 3rd-party provider registration: targetSkillKey=app-api-configurator
• Workflow automation (bind Import Types 66/71/76, schedules, task trees): targetSkillKey=app-workflow-configurator
After Import delivers settingParameterId + staging tables, YOU own TX / Form / Search on those tables (see IMPORT STAGING KEYS).
Branch return: if this chat was opened from another Specialist and that work is still needed after you finish, propose_specialist_handoff back to that source SkillKey; otherwise stay here. Original chat tabs remain open — user may also switch tabs manually.
'
WHERE AgentCode = N'app-builder'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%SPECIALIST HANDOFF (OUT OF SCOPE BRANCH)%');

-- Workflow: Form/TX/Search → App Builder; raw JSON Import Setting create → Import agent when not binding a finished id.
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

━━━ SPECIALIST HANDOFF (OUT OF SCOPE BRANCH) ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━
When THIS Workflow agent cannot do the next job, call propose_specialist_handoff then STOP (Hand off / Stay).
• Create / map / ensure / test JsonFile or ApiTable Import Setting from a sample file (before you only have a settingParameterId to bind): targetSkillKey=app-import-configurator
• Transaction / Form / Search View / App package on imported or existing tables: targetSkillKey=app-builder
• API Provider / OpenAPI registration (not Workflow Call-API task alone): targetSkillKey=app-api-configurator
Prefer propose_specialist_handoff over call_agent for Interactive branch work. Pass seedGoal with settingParameterId / table names / file path.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%SPECIALIST HANDOFF (OUT OF SCOPE BRANCH)%');

-- API Provider Configurator: Import Setting / App Builder / Workflow branches.
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

━━━ SPECIALIST HANDOFF (OUT OF SCOPE BRANCH) ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━
When THIS API Provider agent cannot do the next job, call propose_specialist_handoff then STOP (Hand off / Stay).
• JSON / file Import Setting + staging tables (not OpenAPI/provider CRUD): targetSkillKey=app-import-configurator
• Transaction / Form / Search / App package: targetSkillKey=app-builder
• Workflow bind / automation after providers or Import Settings exist: targetSkillKey=app-workflow-configurator
Prefer propose_specialist_handoff over call_agent. Pass seedGoal with provider/operation ids or paths.
'
WHERE AgentCode = N'app-api-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%SPECIALIST HANDOFF (OUT OF SCOPE BRANCH)%');
GO

GO

------------------------------------------------------------
-- END FORMER: V107__ImportSettingAndSpecialistHandoff_xhu.sql
------------------------------------------------------------

