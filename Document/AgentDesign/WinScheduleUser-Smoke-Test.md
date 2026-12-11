# WinScheduleUser smoke test

This test creates a harmless root-only Workflow Automation definition and one one-shot schedule. The scheduled run uses the backend `CompanyWinScheduleUser` identity (`EmAppUserType.CompanyWinScheduleUser = 88`) and does not call an external system or modify business data.

## 1. Prerequisites

- Apply the scheduler migration `AppAI.Web/Migrations/V109__Workflow_ImportSetting_Consolidated_xhu.sql` (scheduler section) to the tenant database.
- Run the API with an authenticated company session (same process as local port `52740`; Web Hosted scheduler runs inside that process).
- Enable the web-hosted scheduler (simpler first deployment). Edit the effective `appsettings` / environment config and **restart** `AppAI.Web`:

```json
{
  "WorkflowScheduler": {
    "WebHosted": {
      "Enabled": true,
      "HostId": "appai-web-01",
      "PollIntervalSeconds": 5,
      "MaxItemsPerPoll": 20,
      "MaxQueuedRunsPerJob": 1,
      "MaxQueuedRunsPerTenant": 100,
      "MaxQueuedRunsPerHost": 500
    }
  }
}
```

Repository default is `Enabled: false`. Keep the web process running while waiting for triggers.

- If using the separate Windows worker instead, configure the same internal runner key in the API and worker, then start it with `WorkflowScheduler:Enabled=true`.

The separate worker must be able to reach the API base path, for example:

```json
{
  "WorkflowScheduler": {
    "Enabled": true,
    "ApiBaseUrl": "https://your-host/appai/",
    "InternalRunnerKey": "use-a-secret-value",
    "HostId": "workflow-worker-01"
  }
}
```

## 2a. Workflow Config Agent tools

Inside the Workflow Configurator Agent chat (after applying migration `V117__Workflow_Scheduler_Agent_Tools_xhu.sql`):

1. `workflow_get_scheduler` — list jobs for the current / specified Workflow.
2. `workflow_setup_scheduler` — Preview → ask_user → `confirmed=true` to create/update (schedule type, `startAtLocal`, time zone, `activateNow`).
3. Ask whether to turn auto-run on (`workflow_set_scheduler_status`) and/or run a one-off test (`workflow_run_scheduler_now` with confirm).

These write `AppWorkflowScheduleJob` (same as the Schedule UI), not OS `schtasks`.

## 2b. UI path (preferred for learning)

1. Open a saved Workflow Automation in the editor.
2. Click **Schedule** in the header (replaces the old Windows Scheduler menu).
3. On **Configure**: set Job Name, Schedule Type `ONCE`, a future Start (local), Time Zone (e.g. `Eastern Standard Time` or `UTC`), then **Preview** → **Save Job**.
4. Switch to **Monitor**: confirm the job is Active and `Next Run` is set.
5. You may close the browser tab; keep `AppAI.Web` running.
6. After the trigger time, reopen **Schedule → Monitor → Refresh** and confirm a Succeeded/Failed run appears.
7. Use **Pause** / **Resume** on the job row to stop or restart future triggers (does not cancel an already-running run).

APIs used by the UI: `Preview`, `SetupJob`, `ListJobs`, `GetJob`, `SetJobStatus`, `ListRuns` under `/appai/webapi/WorkflowScheduler/`.

## 2c. API smoke endpoint (no-op Workflow)

Call this endpoint from the authenticated company session:

```http
POST /appai/webapi/WorkflowScheduler/CreateWinScheduleUserSmokeTest
Content-Type: application/json

{"DelaySeconds":60}
```

`DelaySeconds` is clamped to 15 seconds through 1 hour. The response contains the created `WorkflowTransactionId`, `JobId`, and `ScheduledForUtc` (PascalCase JSON).

Open that Workflow in the editor and use **Schedule → Monitor** to watch the same job, or query SQL below.

## 3. Verify the run (SQL)

After the scheduled time, check the tenant database:

```sql
SELECT TOP (5)
    RunId, JobId, CompanyId, WorkflowTransactionId, Status,
    WorkflowRevision, RequestedExecutionIdentity, StartedAtUtc, CompletedAtUtc, ErrorMessage
FROM dbo.AppWorkflowRun
ORDER BY StartedAtUtc DESC;

SELECT TOP (5)
    JobId, JobStatus, LastRunAtUtc, NextRunAtUtc, LeaseOwner, LeaseUntilUtc
FROM dbo.AppWorkflowScheduleJob
ORDER BY JobId DESC;
```

Expected result:

- `Status = 4` (`Succeeded`).
- `RequestedExecutionIdentity` starts with `CompanyWinScheduleUser:`.
- `WorkflowRevision = LatestPublished`.
- `NextRunAtUtc` is null because this is a one-shot schedule.

The web application or separate worker log should show a lease claim followed by a successful run-start call.

## 4. What this proves

This validates the scheduler lease, API run-start entry point, tenant data-source resolution, `CompanyWinScheduleUser` runtime identity, idempotency record, and run completion path. It does not prove access to an external resource that specifically requires Windows Integrated Authentication; that is a separate optional deployment gate.

To prevent another test run, pause from the UI (**Pause**) or via API:

```http
POST /appai/webapi/WorkflowScheduler/SetJobStatus
Content-Type: application/json

{"JobId":123,"Status":3}
```

(`Status` 3 = Paused, 2 = Active.) Or SQL:

```sql
UPDATE dbo.AppWorkflowScheduleJob
SET JobStatus = 3, ModifiedAtUtc = SYSUTCDATETIME()
WHERE JobId = <job id>;
```
