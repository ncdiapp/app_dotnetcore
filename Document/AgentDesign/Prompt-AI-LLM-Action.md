# Prompt AI LLM

The AI type group offers **Prompt AI LLM (88)** followed by **Call Local AI Agent (87)** in the Workflow and Data Model command editors. Type 87 retains its existing `ActionAttribute.AiAgent` settings and behavior.

Type 88 sends one prompt to the tenant's configured Provider/Model. It does not load agent tools, chat history, agent sessions or handoffs. The editor displays the current tenant Provider/Model without exposing credentials.

## Configuration

```json
{
  "ActionType": 88,
  "ActionAttribute": {
    "LlmPrompt": {
      "PromptTemplate": "Summarize [TF_123_Description] for entity [LOOPKEY]",
      "ResultFieldId": 456,
      "TimeoutSeconds": 120
    }
  }
}
```

Prompt and result field are required. Result must be a current transaction Level-1 root/sibling text or multiline text field, including a temporary parameter; keys and non-text data types are rejected. Timeout accepts 1–86400 seconds, default 120.

Supported tokens: `[LOOPKEY]`, `{{LoopKey}}`, `{{Loop.Key}}`, `[TF_ID_Name]`, `{{Field.ID}}`, `{{Transaction.Id}}`, `{{Record.Id}}`. Values come from the current execution and are substituted once, so field values that look like tokens are not reinterpreted. Unknown/missing tokens fail before the request. Omit LoopKey tokens when no loop is used.

The complete response is assigned unchanged to the result field; JSON and code fences remain text. A later command sees the assigned value immediately. Add **Save (49)** if the result should persist. Failure, timeout, cancellation, empty text or excessive response length produces a normal command error and preserves the old field value. Existing Continue On Error behavior applies.

Provider/model, duration and response use ordinary server/command logs; workflow detail visibility follows the existing command logging options. Workflow Stop cancels the request. There is no additional agent execution table for this type.

## Workflow Builder

`workflow_plan_configuration` can create a task using `add_task` with `actionType:88` and `llmPrompt:{promptTemplate,resultFieldId,timeoutSeconds}`. `workflow_config_one_task` and `upsert_command` accept the same object under `optionsJson.llmPrompt`. Save/readback preserves the settings in `ActionAttribute.LlmPrompt`; the workflow validator checks required settings.

Migration `V121__Command_Prompt_AI_LLM_xhu.sql` updates tenant-stored tool descriptions for both AI command types. It does not change existing type-87 command JSON.
