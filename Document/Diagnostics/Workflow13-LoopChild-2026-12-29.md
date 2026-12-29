# TenantDB_WORKFLOW13: loop over PLM entities and call a child Workflow

The earlier investigation used WORKFLOW12 and does not establish the outcome of these WORKFLOW13 chats. This investigation used the registered WORKFLOW13 connection (DataSource 2111, company 6059, user 15814), saved chat tool results, and backend logs. No tenant definition was changed and no Workflow or business SQL was executed.

## Saved state at the first audit, before the new 2249 chat

| Resource | Verified value |
| --- | --- |
| Database returned by the registered connection | `TenantDB_WORKFLOW13` |
| Source | `dbo.Plm_EntityList___PLM_GetAllEntityList`, 443 rows |
| DataSet | 2060, source 2111, `SELECT EntityID FROM dbo.Plm_EntityList___PLM_GetAllEntityList` |
| Exact child Workflow | 2247, `2.2 Create One Entity Table` |
| Actual child root command | 3, Composition 200 |
| Child input | field 37, `entityId_37`, temporary parameter, default 4 |
| Child pipeline | 4: Call API 59 (Data Transfer 1), 5: Save 49, 6: Prompt AI LLM 88, 7: Save 49, 8: Execute SQL 42 |
| Child structural validation | valid, zero errors and warnings |
| Parent | 2248 and the exact parent name are currently absent |

The child validation is a configuration check, not an API/LLM/SQL execution test. A currently saved parent cannot be verified while the definition is absent. This investigation did not recreate it or infer why it was removed.

## Two different failure paths

Failed list chat at the first audit: `workflow-config:15814:0:workflow:list`, run `1d74f82fe3c54126a14e111076311af1`.

At backend log time `2026-12-29 16:01:53`, the intent classifier received HTTP 503 from Gemini. The original catch returned `Unclear`; the engine then logged `intent=Unclear readOnly=True constructionPlan=False`, removed write tools, and continued inspection. The saved chat contains 16 tool calls, all inspection/read tools. Its final configuration specification was not an applied configuration. The classifier outage, rather than a missing source table or missing child, explains why this round never created/saved the parent.

Earlier editor chat: `workflow-config:15814:2248:editor:workflow:2248`, run `efc82a79e3204d71853e52ad49571882`.

The original child name in that request was outdated. The agent asked and the user explicitly selected `2.2 Create One Entity Table (ID:2247)`. That answer is authoritative; validation must not reimpose the old name from the first message. The agent created parent 2248/root 9 and DataSet 2060, but repeatedly used unsupported configuration paths:

- `set_edge` resolved only locally owned commands, so it could not update the external edge to child 2247/root 3.
- `isContinueOnError` was silently discarded when the supported operation property is `continueOnError`.
- Failure-handling/logging properties inside `peerKeyMap` were silently discarded; that object only configures the key-to-input mapping.
- Child logging was attempted with the child Workflow as the chat write scope. The supported attached-child path uses the parent Workflow scope and the actual child root command.

The agent eventually used raw command updates as a workaround. Its final saved `workflow_validate(2248, expectedChildWorkflowTransactionId:2247, expectedChildInputFieldId:37, expectedLoopKeyField:"EntityID", requireContinueOnError:true)` returned valid with zero errors and warnings. Therefore the evidence does not support claiming that this earlier round never saved, or that its final key mapping targeted a record ID. It also does not establish runtime success.

## Source changes

- Retry intent classification once. Distinguish infrastructure/malformed-response failure from a legitimate `unclear` intent. After both attempts fail, end the turn with an explicit failure message before entering the execution/tool loop; do not produce an inspection-only substitute for a requested build. Cancellation and read-only intent protections remain.
- Support `set_edge {parent:9, transaction:2247, task:3, continueOnError:true}` by matching the existing external edge on both Workflow and command IDs. A local command with the same ID must remain untouched. Missing external references fail without attaching a substitute.
- Reject unknown operation options and unsupported `peerKeyMap` properties with actionable guidance instead of reporting success after discarding them. Keep the real field-37 key mapping supported.
- Document the canonical external-edge and attached-child logging paths in the agent instructions, and require parent validation with the expected child/input/key/failure policy before claiming completion.
- Include the actual child error messages alongside EntityID and success/failure in each iteration outcome log.
- Remove the previous tenant-specific English request parser. It did not address the outage and could reject the user's later child-selection clarification.

## Verification and limits

Release business-library rebuild succeeded. The focused classifier/external-edge/loop-contract suite passed all 43 tests. The expanded related suite passed 128 of 131 tests. All three remaining failures also reproduce with `WorkflowChangeSet.cs` taken from HEAD before these changes:

- `Invalid_operations_are_rejected_with_reason`, invalid `add_task` key case.
- `Add_task_71_refuses_missing_or_non_import_setting`.
- `Publish_to_menu_previews_the_menu_and_refuses_moving_application`.

At that audit the changes had not been verified through a restarted interactive backend. The model retry tests used a fake service, including the observed transient HTTP 503 path. No live construction chat, child Workflow, PLM API call, LLM generation, or generated SQL execution was performed by this investigation.

## Follow-up: new Workflow 2249 has no independent Iteration Loop task

The user's next test created Workflow 2249, `3.1 Create All Entity Tables`. Its saved editor chat is `workflow-config:15814:2249:editor:workflow:2249`, updated `2026-12-29T22:47:57.79` in the tenant session table. Reading the actual definition confirms:

```text
2249: 3.1 Create All Entity Tables
  root command 10 (Composition 200)
    IsBatchCommand = true
    DataSet = 2060, KEY = EntityID
    start/end and error logging = true
    external edge -> Workflow 2247, root command 3
      continueOnError = true
```

The parent defines only command 10. There is no independent loop task. Iteration settings are present on the root, so this is a task-tree construction defect rather than an absent DataSet binding. The previous code explicitly instructed `create_workflow + attach_external only` and allowed root Iteration in loop-child verification; its valid result therefore did not establish the independent task shape the user expects.

The follow-up patch changes the loop-child plan template, planner instructions, all engine shell instructions and the module guide to require:

```text
Workflow root (Iteration off)
  Iteration Loop (owned Composition 200, Iteration enabled)
    External: 2.2 Create One Entity Table (Workflow 2247/root 3)
```

Shell creation must include `add_task {key:'iterate_each_row', name:'Iteration Loop', actionType:200}` and `attach_external {parent:'iterate_each_row', transaction:2247, task:3}`. The fill step enables Iteration and binds DataSet/KEY on that independent task. Loop-child scaffold checking now refuses a direct root-to-child reference even when the parent has only one owned command. Final expected-child validation excludes the root from qualifying loops and also rejects an enabled root wrapping a second loop. Other generic Workflow validation and runtime support for existing root Iteration are unchanged. The module contract is revised to `wf-contract-15`.

Follow-up validation: 88 related tests pass, including the exact saved root-10/child-2247 shape, an unconfigured independent loop placeholder, prevention of nested root Iteration, and creation/fill/JSON round-trip of a real three-level tree using the normal task operations. Running the updated read-only `workflow_validate` implementation against actual saved Workflow 2249 returns `valid=false`, three loop-child errors and zero warnings: root Iteration is enabled, no independent matching loop exists, and the external child is not attached under such a loop. The investigation still has not changed Workflow 2249 or run any Workflow. The independent-loop patch requires an updated backend and a subsequent save-only construction test before claiming end-to-end success.
