-- Settings remain in ActionAttribute.LlmPrompt JSON. Update tenant-stored agent tool help.
IF OBJECT_ID(N'dbo.AppAgentLibraryTool', N'U') IS NOT NULL
BEGIN
    UPDATE dbo.AppAgentLibraryTool
    SET ToolDescription = COALESCE(ToolDescription,N'') + N'
Prompt AI LLM (88) skill reuse: llmPrompt.skills accepts ordered references [{dataSourceId,skillId,name?}] selected from Skill Management; name is a display hint only. Selected skills precede promptTemplate. {{Skill.DataSourceId.SkillId}} tokens choose inline placement; the same selected skill is then not also prepended. Workflow runs capture all referenced skills before any iteration, reuse those exact contents for the run, and log skill IDs, saved update dates and SHA256 hashes. Field and LoopKey tokens still resolve for each iteration. Preview resolves sample values without an LLM call. Read section=type actionType=88 for details.'
    WHERE ToolName IN (N'workflow_plan_configuration', N'workflow_config_one_task', N'upsert_command')
      AND COALESCE(ToolDescription,N'') NOT LIKE N'%llmPrompt.skills accepts ordered references%';
END;
