# Prompt AI LLM

The AI type group is last in the Workflow and Data Model command editors and offers **Prompt AI LLM (88)**. **Call Local AI Agent (87)** is temporarily hidden from type selection; its existing `ActionAttribute.AiAgent` settings and behavior remain supported.

Type 88 sends one prompt to the tenant's configured Provider/Model. It does not load agent tools, chat history, agent sessions or handoffs. The editor displays the current tenant Provider/Model without exposing credentials.

## Configuration

```json
{
  "ActionType": 88,
  "ActionAttribute": {
    "LlmPrompt": {
      "PromptTemplate": "Summarize [TF_123_Description] for entity [LOOPKEY]",
      "ResultFieldId": 456,
      "TimeoutSeconds": 120,
      "Skills": [{ "DataSourceId": 2100, "SkillId": 7, "Name": "PLM Import Rules" }]
    }
  }
}
```

Prompt and result field are required. Result must be a current transaction Level-1 root/sibling text or multiline text field, including a temporary parameter; keys and non-text data types are rejected. Timeout accepts 1–86400 seconds, default 120.

Supported tokens: `[LOOPKEY]`, `{{LoopKey}}`, `{{Loop.Key}}`, `[TF_ID_Name]`, `{{Field.ID}}`, `{{Transaction.Id}}`, `{{Record.Id}}`. Values come from the current execution and are substituted once, so field values that look like tokens are not reinterpreted. Unknown/missing tokens fail before the request. Omit LoopKey tokens when no loop is used.

The complete response is assigned unchanged to the result field; JSON and code fences remain text. A later command sees the assigned value immediately. Add **Save (49)** if the result should persist. Failure, timeout, cancellation, empty text or excessive response length produces a normal command error and preserves the old field value. Existing Continue On Error behavior applies.

## Named skills and inline tokens

Above Prompt Text, select a **Skill data source**, search active skills by name or description, and click **Add skill**. The selection appears as a removable named chip. Settings store stable data source and skill IDs; the name is only a display hint. Selected skills are prepended in selection order.

**Insert skill token** remains available for explicit positioning. It inserts a token such as `{{Skill.2100.7}}`, identifying data source 2100 and skill 7. If the same skill is also selected as a chip, its inline token determines placement and it is not additionally prepended. Multiple skills and existing saved tokens remain supported. Renaming a skill does not break its reference.

Each reference expands to:

```text
Use this skill:
Name: <skill name>
Description: <skill description>
Content:
<skill content>
```

Skill content is the saved Skill Content text; reference files are not automatically appended. The text is inserted once and is not interpreted as more field or skill tokens. Skills must exist, be active, contain content and belong to a data source accessible to the current tenant. Otherwise capture fails before the workflow's tasks run (or before a standalone command calls the LLM), preserving result fields. This embeds instructions as prompt text without enabling agent tools or executing a skill separately.

## Capture at workflow start

After creating the workflow run log, before executing any task or iteration, the engine traverses the prepared workflow tree, including external commands, and captures all referenced skills for type 88. Explicitly skipped subtrees are excluded. Captured name, description and content remain unchanged throughout that run, even if a skill is edited, renamed, deactivated or deleted while the workflow is running. Current field values and LoopKey are still expanded separately for every iteration. A new run captures the latest saved versions. A standalone Data Model command captures its skills for that invocation.

The snapshot belongs to the invocation, is released at completion/error, and is isolated from concurrent and nested runs. It is not cached under reusable batch numbers. Changing a running workflow to introduce uncaptured skill IDs fails rather than silently using a newer version. The ordinary workflow log records data source ID, skill ID, saved update date and SHA256 of each captured skill's expanded text. No new agent session is created.

## Prompt preview

Click **Preview resolved prompt**, enter sample field values, LoopKey, transaction ID and record ID, then **Resolve preview**. The authenticated `POST /webapi/CommandAi/PreviewPrompt` endpoint uses the same resolver as runtime. It returns the complete assembled prompt and skill hashes without calling an LLM, saving settings, updating result fields, or requiring a result-field binding. Preview uses currently saved skills and creates no workflow snapshot; the workflow captures its versions when it starts. Preview errors surface unresolved fields and unavailable skills. Editing settings/sample values invalidates the displayed preview.

Provider/model, duration and response use ordinary server/command logs; workflow detail visibility follows the existing command logging options. Workflow Stop cancels the request. There is no additional agent execution table for this type.

## Workflow Builder

`workflow_plan_configuration` can create a task using `add_task` with `actionType:88` and `llmPrompt:{promptTemplate,resultFieldId,timeoutSeconds,skills:[{dataSourceId,skillId,name?}]}`. `workflow_config_one_task` and `upsert_command` accept the same object under `optionsJson.llmPrompt`. Save/readback preserves the settings in `ActionAttribute.LlmPrompt`; the workflow validator checks required settings.

Migration `V121__Command_Prompt_AI_LLM_xhu.sql` updates tenant-stored tool descriptions for both AI command types. It does not change existing type-87 command JSON.

Migration `V122__Prompt_LLM_Skill_Reuse_xhu.sql` adds named-skill and snapshot guidance to tenant-stored tool descriptions. Skill selection continues to use the existing ActionAttribute JSON and requires no new schema.
