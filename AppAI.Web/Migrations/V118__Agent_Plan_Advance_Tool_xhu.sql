-- V118: Workflow agent_plan_advance + Import CREATE auto-sample / api_cfg_open / resolve_api
-- 1) LLM-driven agent_plan_advance (Reuse Import → advance Current, not force API Hand-off)
-- 2) api_cfg_open, import_cfg_resolve_api_for_create, Import agent API-library subscribe

SET NOCOUNT ON;
GO

------------------------------------------------------------
-- A) Workflow Config Agent — agent_plan_advance
------------------------------------------------------------
DECLARE @Lib nvarchar(100) = N'platform-workflow-config';
DECLARE @Type nvarchar(300) = N'App.BL.AIAgent.GenericAgent.Plugins.AgentPlanAdvancePlugin';

IF OBJECT_ID(N'dbo.AppAgentLibraryTool', N'U') IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = @Lib)
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM dbo.AppAgentLibraryTool
        WHERE LibraryKey = @Lib AND ToolName = N'agent_plan_advance')
    BEGIN
        INSERT INTO dbo.AppAgentLibraryTool
            (LibraryKey, ToolName, ToolDescription, ParameterSchemaJson, ToolType, ToolConfig, IsActive, SortOrder)
        VALUES
        (@Lib, N'agent_plan_advance',
         N'Advance the approved agent-plan Current pointer when THIS chat evidence shows Current is already satisfied (e.g. user Reused Import Setting — parent API already configured). Pass reason (+ optional evidence / toStepIndex). Does NOT open Hand off; after advance continue or propose_specialist_handoff only if the NEW Current still needs that Specialist. Do not use to skip Scaffold.',
         N'{"type":"object","properties":{"reason":{"type":"string","description":"Why Current is satisfied — cite Reuse / binds / parent API"},"evidence":{"type":"string"},"toStepIndex":{"type":"integer","description":"Optional 0-based target > Current"}},"required":["reason"]}',
         N'BuiltIn',
         N'{"TypeName":"' + @Type + N'","MethodName":"AdvancePlan"}',
         1, 25);
    END
    ELSE
    BEGIN
        UPDATE dbo.AppAgentLibraryTool
        SET ToolDescription = N'Advance the approved agent-plan Current pointer when THIS chat evidence shows Current is already satisfied (e.g. user Reused Import Setting — parent API already configured). Pass reason (+ optional evidence / toStepIndex). Does NOT open Hand off; after advance continue or propose_specialist_handoff only if the NEW Current still needs that Specialist. Do not use to skip Scaffold.',
            ParameterSchemaJson = N'{"type":"object","properties":{"reason":{"type":"string","description":"Why Current is satisfied — cite Reuse / binds / parent API"},"evidence":{"type":"string"},"toStepIndex":{"type":"integer","description":"Optional 0-based target > Current"}},"required":["reason"]}',
            ToolConfig = N'{"TypeName":"' + @Type + N'","MethodName":"AdvancePlan"}',
            IsActive = 1,
            SortOrder = 25
        WHERE LibraryKey = @Lib AND ToolName = N'agent_plan_advance';
    END
END
GO

/* Soft prompt nudge on Workflow agent (once) */
IF OBJECT_ID(N'dbo.AppAgent', N'U') IS NOT NULL
BEGIN
    IF EXISTS (
        SELECT 1 FROM dbo.AppAgent
        WHERE AgentCode = N'app-workflow-configurator'
          AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%agent_plan_advance%'))
    BEGIN
        UPDATE dbo.AppAgent
        SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

AGENT PLAN ADVANCE (LLM-driven)
- After the user Reuses existing Import Settings, parent APIs are already configured — call agent_plan_advance(reason=…) instead of Hand off to API Provider.
- Do not treat plan ownerSkillKey as a mandatory Hand-off script; decide from chat evidence (Reuse / binds / tool results).
- Only propose_specialist_handoff when that Specialist work is still missing. Never re-Approve the trunk plan on a leaf Agent.'
        WHERE AgentCode = N'app-workflow-configurator';
    END
END
GO

------------------------------------------------------------
-- B) api_cfg_open on platform-api-integration-config
------------------------------------------------------------
DECLARE @ApiLib nvarchar(100) = N'platform-api-integration-config';
DECLARE @ApiPlugin nvarchar(300) = N'App.BL.AIAgent.GenericAgent.Plugins.ApiIntegrationConfigPlugin';

IF OBJECT_ID(N'dbo.AppAgentLibraryTool', N'U') IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = @ApiLib)
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM dbo.AppAgentLibraryTool
        WHERE LibraryKey = @ApiLib AND ToolName = N'api_cfg_open')
    BEGIN
        INSERT INTO dbo.AppAgentLibraryTool
            (LibraryKey, ToolName, ToolDescription, ParameterSchemaJson, ToolType, ToolConfig, IsActive, SortOrder)
        VALUES
        (@ApiLib, N'api_cfg_open',
         N'Host tool: open Third-Party API editor for settingParameterId. Use when Import CREATE cannot live-capture sample and user chose to manually fix the existing API. After opened=true STOP until user Saves; then api_cfg_capture_sample → import_cfg_create_from_api.',
         N'{"type":"object","properties":{"settingParameterId":{"type":"integer","description":"API Operation SettingParameterId"}},"required":["settingParameterId"]}',
         N'BuiltIn',
         N'{"TypeName":"' + @ApiPlugin + N'","MethodName":"OpenApiEditor"}',
         1, 41);
    END
    ELSE
    BEGIN
        UPDATE dbo.AppAgentLibraryTool
        SET ToolDescription = N'Host tool: open Third-Party API editor for settingParameterId. Use when Import CREATE cannot live-capture sample and user chose to manually fix the existing API. After opened=true STOP until user Saves; then api_cfg_capture_sample → import_cfg_create_from_api.',
            ParameterSchemaJson = N'{"type":"object","properties":{"settingParameterId":{"type":"integer","description":"API Operation SettingParameterId"}},"required":["settingParameterId"]}',
            ToolConfig = N'{"TypeName":"' + @ApiPlugin + N'","MethodName":"OpenApiEditor"}',
            IsActive = 1,
            SortOrder = 41
        WHERE LibraryKey = @ApiLib AND ToolName = N'api_cfg_open';
    END
END
GO

------------------------------------------------------------
-- C) import_cfg_resolve_api_for_create + create_from_api description
------------------------------------------------------------
DECLARE @ImportLib nvarchar(100) = N'platform-data-integration-config';
DECLARE @ImportPlugin nvarchar(300) = N'App.BL.AIAgent.GenericAgent.Plugins.ApiTableImportConfigPlugin';

IF OBJECT_ID(N'dbo.AppAgentLibraryTool', N'U') IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = @ImportLib)
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM dbo.AppAgentLibraryTool
        WHERE LibraryKey = @ImportLib AND ToolName = N'import_cfg_resolve_api_for_create')
    BEGIN
        INSERT INTO dbo.AppAgentLibraryTool
            (LibraryKey, ToolName, ToolDescription, ParameterSchemaJson, ToolType, ToolConfig, IsActive, SortOrder)
        VALUES
        (@ImportLib, N'import_cfg_resolve_api_for_create',
         N'CREATE mode: resolve LIVE ApiOperation by user/handoff API URL (not ParentOperationId from leftover Import Settings). Returns apiOperationId + hasSample + url. Prefer hasSample=true then create_from_api (auto-captures sample when empty).',
         N'{"type":"object","properties":{"apiUrl":{"type":"string","description":"List/Detail API URL from handoff / user"},"take":{"type":"integer"}},"required":["apiUrl"]}',
         N'BuiltIn',
         N'{"TypeName":"' + @ImportPlugin + N'","MethodName":"ResolveApiForCreate"}',
         1, 35);
    END

    UPDATE dbo.AppAgentLibraryTool
    SET ToolDescription = N'Create NEW ApiTableImportSetting from a LIVE ApiOperation (pass apiOperationId or apiUrl). Auto live-captures sample when empty. On CREATE: forbidden to use ParentOperationId from list_settings leftovers. Preview → ask_user → confirmed=true.',
        ParameterSchemaJson = N'{"type":"object","properties":{"apiOperationId":{"type":"integer"},"apiUrl":{"type":"string"},"importToExistingTable":{"type":"boolean"},"createTables":{"type":"boolean"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}}}'
    WHERE LibraryKey = @ImportLib AND ToolName = N'import_cfg_create_from_api';
END
GO

------------------------------------------------------------
-- D) Import Setting Agent: subscribe API config library
------------------------------------------------------------
DECLARE @ImportAgentId int = (
    SELECT TOP 1 AgentID FROM dbo.AppAgentSkillSet WHERE AgentCode = N'app-import-configurator');
DECLARE @ApiLib2 nvarchar(100) = N'platform-api-integration-config';

IF @ImportAgentId IS NOT NULL
   AND OBJECT_ID(N'dbo.AppAgentLibrarySubscription', N'U') IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = @ApiLib2)
   AND NOT EXISTS (
       SELECT 1 FROM dbo.AppAgentLibrarySubscription
       WHERE AgentID = @ImportAgentId AND LibraryKey = @ApiLib2)
BEGIN
    INSERT INTO dbo.AppAgentLibrarySubscription (AgentID, LibraryKey)
    VALUES (@ImportAgentId, @ApiLib2);
END
GO

-- Exclude heavy / non-CREATE API tools from Import agent (keep list/get/upsert/capture/open)
IF OBJECT_ID(N'dbo.AppAgentToolExclusion', N'U') IS NOT NULL
BEGIN
    DECLARE @ImportAgentId2 int = (
        SELECT TOP 1 AgentID FROM dbo.AppAgentSkillSet WHERE AgentCode = N'app-import-configurator');

    IF @ImportAgentId2 IS NOT NULL
    BEGIN
        INSERT INTO dbo.AppAgentToolExclusion (LibraryKey, ToolName, AgentID)
        SELECT N'platform-api-integration-config', v.ToolName, @ImportAgentId2
        FROM (VALUES
            (N'api_cfg_delete_api'),
            (N'api_cfg_batch_delete_apis'),
            (N'api_cfg_delete_provider'),
            (N'api_cfg_upsert_provider'),
            (N'api_cfg_create_from_datamodel'),
            (N'api_cfg_create_from_search'),
            (N'api_cfg_create_sql_query'),
            (N'api_cfg_create_tx_simple_query'),
            (N'api_cfg_list_sp_catalog'),
            (N'api_cfg_create_from_sp_batch'),
            (N'api_cfg_create_excel_import'),
            (N'api_cfg_api_where_used'),
            (N'api_cfg_test_api'),
            (N'openapi_list'),
            (N'openapi_get'),
            (N'openapi_list_selectable'),
            (N'openapi_upsert'),
            (N'openapi_delete'),
            (N'openapi_set_published'),
            (N'openapi_regenerate'),
            (N'request_api_mgmt_reload')
        ) v(ToolName)
        WHERE EXISTS (
            SELECT 1 FROM dbo.AppAgentLibraryTool t
            WHERE t.LibraryKey = N'platform-api-integration-config' AND t.ToolName = v.ToolName)
          AND NOT EXISTS (
            SELECT 1 FROM dbo.AppAgentToolExclusion x
            WHERE x.AgentID = @ImportAgentId2
              AND x.LibraryKey = N'platform-api-integration-config'
              AND x.ToolName = v.ToolName);
    END
END
GO
