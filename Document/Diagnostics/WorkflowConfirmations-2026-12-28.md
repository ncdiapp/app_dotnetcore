# Workflow build confirmation audit

Read-only audit of the latest saved chat, `workflow-config:15812:2250:editor:workflow:2250`, updated 2026-12-28 17:49:26 in the tenant database.

The transcript contains one initial Steps approval and six subsequent Apply decisions: structural configuration, combined Iteration/peer KEY mapping, parent logging, another structural configuration, loop logging and child root logging. It also asks for the child Workflow ID and approval to fetch all 443 entity rows. Tool histories are cumulative; repeated tool entries were not counted as separate confirmation events.

The six Apply cards originated in two independent server gates: configuration-plan application and task-detail configuration. Previously only shell creation reused the initial Steps approval. This caused necessary implementation details to interrupt a goal the user had already approved.

## Changes

- `WorkflowBuildApproval` reuses the persisted Steps plan for routine configuration of its new parent, while the current step is Workflow-owned and past scaffold. The exact `ScaffoldWorkflowTransactionId` must match. There is no model-supplied approval flag. A local plan, including a completed plan, takes precedence over a list-chat fallback.
- Both write gates consult this policy after their existing identity, scope, preview and validation checks. Parent task details and additive/configuration operations save without another Apply card. Moving the same command reference (detach plus matching attach in one validated package) is covered; standalone detachment or replacement with a different target is not. Deletion and scheduling still require their existing decision. Active builds defer menu publication until final validation, rather than publishing partway through task configuration. Existing workflows unrelated to this build do not inherit configuration approval.
- Attached child roots may automatically receive invocation KEY mapping and basic outcome logging. Changing other child tasks, prompt/SQL logic, payload logging or shared behavior retains confirmation. Existing resource reuse/source selection gates remain in effect.
- Initial approval text explicitly covers creating, configuring, validating, saving and adding the full Workflow to the Workflow Automation menu, with separate approval for execution and other excluded actions. After the user's follow-up clarification, successful final configuration defaults to menu publication through the existing auto-applying `workflow_publish_to_main_menu` tool, then Done. That tool now revalidates the saved definition before publishing. Explicit requests not to publish take precedence. Publication does not run the Workflow or enable scheduling.
- Scaffold exposes the existing read-only `workflow_list_workflows` tool. Name lookup must precede asking for an ID. `explore_platform` does not enumerate Workflow definitions.
- DataSet configuration instructions use column metadata or one sample row rather than fetching every loop key. The preview query is separate from the persisted runtime query: default runtime SQL selects all requested rows without TOP, OFFSET/FETCH or a fixed preview count unless the user requests a limit. Row-limit protection stays enabled for actual requests to retrieve/display data. Instructions require a dedicated DataSet rather than overwriting an unrelated existing one.

Runtime confirmation: `ExecuteBatchCommand_LoopOnDataSetOrSearch` executes the saved DataSet QueryText and iterates every returned DataRow. It does not use chat preview limits. Current 443 rows is an observation, not a saved execution limit; future runs query the then-current rows.

## Validation and rollout

Focused tests: 71 passed, covering approval scope, observed loop/KEY/logging settings and reference moves, protected operations in mixed packages, shared-child restrictions, completed plans and scaffold lookup availability. Backend build result is recorded with the implementation report.

No live Workflow/chat/DataSet records were changed, and no Workflow was run. Changes require backend deployment. These additional changes add no SQL schema or tool-parameter changes; approval policy and late Agent instructions run in application code. Earlier uncommitted V128 changes remain separate deployment requirements for their own features.
