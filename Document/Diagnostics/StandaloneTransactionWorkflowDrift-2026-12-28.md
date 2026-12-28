# Standalone transaction request drifted into an unrelated Workflow

Session: `workflow-config:15812:0:workflow:list`, latest run 2026-12-28 20:31 UTC.

## Request and actual result

The user sent only the first split request: create/reuse Master-Detail transaction `PlmImportQuery_EntityTable` rooted in the existing table, include EntityId as record key and QueryInsertData as a field, then save/verify its Execute SQL command. No Workflow was requested.

The first App Builder handoff was refused because the caller had no Workflow shell. The agent then listed old Workflows, inspected unrelated ones, and performed business metadata creation locally. Application 5596 was rejected as ineligible, so the agent invented application name `PLM Management`, created package 5608 and created transaction 2256 with 13 fields. QueryInsertData is field 185. The requested command preview using `[TF_185_QueryInsertData]` failed because FormConfig required HostContext before considering the explicit transactionId. No successful save of that command is present in the trace.

The agent finally called `workflow_open(2250)`, opening the old `Process PLM Entity Tables` Workflow rather than the requested business transaction. The current source chat ended as `Stopped by user` following that UI handoff. This was a scope/routing failure, not a request to build the second-stage loop.

## Changes

- Recognize the current standalone Master-Detail/table request separately from combined Workflow builds. Route it directly to the actual App Builder handoff before Workflow planning or LLM tool selection. A continuation uses the latest substantive user request, not an old assistant Workflow summary; a new Workflow request takes precedence.
- Apply shell-first/unfinished-import/old-branch gates only to the applicable Workflow construction scope. A standalone transaction handoff to App Builder needs no Workflow shell. Active-specialist and actual card/navigation behavior remain unchanged.
- Give App Builder the complete current goal, instructions to reuse a matching partial transaction/command, and an explicit scope excluding old/new Workflow operations.
- Permit App Builder metadata tools to resolve an explicit existing business transaction when no editor transaction is bound. Validate the loaded ID and reject Workflow targets on this fallback. Existing bound Form/Search restrictions remain; malformed hosts fail closed. Other skills do not gain this fallback.
- Instruct App Builder to pass the actual transactionId, use returned field tokens, read back the saved command, and reuse an eligible application package. A missing application choice should be resolved with the user rather than inventing a package name.

## Operational limits

Validation: 147 focused regression tests passed in Release. New coverage exercises the exact split request, continuation/new-goal precedence, preservation of combined Workflow requests, explicit App Builder transaction resolution, missing/Workflow target rejection, bound-form isolation and invalid-host handling. The backend Release build succeeded with zero warnings/errors; `git diff --check` passed.

Only chat/log reads and source/test edits were performed during this investigation. No live definition was repaired or removed, and no business SQL was executed. Transaction 2256 and package 5608 were created by the user's earlier agent run, not this investigation. After the updated backend starts, complete the first request by reusing transaction 2256; verify the requested command before proceeding to the separate loop request.
