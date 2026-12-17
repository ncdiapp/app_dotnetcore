-- Types 87/88 use existing ActionAttribute JSON; no new execution/session tables.
IF OBJECT_ID(N'dbo.AppAgentLibraryTool', N'U') IS NOT NULL
BEGIN
    UPDATE dbo.AppAgentLibraryTool
    SET ToolDescription = REPLACE(ToolDescription, N'Call AI Agent', N'Call Local AI Agent')
    WHERE ToolDescription LIKE N'%Call AI Agent%';

    UPDATE dbo.AppAgentLibraryTool
    SET ToolDescription = COALESCE(ToolDescription,N'') + N'
AI group: Prompt AI LLM (88), Call Local AI Agent (87). Prompt AI LLM sends one tool-free prompt to the tenant Provider/Model. add_task accepts llmPrompt:{promptTemplate,resultFieldId,timeoutSeconds}; resultFieldId is required and must be a current Level-1 text field. Tokens include [LOOPKEY], {{Loop.Key}}, {{Field.ID}}, [TF_ID_Name], {{Transaction.Id}}, {{Record.Id}}. The complete raw reply replaces the field in memory; add Save to persist. No tools, handoffs, agent session or JSON parsing. Errors/timeouts/empty replies preserve the original value. Read section=type actionType=88 for the contract.'
    WHERE ToolName=N'workflow_plan_configuration'
      AND COALESCE(ToolDescription,N'') NOT LIKE N'%llmPrompt%';

    UPDATE dbo.AppAgentLibraryTool
    SET ToolDescription = COALESCE(ToolDescription,N'') + N'
Prompt AI LLM (88): optionsJson.llmPrompt:{promptTemplate,resultFieldId,timeoutSeconds}. Required prompt and Level-1 text result field; timeout default 120 seconds. One tool-free request using tenant Provider/Model; raw reply to field, Save persists. Call Local AI Agent remains type 87 with aiAgent settings.'
    WHERE ToolName IN (N'workflow_config_one_task', N'upsert_command')
      AND COALESCE(ToolDescription,N'') NOT LIKE N'%llmPrompt%';
END;
