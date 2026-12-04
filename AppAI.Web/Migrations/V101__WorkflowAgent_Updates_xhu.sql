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
