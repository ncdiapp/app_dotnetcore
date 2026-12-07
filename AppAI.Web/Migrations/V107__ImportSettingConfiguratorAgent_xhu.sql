-- V107: Import Setting Configurator Agent (app-import-configurator)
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
 N'Host tool: open browser file picker, upload JSON as AppFile, return fileId. When user names a local/Downloads file, call THIS — never ask to paste JSON. Then import_cfg_create_from_json_file(fileId).',
 N'{"type":"object","properties":{}}'),
(N'import_cfg_create_from_json_file', N'CreateFromJsonFile', 45,
 N'Create JsonFileTableImportSetting from fileId (preferred after pick), localFilePath on APP server, or small sampleJson. Preview → ask_user → confirmed=true.',
 N'{"type":"object","properties":{"fileId":{"type":"integer"},"localFilePath":{"type":"string"},"sampleJson":{"type":"string"},"tablePrefix":{"type":"string"},"dataSourceId":{"type":"integer"},"createTables":{"type":"boolean"},"actionCode":{"type":"string"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}}}'),
(N'import_cfg_propose_mapping', N'ProposeMapping', 50,
 N'Propose ProcessMode patches. BEFORE ask_user show node tree (node/kind/mode) in chat — not opaque Standard/Full labels. Options must name nodes; optional open_editor_refine. Then apply_mapping_patch.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"preference":{"type":"string"}},"required":["settingParameterId"]}'),
(N'import_cfg_apply_mapping_patch', N'ApplyMappingPatch', 55,
 N'Apply mapping patches (processMode, rollUpToParentNodeName, tablePrefix, columns). Preview → ask_user → confirmed=true.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"patchesJson":{"type":"string"},"tablePrefix":{"type":"string"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}},"required":["settingParameterId"]}'),
(N'import_cfg_reset_from_sample', N'ResetFromSample', 60,
 N'Regenerate SchemaDataSetMapping from JsonSampleData. Preview → ask_user → confirmed=true.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}},"required":["settingParameterId"]}'),
(N'import_cfg_update_sample', N'UpdateSample', 65,
 N'Replace JsonSampleData from sampleJson or fileId. Preview → ask_user → confirmed=true.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"sampleJson":{"type":"string"},"fileId":{"type":"integer"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}},"required":["settingParameterId"]}'),
(N'import_cfg_ensure_tables', N'EnsureTables', 70,
 N'Create/alter staging tables. forceDrop drops first. Preview → ask_user → confirmed=true.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"forceDrop":{"type":"boolean"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}},"required":["settingParameterId"]}'),
(N'import_cfg_drop_staging_tables', N'DropStagingTables', 75,
 N'DROP staging tables. Destructive. Preview → ask_user → confirmed=true.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}},"required":["settingParameterId"]}'),
(N'import_cfg_test_import', N'TestImport', 80,
 N'Test import JSON (sample/filePath/folderPath) or API (query/path). Writes tables. Preview → ask_user → confirmed=true.',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"queryParamsJson":{"type":"string"},"pathParamsJson":{"type":"string"},"filePath":{"type":"string"},"folderPath":{"type":"string"},"ftpUserName":{"type":"string"},"ftpPassword":{"type":"string"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}},"required":["settingParameterId"]}'),
(N'import_cfg_open', N'OpenImportSetting', 85,
 N'Open Import Setting EDITOR after setting exists; continues same Configurator chat. Prefer after create + mapping choice (or user asks to refine visually).',
 N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"kind":{"type":"string"}}}'),
(N'request_import_setting_reload', N'RequestImportSettingReload', 90,
 N'Host tool: reload Import Setting editor after durable writes. Soft no-op outside dock.',
 N'{"type":"object","properties":{}}'),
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
✓ Aggregate To Parent MUST set rollUpToParentNodeName (parent node path) via apply_mapping_patch
✓ From a user file / Downloads path: call import_cfg_pick_json_sample (browser upload → fileId) then import_cfg_create_from_json_file(fileId). NEVER ask the user to paste JSON content.
✓ Keep JsonSampleData small; bulk test uses filePath/folderPath — do not paste 50MB into sample
✓ Drop / forceDrop / full test: always NeedsConfirm
✗ Do not invent setting ids — read tools or ask_user
✗ Do not claim success unless tool returned ok=true
✗ Do not ask_user for pasted file contents when import_cfg_pick_json_sample is available

━━━ PLAYBOOK ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━
0) User has a local JSON file → import_cfg_pick_json_sample → create_from_json_file(fileId) → …
1) Analyze sample (import_cfg_analyze_sample / get_mapping_summary). In chat, show a SHORT structure tree: node · Object/Array · suggested ProcessMode · one-line reason. Do NOT ask_user with only "Standard" vs "Full".
2) propose_mapping → ask_user with CONCRETE options that name nodes (e.g. "products+variants+options CreateTable; images Ignore") plus optional "open_editor_refine".
3) apply_mapping_patch → ensure_tables (forceDrop if recreating) → test_import
4) Editor handoff: AFTER settingParameterId exists and a plan is chosen (or user asks to fine-tune), call import_cfg_open(kind=json|api) — dock opens Import Setting Editor and CONTINUES this same chat. Prefer open after create+patch so the left pane shows the mapping UI while you keep configuring.
5) Optional: Workflow next step (JSON 66/76 jsonImportSettingId; API 71 restApiDbImportSettingId)
6) request_import_setting_reload after durable writes when already in the editor

HostContext may include surface=import-setting, kind=json|api|excel, settingParameterId, dataSourceId, tablePrefix.',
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
✓ Aggregate To Parent MUST set rollUpToParentNodeName (parent node path) via apply_mapping_patch
✓ From a user file / Downloads path: call import_cfg_pick_json_sample (browser upload → fileId) then import_cfg_create_from_json_file(fileId). NEVER ask the user to paste JSON content.
✓ Keep JsonSampleData small; bulk test uses filePath/folderPath — do not paste 50MB into sample
✓ Drop / forceDrop / full test: always NeedsConfirm
✗ Do not invent setting ids — read tools or ask_user
✗ Do not claim success unless tool returned ok=true
✗ Do not ask_user for pasted file contents when import_cfg_pick_json_sample is available

━━━ PLAYBOOK ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━
0) User has a local JSON file → import_cfg_pick_json_sample → create_from_json_file(fileId) → …
1) Analyze sample (import_cfg_analyze_sample / get_mapping_summary). In chat, show a SHORT structure tree: node · Object/Array · suggested ProcessMode · one-line reason. Do NOT ask_user with only "Standard" vs "Full".
2) propose_mapping → ask_user with CONCRETE options that name nodes (e.g. "products+variants+options CreateTable; images Ignore") plus optional "open_editor_refine".
3) apply_mapping_patch → ensure_tables (forceDrop if recreating) → test_import
4) Editor handoff: AFTER settingParameterId exists and a plan is chosen (or user asks to fine-tune), call import_cfg_open(kind=json|api) — dock opens Import Setting Editor and CONTINUES this same chat. Prefer open after create+patch so the left pane shows the mapping UI while you keep configuring.
5) Optional: Workflow next step (JSON 66/76 jsonImportSettingId; API 71 restApiDbImportSettingId)
6) request_import_setting_reload after durable writes when already in the editor

HostContext may include surface=import-setting, kind=json|api|excel, settingParameterId, dataSourceId, tablePrefix.',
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
GO
