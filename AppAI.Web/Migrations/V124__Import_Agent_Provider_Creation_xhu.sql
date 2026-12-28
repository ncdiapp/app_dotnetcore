-- V118 excluded provider creation even though Import CREATE may need a new HTTP provider.
-- Restore that prerequisite without enabling provider deletion or unrelated API tools.
SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;

    DECLARE @Library NVARCHAR(100) = N'platform-api-integration-config';

    INSERT dbo.AppAgentLibrarySubscription (AgentID, LibraryKey)
    SELECT a.AgentID, @Library
    FROM dbo.AppAgentSkillSet AS a
    WHERE a.AgentCode = N'app-import-configurator'
      AND EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = @Library)
      AND NOT EXISTS (
          SELECT 1 FROM dbo.AppAgentLibrarySubscription AS s WITH (UPDLOCK, HOLDLOCK)
          WHERE s.AgentID = a.AgentID AND s.LibraryKey = @Library);

    DELETE x
    FROM dbo.AppAgentToolExclusion AS x
    JOIN dbo.AppAgentSkillSet AS a ON a.AgentID = x.AgentID
    WHERE a.AgentCode = N'app-import-configurator'
      AND x.LibraryKey = @Library
      AND x.ToolName = N'api_cfg_upsert_provider';

    UPDATE dbo.AppAgentSkillSet
    SET SystemPrompt = COALESCE(SystemPrompt, N'') + N'

[IMPORT_API_PROVIDER_CREATION_V124]
For a new third-party HTTP API, resolve its provider with api_cfg_list_providers / api_cfg_get_provider. If none matches, use api_cfg_upsert_provider with a stable internalCode and the user-supplied base URL; follow its preview/confirmation flow. Pass the returned providerId to api_cfg_upsert_api. Never guess provider IDs or attach external HTTP APIs to the built-in App provider (id=1).
If API creation reports a missing provider, resolve or create the provider before retrying. After saving the API, api_cfg_capture_sample must succeed before import_cfg_create_from_api. Preserve the requested HTTP headers and destination table name. Stop on unresolved errors; do not claim the import is configured without a saved API and Import Setting.'
    WHERE AgentCode = N'app-import-configurator'
      AND CHARINDEX(N'[IMPORT_API_PROVIDER_CREATION_V124]', COALESCE(SystemPrompt, N'')) = 0;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
