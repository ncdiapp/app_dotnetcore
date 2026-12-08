# Workflow Agent Backend Scheduler — Product Requirements Document

**Project:** App-netore  
**Author:** Sean Zhang / Codex  
**Date:** 2026-12-04  
**Status:** Proposed  
**Audience:** Product, platform engineering, workflow administrators, QA, operations

---

## 1. Summary

This product lets an administrator finish configuring a Workflow through the Workflow Agent, click **Setup Job**, and have the backend execute that Workflow automatically on a defined schedule.

The scheduled execution path is a backend job system. It must not depend on an open browser, an active Agent chat, or a long-running HTTP request. The Workflow Agent is responsible for helping the user configure and validate the Workflow; the scheduler is a deterministic backend service that persists the schedule, creates a durable run, and invokes the existing Workflow Automation runtime.

The first implementation host is the ASP.NET Core web application using a `BackgroundService` and durable database leases. This keeps deployment simple while preserving the same adapter-neutral contract for a later separate Windows Service or other worker host. The current Windows Task Scheduler integration remains a compatibility/migration path.

## 2. Problem Statement

Today a user can configure a Workflow Automation definition, but the path from configuration to reliable backend execution is incomplete:

- Configuration completion and schedule setup are separate concepts but are not represented by one durable job record.
- The current Windows Scheduler path creates an OS task directly from the web request.
- The task command carries only a Workflow ID, which is insufficient to prove tenant, company, data source, authorization, configuration revision, and runtime parameter context.
- A successful `schtasks /create` call does not prove that a Workflow run was created or completed.
- Schedule fields such as start date, end date, time zone, overlap behavior, and misfire behavior need a single validated contract.
- Users need to see whether a job is configured, deployed, waiting, running, succeeded, or failed and must be able to inspect the exact run.

The product must turn **Setup Job** into an auditable, repeatable flow:

```text
Configure Workflow Agent
        │
        ▼
Validate configuration + parameters + runtime capability
        │
        ▼
Setup Job → persist job + immutable configuration snapshot
        │
        ▼
Provision scheduler adapter / runner
        │
        ▼
Trigger creates durable Workflow Run
        │
        ▼
Workflow Automation runtime executes in the backend
        │
        ▼
Monitor status, logs, result, retry, or stop
```

## 3. Goals

| Goal | Success condition |
|---|---|
| Configure and schedule without developer intervention | An authorized administrator can complete configuration, validation, and Setup Job from the Workflow surface. |
| Execute without a browser session | A closed browser or disconnected Agent chat does not affect a scheduled run. |
| Preserve execution context | Every run has tenant/company identity, Workflow ID, job ID, configuration revision/hash, parameter snapshot, trigger source, and a correlation ID. |
| Make configuration changes safe | Each run resolves the latest published Workflow revision at run start and then stores an immutable snapshot for that run; a run already accepted never changes underneath the worker. |
| Make outcomes observable | The user can see next run, last run, current state, run ID, task-level progress, errors, and logs. |
| Prevent duplicate business execution | Trigger delivery and worker retry are idempotent; the default policy allows at most one active run per Workflow job. |
| Support the current web deployment | The ASP.NET Core host can run the scheduler, runner, and worker through a durable `BackgroundService`; a separate Windows Service remains an optional scale-out adapter. |
| Keep the platform extensible | The schedule and run contracts do not expose `schtasks` syntax or a hard-coded executable path to the UI or Agent. |

## 4. Non-Goals

- Replacing the Workflow Automation editor or the Workflow Configurator Agent.
- Allowing the LLM to execute arbitrary operating-system commands.
- Providing a general-purpose cron editor in the first release.
- Running multiple business records in parallel unless the Workflow runtime explicitly supports the configured concurrency.
- Treating a scheduler task creation success as a Workflow business success.
- Automatically changing Workflow configuration when a scheduled run fails.
- Building a new visual workflow engine; execution reuses the existing Workflow Automation runtime.
- Supporting every operating system in the first release. The ASP.NET Core web host is the first implementation host; the adapter contract must support a later Windows Service or cloud worker.

## 5. Personas and Roles

### 5.1 Workflow Administrator

Configures the Workflow Agent, supplies parameter defaults or schedule inputs, clicks Setup Job, and monitors runs. The administrator must have permission to configure and run the target Workflow in the selected tenant/company context.

### 5.2 Platform Operator

Installs and monitors the scheduler adapter/runner, verifies host health, manages deployment permissions, and investigates infrastructure failures. The operator cannot use host access to bypass tenant authorization.

### 5.3 Workflow Runtime Worker

A backend process, not a human and not an LLM. It claims due jobs, creates runs, invokes the Workflow Automation runtime, records progress, and emits terminal status.

### 5.4 Workflow Configurator Agent

An AI-assisted configuration surface. It may propose configuration changes, but the user must explicitly apply them. It cannot silently create an active scheduled job or execute a production Workflow as part of configuration.

## 6. User Experience

### 6.1 Preconditions

The **Setup Job** action is enabled only when all of the following are true:

1. The Workflow is saved and has a stable Workflow transaction ID.
2. The Workflow configuration passes the same server-side validator used by the editor.
3. All required Workflow parameters have a valid default, a schedule input mapping, or an explicitly approved runtime source.
4. Every task has a supported execution contract and its referenced resources are accessible.
5. The current user can configure and run the Workflow in the current tenant/company context.
6. The selected scheduler adapter reports that it is available, or the user is shown that the job will be saved as **Not Deployed** and cannot run automatically.

The client must never decide that a Workflow is runnable based only on the presence of fields in the form. The backend repeats every check.

### 6.2 Setup Job flow

1. The user completes Workflow configuration with the Workflow Agent.
2. The user saves the Workflow.
3. The user clicks **Setup Job**.
4. The backend returns a validation summary, including errors, warnings, configuration revision/hash, and scheduler capability status.
5. The user selects or confirms:
   - Job name.
   - Schedule type: `ONCE`, `MINUTE`, `HOURLY`, `DAILY`, `WEEKLY`, or `MONTHLY`.
   - Start date/time.
   - Time zone.
   - Repeat interval and weekday/month-day values where applicable.
   - Optional end date/time.
   - Runtime parameter values or parameter mappings.
   - Overlap policy.
   - Misfire policy.
6. The UI shows a preview: configuration revision, parameter summary, next trigger time, execution identity, adapter/runner, and any deployment warning.
7. The user clicks **Create Job** and confirms the side effects.
8. The backend atomically persists the job definition and snapshot, then provisions or updates the scheduler adapter.
9. The UI shows the job ID, status, next run time, and deployment result.
10. The user can navigate to **Job Details**, **Run History**, or **Monitor** without reopening the Agent chat.

`Setup Job` creates a schedule. It does not mean “run the Workflow now.” A separate **Run Now** action creates an on-demand run through the same run-start service.

### 6.3 Job management

The Job Details screen must support:

- View job definition, configuration revision/hash, parameter snapshot, and audit history.
- Preview the next five trigger times.
- Enable, disable, pause, resume, update, and delete a job.
- Run now, subject to authorization and concurrency rules.
- Reconcile the logical job with the scheduler adapter.
- View last run, active run, failed run count, and next run.
- Open a specific run in the existing Workflow Monitor.

Updating a job creates a new job revision. An active run keeps the snapshot it already accepted. Deleting a job removes future triggers but does not delete historical runs or logs.

## 7. Functional Requirements

### FR-1: Configuration validation

The setup endpoint must validate the complete Workflow definition before creating an active job:

- Workflow exists and is in the current tenant/company scope.
- Workflow is saved and not in an editor-only unsaved state.
- Workflow tree has no structural errors, orphan commands, unsupported operation types, invalid edges, or unresolved external references.
- Required fields, parameters, data sources, mappings, formulas, imports, API settings, files, and plugin references are valid.
- Scheduler-invoked execution is permitted for every task. UI-only operations must be rejected or clearly marked unsupported.
- The Workflow can run without browser-only state, chat state, or user-local memory.
- The server returns warnings separately from blocking errors.

### FR-2: Parameter contract

Every scheduled parameter must declare:

| Field | Requirement |
|---|---|
| `fieldId` / `stableKey` | Identifies the actual Workflow field or parameter. |
| `type` | Server-supported type; values are type-checked before execution. |
| `nullable` / `required` | Required values cannot be omitted. |
| `defaultValue` | Optional setup-time default. |
| `source` | `JobDefault`, `TriggerInput`, `System`, or approved runtime source. |
| `writable` | Prevents a schedule from writing protected system fields. |
| `allowedValues` / range | Optional validation constraint. |
| `logPolicy` | Full, masked, or never log. Secrets are never logged. |

The schedule must store a typed, normalized parameter snapshot. It must not store an opaque string that the runtime later interprets differently.

Because jobs follow `LatestPublished`, the run-start API must revalidate and normalize the stored job inputs against the latest published parameter contract on every run. If a published revision removes, renames, or incompatibly changes a required parameter, the run is blocked with an actionable validation error; the service must not guess a mapping or fall back to an older revision.

### FR-3: Schedule types

| Type | Required values | Semantics |
|---|---|---|
| `ONCE` | Start date, start time, time zone | One trigger; job becomes completed or disabled after the trigger is accepted. |
| `MINUTE` | Start time, positive interval | Every N minutes within the optional active window. |
| `HOURLY` | Start time, positive interval | Every N hours within the optional active window. |
| `DAILY` | Start time, positive day interval | Every N days. |
| `WEEKLY` | Start time, weekday set, positive week interval | Selected weekdays every N weeks. |
| `MONTHLY` | Start time, valid month-day set, positive month interval | Selected days every N months. Invalid dates must have an explicit policy. |

The service must calculate and return `nextRunAt` in both the configured time zone and UTC. Daylight-saving transitions must be handled by the time-zone library, not by string arithmetic.

### FR-4: Overlap and misfire policy

The first release supports:

- `QUEUE_ONE`: default; keep one pending occurrence while a run is active.
- `SKIP`: do not create a run when another run for the same job is active; record a skipped occurrence.
- `REJECT`: reject a setup request if the selected policy is unsupported by the adapter.

The first release does not support `PARALLEL` for a Workflow job by default. Parallel execution requires an explicit future capability and a resource-locking design.

If the scheduler is unavailable at the expected trigger time, the job uses the configured misfire policy:

- `RUN_ONCE`: create one run when the adapter recovers.
- `SKIP`: record the missed occurrence and wait for the next schedule.
- `FAIL_JOB`: disable the job and require administrator action.

### FR-5: Durable job creation

The setup operation must be idempotent. A client retry with the same idempotency key must return the original job result and must not create duplicate adapter provisioning or a duplicate active job.

The transaction must persist:

1. Job definition and recurrence.
2. Tenant/company and authorization context.
3. Workflow identity and revision policy (`LatestPublished` for this product).
4. Typed parameter snapshot.
5. Adapter provisioning request/outbox message.
6. Audit record identifying the user and confirmation.

The system must not report `Active` until adapter provisioning has succeeded or the platform explicitly supports a durable hosted worker with no external provisioning step.

### FR-6: Canonical backend run start API

The implementation must recreate one canonical backend run-start API rather than letting each trigger source call a different Workflow runtime entry point. The initial contract is:

`POST /internal/workflow-runtime/runs/start`

The API accepts a validated job/run request containing `JobId`, `TenantId`, `CompanyId`, `WorkflowTransactionId`, `WorkflowTransactionRId`, `TriggerSource`, `TriggerOccurrenceId`, `IdempotencyKey`, `ParameterOverrides`, `CorrelationId`, and the requested execution identity. It resolves the latest published Workflow revision, validates it, creates the durable run, and returns the Run ID. It must be callable by the Windows Service and by approved application triggers, but not by the browser directly.

Every trigger source uses this one run-start service:

- Scheduler trigger.
- Run Now.
- Approved API/Webhook trigger.
- Existing application trigger, when migrated.

The run-start service must:

1. Authenticate the trigger or validate an internal adapter credential.
2. Resolve the job and tenant/company context.
3. Verify that the job is enabled and resolve the latest published Workflow revision.
4. Apply overlap and idempotency rules.
5. Create a durable `WorkflowRun` before invoking business execution.
6. Store the exact published configuration revision/hash and typed parameter snapshot selected for this run.
7. Create or link the existing `AppBatchLog` record and correlation identifiers.
8. Queue the run for a worker and return the run ID.

The scheduler callback must not execute the full Workflow synchronously inside the scheduler loop, OS task, or web request.

### FR-7: Workflow execution

The worker invokes the existing Workflow Automation runtime using the run context. The runtime must receive:

- Tenant/company identity.
- Workflow transaction ID and transaction RID when applicable.
- Job ID and run ID.
- Configuration revision/hash.
- Typed runtime parameter values.
- Correlation ID.
- Cancellation token and execution deadline.
- Approved execution identity.

Task progress, errors, command logs, external call results, batch iteration records, and final status must be linked to the same run. The worker must not treat a process exit code as sufficient proof of business success.

### FR-8: Run lifecycle

Supported run states:

```text
Requested → Accepted → Queued → Running → Succeeded
                                      ├→ Failed
                                      ├→ CancelRequested → Cancelled
                                      ├→ TimedOut
                                      ├→ Blocked
                                      └→ Unknown
```

State changes are server-side and append an audit event. `Unknown` means the worker or external system may have executed work but the final outcome cannot yet be proven; it must not be silently converted to `Failed` and retried if the Workflow has non-idempotent side effects.

### FR-9: Retry and recovery

- Adapter delivery may retry with exponential backoff and an idempotency key.
- Run creation may retry safely before the run is accepted by the worker.
- Each published Workflow has a retry policy flag: `ManualOnly` (default) or `AutomaticIfSafe`.
- A Workflow may use `AutomaticIfSafe` only when its operations are explicitly marked retry-safe. If any operation is non-idempotent or unknown, the run is not automatically retried.
- An unknown external outcome becomes `ReconciliationRequired`; an administrator may manually reconcile the external status and then explicitly start a follow-up run.
- Business task retry follows the Workflow operation’s idempotency contract and the Workflow-level retry policy.
- A stopped worker must resume or reconcile queued/running runs after restart.
- A run cannot be created for an unknown tenant, missing Workflow, invalid snapshot, or unauthorized identity.

Manual reconciliation must preserve the original Run ID, external reference, evidence, operator, decision, and follow-up Run ID. Clearing logs or blindly rerunning the original run is not reconciliation.

### FR-10: Observability

Every job and run must expose:

- Job ID / Run ID / correlation ID.
- Workflow name and ID.
- Trigger source and scheduled occurrence.
- Configuration revision/hash.
- Tenant/company and execution identity, subject to authorization.
- Created, accepted, started, completed, and last-heartbeat timestamps.
- Current status and terminal reason.
- Next run and last run.
- Task-level progress and command logs.
- Adapter deployment state and last reconciliation result.

Logs must be searchable by job ID, run ID, batch number, Workflow ID, and correlation ID. Credentials, access tokens, and masked parameter values must not be written to ordinary logs.

## 8. Proposed Architecture

```text
Workflow Editor / Workflow Agent
              │ HTTPS
              ▼
Workflow Schedule API
              │
       Schedule/Run Service
       ┌──────┴─────────┐
       │                │
 Job/Run Store       Outbox
       │                │
       ▼                ▼
 Hosted Scheduler   Windows Scheduler Adapter
       │                │
       └──────┬─────────┘
              ▼
       Runner callback
              ▼
        Run-start service
              ▼
        Workflow work queue
              ▼
   Workflow Automation Worker
              ▼
 Existing Workflow runtime + AppBatchLog/AppLogTrack
```

### 8.1 Components

**Schedule API** — validates requests, returns preview/capabilities, and handles job lifecycle commands.

**Schedule/Run Service** — owns job state, snapshotting, trigger calculation, idempotency, run creation, overlap, misfire, and reconciliation.

**Scheduler adapter** — maps a logical job to a trigger mechanism. The first adapter is `WebHostedSchedulerAdapter`: an ASP.NET Core `BackgroundService` owns the polling loop, leases due jobs from the database, and starts runs in-process. A later `WindowsServiceSchedulerAdapter` can use the same contracts and durable lease tables. Neither adapter creates one OS Task Scheduler task per Workflow job.

**Runner** — the hosted scheduler or separate worker process that resolves due jobs, submits trigger requests, and consumes Workflow runs. It must resolve tenant/job context from the durable job record; it must not infer tenant context from only a Workflow ID.

**Workflow worker** — consumes a run, invokes the existing Workflow runtime, updates heartbeat/progress, and persists terminal outcome.

**Reconciler** — compares logical job state with adapter state and reports drift, missing task, duplicate task, disabled task, or wrong command identity.

### 8.2 Web-hosted worker and tenant context requirements

The web-hosted scheduler must:

- Run as an ASP.NET Core `BackgroundService`, not as a fire-and-forget thread created by a controller.
- Resolve scoped services through `IServiceScopeFactory` for each polling cycle.
- Lease due jobs with SQL row locks and lease expiration so multiple web instances do not execute the same occurrence.
- Reclaim work after an application restart when the previous lease expires.
- Submit each occurrence with a durable job reference and idempotency key.
- Return or log scheduler health, next run time, lease state, and database connectivity.
- Preserve existing run history when a job is updated, disabled, or deleted.

The web application must not require one physical Windows account per tenant. `CompanyWinScheduleUser` is the application-level execution identity. At setup time, the server captures the authenticated user's tenant context and creator ID. At run time, it creates a synthetic `AppClientIdentity` containing the saved `CompanyId`, the authoritative tenant `DataSourceId`, the decrypted tenant connection string, tenant database name, internal session token, and `CurrentLoginUserType = CompanyWinScheduleUser`.

The original browser session is never reused for a later run. The creator user ID is retained for audit only. If a future integration requires Windows Integrated Authentication to an external resource, that resource may add a separate credential/identity mapping; it is not required for ordinary tenant database routing.

A separate Windows Service remains an optional adapter for workloads that need independent scaling, stronger process isolation, or long-running execution. It must use the same job, lease, tenant-context, and run-start contracts.

## 9. Data Model

The following logical entities are required. Physical names may follow the project’s existing naming conventions.

### 9.1 `WorkflowScheduleJob`

| Field | Description |
|---|---|
| `JobId` | Durable primary key. |
| `TenantId`, `CompanyId` | Execution scope; never inferred from Workflow ID. |
| `WorkflowTransactionId`, `WorkflowTransactionRId` | Target Workflow identity. |
| `JobName` | User-facing unique name within tenant/company. |
| `Status` | `Draft`, `Provisioning`, `Active`, `Paused`, `Disabled`, `NotDeployed`, `Error`, `Deleted`. |
| `ScheduleType`, `ScheduleJson` | Validated recurrence definition. |
| `TimeZoneId` | IANA or Windows time-zone identifier with normalized server representation. |
| `StartAt`, `EndAt` | Optional active window. |
| `OverlapPolicy`, `MisfirePolicy` | Explicit execution policy. |
| `WorkflowRevisionPolicy` | `LatestPublished`; the revision is resolved at each run start. |
| `LastResolvedWorkflowRevision`, `LastResolvedWorkflowHash` | Most recent published revision used by a run; informational only. |
| `ParameterSnapshotJson` | Typed values, masked/encrypted according to policy. |
| `AdapterType`, `AdapterTaskId` | Logical adapter and external identity. |
| `RetryPolicy` | `ManualOnly` or `AutomaticIfSafe`; bounded by application settings. |
| `NextRunAtUtc`, `LastRunAtUtc` | Materialized scheduling values. |
| `IdempotencyKey` | Setup request deduplication. |
| Audit fields | Created/modified user, company, timestamps, and reason. |

### 9.2 `WorkflowRun`

| Field | Description |
|---|---|
| `RunId` | Publicly traceable run identity. |
| `JobId` | Source schedule job; null only for approved non-job triggers. |
| `TriggerOccurrenceId` | Prevents duplicate handling of one scheduled occurrence. |
| `TriggerSource` | `Scheduler`, `RunNow`, `Api`, or migrated application trigger. |
| `TenantId`, `CompanyId` | Copied from the accepted job snapshot. |
| `WorkflowTransactionId`, `WorkflowTransactionRId` | Target Workflow. |
| `WorkflowRevision`, `WorkflowHash` | Exact configuration executed. |
| `ParameterSnapshotJson` | Exact typed values used by the run. |
| `RetryMode` | Whether the run was eligible for automatic retry or required manual reconciliation. |
| `Status`, `StatusReason` | Lifecycle state and diagnostic reason. |
| `BatchNumber` | Link to existing batch/run logging. |
| `AppBatchLogId` | Link to `AppBatchLog` where available. |
| `CorrelationId` | Cross-service trace identity. |
| `Attempt`, `HeartbeatAt`, timestamps | Recovery and monitoring. |
| `IdempotencyKey` | Prevents duplicate run creation. |

### 9.3 Relationship to existing runtime logs

`AppBatchLog` and `AppLogTrack` remain the detailed Workflow runtime log stores. The new job/run records provide durable orchestration identity and must link to those records. The implementation must not create a second unconnected history screen.

### 9.4 `TenantExecutionIdentity`

Each scheduled run must have a tenant-scoped application execution identity. A physical Windows account is not required unless an external resource explicitly requires Windows Integrated Authentication.

| Field | Description |
|---|---|
| `IdentityId`, `TenantId`, `CompanyId` | Durable identity scope. |
| `IdentityType`, `RuntimeUserId` | Application identity type and optional tenant service-user ID; the first implementation uses `CompanyWinScheduleUser`. |
| `CredentialReference` | Optional reference to an approved credential/secret store for future external resources; never a raw password. |
| `DataSourceScope` | Resources the identity is allowed to access. |
| `Status` | `Pending`, `Active`, `Disabled`, `RotationRequired`, or `AccessTestFailed`. |
| `LastAccessTestAt`, `LastAccessTestResult` | Evidence that the identity can access the required data source. |
| `CreatedBy`, `ApprovedBy`, `RotatedAt`, `DisabledAt` | Identity lifecycle audit. |

The hosted worker applies this identity through a controlled `AppClientIdentity`/`ServerContext` scope. It must not reuse a browser session or infer a tenant from only a Workflow ID.

## 9.5 Application settings

Queue capacity, retry limits, and retention are deployment/application settings, not user-editable schedule fields. The effective values must be visible to platform operators and returned by capability diagnostics.

Required setting keys:

| Setting | Scope |
|---|---|
| `WorkflowScheduler:WebHosted:MaxQueuedRunsPerJob` | Maximum queued runs for one job in the web-hosted adapter. |
| `WorkflowScheduler:WebHosted:MaxQueuedRunsPerTenant` | Maximum queued runs across one tenant in the web-hosted adapter. |
| `WorkflowScheduler:WebHosted:MaxQueuedRunsPerHost` | Maximum queued runs on one web-hosted scheduler instance. |
| `WorkflowScheduler:MaxAutomaticRetryAttempts` | Upper bound for approved automatic retries. |
| `WorkflowScheduler:Retention:JobSnapshotsDays` | Retention for schedule/job snapshots. |
| `WorkflowScheduler:Retention:RunHistoryDays` | Retention for run records and summary status. |
| `WorkflowScheduler:Retention:DetailedLogsDays` | Retention for task/command details and payload diagnostics. |
| `WorkflowScheduler:Retention:AuditRecordsDays` | Retention for setup, security, reconciliation, and state-change audit. |

The application must reject unsafe or missing production values at startup or mark scheduling `NotReady`; it must not silently use unlimited queues or delete records immediately when a setting is absent.

## 10. API Contract

The exact controller naming may follow the existing `AppTransactionController` conventions. The logical API contract is:

| Endpoint | Purpose |
|---|---|
| `GET /workflows/{workflowId}/scheduler/capabilities` | Return adapter, OS, runner, permission, health, deployment, and supported schedule capabilities. |
| `POST /workflows/{workflowId}/scheduler/preview` | Validate configuration/parameters and return warnings, errors, normalized schedule, hash, and next trigger times. |
| `POST /workflows/{workflowId}/jobs` | Create or update a job with idempotency key and explicit user confirmation. |
| `GET /workflows/{workflowId}/jobs` | List jobs visible to the current user. |
| `GET /jobs/{jobId}` | Return job definition, deployment, next/last run, and audit summary. |
| `POST /jobs/{jobId}/enable` | Provision/enable future triggers. |
| `POST /jobs/{jobId}/disable` | Disable future triggers without deleting history. |
| `POST /jobs/{jobId}/reconcile` | Compare logical and adapter state. |
| `POST /jobs/{jobId}/run-now` | Create an on-demand run through the common run-start service. |
| `GET /jobs/{jobId}/runs` | List run history with pagination and status filters. |
| `GET /runs/{runId}` | Return snapshot, status, progress, errors, and links to detailed logs/monitor. |
| `POST /runs/{runId}/cancel` | Request cancellation and report actual cancellation state separately. |
| `POST /runs/{runId}/reconcile` | Record an administrator’s external-outcome decision and optionally authorize a follow-up run. |
| `POST /internal/workflow-runtime/runs/start` | Canonical internal run-start API used by the Windows Service and approved application triggers. |
| `POST /runner/v1/triggers` | Authenticated adapter/runner trigger endpoint; creates or resolves one run idempotently. |
| `POST /runner/v1/heartbeat` | Runner/worker health and run heartbeat. |

Every mutating endpoint returns a machine-readable error code, human-readable message, correlation ID, and current resource state. No endpoint accepts raw `schtasks` command text.

## 11. Security and Tenant Isolation

- Resolve tenant/company from the authenticated user or signed internal runner credential.
- Verify Workflow access, schedule-job access, and runtime execution permission independently.
- Resolve and validate the tenant-scoped application execution identity before a worker accesses tenant/company data.
- Revoke or disable the tenant identity when the tenant is suspended, deleted, or fails security review.
- Store adapter credentials and secrets in the existing approved secret mechanism; never put them in task names, command-line arguments, or ordinary logs.
- Do not allow a user to choose an arbitrary executable, working directory, task folder, run-as identity, or shell command.
- Treat parameter mappings and external references as untrusted input and validate against the Workflow contract.
- Audit setup, update, enable, disable, delete, run-now, cancel, reconcile, and adapter failures.
- If a job points to a deleted, moved, or unauthorized Workflow, disable future execution and report the reason.
- A job created by one tenant must not be discoverable by task enumeration, ID guessing, or runner callbacks from another tenant.

## 12. Failure Handling

| Failure | Required behavior |
|---|---|
| Validation error | Do not persist an active job; return field/task-level errors. |
| Runner not installed/healthy | Save only as `NotDeployed` if the user explicitly confirms; show that it cannot run automatically. |
| Adapter permission failure | Keep logical job, set `Error`, preserve provisioning diagnostics, and offer retry after remediation. |
| Duplicate setup request | Return original job/provisioning result; do not create a duplicate task. |
| Duplicate trigger | Resolve to the existing run using occurrence/idempotency key. |
| Worker restart | Reconcile queued/running runs using heartbeat and policy; do not blindly rerun unknown side effects. |
| Latest published revision is invalid | Do not start the run; record the resolved revision and validation error, and require the Workflow to be fixed/published before the next attempt. |
| Runtime task failure | Mark run `Failed`, retain task-level error, and apply only the configured retry contract. |
| External integration unknown | Mark run `Unknown` or reconciliation-required; do not claim successful completion. |
| Schedule disabled/deleted | Stop future triggers; retain run history and audit records. |
| Tenant Windows identity unavailable | Do not start tenant work; mark the run `Blocked`/`Failed` with identity diagnostics and alert the operator. |

## 13. Acceptance Criteria

### Setup and validation

- AC-01: A saved, valid Workflow with valid scheduled parameters enables Setup Job.
- AC-02: An unsaved Workflow, invalid Workflow, missing required parameter, unsupported UI-only task, or unauthorized Workflow cannot create an active job.
- AC-03: Preview returns normalized schedule, time zone, configuration hash, parameter summary, adapter status, and at least the next five trigger times.
- AC-04: A retry of the same setup request returns the same job and does not create duplicate adapter provisioning.

### Backend scheduling and execution

- AC-05: After successful Setup Job, closing the browser does not prevent the scheduled trigger.
- AC-06: A real adapter trigger creates exactly one durable run with job ID, tenant/company, Workflow revision/hash, typed parameter snapshot, and correlation ID.
- AC-07: The worker invokes the existing Workflow Automation runtime and links progress/logs to the run and existing `AppBatchLog`/`AppLogTrack` records.
- AC-08: A completed Workflow reports `Succeeded` only when the runtime reports success; task creation alone is never treated as success.
- AC-09: Duplicate trigger delivery cannot create duplicate business execution for the same scheduled occurrence.
- AC-10: The default overlap policy prevents two active runs for the same job.

### Windows adapter

- AC-11: Capability discovery identifies Windows Service version, service permissions, tenant identity health, database connectivity, and scheduler health before activation.
- AC-12: The Windows Service leases due jobs from durable storage and submits one idempotent trigger occurrence without requiring a per-job `schtasks` task.
- AC-13: Enable, disable, update, delete, and reconcile produce observable logical job and Windows Service states.
- AC-14: A stopped/restarted Windows Service does not lose due occurrences and does not create duplicate runs.

### Monitoring and recovery

- AC-15: Job Details shows next run, last run, deployment state, configuration hash, and current active run.
- AC-16: Run Details shows status transitions, timestamps, parameter masking, task-level progress, errors, and links to the Workflow Monitor.
- AC-17: Worker restart and adapter retry do not silently duplicate a non-idempotent Workflow.
- AC-18: Disable/delete stops future triggers while preserving historical runs and logs.
- AC-19: Every mutating action is auditable with user/identity, timestamp, tenant/company, old state, new state, and correlation ID.

## 14. Metrics and Operational SLOs

The first release should measure:

- `job_setup_success_rate` and validation failure reasons.
- `adapter_provisioning_success_rate`.
- `trigger_to_run_acceptance_latency`.
- `run_queue_wait_duration` and `run_duration`.
- `scheduled_occurrence_miss_rate`.
- `duplicate_trigger_suppression_count`.
- `unknown_run_count`.
- `job_drift_count` and runner heartbeat age.
- Workflow success/failure rate by job, tenant, operation type, and adapter.

Initial operational targets:

- 99% of healthy, provisioned triggers create an accepted run within 60 seconds.
- 100% of accepted runs have a traceable Run ID and configuration snapshot.
- 0 known duplicate business executions caused by scheduler redelivery in the acceptance suite.
- 100% of adapter drift and runner health failures are visible in Job Details and server logs.

## 15. Implementation Plan

### Phase 0 — Contract and safety foundation

- Define job, run, occurrence, snapshot, state, idempotency, and capability contracts.
- Add server-side Workflow configuration/parameter preflight.
- Add persistence and audit records.
- Implement common run-start service and link to existing `AppBatchLog`/`AppLogTrack`.
- Add API tests for tenant isolation, idempotency, validation, and state transitions.

### Phase 1 — Web-hosted end-to-end

- Implement the ASP.NET Core `BackgroundService` with a scheduler loop, durable leases, canonical run-start service, worker, heartbeat, and reconciler.
- Bind Setup Job to the authenticated user's tenant context and record creator audit fields.
- Replace direct web-request `schtasks` behavior with the durable web-hosted scheduler; retain the old path only for migration.
- Trigger a real Workflow, create a traceable run, execute it in the backend, and verify monitor/log results.
- Implement enable/disable/update/reconcile and drift detection.

### Phase 1b — Optional Windows Service host

- Package the same scheduler and run-start contracts as a separate Windows Service when web-host resource isolation or independent scaling is required.
- Add Windows-specific service identity provisioning only for external resources that require Windows Integrated Authentication.

### Phase 2 — User experience and operations

- Add Setup Job wizard, schedule preview, job details, run history, Run Now, and stop/cancel controls.
- Add user-facing deployment errors and recovery actions.
- Add dashboards, alerts, and operational runbooks.
- Migrate existing scheduler tasks to logical job records where ownership and tenant context can be proven.

### Phase 3 — Additional adapters

- Add another scheduler/runner adapter only where deployment requires it.
- Add Linux/cron or a cloud scheduler only after the web-hosted or Windows Service production path is stable; these are future adapters, not required for the first release.

## 16. Current Repository Alignment and Required Changes

The repository already contains useful building blocks:

- Workflow configuration and validation are described in [`Workflow-Agent-Design.md`](./Workflow-Agent-Design.md).
- Existing runtime history uses `AppBatchLog` and `AppLogTrack` (`AppAI.Web/Migrations/V096__WorkflowRuntimeLogTables_xhu.sql`).
- The current UI has `WorkflowWindowsSchedulerTaskPopup.tsx` and scheduler API calls in `AppReact/src/webapi/apptransactionsvc.ts`.
- `AppWinSchedulerTaskDto` already includes schedule fields such as `StartDate`, `EndDate`, `Days`, `Months`, and `RepeatEvery`.
- The current controller exposes `CreateWorkflowWindowsSchedulerTask` and `ListWorkflowSchedulerTasks`.

The following current behaviors must be replaced or wrapped by the production design:

- `AppTransactionCommandBL.CreateWorkflowWindowsSchedulerTask` directly executes `schtasks` from the backend request.
- The current Workflow command is hard-coded as `C:\temp\AppScheduler\AppWinSchedule.exe -workflow {TransactionId}`.
- The current path uses `System` as the run account and does not persist the authenticated creator's tenant context; Setup Job must bind `CompanyId`, `DataSourceId`, and creator audit fields server-side.
- The current create path performs only basic field validation and does not fully consume all schedule fields.
- The current list path scans `schtasks /query /fo CSV /v` and matches `-workflow {id}`; it is not a durable job registry or a tenant-safe reconciliation model.
- No production `AppWinSchedule.exe` implementation was found in the repository during PRD preparation; it is not the target runner for the new design. The Windows Service implementation and deployment ownership must be completed before claiming end-to-end completion.
- A new canonical `POST /internal/workflow-runtime/runs/start` API must be implemented and all scheduler, Run Now, and approved application triggers must use it.

Backward compatibility may keep the existing endpoint temporarily, but it must delegate to the new schedule service and return a logical Job ID plus deployment state. It must not remain an independent execution path.

## 17. Resolved Decisions and Remaining Configuration

The following product decisions are now fixed for implementation:

1. **Runner host:** The first runner, scheduler loop, worker, heartbeat, and reconciliation components execute inside the ASP.NET Core web host as a durable `BackgroundService`. A separate Windows Service is an optional adapter.
2. **Tenant execution identity:** The platform uses an audited application-level `CompanyWinScheduleUser` identity with the tenant's authoritative `CompanyId`, `DataSourceId`, database connection, and database name. Physical Windows accounts are not created per tenant unless an external resource requires them.
3. **Canonical run-start API:** Implement `POST /internal/workflow-runtime/runs/start` as a new canonical backend API. Scheduler triggers, Run Now, and approved application triggers all use this API.
4. **Workflow revision policy:** Jobs always follow the latest published Workflow revision. At run start, the service resolves and validates that revision, then stores its immutable revision/hash snapshot on the run. An invalid latest revision blocks the run; the service does not silently fall back to an older revision.
5. **Queue depth:** Maximum queue depth per job, per tenant, and per scheduler host is controlled by application settings: `WorkflowScheduler:WebHosted:MaxQueuedRunsPerJob`, `WorkflowScheduler:WebHosted:MaxQueuedRunsPerTenant`, and `WorkflowScheduler:WebHosted:MaxQueuedRunsPerHost` for the web host; the same logical limits apply to later adapters.
6. **Retry and reconciliation:** Each Workflow has a retry policy flag. `ManualOnly` is the default. `AutomaticIfSafe` is allowed only for Workflows whose operations are explicitly retry-safe and remains bounded by `WorkflowScheduler:MaxAutomaticRetryAttempts`. Unknown external outcomes require manual reconciliation; reconciliation preserves evidence and does not blindly rerun the original run.
7. **Retention:** Job snapshots, run history, detailed logs, and audit records use application settings: `WorkflowScheduler:Retention:JobSnapshotsDays`, `RunHistoryDays`, `DetailedLogsDays`, and `AuditRecordsDays`. Production values must be supplied by deployment configuration before activation.
8. **Adapter strategy:** `WebHostedSchedulerAdapter` is the first implementation standard. `WindowsServiceSchedulerAdapter` remains the optional scale-out/isolation adapter. Both schedule from durable application state and do not create one Windows Task Scheduler task per Workflow job.

The remaining implementation configuration is limited to deployment-owned values: queue limits, retry-attempt limit, retention durations, web-host lifecycle/Always-On settings, database connectivity, and service endpoint secrets. Windows account provisioning is only required for optional external Windows-authenticated resources.

## 18. Release Gate

The feature is ready for production pilot only when a test tenant can complete this scenario:

1. Configure a Workflow and all required parameters through the Workflow Agent.
2. Save and validate the Workflow.
3. Click Setup Job and confirm a daily schedule in a named time zone.
4. Close the browser and Agent chat.
5. Observe the adapter trigger create one accepted Run ID.
6. Verify the backend executes the Workflow with the stored tenant/company and parameter context.
7. Verify `AppBatchLog`, `AppLogTrack`, task progress, and final result are linked to the same run.
8. Force a failure, inspect the diagnostic, disable the job, and verify no later trigger runs.
9. Re-enable or update the job and verify a new configuration revision is used without changing the historical run snapshot.
10. Deliver evidence for duplicate trigger, worker restart, adapter drift, time-zone/DST, permission failure, and cross-tenant isolation tests.

## 19. Initial Implementation Slice

The repository now contains the first backend slice for this design:

- `AppAI.Web/Services/WorkflowSchedulerHostedService.cs` is an ASP.NET Core `BackgroundService` configured with a disabled-by-default scheduler loop, scoped service resolution, host queue settings, and durable database leases.
- `AppWorkflow.Worker` remains an optional separate .NET Worker Service adapter configured with `AddWindowsService`, a scheduler loop, host queue settings, and an internal runner credential.
- `APP.Components.Dto/WorkflowScheduler/WorkflowSchedulerContracts.cs` defines adapter-neutral schedule, lease, run-start, and capability contracts.
- `APP.BL/WorkflowScheduler/WorkflowScheduleCalculator.cs` validates time zones and computes future occurrences with DST-invalid local times skipped; its initial unit tests are in `APP.BL.Tests/WorkflowScheduler`.
- `AppAI.Web/Migrations/V109__Workflow_ImportSetting_Consolidated_xhu.sql` (scheduler section) adds durable schedule-job and run tables to each company-master tenant database.
- `POST /internal/workflow-scheduler/leases/claim` leases due jobs with SQL row locks and configured per-job, per-tenant, and per-host queue caps.
- `POST /internal/workflow-runtime/runs/start` creates the run record, establishes the tenant's `CompanyWinScheduleUser` execution identity, invokes the existing Workflow Automation runtime, and advances the durable schedule.
- `POST /webapi/WorkflowScheduler/SetupJob` stores a validated logical job and its first calculated occurrence; `Preview` exposes the same calculation without persistence.
- `WorkflowSchedulerJobService` binds job creation to the authenticated tenant context, validates that the Workflow belongs to that tenant, and records `CreatedByUserId`/`CreatedByCompanyId`.
- `POST /webapi/WorkflowScheduler/CreateWinScheduleUserSmokeTest` creates a harmless root-only workflow and one-shot job for validating the web-hosted or separate-worker scheduler path; the procedure is documented in `Document/AgentDesign/WinScheduleUser-Smoke-Test.md`.

The web-hosted scheduler is intentionally disabled by default through `WorkflowScheduler:WebHosted:Enabled=false`. The existing `AppTransactionController.CreateWorkflowWindowsSchedulerTask` compatibility path still needs to delegate to `SetupJob`, and end-to-end run evidence (including external-side-effect reconciliation) must be completed before enabling automatic execution in production.

