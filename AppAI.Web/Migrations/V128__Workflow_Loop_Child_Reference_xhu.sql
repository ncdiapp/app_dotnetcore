-- Resolve real child Workflow references and verify the saved loop/input/error-policy contract.
SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;
    UPDATE dbo.AppAgentLibraryTool
    SET ParameterSchemaJson=JSON_MODIFY(JSON_MODIFY(JSON_MODIFY(JSON_MODIFY(
        ParameterSchemaJson,
        '$.properties.expectedChildWorkflowTransactionId',JSON_QUERY(N'{"type":"integer"}')),
        '$.properties.expectedChildInputFieldId',JSON_QUERY(N'{"type":"integer"}')),
        '$.properties.expectedLoopKeyField',JSON_QUERY(N'{"type":"string"}')),
        '$.properties.requireContinueOnError',JSON_QUERY(N'{"type":"boolean"}'))
    WHERE LibraryKey=N'platform-workflow-config' AND ToolName=N'workflow_validate';

    UPDATE dbo.AppAgentLibraryTool SET ToolDescription=COALESCE(ToolDescription,N'')+
        N' [LOOP_CHILD_V128] For Iteration -> existing child Workflow, pass expectedChildWorkflowTransactionId, expectedChildInputFieldId, expectedLoopKeyField and requireContinueOnError. Checks real enabled loop, real external child root, KEY-to-input mapping, skip/error logging. Task names are not evidence.'
    WHERE LibraryKey=N'platform-workflow-config' AND ToolName=N'workflow_validate'
        AND CHARINDEX(N'[LOOP_CHILD_V128]',COALESCE(ToolDescription,N''))=0;
    UPDATE dbo.AppAgentLibraryTool SET ToolDescription=COALESCE(ToolDescription,N'')+
        N' [EXTERNAL_READ_V128] Read-only: may inspect another accessible child Workflow root and input fields without changing the current chat write scope. Use includeParameters=true; never guess root command ID from Workflow ID.'
    WHERE LibraryKey=N'platform-workflow-config' AND ToolName=N'workflow_get_tasks_hierarchy'
        AND CHARINDEX(N'[EXTERNAL_READ_V128]',COALESCE(ToolDescription,N''))=0;
    UPDATE dbo.AppAgentLibraryTool SET ToolDescription=COALESCE(ToolDescription,N'')+
        N' [ROOT_DETAILS_V128] Parent root allows iteration/peerKeyMap/logging. An attached child Workflow root allows batchLoopKeyMapToFieldId and actionAttribute={IsLogCommandStartEnd:true,IsLogErrorDetails:true}. Root SQL, childActionList and root marker are protected.'
    WHERE LibraryKey=N'platform-workflow-config' AND ToolName=N'workflow_config_one_task'
        AND CHARINDEX(N'[ROOT_DETAILS_V128]',COALESCE(ToolDescription,N''))=0;
    UPDATE dbo.AppAgentSkillSet SET SystemPrompt=COALESCE(SystemPrompt,N'')+N'

[WORKFLOW_LOOP_CHILD_V128]
For table -> Iteration -> existing child Workflow: read the child hierarchy with includeParameters=true and resolve its real root command and non-PK input field. Read-only lookup may inspect another accessible Workflow; writes remain scoped to the parent. Workflow ID is not root command ID.
If that child is missing or inaccessible, ask for the correct ID. Never guess, silently choose a different child, or create an empty Composition as a substitute for attach_external. Saved task names do not prove executable references.
After scaffold continue configuration in this chat: real DataSet SELECTing the source table key, enabled Iteration, actual external child root, batchLoopKeyMapToFieldId to the child input, and continueOnError only when requested. Keep child table-creation tasks stop-on-error. Enable loop/child command start/end and error logging; Iteration Result records show each key and Succeeded/Failed.
Call workflow_validate with expectedChildWorkflowTransactionId, expectedChildInputFieldId, expectedLoopKeyField and requireContinueOnError; require valid=true before claiming completion. Correct gaps with tools instead of returning manual editor instructions. Do not run table-creation workflows merely for configuration validation.'
    WHERE AgentCode=N'app-workflow-configurator'
        AND CHARINDEX(N'[WORKFLOW_LOOP_CHILD_V128]',COALESCE(SystemPrompt,N''))=0;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
