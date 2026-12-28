# Master-Detail command plus iteration Workflow stopped at its shell

Session audited: `workflow-config:15812:2253:editor:workflow:2253`.

## Requested and saved results

The request has five deliverables: a Master-Detail transaction rooted in the existing `PlmImportQuery_EntityTable`, its `QueryInsertData` field, an Execute SQL command using that field's token, a new DataSet with the supplied nonempty-query filter, and a Workflow that iterates EntityId and calls the external transaction command. Completion also requires validation and menu publication.

The saved result contains only Workflow 2253, root Composition 20, Composition 21 named `Loop Entity Table Insert Query`, and an owned SQL task 22 named `Execute one entity data insert query`. Task 22 contains `SELECT 1`. Task 21 has no enabled iteration, DataSet or key. No transaction with the requested business name was found. The chat called only platform exploration and Workflow tree planning/apply/read/reload tools; it did not create the requested Master-Detail transaction or DataSet, configure its command, or publish the Workflow.

## Causes

1. Peer-transaction intent recognition required wording such as “based on/built on table.” It missed “use the table as root unit.” The approved plan omitted transaction creation entirely and assigned command configuration to Workflow without the prerequisite App Builder branch.
2. Applying Composition 21 advanced Current past scaffold. Fresh-fill continuation required an API/LLM/SQL leaf or external edge, so the two-Composition shell did not trigger it. The model remained in the restricted shell turn and added the owned `SELECT 1` task. That second apply had no scaffold transition left to trigger continuation.
3. The final answer was a nonempty summary of the tree. Existing recovery handled only empty replies, so it did not continue the unfinished approved build.
4. Scaffold classification treated any mention of “placeholder” in a step's instructions as shell construction, including instructions for configuring or removing a placeholder.

## Changes

- Recognize the root-unit wording. For the specific stored-SQL peer-command loop pattern, construct a complete plan: Workflow/loop shell, App Builder transaction/fields prerequisite, peer SQL command, exact requested DataSet/query/key, external attachment/validation/menu, Done. Other Master-Detail/API/literal-SQL and explicitly multi-Workflow requests keep the general planner.
- On continuation, repair the omitted transaction prerequisite in early unfinished legacy plans while preserving their existing Workflow ID. Existing completed/later plans and plans with a Builder branch are unchanged.
- Fresh-fill continuation accepts Composition-only shells and pending specialist handoffs. Once the host queues that fresh turn, terminate the restricted shell invocation so it cannot continue fabricating task details. Existing handoff cards remain boundaries.
- Fill/bind/configure titles are not reclassified as scaffold because their descriptions mention placeholders.
- Reject the requested business SQL command as an owned Workflow substitute in both plan and apply paths. Validation requires enabled DataSet iteration plus the real external Execute SQL command bound to a field token before publication.
- If a round makes successful configuration writes but returns an early summary while the approved plan remains incomplete, continue on the same thread. Allow at most three additional progress continuations; respect user interaction, background execution and completed plans. Surface an explicit incomplete state at the bound. Empty-reply recovery remains bounded.

## Validation and operational limits

Final focused regression run: 111 passed in Release. Final backend Release build: zero warnings/errors. `git diff --check` passed. The expanded Workflow/Agent suite initially reported 351 passing and four failures. All four also reproduce against the pre-change Release `APP.BL.dll` (built at 14:12 local), copied into a temporary test directory: reply fence preservation, invalid task-key handling, missing REST import binding, and menu preview wording. Those failures are outside this fix.

No live Workflow/transaction/DataSet definition or business table data was modified by this investigation. No stored insert SQL or Workflow was executed. Restart the backend and continue the existing Chat to activate the repaired plan and configuration path. Workflow 2253 is not yet complete.
