-- Normal tenant upgrade: repair Workflow capabilities on existing AND newly provisioned tenants.
-- Do not edit/rely on re-running historical migrations (V095/V118 exclusions are already applied).
SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;

    DECLARE @ApiLib NVARCHAR(100) = N'platform-api-integration-config';
    DECLARE @Plugin NVARCHAR(300) = N'App.BL.AIAgent.GenericAgent.Plugins.ApiIntegrationConfigPlugin';
    IF NOT EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = @ApiLib)
        INSERT dbo.AppAgentToolLibrary (LibraryKey, DomainKey, LibraryName, Description, ToolCategory, IsActive)
        VALUES (@ApiLib, N'platform', N'BuiltIn: API Management Config', N'Configure providers and API operations.', N'BuiltIn', 1);

    -- Restore missing/inactive core registrations, as well as subscriptions and exclusions.
    DECLARE @Required TABLE (ToolName NVARCHAR(200) PRIMARY KEY, MethodName NVARCHAR(100), Description NVARCHAR(MAX), SchemaJson NVARCHAR(MAX));
    INSERT @Required VALUES
    (N'api_cfg_list_providers', N'ListProviders', N'List persisted providers, with secrets redacted.',
     N'{"type":"object","properties":{"includeApis":{"type":"boolean"},"includeAppBuiltIn":{"type":"boolean"}}}'),
    (N'api_cfg_get_provider', N'GetProvider', N'Get a persisted provider and its API summaries. Secrets redacted.',
     N'{"type":"object","properties":{"providerId":{"type":"integer"}},"required":["providerId"]}'),
    (N'api_cfg_upsert_provider', N'UpsertProvider', N'Create/update a third-party provider. dtoJson: name, internalCode, restApiUrl, environmentVariables. Resolve by internalCode/name on create. Preview then confirmed=true. Use the returned providerId; never guess IDs.',
     N'{"type":"object","properties":{"providerId":{"type":"integer"},"dtoJson":{"type":"string"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}},"required":["dtoJson"]}'),
    (N'api_cfg_list_apis', N'ListApis', N'List registered API operations. Prefer urlContains to resolve the user URL.',
     N'{"type":"object","properties":{"providerId":{"type":"integer"},"query":{"type":"string"},"urlContains":{"type":"string"},"take":{"type":"integer"}}}'),
    (N'api_cfg_get_api', N'GetApi', N'Get saved API configuration and sample, with secrets redacted.',
     N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"actionCode":{"type":"string"}}}'),
    (N'api_cfg_upsert_api', N'UpsertApi', N'Create/update API operation. dtoJson: providerId, actionCode, httpMethod (Get|Post|Put|Delete), apiConfig:{apiUrl,method,headers,queryParams,pathParams}. Use an existing providerId from list/upsert_provider. Preview then confirmed=true. Capture a real sample next; never invent response JSON.',
     N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"dtoJson":{"type":"string"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"},"duplicateDecision":{"type":"string"},"reuseSettingParameterId":{"type":"integer"}},"required":["dtoJson"]}'),
    (N'api_cfg_capture_sample', N'CaptureSample', N'Live Send Request using saved API config; persist sample/schema. Required before creating an API Import Setting. Preview then confirmed=true.',
     N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"actionCode":{"type":"string"},"idsJson":{"type":"string"},"samplePayloadJson":{"type":"string"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}}}'),
    (N'api_cfg_open', N'OpenApiEditor', N'Open saved API in the editor when the user chooses manual editing. Wait for Save before capturing a sample.',
     N'{"type":"object","properties":{"settingParameterId":{"type":"integer"}},"required":["settingParameterId"]}'),
    (N'api_cfg_test_api', N'TestApi', N'Test saved API parameters (legacy/staging). Use capture_sample for live response structure. Preview then confirmed=true for non-simulate runs.',
     N'{"type":"object","properties":{"settingParameterId":{"type":"integer"},"actionCode":{"type":"string"},"isSimulate":{"type":"boolean"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}}}');

    UPDATE t SET IsActive = 1, ToolType = N'BuiltIn',
        ToolConfig = N'{"TypeName":"' + @Plugin + N'","MethodName":"' + r.MethodName + N'"}'
    FROM dbo.AppAgentLibraryTool AS t JOIN @Required AS r ON r.ToolName = t.ToolName
    WHERE t.LibraryKey = @ApiLib;
    INSERT dbo.AppAgentLibraryTool (LibraryKey, ToolName, ToolDescription, ParameterSchemaJson, ToolType, ToolConfig, IsActive, SortOrder)
    SELECT @ApiLib, r.ToolName, r.Description, r.SchemaJson, N'BuiltIn',
           N'{"TypeName":"' + @Plugin + N'","MethodName":"' + r.MethodName + N'"}', 1, 30
    FROM @Required AS r
    WHERE NOT EXISTS (SELECT 1 FROM dbo.AppAgentLibraryTool AS t WITH (UPDLOCK, HOLDLOCK)
                      WHERE t.LibraryKey = @ApiLib AND t.ToolName = r.ToolName);

    DECLARE @HandoffDescription NVARCHAR(MAX) = N'Propose confirmed Hand-off to the specialist that owns a required capability missing here. For a blocked prerequisite pass requiredToolName: platform verifies it is absent here and registered on the target, allowing a related nested specialist before the caller finishes. Carry original goal, blocker, known IDs and remaining work. Do not hand off normal API/Import work when local tools exist. Runtime errors alone do not mean tools are missing. returnToCaller=true only after completing this branch. STOP after proposing.';
    UPDATE dbo.AppAgentLibraryTool
    SET ToolDescription = @HandoffDescription, IsActive = 1,
        ParameterSchemaJson = JSON_MODIFY(CASE WHEN ISJSON(ParameterSchemaJson) = 1 THEN ParameterSchemaJson
            ELSE N'{"type":"object","properties":{"targetSkillKey":{"type":"string"},"reason":{"type":"string"},"seedGoal":{"type":"string"},"returnToCaller":{"type":"boolean"}}}' END, '$.properties.requiredToolName',
            JSON_QUERY(N'{"type":"string","description":"Exact missing tool for prerequisite recovery. Must be absent from this turn and registered on the target specialist."}'))
    WHERE ToolName = N'propose_specialist_handoff'
      AND LibraryKey IN (N'platform-multi-agent', N'platform-data-integration-config');

    IF NOT EXISTS (SELECT 1 FROM dbo.AppAgentLibraryTool WHERE LibraryKey = N'platform-multi-agent' AND ToolName = N'propose_specialist_handoff')
        INSERT dbo.AppAgentLibraryTool (LibraryKey, ToolName, ToolDescription, ParameterSchemaJson, ToolType, ToolConfig, IsActive, SortOrder)
        VALUES (N'platform-multi-agent', N'propose_specialist_handoff', @HandoffDescription,
            N'{"type":"object","properties":{"targetSkillKey":{"type":"string"},"reason":{"type":"string"},"seedGoal":{"type":"string"},"returnToCaller":{"type":"boolean"},"requiredToolName":{"type":"string"}},"required":["reason"]}',
            N'BuiltIn', N'{"TypeName":"App.BL.AIAgent.GenericAgent.SpecialistHandoffPlugin","MethodName":"ProposeSpecialistHandoff"}', 1, 20);

    UPDATE dbo.AppAgentToolLibrary SET IsActive = 1
    WHERE LibraryKey IN (@ApiLib, N'platform-data-integration-config', N'platform-multi-agent');

    INSERT dbo.AppAgentLibrarySubscription (AgentID, LibraryKey)
    SELECT a.AgentID, l.LibraryKey FROM dbo.AppAgentSkillSet AS a
    CROSS JOIN dbo.AppAgentToolLibrary AS l
    WHERE a.AgentCode IN (N'app-workflow-configurator', N'app-import-configurator')
      AND l.LibraryKey IN (@ApiLib, N'platform-data-integration-config', N'platform-multi-agent')
      AND NOT EXISTS (SELECT 1 FROM dbo.AppAgentLibrarySubscription AS s WITH (UPDLOCK, HOLDLOCK)
                      WHERE s.AgentID = a.AgentID AND s.LibraryKey = l.LibraryKey);

    DELETE x FROM dbo.AppAgentToolExclusion AS x
    JOIN dbo.AppAgentSkillSet AS a ON a.AgentID = x.AgentID
    WHERE (a.AgentCode = N'app-workflow-configurator' AND x.LibraryKey = @ApiLib
           AND x.ToolName IN (SELECT ToolName FROM @Required))
       OR (a.AgentCode = N'app-import-configurator' AND x.LibraryKey = @ApiLib
           AND x.ToolName IN (N'api_cfg_get_provider', N'api_cfg_upsert_provider'))
       OR (a.AgentCode = N'app-workflow-configurator' AND x.LibraryKey = N'platform-data-integration-config'
           AND (x.ToolName LIKE N'import[_]cfg[_]%' OR x.ToolName IN (N'request_import_preview_tables', N'request_import_setting_reload')))
       OR (a.AgentCode IN (N'app-workflow-configurator', N'app-import-configurator')
           AND x.LibraryKey IN (N'platform-multi-agent', N'platform-data-integration-config')
           AND x.ToolName = N'propose_specialist_handoff');

    UPDATE dbo.AppAgentSkillSet
    SET SystemPrompt = COALESCE(SystemPrompt, N'') + N'

[WORKFLOW_INLINE_INTEGRATION_V125]
This section supersedes historical instructions requiring API Provider or Import Setting Hand-off. After the approved Workflow shell exists, complete ordinary provider/API configuration, real sample capture, Import Setting mapping/staging/test and binding directly in this Workflow chat with api_cfg_* / import_cfg_*.
List/find the real provider; create a missing one with api_cfg_upsert_provider and use its returned ID. Never guess IDs, response fields or omit the requested headers/table name. Preserve confirmation, mapping-choice, live-sample and FilePath gates.
API/Import steps are Workflow-owned; Forms, Search, application building and other genuinely unavailable capabilities still use the corresponding specialist. If an old plan names API/Import as its owner, continue that supported work here rather than opening a redundant branch.'
    WHERE AgentCode = N'app-workflow-configurator'
      AND CHARINDEX(N'[WORKFLOW_INLINE_INTEGRATION_V125]', COALESCE(SystemPrompt, N'')) = 0;

    UPDATE dbo.AppAgentSkillSet
    SET SystemPrompt = COALESCE(SystemPrompt, N'') + N'

[SPECIALIST_CAPABILITY_RECOVERY_V125]
If a required operation is missing from the actual tools, propose_specialist_handoff(requiredToolName=exact missing tool) to its registered specialist with the original goal, blocked prerequisite, completed IDs and remaining work. Platform verifies absence here and registration on the target. Do not silently stop, guess IDs, simulate missing tools, or give manual UI instructions as the sole fallback.
A related missing prerequisite may open a nested specialist while this leaf is unfinished, then return and resume. This is not an unrelated new branch. Historical rules against premature successful Return or unrelated branches must not prevent prerequisite recovery. Use returnToCaller=true only when complete.
An available tool failing with a database, permission, HTTP or validation error is a runtime failure, not evidence of a missing tool. Correct a supported cause once or report the actual blocker; do not repeatedly try unchanged arguments or bounce between agents. Keep approval and shell-first/order gates.'
    WHERE IsActive = 1 AND COALESCE(ExecutionMode, 'Interactive') = 'Interactive'
      AND CHARINDEX(N'[SPECIALIST_CAPABILITY_RECOVERY_V125]', COALESCE(SystemPrompt, N'')) = 0;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
