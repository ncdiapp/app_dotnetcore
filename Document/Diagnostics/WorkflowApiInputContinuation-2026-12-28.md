# Repeated API details questions after opening Workflow 2247

Tenant: `TenantDB_WORKFLOW11`. Checked on 2026-12-28.

## Evidence

The original request supplied the PLM entity-list endpoint, a shared header credential, a response described as an object array, and destination table `Plm_EntityList`.

The latest editor chat is `workflow-config:15812:2247:editor:workflow:2247`. After shell creation, it listed no existing API operations, then asked:

1. Register a new API, select an existing provider, or provide details in text.
2. A blank form requiring actionCode, API URL and HTTP method.

The user selected registration, then cancelled the blank details form. No `api_cfg_upsert_provider`, `api_cfg_upsert_api`, or live sample capture occurred in this editor run.

The editor run in the application log (`2971fdbc...`) reports `hist=1`: its only model input was the platform's generic continuation message. The original request remained visible in the persisted transcript but was absent from that model invocation. This is direct evidence of missing runtime conversation context.

## Causes and fixes

- `SharedAgentController` passed `request.Messages` through to the engine without recovering persisted history. Editor auto-continue could send an empty/stale client history. The engine now restores the current user's/current skill's saved conversation before plan routing and model invocation, with client history as fallback when no saved conversation exists.
- The active user request was saved only when a run finished. Opening the editor cancels the old run, so transcript copying could precede saving the initial API request. It is now persisted before tools, HITL questions or editor navigation begin; end-of-run persistence retains its existing deduplication.
- `SharedAgentChat` called `setMessages` and queued auto-continue before a React render updated `messagesRef`. Restored history now updates the ref synchronously.
- `ConfiguratorAgentDock` exposed the old list chat and auto-continue while remapping/copying to the editor chat. The editor key and continuation message are now published together after transcript adoption.
- Integration instructions now distinguish missing saved configuration from missing user input. Provider/internal/API names can be generated. A clearly read/list endpoint can propose GET in the preview; an ambiguous method can be asked alone.
- `ask_user` rejects the observed generic discovery menu and a blank API URL field when the user already supplied an endpoint. It directs the agent back to the original input. Missing-method questions, actual duplicate API choices, and mutation confirmations remain allowed. Unrelated/reference documentation URLs do not count as supplied operation endpoints.

V126 appends the input-reuse rule to Workflow/API/Import agents through the normal tenant migration chain, covering current and newly provisioned tenants. Backend and frontend code changes must be deployed together; prompt changes alone do not repair dropped history.

## Validation

Focused regressions cover empty/stale editor history, later user corrections, stateless callers, duplicate active bubbles, repeat API URL forms/menus, permitted confirmation/method questions, and documentation-link exceptions. The complete fresh-tenant migration regression also executes V126 and verifies its idempotent prompt marker. Existing plan, hand-off, provider and history-summary regressions are included.

The frontend TypeScript check and backend Release build are run separately. No real PLM request/import is executed by these checks. Credentials and full HTTP headers are intentionally omitted from this report.
