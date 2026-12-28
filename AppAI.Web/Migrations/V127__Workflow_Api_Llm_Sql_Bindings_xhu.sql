-- Upgrade existing and newly provisioned tenants with real Skill-token discovery and saved-pipeline checks.
SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;
    DECLARE @Library NVARCHAR(100) = N'platform-workflow-config';
    DECLARE @Plugin NVARCHAR(300) = N'App.BL.AIAgent.GenericAgent.Plugins.WorkflowConfigPlugin';
    DECLARE @Tools TABLE (ToolName NVARCHAR(200), MethodName NVARCHAR(100), Description NVARCHAR(MAX), SchemaJson NVARCHAR(MAX));
    INSERT @Tools VALUES
    (N'workflow_find_prompt_skills', N'FindPromptSkills',
     N'Find real active Skill Management records by name/slug on tenant-accessible data sources. Returns exact {{Skill.DataSourceId.SkillId}} tokens. Read-only. Never invent IDs or substitute a skill name in prose.',
     N'{"type":"object","properties":{"query":{"type":"string"},"dataSourceId":{"type":"integer"}},"required":["query"]}'),
    (N'workflow_verify_api_llm_sql_pipeline', N'VerifyApiLlmSqlPipeline',
     N'Read back and verify saved Call API -> Save -> Prompt AI LLM -> Save -> Execute SQL bindings: real task types, whole JSON mapping, real Skill/input tokens, generated SQL field binding, path parameter mapping and execution edges. Does not run the pipeline. Correct errors; require valid=true before claiming this recipe is configured.',
     N'{"type":"object","properties":{"workflowTransactionId":{"type":"integer"},"apiCommandId":{"type":"integer"},"llmCommandId":{"type":"integer"},"sqlCommandId":{"type":"integer"},"metadataFieldId":{"type":"integer"},"sqlFieldId":{"type":"integer"},"requiredSkillToken":{"type":"string"},"inputFieldId":{"type":"integer"},"pathParameterName":{"type":"string"}},"required":["apiCommandId","llmCommandId","sqlCommandId","metadataFieldId","sqlFieldId","requiredSkillToken","inputFieldId","pathParameterName"]}');
    UPDATE t SET ToolDescription=r.Description, ParameterSchemaJson=r.SchemaJson, ToolType=N'BuiltIn', IsActive=1,
        ToolConfig=N'{"TypeName":"'+@Plugin+N'","MethodName":"'+r.MethodName+N'"}'
    FROM dbo.AppAgentLibraryTool t JOIN @Tools r ON r.ToolName=t.ToolName WHERE t.LibraryKey=@Library;
    INSERT dbo.AppAgentLibraryTool(LibraryKey,ToolName,ToolDescription,ParameterSchemaJson,ToolType,ToolConfig,IsActive,SortOrder)
    SELECT @Library,r.ToolName,r.Description,r.SchemaJson,N'BuiltIn',
        N'{"TypeName":"'+@Plugin+N'","MethodName":"'+r.MethodName+N'"}',1,90
    FROM @Tools r WHERE NOT EXISTS(SELECT 1 FROM dbo.AppAgentLibraryTool t WITH(UPDLOCK,HOLDLOCK)
        WHERE t.LibraryKey=@Library AND t.ToolName=r.ToolName);
    UPDATE dbo.AppAgentToolLibrary SET IsActive=1 WHERE LibraryKey=@Library;
    INSERT dbo.AppAgentLibrarySubscription(AgentID,LibraryKey)
    SELECT a.AgentID,@Library FROM dbo.AppAgentSkillSet a WHERE a.AgentCode=N'app-workflow-configurator'
      AND NOT EXISTS(SELECT 1 FROM dbo.AppAgentLibrarySubscription s WITH(UPDLOCK,HOLDLOCK)
          WHERE s.AgentID=a.AgentID AND s.LibraryKey=@Library);
    DELETE x FROM dbo.AppAgentToolExclusion x JOIN dbo.AppAgentSkillSet a ON a.AgentID=x.AgentID
    WHERE a.AgentCode=N'app-workflow-configurator' AND x.LibraryKey=@Library
      AND x.ToolName IN(SELECT ToolName FROM @Tools);

    DECLARE @ScaffoldRule NVARCHAR(MAX)=N' [TYPED_TASK_SCAFFOLD_V127] During approved shell creation, add_task 59/88/42 can omit dataTransferSettingId/llmPrompt/sql until fill. Keep the real operation type; never substitute Composition or SELECT 1. Unconfigured typed tasks still fail workflow_validate and are not ready to run.';
    UPDATE dbo.AppAgentLibraryTool SET ToolDescription=COALESCE(ToolDescription,N'')+@ScaffoldRule
    WHERE LibraryKey=@Library AND ToolName=N'workflow_plan_configuration'
      AND CHARINDEX(N'[TYPED_TASK_SCAFFOLD_V127]',COALESCE(ToolDescription,N''))=0;
    UPDATE dbo.AppAgentSkillSet SET SystemPrompt=COALESCE(SystemPrompt,N'')+N'

[WORKFLOW_API_LLM_SQL_V127]
For API JSON -> Save -> LLM -> Save -> Execute SQL, create real task types 59,49,88,49,42. Approved scaffold may omit mapping/LLM/SQL configuration; continue fill after the shell. Empty Composition and SELECT 1 are not substitutes.
Configure Call API on the Workflow itself, type-4 Data Transfer: request Name="Path Parameter - entityId" from the workflow input; response isBlankTargetField=true,jsonPropertyPathName="$",targetFieldId=Description. Disable autoCompleteResponseMappings for whole JSON. Bind the returned setting ID to task 59. No ApiTableImport or extra peer Form is needed for this recipe.
Use workflow_find_prompt_skills to resolve the requested skill by name or slug. Insert the returned {{Skill.DataSourceId.SkillId}} token and {{Field.DescriptionFieldId}} into llmPrompt.promptTemplate. Skill names and field display names in prose do not load content/values. Save SQL to a separate existing text field via resultFieldId.
Execute SQL reads notificationMessage: set it to [GlobalTF_SQLFieldId_DbName] alone to execute that saved field value. Never SELECT 1 or a comment.
Read back task configuration and run workflow_verify_api_llm_sql_pipeline plus workflow_validate. Require valid=true and fix errors before claiming completion. Saved task names/structure are not proof of bindings. These checks do not execute HTTP/LLM/SQL. Finish all remaining configuration in this chat; do not leave manual editor instructions as completion.'
    WHERE AgentCode=N'app-workflow-configurator'
      AND CHARINDEX(N'[WORKFLOW_API_LLM_SQL_V127]',COALESCE(SystemPrompt,N''))=0;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
