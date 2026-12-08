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
