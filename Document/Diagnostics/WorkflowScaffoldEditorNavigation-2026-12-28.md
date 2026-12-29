# Workflow scaffold continued on the Management page

## Evidence and cause

The latest inspected Workflow request in `TenantDB_WORKFLOW11`, session `workflow-config:15812:0:workflow:list`, created Workflow 2259 (`4.5.2 Generate All Entity Table Insert Query`). After applying the skeleton, the client immediately sent the scaffold-fill continuation on the list session. No `workflow_open` call occurred before configuration continued.

`WorkflowConfigPlanPlugin` emits `workflow_scaffold_ready` and ends the restricted scaffold turn so a new turn can use the fill tools. The original SharedAgentChat handler always started that new turn in its existing host. This bypassed the tool result's instruction to open the editor. Explicit Workflow IDs allowed configuration to continue on Management.

## Correction

After the saved scaffold turn finishes, SharedAgentChat now checks whether its host is the editor for that exact Workflow. If so, it continues the fill turn there. Otherwise, it opens `workflow-automation-editor` for the saved ID, passes the original chat key and opens the Configurator panel. The existing destination dock creates the editor-bound session, requests copying the original transcript (including the current plan), loads it, and then schedules continuation.

The source does not start a fill turn when navigating. The handoff backup is written without broadcasting an event that could also wake the Management dock. Existing specialist-return notifications retain their default behavior. Failed/cancelled scaffold turns do not trigger this navigation; invalid IDs are ignored. Missing chat identity or navigation failure surfaces an error rather than silently continuing on Management.

## Verification

Focused tests cover Management-to-editor routing, unbound hosts, a different open Workflow, continuation inside the target editor, session-storage recovery, suppressing source wakeups, preserving existing return notifications, missing chat identity, and navigation failure. A destination-dock integration test checks the source-copy request, editor-bound chat identity, Workflow host context and automatic continuation setup.

Both focused Jest suites passed (12 tests total). Frontend TypeScript checking (`tsc --noEmit`) passed. No interactive browser session was used for validation.

No live Workflow definition was changed or executed as part of this fix.
