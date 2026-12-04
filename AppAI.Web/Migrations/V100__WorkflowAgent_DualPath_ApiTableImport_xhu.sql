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
