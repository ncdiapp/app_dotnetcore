# Loop table rows -> existing child Workflow

Inspected latest session `workflow-config:15812:2250:editor:workflow:2250` in tenant data source 2109 on 2026-12-28. No live Workflow or source table was changed or executed during diagnosis.

## Requested and saved behavior

Requested: iterate `PLM_GetAllEntityList___All.EntityId`, call existing Workflow 2246 for each key mapped to its EntityId input, continue past failures, record each entity's outcome.

Saved Workflow 2250: root command 13 -> Composition 14 named Loop Each EntityId -> empty Composition 15 named Call Child Workflow 2246. Iteration is disabled; no DataSet/key is bound; there is no external child reference, input mapping or continue-on-error edge. The Agent returned manual editor instructions instead of filling the workflow.

The tool history shows:

1. Reading child 2246's hierarchy was refused because the chat was bound to parent 2250, contradicting scaffold instructions that required this read.
2. `attach_external` without a root command ID failed. The Agent then guessed task ID 2246 from the Workflow ID.
3. The guessed attachment failed because Workflow 2246 does not exist or is not accessible in this tenant.
4. The Agent substituted an empty Composition. The scaffold checker counted extra tasks as completion and advanced the plan.
5. Automatic fresh-turn continuation only covered API/LLM/SQL typed pipelines, so this loop-child scaffold stopped with its configuration tools unavailable.

## Resource mismatches requiring clarification

Current accessible workflows are 2248, 2249 and 2250. Workflow 2246 is absent. Workflow 2249 is named Create Entity Table from PLM Metadata; it must not be substituted without the user's clarification.

The requested source table is also absent from data source 2109. The existing entity-list table is `dbo.Plm_EntityList___PLM_GetAllEntityList`, with key column `EntityID`. No DataSet selecting the requested source table was created by the failed chat. The actual source identity also needs clarification; do not silently substitute it.

## Source changes

- Hierarchy inspection can read another accessible child Workflow without changing the parent chat's write scope. All existing write tools retain their scope checks.
- Loop-child scaffold preview, apply and advancement require a real reachable external reference to the requested child root. An empty Composition or another child's ID cannot satisfy that contract.
- A real external-child scaffold now triggers the same fresh fill turn as the typed pipeline. Continuation follows the original goal and includes Iteration/key, child input mapping, error policy and logging. It no longer assumes API/LLM/SQL for every pipeline.
- Root detail configuration no longer blocks legitimate parent Iteration or attached-child KEY mapping. A limited option whitelist preserves root identity, child edges and SQL/operation structure.
- `workflow_validate` accepts expected child Workflow/input/key and skip-policy arguments, checking actual saved execution shape and logging. It also checks the actual child input exists and is not the Workflow record primary key. Tool schemas and instructions are upgraded by V128.
- Runtime writes an explicit `Iteration Result` log per processed key, including e.g. `EntityId=4; Result=Succeeded` or `EntityId=5; Result=Failed`. Errors remain visible in detailed logs and are not reclassified as success merely because the parent continues.

## Verification and rollout

Regression covers the observed empty-composition fallback, missing/wrong/skipped/unreachable references, real distinct Workflow/command IDs, enabled Iteration/key, child mapping and error policy, preserved root structure, read-vs-write scope, automatic continuation, and per-key success/failure outcomes. Migration coverage runs the complete normal chain on a disposable database and repeats V128 to check idempotence.

Final checks: **72 focused tests passed**, including migration, iteration configuration, plan/routing and existing pipeline coverage. Backend web Release build passed with 0 warnings/errors. Frontend TypeScript check and `git diff --check` passed.

Source changes and migration are prepared; deployment/restart and normal tenant migrations remain pending. Existing Workflow 2250 remains incomplete until the user confirms the actual child Workflow and source table identities. No table-creation workflow was executed.
