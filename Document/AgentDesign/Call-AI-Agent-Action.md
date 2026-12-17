# Call Local AI Agent command

ActionType **87**, `EmAppTransactionCommandType.CallAiAgent`, is available in Workflow,
Master–Detail and List Edit command editors. Settings live in existing
`ActionAttribute.AiAgent` JSON; managed agent definitions are not changed by a run.

The editor offers it under **AI**, after **Prompt AI LLM (88)**. The latter sends a
single tool-free prompt to the tenant LLM and assigns the raw reply to a text field;
see [Prompt AI LLM](Prompt-AI-LLM-Action.md).

## Configuration

```json
{
  "EntryAgentSkillKey": "app-workflow-configurator",
  "PromptTemplate": "For EntityId=[LOOPKEY], use the supplied PLM API to create or reuse a dedicated API operation and Import Setting, synchronize its table, import and verify actual results. Do not create another Workflow. Return the configuration IDs, actual table name and row count.",
  "DecisionInstructions": "Prefer reusing configuration for this Entity. Use automatic mapping. Continue through synchronization, import and verification. Return a failure with a concrete reason if required information cannot be obtained.",
  "TimeoutSeconds": 900,
  "MaxSteps": 200,
  "MaxHandoffDepth": 8,
  "InputFieldMappings": {},
  "ResultFieldId": null
}
```

The entry is an active managed Agent selected from Agent Management, not an AI Skill.
Agent tools still run with the calling user's tenant, company and identity. A handoff
can select another active registered agent; existing registered `call_agent` child
mapping checks remain in force.

Tokens expand once, before invoking any tools:

| Token | Value |
|---|---|
| `[LOOPKEY]`, `{{LoopKey}}`, `{{Loop.Key}}` | Current iteration key; fails outside iteration |
| `[TF_123_Name]`, `{{Field.123}}` | Current field ID 123 |
| `{{Input.Code}}` | Field mapped under `InputFieldMappings.Code` |
| `{{Transaction.Id}}` | Executing transaction ID |
| `{{Record.Id}}` | Current root record key |

Unknown tokens or unavailable fields fail before calling the agent. Null field values
become empty text. Field values are not expanded recursively. A DataSet iteration
supplies its key, not the entire source row: load/map other fields explicitly.
Decision instructions support the same tokens.

## Background semantics

The ordinary managed agent execution mode remains unchanged. For this invocation:

* Chat-only plan recovery and front-end handoff orchestration are skipped.
* `ask_user`, tool-internal questions, plan and schema callbacks do not wait for a browser.
* A decision completion receives the original goal, current branch goal, explicit
  decision instructions, question/options and bounded recent tool evidence. Selected
  option IDs and required field answers are validated. Missing inputs are not invented.
* `propose_specialist_handoff` invokes the target on the server, awaits its result and
  returns it to the caller's tool loop. Branch return completes the branch, not the command.
* Each agent gets its own persisted session; the whole chain shares a workflow scope,
  cancellation token, execution-step budget and timeout. Handoff nesting is bounded.
* Browser-host-only operations return an immediate error. The agent must use a
  server-side alternative or report failure; uploads cannot be fabricated.
* The generic entry must return JSON with `status` (`Succeeded` or `Failed`), a nonempty
  `summary`, and object `outputs`. Prose, proposals and missing/invalid results fail.
  The model is instructed to verify tool outcomes; the generic action does not replace
  domain-specific validation of imported tables or other business results.

The returned result also includes `agentRunId`. The full JSON is returned as the
command scalar and optionally assigned to a current Level-1 result field. Field
assignment does not save form data; use the ordinary Save command to persist it.
Failures are added to command validation and use normal Composition Continue On Error
handling. Timeouts and Workflow Force Stop yield `TimedOut` / `Cancelled`.

Cancellation stops waiting and prevents subsequent agent tools from starting. Already
executing legacy tools may finish; their side effects are not rolled back by this action.
Do not automatically retry mutating operations without checking their actual outcome.
The action is not a database transaction spanning agent tools, and does not promise
exactly-once execution or resume after a process crash.

## Deployment and audit

Apply tenant migration `V120__Command_Call_AI_Agent_xhu.sql`, then deploy the backend
and React build. The migration creates `AppCommandAgentRun` and
`AppCommandAgentRunEvent`, and updates managed Workflow tool descriptions for type 87.
The action fails before invoking tools if run audit cannot be initialized.

The run row records caller, command, batch, loop key, entry agent, expanded prompt,
settings and final result. Events record agent starts, tool steps, handoffs and automatic
decisions. These tables contain business data and follow tenant database access rules.

Workflow Agent configuration uses `add_task` with `actionType:87, aiAgent:{...}`;
`workflow_config_one_task` accepts `optionsJson.aiAgent` for subsequent edits.

## Validation

Automated tests cover token expansion and missing inputs, result validation,
decision option validation, child execution and parent continuation, context cleanup,
shared step/depth limits, cancellation, browser-host rejection, and Workflow plan/DTO
serialization. A live PLM import still requires a configured tenant, AI credentials,
reachable PLM URL and representative integration validation.
