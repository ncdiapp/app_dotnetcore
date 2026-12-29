# Inline SQL transaction request routed into Workflow construction

Tenant: `TenantDB_WORKFLOW11`. Chat: `workflow-config:15812:0:workflow:list`. Latest saved turn ended at 2026-12-29 15:47:16 UTC (10:47:16 America/Toronto).

## Requested and observed behavior

The user requested only a Master-Detail transaction rooted in the existing `dbo.PlmImportQuery_EntityTable`, its EntityId record key, and an Execute SQL command named `Import Entity Relation Data From MetaData`. The complete relation-import SQL was supplied, with `[TF_xxxx_EntityId]` to be replaced by the real field token. The existing record should load before command execution. The request explicitly ended with saving/verifying metadata without executing SQL. It did not ask for a Workflow or an Iteration.

The agent generated a five-step Workflow construction plan, including a shell, an Iteration, and external command attachment. The plan approval button itself introduced the text “build, save and add Workflow to menu”. After approval, the agent said that the Workflow session lacked transaction editing tools and returned manual UI instructions, still containing the placeholder token.

Run `215c6b255434479a949c0bc945ad94b1` in the local agent log invoked only `explore_platform` and `workflow_list_workflows`. No App Builder handoff, transaction/command write, Workflow creation, or business SQL execution appears in that run. The saved plan is therefore not evidence of completed configuration.

## Cause and correction

`StandaloneTransactionRequest.Matches` previously rejected any request containing the words Workflow or Automation anywhere in its text. The provided SQL includes this error message:

```sql
N'The saved user relation target is missing. Repair the Workflow/catalogue; no replacement table will be created.'
```

That implementation string prevented the existing early App Builder routing from recognizing the standalone request. Workflow planning subsequently examined the whole SQL and history as natural language and invented the extra scope.

The routing check now masks SQL string literals, SQL comments and fenced implementation blocks before checking request scope. The original request, including its entire SQL payload and token placeholder, is preserved for App Builder. A genuine additional request to create a Workflow outside the supplied code still prevents standalone routing.

Continuation recovery skips the recorded standard plan approval buttons when identifying the latest substantive request. A newly typed Workflow request, including a substantive free-text answer, still takes precedence. This lets a continuation recover the original transaction request instead of following the erroneous assistant-generated Workflow plan.

App Builder instructions also distinguish inline SQL from SQL held in a form field: preserve the entire inline script in Execute SQL NotificationMessage, replace the actual field-token placeholders, and read back the saved SQL/load-record setting. Do not substitute the key token alone or return UI instructions while the configuration tools are available.

## Validation and limits

Regression tests cover the supplied relation SQL error message, SQL comments and escaped literals, fenced code, whole-payload preservation during handoff, a genuine follow-on Workflow request, recovery past the mistaken plan approval, and explicit new requests overriding recovery. Existing routing, command completion and peer Workflow tests are included in the focused validation.

Focused Release validation: 53 tests passed, 0 failed.

This investigation reads chat/log records and changes source/tests only. It does not repair live transaction/command metadata, rewrite the saved chat plan, run the SQL, or restart the running backend. The running application must load the updated backend before retrying/continuing the original request.
