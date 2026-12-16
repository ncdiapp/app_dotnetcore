-- V119: Agent session TrustJson + workflow_publish_to_main_menu
-- A) Persist Workflow Fill Reuse/Trust markers on AppGenericAgentSession
--    (Trusted Import Setting / DataSet ids survive restart). Runtime also EnsureSchema.
-- B) Register workflow_publish_to_main_menu (editor Add To Main Menu) — tool existed in
--    WorkflowConfigPlanPlugin but was never in AppAgentLibraryTool. Parent = Workflow Automation.

SET NOCOUNT ON;
GO

------------------------------------------------------------
-- A) AppGenericAgentSession.TrustJson
------------------------------------------------------------
IF OBJECT_ID(N'dbo.AppGenericAgentSession', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.AppGenericAgentSession', N'TrustJson') IS NULL
BEGIN
    ALTER TABLE dbo.AppGenericAgentSession ADD TrustJson NVARCHAR(MAX) NULL;
END
GO

------------------------------------------------------------
-- B) workflow_publish_to_main_menu on platform-workflow-config
------------------------------------------------------------
DECLARE @Lib nvarchar(100) = N'platform-workflow-config';
DECLARE @Type nvarchar(300) = N'App.BL.AIAgent.GenericAgent.Plugins.WorkflowConfigPlanPlugin';

IF OBJECT_ID(N'dbo.AppAgentLibraryTool', N'U') IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = @Lib)
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM dbo.AppAgentLibraryTool
        WHERE LibraryKey = @Lib AND ToolName = N'workflow_publish_to_main_menu')
    BEGIN
        INSERT INTO dbo.AppAgentLibraryTool
            (LibraryKey, ToolName, ToolDescription, ParameterSchemaJson, ToolType, ToolConfig, IsActive, SortOrder)
        VALUES
        (@Lib, N'workflow_publish_to_main_menu',
         N'Same as Workflow Editor Add To Main Menu: add this Workflow under the system left-sidebar parent Workflow Automation (before Workflow Management). Idempotent if already published. Internally ensures run Form/Search scaffolding — say only that the Workflow was added to Workflow Automation menu; do NOT say Created Search View for imported tables. applicationId optional when Workflow already has SaasApplicationId. Platform often auto-publishes after Import bind; call this if the menu item is still missing.',
         N'{"type":"object","properties":{"workflowTransactionId":{"type":"integer","description":"Omit = Workflow open in the editor"},"applicationId":{"type":"integer","description":"Application id when Workflow has none"}},"required":[]}',
         N'BuiltIn',
         N'{"TypeName":"' + @Type + N'","MethodName":"PublishToMainMenu"}',
         1, 84);
    END
    ELSE
    BEGIN
        UPDATE dbo.AppAgentLibraryTool
        SET ToolDescription = N'Same as Workflow Editor Add To Main Menu: add this Workflow under the system left-sidebar parent Workflow Automation (before Workflow Management). Idempotent if already published. Internally ensures run Form/Search scaffolding — say only that the Workflow was added to Workflow Automation menu; do NOT say Created Search View for imported tables. applicationId optional when Workflow already has SaasApplicationId. Platform often auto-publishes after Import bind; call this if the menu item is still missing.',
            ParameterSchemaJson = N'{"type":"object","properties":{"workflowTransactionId":{"type":"integer","description":"Omit = Workflow open in the editor"},"applicationId":{"type":"integer","description":"Application id when Workflow has none"}},"required":[]}',
            ToolConfig = N'{"TypeName":"' + @Type + N'","MethodName":"PublishToMainMenu"}',
            IsActive = 1,
            SortOrder = 84
        WHERE LibraryKey = @Lib AND ToolName = N'workflow_publish_to_main_menu';
    END
END
GO

/* Soft prompt: ensure Publish To Main Menu is explicit once */
IF OBJECT_ID(N'dbo.AppAgent', N'U') IS NOT NULL
BEGIN
    IF EXISTS (
        SELECT 1 FROM dbo.AppAgent
        WHERE AgentCode = N'app-workflow-configurator'
          AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%workflow_publish_to_main_menu%'))
    BEGIN
        UPDATE dbo.AppAgent
        SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

ADD TO MAIN MENU
- Editor button Add To Main Menu = tool workflow_publish_to_main_menu (parent = Workflow Automation only).
- Platform auto-publishes under Workflow Automation after Import tasks are fully bound (including list→loop→detail Done).
- If the sidebar item is still missing after Done, call workflow_publish_to_main_menu then request_sidebar_menu_reload.
- ✗ Never publish under Application package root or a random menu node. ✗ Never describe Add To Main Menu as Created Search View.'
        WHERE AgentCode = N'app-workflow-configurator';
    END
END
GO
