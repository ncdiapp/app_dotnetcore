# WinScheduleUser smoke test

This test creates a harmless root-only Workflow Automation definition and one one-shot schedule. The scheduled run uses the backend `CompanyWinScheduleUser` identity (`EmAppUserType.CompanyWinScheduleUser = 88`) and does not call an external system or modify business data.

## 1. Prerequisites

- Apply the scheduler migration `AppAI.Web/Migrations/V109__Workflow_ImportSetting_Consolidated_xhu.sql` (scheduler section) to the tenant database.
- Run the API with an authenticated company session.
- Enable either the web-hosted scheduler or the separate Windows worker. The web-hosted option is the simpler first deployment:

```json
{
  "WorkflowScheduler": {
    "WebHosted": {
      "Enabled": true,
      "HostId": "appai-web-01"
    }
  }
}
```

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

## 2. Create the test job

Call this endpoint from the authenticated company session:

```http
POST /appai/webapi/WorkflowScheduler/CreateWinScheduleUserSmokeTest
Content-Type: application/json

{"delaySeconds":60}
```

`delaySeconds` is clamped to 15 seconds through 1 hour. The response contains the created `workflowTransactionId`, `jobId`, and `scheduledForUtc`.

## 3. Verify the run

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

To prevent another test run, pause the job after verification:

```sql
UPDATE dbo.AppWorkflowScheduleJob
SET JobStatus = 3, ModifiedAtUtc = SYSUTCDATETIME()
WHERE JobId = <job id>;
```
