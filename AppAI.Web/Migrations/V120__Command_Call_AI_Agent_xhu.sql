-- Call AI Agent uses the existing ActionAttribute JSON; only execution audit needs a table.
IF OBJECT_ID(N'dbo.AppCommandAgentRun', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AppCommandAgentRun (
        RunId nvarchar(32) NOT NULL PRIMARY KEY,
        UserId int NOT NULL,
        CompanyId int NOT NULL,
        TransactionId int NOT NULL,
        CommandId int NOT NULL,
        BatchNumber nvarchar(100) NULL,
        LoopKey nvarchar(max) NULL,
        EntryAgentSkillKey nvarchar(200) NOT NULL,
        Prompt nvarchar(max) NOT NULL,
        SettingsJson nvarchar(max) NOT NULL,
        Status nvarchar(20) NOT NULL,
        ResultJson nvarchar(max) NULL,
        StartedAt datetime2 NOT NULL CONSTRAINT DF_AppCommandAgentRun_Start DEFAULT SYSUTCDATETIME(),
        FinishedAt datetime2 NULL
    );
    CREATE INDEX IX_AppCommandAgentRun_Command ON dbo.AppCommandAgentRun(TransactionId, CommandId, StartedAt DESC);
END;

-- Managed tool descriptions are stored in the tenant, separately from C# attributes.
IF OBJECT_ID(N'dbo.AppAgentLibraryTool', N'U') IS NOT NULL
BEGIN
    UPDATE dbo.AppAgentLibraryTool
    SET ToolDescription = COALESCE(ToolDescription,N'') + N'
Call AI Agent (87) is supported. add_task accepts aiAgent:{entryAgentSkillKey,promptTemplate,decisionInstructions,timeoutSeconds,maxSteps,maxHandoffDepth,inputFieldMappings,resultFieldId}. The selected entry agent runs server-side with automatic questions and specialist handoffs. Prompt tokens include [LOOPKEY], {{Loop.Key}}, {{Field.ID}} and [TF_ID_Name]. Read section=type actionType=87 for the contract.'
    WHERE ToolName=N'workflow_plan_configuration'
      AND COALESCE(ToolDescription,N'') NOT LIKE N'%Call AI Agent (87)%';
    UPDATE dbo.AppAgentLibraryTool
    SET ToolDescription = COALESCE(ToolDescription,N'') + N'
Call AI Agent (87): optionsJson.aiAgent contains entryAgentSkillKey, promptTemplate, decisionInstructions, timeoutSeconds, maxSteps, maxHandoffDepth, inputFieldMappings and resultFieldId.'
    WHERE ToolName=N'workflow_config_one_task'
      AND COALESCE(ToolDescription,N'') NOT LIKE N'%Call AI Agent (87)%';
END;
IF OBJECT_ID(N'dbo.AppCommandAgentRunEvent', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AppCommandAgentRunEvent (
        EventId bigint IDENTITY PRIMARY KEY,
        RunId nvarchar(32) NOT NULL REFERENCES dbo.AppCommandAgentRun(RunId),
        EventType nvarchar(50) NOT NULL,
        DataJson nvarchar(max) NOT NULL,
        CreatedAt datetime2 NOT NULL CONSTRAINT DF_AppCommandAgentRunEvent_Time DEFAULT SYSUTCDATETIME()
    );
    CREATE INDEX IX_AppCommandAgentRunEvent_Run ON dbo.AppCommandAgentRunEvent(RunId, EventId);
END;
