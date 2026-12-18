-- Register deterministic table upsert SQL generation during normal tenant upgrades.
-- A dedicated library grants this tool to the three configurators below without
-- expanding every platform-database subscriber's tool set. Generates SQL only.
SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;

    DECLARE @Library NVARCHAR(100) = N'platform-table-data-sql';
    DECLARE @Tool NVARCHAR(200) = N'generate_table_upsert_sql_from_json_array';
    DECLARE @Description NVARCHAR(MAX) = N'Generate SQL from a local SQL Server table and JSON object array using physical primary keys and types. Updates supplied fields and inserts missing keys. Returns SQL only; does not execute it. Missing fields preserve existing values; explicit null clears. No physical PK is an error. For a sole identity PK, omit ID to insert; a supplied ID must already exist.';
    DECLARE @Parameters NVARCHAR(MAX) = N'{"type":"object","properties":{"tableName":{"type":"string","description":"Existing local table name, optionally schema-qualified."},"jsonArray":{"type":"string","description":"JSON object array as text, including [] for zero rows."}},"required":["tableName","jsonArray"],"additionalProperties":false}';
    DECLARE @Config NVARCHAR(MAX) = N'{"TypeName":"App.BL.AIAgent.GenericAgent.Plugins.TableDataSqlPlugin","MethodName":"GenerateTableUpsertQueryFromJsonArray"}';

    IF NOT EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WITH (UPDLOCK,HOLDLOCK) WHERE LibraryKey = @Library)
        INSERT dbo.AppAgentToolLibrary (LibraryKey,DomainKey,LibraryName,Description,ToolCategory,IsActive)
        VALUES (@Library,N'platform',N'Table Data SQL',N'Generate local table upsert SQL from JSON arrays. Does not execute SQL.',N'BuiltIn',1);

    UPDATE dbo.AppAgentLibraryTool
    SET ToolDescription = @Description, ParameterSchemaJson = @Parameters,
        ToolType = N'BuiltIn', ToolConfig = @Config, IsActive = 1
    WHERE LibraryKey = @Library AND ToolName = @Tool;
    IF @@ROWCOUNT = 0
        INSERT dbo.AppAgentLibraryTool (LibraryKey,ToolName,ToolDescription,ParameterSchemaJson,ToolType,ToolConfig,IsActive,SortOrder)
        VALUES (@Library,@Tool,@Description,@Parameters,N'BuiltIn',@Config,1,10);

    -- Adopt installs where the earlier standalone seed was run; leave other tools intact.
    DELETE FROM dbo.AppAgentLibraryTool
    WHERE LibraryKey = N'platform-database' AND ToolName = @Tool;

    IF OBJECT_ID(N'dbo.AppAgentToolCatalog',N'U') IS NOT NULL
    BEGIN
        DELETE FROM dbo.AppAgentToolCatalog
        WHERE LibraryKey = N'platform-database' AND ToolName = @Tool;

        UPDATE dbo.AppAgentToolCatalog
        SET Source = N'builtin', Description = @Description,
            InputSummary = N'tableName*, jsonArray*', Risk = N'read', SyncedAt = GETUTCDATE()
        WHERE LibraryKey = @Library AND ToolName = @Tool;
        IF @@ROWCOUNT = 0
            INSERT dbo.AppAgentToolCatalog (Source,LibraryKey,ToolName,Description,InputSummary,Risk)
            VALUES (N'builtin',@Library,@Tool,@Description,N'tableName*, jsonArray*',N'read');
    END;

    INSERT dbo.AppAgentLibrarySubscription (AgentID,LibraryKey)
    SELECT a.AgentID,@Library
    FROM dbo.AppAgentSkillSet AS a
    WHERE a.AgentCode IN (N'app-builder',N'app-workflow-configurator',N'app-import-configurator')
      AND NOT EXISTS (SELECT 1 FROM dbo.AppAgentLibrarySubscription AS s WITH (UPDLOCK,HOLDLOCK)
                      WHERE s.AgentID = a.AgentID AND s.LibraryKey = @Library);

    -- Describe the new capability to the selected agents without replacing their prompts.
    UPDATE dbo.AppAgentSkillSet
    SET SystemPrompt = COALESCE(SystemPrompt,N'') + N'

[TABLE_UPSERT_SQL_FROM_JSON_ARRAY_V123]
When the user needs upsert SQL from an existing local table and a JSON object array, call generate_table_upsert_sql_from_json_array(tableName,jsonArray). It uses physical primary keys and SQL types without an LLM generation request. Omitted fields preserve existing values; explicit null clears. Missing physical PK is an error. The tool only generates SQL. Execute SQL is a separate action under the existing execution/approval rules.
For a reusable Workflow or MasterDetail command, configure Generate Table Upsert SQL From Json Array (ActionType 89), with tableUpsertSql:{tableNameInput:{source:"constant",value:"dbo.Table"},jsonArrayInput:{source:"field",fieldId:123},resultFieldId:456}. Input sources also support field and iterationKey. Use actual current master/sibling field IDs and an editable long text output. Save persists the generated field; Execute SQL performs the import. Read section=type actionType=89 for the contract.'
    WHERE AgentCode IN (N'app-builder',N'app-workflow-configurator',N'app-import-configurator')
      AND CHARINDEX(N'[TABLE_UPSERT_SQL_FROM_JSON_ARRAY_V123]',COALESCE(SystemPrompt,N'')) = 0;

    UPDATE dbo.AppAgentLibraryTool
    SET ToolDescription = COALESCE(ToolDescription,N'') + N'
Generate Table Upsert SQL From Json Array (89): tableUpsertSql:{tableNameInput:{source:"constant",value:"dbo.Table"},jsonArrayInput:{source:"field",fieldId:123},resultFieldId:456}. Sources: constant/value, field/fieldId, iterationKey. Uses physical PK and types; generates SQL into an editable current master/sibling text field. Save persists it; Execute SQL is separate. Read section=type actionType=89.'
    WHERE ToolName IN (N'workflow_plan_configuration',N'workflow_config_one_task',N'upsert_command')
      AND COALESCE(ToolDescription,N'') NOT LIKE N'%tableUpsertSql%';

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
