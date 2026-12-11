-- V117: Workflow Config Agent — backend scheduler tools
-- Registers workflow_get_scheduler / workflow_setup_scheduler / workflow_set_scheduler_status / workflow_run_scheduler_now
-- and updates the agent system prompt so the model prefers them over legacy Windows schtasks / upsert_start_trigger.

SET NOCOUNT ON;
GO

DECLARE @Lib nvarchar(100) = N'platform-workflow-config';
DECLARE @Type nvarchar(300) = N'App.BL.AIAgent.GenericAgent.Plugins.WorkflowSchedulerPlugin';

IF OBJECT_ID(N'dbo.AppAgentLibraryTool', N'U') IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = @Lib)
BEGIN
    DECLARE @Tools TABLE (
        ToolName nvarchar(100) NOT NULL,
        MethodName nvarchar(100) NOT NULL,
        SortOrder int NOT NULL,
        ToolDescription nvarchar(max) NOT NULL, 
        ParameterSchemaJson nvarchar(max) NOT NULL
    );

    INSERT INTO @Tools VALUES
    (N'workflow_get_scheduler', N'GetScheduler', 38,
     N'Read BACKEND schedule jobs for ONE Workflow (AppWorkflowScheduleJob — not Windows Task Scheduler). section: jobs (default) | job (needs jobId) | preview (needs scheduleJson) | runs (needs jobId). Omit workflowTransactionId inside the editor. Read-only; does not start a run.',
     N'{"type":"object","properties":{"section":{"type":"string","description":"jobs | job | preview | runs"},"workflowTransactionId":{"type":"integer"},"jobId":{"type":"integer"},"scheduleJson":{"type":"string","description":"For section=preview"},"take":{"type":"integer"}}}'),
    (N'workflow_setup_scheduler', N'SetupScheduler', 86,
     N'Create or update a BACKEND schedule job for the current or a specified Workflow. scheduleType ONCE|MINUTE|HOURLY|DAILY|WEEKLY|MONTHLY; startAtLocal yyyy-MM-ddTHH:mm; timeZoneId (e.g. Eastern Standard Time / UTC); activateNow true=Active auto-run / false=Paused. Pass jobId to update. First call returns preview only — ask_user then confirmed=true. Does NOT Run Now; after save ask to activate and/or call workflow_run_scheduler_now.',
     N'{"type":"object","properties":{"workflowTransactionId":{"type":"integer"},"jobId":{"type":"integer"},"jobName":{"type":"string"},"scheduleType":{"type":"string"},"startAtLocal":{"type":"string"},"timeZoneId":{"type":"string"},"repeatEvery":{"type":"integer"},"weekDays":{"type":"string"},"monthDays":{"type":"string"},"endAtLocal":{"type":"string"},"activateNow":{"type":"boolean"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}},"required":["scheduleType","startAtLocal"]}'),
    (N'workflow_set_scheduler_status', N'SetSchedulerStatus', 87,
     N'Turn backend schedule auto-run On (Active) or Off (Paused) for an existing job. Run Now still works when Paused. Preview → ask_user → confirmed=true.',
     N'{"type":"object","properties":{"jobId":{"type":"integer"},"enabled":{"type":"boolean"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}},"required":["jobId","enabled"]}'),
    (N'workflow_run_scheduler_now', N'RunSchedulerNow', 88,
     N'Start ONE on-demand backend run for an existing schedule job (Run Now). Returns RunId; does not wait. Prefer jobId; else latest job for the Workflow. Preview → ask_user → confirmed=true. Does not change Active/Paused.',
     N'{"type":"object","properties":{"jobId":{"type":"integer"},"workflowTransactionId":{"type":"integer"},"confirmed":{"type":"boolean"},"dryRun":{"type":"boolean"}}}');

    INSERT INTO dbo.AppAgentLibraryTool
        (LibraryKey, ToolName, ToolDescription, ParameterSchemaJson, ToolType, ToolConfig, IsActive, SortOrder)
    SELECT @Lib, t.ToolName, t.ToolDescription, t.ParameterSchemaJson, N'BuiltIn',
           N'{"TypeName":"' + @Type + N'","MethodName":"' + t.MethodName + N'"}', 1, t.SortOrder
    FROM @Tools t
    WHERE NOT EXISTS (
        SELECT 1 FROM dbo.AppAgentLibraryTool x
        WHERE x.LibraryKey = @Lib AND x.ToolName = t.ToolName);

    UPDATE x
    SET ToolDescription = t.ToolDescription,
        ParameterSchemaJson = t.ParameterSchemaJson,
        ToolConfig = N'{"TypeName":"' + @Type + N'","MethodName":"' + t.MethodName + N'"}',
        IsActive = 1,
        SortOrder = t.SortOrder
    FROM dbo.AppAgentLibraryTool x
    JOIN @Tools t ON t.ToolName = x.ToolName
    WHERE x.LibraryKey = @Lib;
END
GO

/* ── System prompt: scheduler tools (prefer dedicated tools over Windows / plan op) ─ */
IF OBJECT_ID(N'dbo.AppAgent', N'U') IS NOT NULL
BEGIN
    UPDATE dbo.AppAgent
    SET SystemPrompt = REPLACE(
        SystemPrompt,
        N'Everything in workflow_get_module_and_task_config_guide toolInventory with status planned does NOT exist yet: workflow_get_scheduler, workflow_preview_run, workflow_start_run, workflow_list_run_work_items, workflow_change_run, plus integration pipeline and ID-map tools.',
        N'Everything in workflow_get_module_and_task_config_guide toolInventory with status planned does NOT exist yet: workflow_preview_run, workflow_start_run, workflow_list_run_work_items, workflow_change_run, plus integration pipeline and ID-map tools. Scheduler tools ARE implemented: workflow_get_scheduler, workflow_setup_scheduler, workflow_set_scheduler_status, workflow_run_scheduler_now (backend AppWorkflowScheduleJob — not OS schtasks).')
    WHERE AgentCode = N'app-workflow-configurator'
      AND SystemPrompt LIKE N'%workflow_get_scheduler, workflow_preview_run, workflow_start_run%';

    UPDATE dbo.AppAgent
    SET SystemPrompt = REPLACE(
        SystemPrompt,
        N'upsert_start_trigger creates a Windows scheduled task that starts this Workflow later; it does not start a run now. Task name: letters, digits, spaces, hyphens, underscores. scheduleType: MINUTE, HOURLY, DAILY, WEEKLY, MONTHLY, ONCE. startTime: HH:mm.',
        N'For schedules prefer workflow_setup_scheduler (full startAtLocal + timeZoneId + activateNow) then ask to workflow_run_scheduler_now for a test. Legacy plan op upsert_start_trigger also creates a BACKEND job (HH:mm only). Neither starts a run until Run Now / Active trigger.')
    WHERE AgentCode = N'app-workflow-configurator'
      AND SystemPrompt LIKE N'%upsert_start_trigger creates a Windows scheduled task%';

    -- Append SCHEDULER TOOLS block once when missing
    IF EXISTS (
        SELECT 1 FROM dbo.AppAgent
        WHERE AgentCode = N'app-workflow-configurator'
          AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%SCHEDULER TOOLS (backend — REQUIRED for schedules)%'))
    BEGIN
        UPDATE dbo.AppAgent
        SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

SCHEDULER TOOLS (backend — REQUIRED for schedules)
- Prefer workflow_get_scheduler → workflow_setup_scheduler (Preview → ask_user → confirmed=true) → ask activateNow / workflow_set_scheduler_status → optional workflow_run_scheduler_now for a test.
- These write AppWorkflowScheduleJob (Web Hosted / Windows Service worker). Do NOT invent schtasks / AppWinSchedule.exe paths.
- Setup saves a job; it is NOT Run Now. After create/update, always ask the user whether to turn auto-run on and whether to run once now.
- workflow_list_runs / workflow_get_run are batch-log history; schedule run rows use workflow_get_scheduler(section=runs).'
        WHERE AgentCode = N'app-workflow-configurator';
    END
END
GO
