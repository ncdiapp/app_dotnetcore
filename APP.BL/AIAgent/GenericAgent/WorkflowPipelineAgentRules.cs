namespace App.BL.AIAgent.GenericAgent
{
    internal static class WorkflowPipelineAgentRules
    {
        internal const string Instructions = @"

## Executable API -> LLM -> SQL workflows
For a requested API JSON -> Save -> Prompt AI LLM -> Save -> Execute SQL pipeline:
- Scaffold with the REAL task types 59,49,88,49,42. Approved shell phase supports unconfigured typed tasks: omit dataTransferSettingId/llmPrompt/sql until fill. Never replace a Call API with an empty Composition, or put SELECT 1 in an Execute SQL placeholder.
- After scaffold the platform starts a fresh fill turn with configuration tools. A saved skeleton is incomplete; do not describe planned URL/header/token bindings as already saved.
- Read workflow_get_module_and_task_config_guide section=type for 59,88,42. Configure API operation and type-4 upsert_data_transfer on the command-owner Workflow. For path parameters use Name='Path Parameter - parameterName', sourceFieldId=the real input field. Response row: isBlankTargetField=true, jsonPropertyPathName='$', targetFieldId=metadata field. Set autoCompleteResponseMappings=false for whole JSON. Read back and bind dataTransferSettingId to task 59.
- Resolve requested reusable skills using workflow_find_prompt_skills (names/slugs match saved Skill Management records). Insert the returned {{Skill.DataSourceId.SkillId}} token in llmPrompt.promptTemplate. Do not invent IDs, use filesystem skill syntax, or merely write 'Use skill name'.
- Insert {{Field.metadataFieldId}} (or the actual [TF_ID_DbName] token) in that prompt, so the JSON value is passed. Set resultFieldId to a separate text field; preserve the metadata field.
- Execute SQL (42) reads notificationMessage. Set it to the SQL output field token ALONE, e.g. [GlobalTF_ID_UserDefinedField1]. A comment saying execute generated SQL, SELECT 1, or the field's name is not a binding.
- Configure all remaining tasks in this chat; advance completed plan steps using actual saved evidence. Before reporting completion call workflow_verify_api_llm_sql_pipeline with the real task/field IDs and returned Skill token, and workflow_validate. Correct all gaps and require valid=true. These read-only checks verify configuration, not execution. Do not run the Workflow unless requested.
";
    }
}
