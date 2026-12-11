using System.Collections.Concurrent;
using System.Data.SqlClient;
using System.Globalization;
using System.Text.Json;
using App.BL;
using App.BL.WorkflowScheduler;
using APP.Components.Dto;
using APP.Components.Dto.WorkflowScheduler;
using APP.Framework;

namespace AppAI.Web.Services;

public sealed class WorkflowSchedulerJobService
{
    private static readonly ConcurrentDictionary<long, byte> RunNowInFlightByJobId = new();

    private readonly WorkflowRuntimeRunStartService _runStartService;

    public WorkflowSchedulerJobService(WorkflowRuntimeRunStartService runStartService)
    {
        _runStartService = runStartService;
    }

    public async Task<WorkflowScheduleJobDto> SetupJobAsync(
        WorkflowScheduleJobDto request,
        AppClientIdentity currentIdentity,
        CancellationToken cancellationToken)
    {
        var currentCompanyId = Convert.ToInt32(currentIdentity.CurrentWorkingCompanyId ?? 0);
        if (currentCompanyId <= 0 || currentIdentity.DataSourceId <= 0)
            throw new InvalidOperationException("A tenant-scoped authenticated identity is required to create a schedule.");

        if (request.CompanyId > 0 && request.CompanyId != currentCompanyId)
            throw new InvalidOperationException("The schedule company must match the authenticated tenant.");

        request.CompanyId = currentCompanyId;
        request.TenantId = currentCompanyId;
        request.CreatedByCompanyId = currentCompanyId;
        request.CreatedByUserId = TryConvertInt(currentIdentity.UserId);
        request.RequestedExecutionIdentity = $"CompanyWinScheduleUser:{currentCompanyId}";

        if (request.CompanyId <= 0) throw new ArgumentException("CompanyId must be positive.");
        if (request.WorkflowTransactionId <= 0) throw new ArgumentException("WorkflowTransactionId must be positive.");
        if (string.IsNullOrWhiteSpace(request.JobName)) throw new ArgumentException("JobName is required.");
        if (request.JobName.Length > 2000) throw new ArgumentException("JobName is too long.");
        if (request.Schedule == null) throw new ArgumentException("Schedule is required.");

        var preview = WorkflowScheduleCalculator.Preview(request.Schedule, DateTimeOffset.UtcNow, 1);
        if (!preview.IsValid)
            throw new ArgumentException(string.Join(" ", preview.Errors));

        try
        {
            JsonDocument.Parse(request.ParameterSnapshotJson ?? "{}").Dispose();
        }
        catch (JsonException ex)
        {
            throw new ArgumentException("ParameterSnapshotJson must be valid JSON.", ex);
        }

        var connectionString = ResolveTenantConnectionString(currentIdentity, currentCompanyId);
        EnsureWorkflowBelongsToTenant(currentIdentity, request.WorkflowTransactionId);

        var nextRun = preview.NextRunAtUtc.FirstOrDefault();
        var nextRunUtc = nextRun == default ? (DateTime?)null : nextRun.UtcDateTime;
        const string sql = @"
DECLARE @SavedJobId BIGINT;
IF @JobId IS NULL OR @JobId <= 0
BEGIN
    INSERT INTO dbo.AppWorkflowScheduleJob
    (TenantId, CompanyId, WorkflowTransactionId, WorkflowTransactionRId, JobName, JobStatus,
     ScheduleType, StartAtLocal, EndAtLocal, TimeZoneId, RepeatEvery, WeekDaysCsv, MonthDaysCsv,
     OverlapPolicy, MisfirePolicy, WorkflowRevisionPolicy, RetryPolicy, ParameterSnapshotJson,
     RequestedExecutionIdentity, CreatedByUserId, CreatedByCompanyId, NextRunAtUtc)
    VALUES
    (@TenantId, @CompanyId, @WorkflowTransactionId, @WorkflowTransactionRId, @JobName, 2,
     @ScheduleType, @StartAtLocal, @EndAtLocal, @TimeZoneId, @RepeatEvery, @WeekDaysCsv, @MonthDaysCsv,
     @OverlapPolicy, @MisfirePolicy, N'LatestPublished', @RetryPolicy, @ParameterSnapshotJson,
     @RequestedExecutionIdentity, @CreatedByUserId, @CreatedByCompanyId, @NextRunAtUtc);
    SET @SavedJobId = CONVERT(BIGINT, SCOPE_IDENTITY());
END
ELSE
BEGIN
    UPDATE dbo.AppWorkflowScheduleJob
    SET TenantId = @TenantId, CompanyId = @CompanyId, WorkflowTransactionId = @WorkflowTransactionId,
        WorkflowTransactionRId = @WorkflowTransactionRId, JobName = @JobName, JobStatus = 2,
        ScheduleType = @ScheduleType, StartAtLocal = @StartAtLocal, EndAtLocal = @EndAtLocal,
        TimeZoneId = @TimeZoneId, RepeatEvery = @RepeatEvery, WeekDaysCsv = @WeekDaysCsv,
        MonthDaysCsv = @MonthDaysCsv, OverlapPolicy = @OverlapPolicy, MisfirePolicy = @MisfirePolicy,
        WorkflowRevisionPolicy = N'LatestPublished', RetryPolicy = @RetryPolicy,
        ParameterSnapshotJson = @ParameterSnapshotJson, RequestedExecutionIdentity = @RequestedExecutionIdentity,
        NextRunAtUtc = @NextRunAtUtc, LeaseId = NULL, LeaseOwner = NULL, LeaseUntilUtc = NULL,
        ModifiedAtUtc = SYSUTCDATETIME()
    WHERE JobId = @JobId AND CompanyId = @CompanyId AND JobStatus <> 7;
    IF @@ROWCOUNT = 0 THROW 50001, 'Workflow schedule job was not found.', 1;
    SET @SavedJobId = @JobId;
END
SELECT @SavedJobId;";

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@JobId", request.JobId > 0 ? request.JobId : DBNull.Value);
        command.Parameters.AddWithValue("@TenantId", request.TenantId > 0 ? request.TenantId : request.CompanyId);
        command.Parameters.AddWithValue("@CompanyId", request.CompanyId);
        command.Parameters.AddWithValue("@WorkflowTransactionId", request.WorkflowTransactionId);
        command.Parameters.AddWithValue("@WorkflowTransactionRId", (object?)request.WorkflowTransactionRId ?? DBNull.Value);
        command.Parameters.AddWithValue("@JobName", request.JobName.Trim());
        command.Parameters.AddWithValue("@ScheduleType", (int)request.Schedule.ScheduleType);
        command.Parameters.AddWithValue("@StartAtLocal", request.Schedule.StartAtLocal);
        command.Parameters.AddWithValue("@EndAtLocal", (object?)request.Schedule.EndAtLocal ?? DBNull.Value);
        command.Parameters.AddWithValue("@TimeZoneId", request.Schedule.TimeZoneId);
        command.Parameters.AddWithValue("@RepeatEvery", request.Schedule.RepeatEvery);
        command.Parameters.AddWithValue("@WeekDaysCsv", string.Join(',', request.Schedule.WeekDays.Distinct().Select(item => (int)item)));
        command.Parameters.AddWithValue("@MonthDaysCsv", string.Join(',', request.Schedule.MonthDays.Distinct()));
        command.Parameters.AddWithValue("@OverlapPolicy", (int)request.Schedule.OverlapPolicy);
        command.Parameters.AddWithValue("@MisfirePolicy", (int)request.Schedule.MisfirePolicy);
        command.Parameters.AddWithValue("@RetryPolicy", (int)request.RetryPolicy);
        command.Parameters.AddWithValue("@ParameterSnapshotJson", request.ParameterSnapshotJson ?? "{}");
        command.Parameters.AddWithValue("@RequestedExecutionIdentity", (object?)request.RequestedExecutionIdentity ?? DBNull.Value);
        command.Parameters.AddWithValue("@CreatedByUserId", (object?)request.CreatedByUserId ?? DBNull.Value);
        command.Parameters.AddWithValue("@CreatedByCompanyId", (object?)request.CreatedByCompanyId ?? DBNull.Value);
        command.Parameters.AddWithValue("@NextRunAtUtc", (object?)nextRunUtc ?? DBNull.Value);

        request.JobId = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
        request.Status = WorkflowScheduleJobStatus.Active;
        request.WorkflowRevisionPolicy = "LatestPublished";
        request.NextRunAtUtc = nextRun == default ? null : nextRun;
        return request;
    }

    public async Task<IReadOnlyList<WorkflowScheduleJobDto>> ListJobsAsync(
        int workflowTransactionId,
        AppClientIdentity currentIdentity,
        CancellationToken cancellationToken)
    {
        if (workflowTransactionId <= 0)
            throw new ArgumentException("workflowTransactionId must be positive.");

        var companyId = RequireCompanyId(currentIdentity);
        var connectionString = ResolveTenantConnectionString(currentIdentity, companyId);

        const string sql = @"
SELECT JobId, TenantId, CompanyId, WorkflowTransactionId, WorkflowTransactionRId, JobName, JobStatus,
       ScheduleType, StartAtLocal, EndAtLocal, TimeZoneId, RepeatEvery, WeekDaysCsv, MonthDaysCsv,
       OverlapPolicy, MisfirePolicy, WorkflowRevisionPolicy, RetryPolicy, ParameterSnapshotJson,
       RequestedExecutionIdentity, CreatedByUserId, CreatedByCompanyId, NextRunAtUtc, LastRunAtUtc
FROM dbo.AppWorkflowScheduleJob
WHERE CompanyId = @CompanyId
  AND WorkflowTransactionId = @WorkflowTransactionId
  AND JobStatus <> 7
ORDER BY JobId DESC;";

        var jobs = new List<WorkflowScheduleJobDto>();
        await using (var connection = new SqlConnection(connectionString))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = new SqlCommand(sql, connection);
            command.Parameters.AddWithValue("@CompanyId", companyId);
            command.Parameters.AddWithValue("@WorkflowTransactionId", workflowTransactionId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                jobs.Add(ReadJob(reader));
        }

        for (var i = 0; i < jobs.Count; i++)
            jobs[i] = await HealOverdueNextRunAsync(connectionString, jobs[i], cancellationToken).ConfigureAwait(false);

        return jobs;
    }

    public async Task<WorkflowScheduleJobDto> GetJobAsync(
        long jobId,
        AppClientIdentity currentIdentity,
        CancellationToken cancellationToken)
    {
        if (jobId <= 0)
            throw new ArgumentException("jobId must be positive.");

        var companyId = RequireCompanyId(currentIdentity);
        var connectionString = ResolveTenantConnectionString(currentIdentity, companyId);

        const string sql = @"
SELECT JobId, TenantId, CompanyId, WorkflowTransactionId, WorkflowTransactionRId, JobName, JobStatus,
       ScheduleType, StartAtLocal, EndAtLocal, TimeZoneId, RepeatEvery, WeekDaysCsv, MonthDaysCsv,
       OverlapPolicy, MisfirePolicy, WorkflowRevisionPolicy, RetryPolicy, ParameterSnapshotJson,
       RequestedExecutionIdentity, CreatedByUserId, CreatedByCompanyId, NextRunAtUtc, LastRunAtUtc
FROM dbo.AppWorkflowScheduleJob
WHERE JobId = @JobId AND CompanyId = @CompanyId AND JobStatus <> 7;";

        WorkflowScheduleJobDto job;
        await using (var connection = new SqlConnection(connectionString))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = new SqlCommand(sql, connection);
            command.Parameters.AddWithValue("@JobId", jobId);
            command.Parameters.AddWithValue("@CompanyId", companyId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("Workflow schedule job was not found.");
            job = ReadJob(reader);
        }

        return await HealOverdueNextRunAsync(connectionString, job, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// If Active NextRunAtUtc is still in the past (scheduler was off, or occurrence completed
    /// without advancing), jump Next to the next future tick so the UI is not stuck.
    /// </summary>
    private static async Task<WorkflowScheduleJobDto> HealOverdueNextRunAsync(
        string connectionString,
        WorkflowScheduleJobDto job,
        CancellationToken cancellationToken)
    {
        if (job.Status != WorkflowScheduleJobStatus.Active)
            return job;
        if (!job.NextRunAtUtc.HasValue || job.NextRunAtUtc.Value > DateTimeOffset.UtcNow)
            return job;

        // A lease without an in-flight run is orphaned (host restart mid-occurrence).
        // Do not treat it as "busy" — otherwise Next stays in the past and the UI disagrees with Upcoming.
        const string gateSql = @"
SELECT COUNT_BIG(1)
FROM dbo.AppWorkflowRun r
WHERE r.JobId = @JobId AND r.Status IN (1, 2, 3, 6);";

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        long activeRuns;
        await using (var gate = new SqlCommand(gateSql, connection))
        {
            gate.Parameters.AddWithValue("@JobId", job.JobId);
            activeRuns = Convert.ToInt64(await gate.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
        }

        if (activeRuns > 0)
            return job;

        var preview = WorkflowScheduleCalculator.Preview(job.Schedule, DateTimeOffset.UtcNow, 1);
        if (!preview.IsValid || preview.NextRunAtUtc.Count == 0)
            return job;

        var nextUtc = preview.NextRunAtUtc[0].UtcDateTime;
        const string updateSql = @"
UPDATE dbo.AppWorkflowScheduleJob
SET NextRunAtUtc = @NextRunAtUtc,
    LeaseId = NULL,
    LeaseOwner = NULL,
    LeaseUntilUtc = NULL,
    ModifiedAtUtc = SYSUTCDATETIME()
WHERE JobId = @JobId
  AND JobStatus = 2
  AND NextRunAtUtc IS NOT NULL
  AND NextRunAtUtc <= SYSUTCDATETIME()
  AND NOT EXISTS (
        SELECT 1 FROM dbo.AppWorkflowRun r
        WHERE r.JobId = @JobId AND r.Status IN (1, 2, 3, 6));";
        await using (var update = new SqlCommand(updateSql, connection))
        {
            update.Parameters.AddWithValue("@JobId", job.JobId);
            update.Parameters.AddWithValue("@NextRunAtUtc", nextUtc);
            var rows = await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (rows <= 0)
                return job;
        }

        job.NextRunAtUtc = preview.NextRunAtUtc[0];
        return job;
    }

    public async Task<WorkflowScheduleJobDto> SetJobStatusAsync(
        WorkflowScheduleSetJobStatusRequestDto request,
        AppClientIdentity currentIdentity,
        CancellationToken cancellationToken)
    {
        if (request == null || request.JobId <= 0)
            throw new ArgumentException("JobId must be positive.");
        if (request.Status is not (WorkflowScheduleJobStatus.Active or WorkflowScheduleJobStatus.Paused))
            throw new ArgumentException("Only Active or Paused status is supported.");

        var companyId = RequireCompanyId(currentIdentity);
        var connectionString = ResolveTenantConnectionString(currentIdentity, companyId);
        var existing = await GetJobAsync(request.JobId, currentIdentity, cancellationToken).ConfigureAwait(false);

        DateTime? nextRunUtc = existing.NextRunAtUtc?.UtcDateTime;
        if (request.Status == WorkflowScheduleJobStatus.Active)
        {
            var preview = WorkflowScheduleCalculator.Preview(existing.Schedule, DateTimeOffset.UtcNow, 1);
            if (preview.IsValid && preview.NextRunAtUtc.Count > 0)
                nextRunUtc = preview.NextRunAtUtc[0].UtcDateTime;
        }

        const string sql = @"
UPDATE dbo.AppWorkflowScheduleJob
SET JobStatus = @JobStatus,
    NextRunAtUtc = @NextRunAtUtc,
    LeaseId = CASE WHEN @JobStatus = 3 THEN NULL ELSE LeaseId END,
    LeaseOwner = CASE WHEN @JobStatus = 3 THEN NULL ELSE LeaseOwner END,
    LeaseUntilUtc = CASE WHEN @JobStatus = 3 THEN NULL ELSE LeaseUntilUtc END,
    ModifiedAtUtc = SYSUTCDATETIME()
WHERE JobId = @JobId AND CompanyId = @CompanyId AND JobStatus <> 7;
IF @@ROWCOUNT = 0 THROW 50001, 'Workflow schedule job was not found.', 1;";

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@JobId", request.JobId);
        command.Parameters.AddWithValue("@CompanyId", companyId);
        command.Parameters.AddWithValue("@JobStatus", (int)request.Status);
        command.Parameters.AddWithValue("@NextRunAtUtc", (object?)nextRunUtc ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        return await GetJobAsync(request.JobId, currentIdentity, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<WorkflowScheduleRunDto>> ListRunsAsync(
        long jobId,
        int take,
        AppClientIdentity currentIdentity,
        CancellationToken cancellationToken)
    {
        if (jobId <= 0)
            throw new ArgumentException("jobId must be positive.");

        take = Math.Clamp(take <= 0 ? 20 : take, 1, 100);
        var companyId = RequireCompanyId(currentIdentity);
        var connectionString = ResolveTenantConnectionString(currentIdentity, companyId);

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        // Reconcile orphan in-flight rows BEFORE GetJob heal (heal skips while Status=Running).
        const string reconcileSql = @"
UPDATE dbo.AppWorkflowRun
SET Status = @TimedOutStatus,
    ErrorMessage = N'Run marked timed out after host restart (was still in progress).',
    CompletedAtUtc = SYSUTCDATETIME()
WHERE JobId = @JobId AND CompanyId = @CompanyId
  AND Status IN (@Requested, @Accepted, @Queued, @Running)
  AND StartedAtUtc < @ProcessStartedUtc
  AND CompletedAtUtc IS NULL;";
        await using (var reconcile = new SqlCommand(reconcileSql, connection))
        {
            reconcile.Parameters.AddWithValue("@JobId", jobId);
            reconcile.Parameters.AddWithValue("@CompanyId", companyId);
            reconcile.Parameters.AddWithValue("@TimedOutStatus", (int)WorkflowRunStatus.TimedOut);
            reconcile.Parameters.AddWithValue("@Requested", (int)WorkflowRunStatus.Requested);
            reconcile.Parameters.AddWithValue("@Accepted", (int)WorkflowRunStatus.Accepted);
            reconcile.Parameters.AddWithValue("@Queued", (int)WorkflowRunStatus.Queued);
            reconcile.Parameters.AddWithValue("@Running", (int)WorkflowRunStatus.Running);
            reconcile.Parameters.AddWithValue("@ProcessStartedUtc", WorkflowRuntimeRunStartService.ProcessStartedUtc);
            await reconcile.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Tenant check + overdue Next / orphan-lease heal.
        _ = await GetJobAsync(jobId, currentIdentity, cancellationToken).ConfigureAwait(false);

        const string sql = @"
SELECT TOP (@Take)
       RunId, JobId, WorkflowTransactionId, Status, TriggerSource, TriggerOccurrenceId,
       CorrelationId, RequestedExecutionIdentity, ErrorMessage, CreatedAtUtc, StartedAtUtc, CompletedAtUtc
FROM dbo.AppWorkflowRun
WHERE JobId = @JobId AND CompanyId = @CompanyId
ORDER BY CreatedAtUtc DESC;";

        var runs = new List<WorkflowScheduleRunDto>();
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@JobId", jobId);
        command.Parameters.AddWithValue("@CompanyId", companyId);
        command.Parameters.AddWithValue("@Take", take);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            runs.Add(new WorkflowScheduleRunDto
            {
                RunId = reader.GetGuid(0),
                JobId = reader.IsDBNull(1) ? null : reader.GetInt64(1),
                WorkflowTransactionId = reader.GetInt32(2),
                Status = (WorkflowRunStatus)reader.GetInt32(3),
                TriggerSource = (WorkflowTriggerSource)reader.GetInt32(4),
                TriggerOccurrenceId = reader.IsDBNull(5) ? null : reader.GetString(5),
                CorrelationId = reader.IsDBNull(6) ? string.Empty : reader.GetString(6),
                RequestedExecutionIdentity = reader.IsDBNull(7) ? null : reader.GetString(7),
                ErrorMessage = reader.IsDBNull(8) ? null : reader.GetString(8),
                CreatedAtUtc = ToUtcOffset(reader.GetDateTime(9)),
                StartedAtUtc = reader.IsDBNull(10) ? null : ToUtcOffset(reader.GetDateTime(10)),
                CompletedAtUtc = reader.IsDBNull(11) ? null : ToUtcOffset(reader.GetDateTime(11)),
            });
        }

        return runs;
    }

    public async Task DeleteJobAsync(
        long jobId,
        AppClientIdentity currentIdentity,
        CancellationToken cancellationToken)
    {
        if (jobId <= 0)
            throw new ArgumentException("jobId must be positive.");

        var companyId = RequireCompanyId(currentIdentity);
        var connectionString = ResolveTenantConnectionString(currentIdentity, companyId);
        _ = await GetJobAsync(jobId, currentIdentity, cancellationToken).ConfigureAwait(false);

        const string sql = @"
UPDATE dbo.AppWorkflowScheduleJob
SET JobStatus = 7,
    NextRunAtUtc = NULL,
    LeaseId = NULL,
    LeaseOwner = NULL,
    LeaseUntilUtc = NULL,
    ModifiedAtUtc = SYSUTCDATETIME()
WHERE JobId = @JobId AND CompanyId = @CompanyId AND JobStatus <> 7;
IF @@ROWCOUNT = 0 THROW 50001, 'Workflow schedule job was not found.', 1;";

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@JobId", jobId);
        command.Parameters.AddWithValue("@CompanyId", companyId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<WorkflowRunAcceptedDto> RunNowAsync(
        long jobId,
        AppClientIdentity currentIdentity,
        CancellationToken cancellationToken)
    {
        if (jobId <= 0)
            throw new ArgumentException("jobId must be positive.");

        var job = await GetJobAsync(jobId, currentIdentity, cancellationToken).ConfigureAwait(false);
        if (job.Status == WorkflowScheduleJobStatus.Deleted)
            throw new InvalidOperationException("The schedule job was deleted.");

        if (!RunNowInFlightByJobId.TryAdd(jobId, 0))
            throw new InvalidOperationException(
                "A run is already in progress for this schedule job. Wait for it to finish, then try Run Now again.");

        try
        {
            var occurrenceId = $"runnow:{jobId}:{Guid.NewGuid():N}";
            // Return Running immediately; execution continues in-process while the UI polls ListRuns
            // (same cadence as manual Start Run / WorkflowExecutionMonitor).
            return await _runStartService.StartAsync(
                new WorkflowRunStartRequestDto
                {
                    JobId = job.JobId,
                    TenantId = job.TenantId > 0 ? job.TenantId : job.CompanyId,
                    CompanyId = job.CompanyId,
                    WorkflowTransactionId = job.WorkflowTransactionId,
                    WorkflowTransactionRId = null,
                    TriggerSource = WorkflowTriggerSource.RunNow,
                    TriggerOccurrenceId = occurrenceId,
                    IdempotencyKey = occurrenceId,
                    CorrelationId = Guid.NewGuid().ToString("N"),
                    ParameterOverridesJson = job.ParameterSnapshotJson ?? "{}",
                    RequestedExecutionIdentity = job.RequestedExecutionIdentity,
                    ScheduledForUtc = DateTimeOffset.UtcNow
                },
                waitForCompletion: false,
                onFinished: () => RunNowInFlightByJobId.TryRemove(jobId, out _),
                cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            RunNowInFlightByJobId.TryRemove(jobId, out _);
            throw;
        }
    }

    private static void EnsureWorkflowBelongsToTenant(AppClientIdentity currentIdentity, int workflowTransactionId)
    {
        var previousIdentity = ServerContext.Instance.CurrnetClientIdentity;
        try
        {
            ServerContext.OverrideThreadIdentity(currentIdentity);
            var workflow = AppTransactionBL.GetHierarchyTranscationFromDatabase(workflowTransactionId, null);
            if (workflow == null || workflow.BusinessScopeId != (int)EmAppTransactionScopeUsage.WorkflowAutomation)
                throw new InvalidOperationException("The Workflow does not belong to the authenticated tenant or is not a Workflow Automation definition.");
        }
        finally
        {
            ServerContext.OverrideThreadIdentity(previousIdentity);
        }
    }

    private static int RequireCompanyId(AppClientIdentity currentIdentity)
    {
        var companyId = Convert.ToInt32(currentIdentity.CurrentWorkingCompanyId ?? 0);
        if (companyId <= 0 || currentIdentity.DataSourceId <= 0)
            throw new InvalidOperationException("A tenant-scoped authenticated identity is required.");
        return companyId;
    }

    private static string ResolveTenantConnectionString(AppClientIdentity currentIdentity, int companyId)
    {
        var dataSource = AppDataSourceRegisterBL.RetrievAppDataSourceRegisterEntityByCompanyId(companyId);
        if (dataSource == null || string.IsNullOrWhiteSpace(dataSource.ConnectionString))
            throw new InvalidOperationException($"No company-master data source is registered for company {companyId}.");
        if (dataSource.DataSourceId != currentIdentity.DataSourceId)
            throw new InvalidOperationException("The authenticated tenant data source does not match the company-master registry.");
        return AppConnectionStringEncryptionBL.Decrypt(dataSource.ConnectionString);
    }

    private static WorkflowScheduleJobDto ReadJob(SqlDataReader reader)
    {
        var weekDaysCsv = reader.IsDBNull(12) ? null : reader.GetString(12);
        var monthDaysCsv = reader.IsDBNull(13) ? null : reader.GetString(13);
        return new WorkflowScheduleJobDto
        {
            JobId = reader.GetInt64(0),
            TenantId = reader.GetInt32(1),
            CompanyId = reader.GetInt32(2),
            WorkflowTransactionId = reader.GetInt32(3),
            WorkflowTransactionRId = reader.IsDBNull(4) ? null : reader.GetString(4),
            JobName = reader.GetString(5),
            Status = (WorkflowScheduleJobStatus)reader.GetInt32(6),
            Schedule = new WorkflowScheduleDefinition
            {
                ScheduleType = (WorkflowScheduleType)reader.GetInt32(7),
                StartAtLocal = DateTime.SpecifyKind(reader.GetDateTime(8), DateTimeKind.Unspecified),
                EndAtLocal = reader.IsDBNull(9)
                    ? null
                    : DateTime.SpecifyKind(reader.GetDateTime(9), DateTimeKind.Unspecified),
                TimeZoneId = reader.GetString(10),
                RepeatEvery = reader.GetInt32(11),
                WeekDays = ParseWeekDays(weekDaysCsv),
                MonthDays = ParseMonthDays(monthDaysCsv),
                OverlapPolicy = (WorkflowOverlapPolicy)reader.GetInt32(14),
                MisfirePolicy = (WorkflowMisfirePolicy)reader.GetInt32(15),
            },
            WorkflowRevisionPolicy = reader.IsDBNull(16) ? "LatestPublished" : reader.GetString(16),
            RetryPolicy = (WorkflowRetryPolicy)reader.GetInt32(17),
            ParameterSnapshotJson = reader.IsDBNull(18) ? "{}" : reader.GetString(18),
            RequestedExecutionIdentity = reader.IsDBNull(19) ? null : reader.GetString(19),
            CreatedByUserId = reader.IsDBNull(20) ? null : reader.GetInt32(20),
            CreatedByCompanyId = reader.IsDBNull(21) ? null : reader.GetInt32(21),
            NextRunAtUtc = reader.IsDBNull(22) ? null : ToUtcOffset(reader.GetDateTime(22)),
            LastRunAtUtc = reader.IsDBNull(23) ? null : ToUtcOffset(reader.GetDateTime(23)),
        };
    }

    private static List<DayOfWeek> ParseWeekDays(string? csv)
    {
        var result = new List<DayOfWeek>();
        if (string.IsNullOrWhiteSpace(csv)) return result;
        foreach (var part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                && Enum.IsDefined(typeof(DayOfWeek), value))
                result.Add((DayOfWeek)value);
        }
        return result;
    }

    private static List<int> ParseMonthDays(string? csv)
    {
        var result = new List<int>();
        if (string.IsNullOrWhiteSpace(csv)) return result;
        foreach (var part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                && value is >= 1 and <= 31)
                result.Add(value);
        }
        return result;
    }

    private static DateTimeOffset ToUtcOffset(DateTime value)
    {
        var utc = value.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(value, DateTimeKind.Utc)
            : value.ToUniversalTime();
        return new DateTimeOffset(utc);
    }

    private static int? TryConvertInt(object? value)
    {
        if (value == null) return null;
        return int.TryParse(Convert.ToString(value), out var result) && result > 0 ? result : null;
    }
}
