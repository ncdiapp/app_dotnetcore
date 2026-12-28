# App Builder handoff left transaction without command

## Observed latest chat

Tenant WORKFLOW11, user 15812. Specialist session `2d4dbe78-673b-4490-9365-3c86547afc90`, updated 2026-12-28 20:44 UTC.

- Caller handed the standalone transaction request to App Builder.
- App Builder reused transaction 2256, `PlmImportQuery_EntityTable`, and inspected its fields (EntityId 182; QueryInsertData 185).
- No command write occurred. App Builder lacked `upsert_command`, tried command and form specialists that did not register it, then returned to the Workflow caller.
- The transferred original request was clipped around `- Load`, losing the load-existing-record and verify-without-execution constraints.
- The generic chat auto-start sent `Resume the Workflow trunk now` even to App Builder.
- Handoff navigation opened a specialist chat without opening the completed business transaction.

## Source corrections

- App Builder receives only the active registered command metadata tools and file reader it needs from the shared platform libraries. Explicit exclusions and agent-owned overrides still apply. Runtime and handoff capability inventory use the same resolver.
- Command knowledge reads fall back to the shared configurator KB if the App Builder starter lacks that file.
- Preserve full user request text across handoff evidence and the original-request block.
- Specialist auto-start resumes its own branch; Workflow keeps its existing trunk resume instruction.
- For the explicit named transaction + named stored-SQL command request, verify saved transaction metadata, command existence, Execute SQL type, and the real requested field token. Refuse premature return and attempt bounded continuation if the model stops early.
- After successful metadata verification, emit a completion event. The UI opens that transaction's Data Model Operation page after the turn ends.

No business SQL was executed. No live transaction or command metadata was changed during this investigation.

## Verification

Targeted backend regression suite covers missing command, wrong command type, wrong field token, exact full handoff request preservation, limited App Builder capability selection, and preserving the boundary of a Workflow-owned multi-step plan. Frontend TypeScript check passed. Final suite and Release build results are recorded in the task response.
