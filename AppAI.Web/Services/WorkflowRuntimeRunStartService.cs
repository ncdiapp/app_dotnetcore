using System.Data.SqlClient;
using App.BL;
using APP.Components.Dto;
using APP.Components.Dto.WorkflowScheduler;
using APP.Components.EntityDto;
using APP.Framework;
using APP.Framework.Communication;
using App.BL.WorkflowScheduler;
using Microsoft.Extensions.Configuration;

namespace AppAI.Web.Services;

public sealed class WorkflowRuntimeRunStartService
{
    /// <summary>Runs that started before this process cannot still be executing in-process.</summary>
    internal static readonly DateTime ProcessStartedUtc = DateTime.UtcNow;

    private readonly IConfiguration _configuration;
    private readonly ILogger<WorkflowRuntimeRunStartService> _logger;

    public WorkflowRuntimeRunStartService(
        IConfiguration configuration,
        ILogger<WorkflowRuntimeRunStartService> logger)
    {
        _configuration = configuration;
        _logger = logger;
    }

    public Task<WorkflowRunAcceptedDto> StartAsync(
        WorkflowRunStartRequestDto request,
        CancellationToken cancellationToken) =>
        StartAsync(request, waitForCompletion: true, onFinished: null, cancellationToken);

    /// <param name="waitForCompletion">
    /// Scheduler keeps true (lease owns the work). Run Now uses false so the API returns Running
    /// immediately and the UI can poll status every few seconds like manual Start Run.
    /// </param>
    public async Task<WorkflowRunAcceptedDto> StartAsync(
        WorkflowRunStartRequestDto request,
        bool waitForCompletion,
        Action? onFinished,
        CancellationToken cancellationToken)
    {
        Validate(request);

        var dataSource = AppDataSourceRegisterBL.RetrievAppDataSourceRegisterEntityByCompanyId(request.CompanyId);
        if (dataSource == null || string.IsNullOrWhiteSpace(dataSource.ConnectionString))
            throw new InvalidOperationException($"No company-master data source is registered for company {request.CompanyId}.");

        var connectionString = AppConnectionStringEncryptionBL.Decrypt(dataSource.ConnectionString);
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException($"The company-master data source for company {request.CompanyId} has no usable connection string.");

        if (request.TriggerSource == WorkflowTriggerSource.Scheduler)
        {
            if (!request.JobId.HasValue || request.JobId.Value <= 0)
                throw new ArgumentException("A scheduled run must reference a schedule job.");

            await ValidateAndNormalizeScheduledJobAsync(connectionString, request, cancellationToken)
                .ConfigureAwait(false);
        }

        // The requested identity is descriptive input only. The server selects the
        // tenant-scoped application identity after resolving the authoritative job/company.
        request.RequestedExecutionIdentity = $"CompanyWinScheduleUser:{request.CompanyId}";

        var existing = await FindExistingRunAsync(connectionString, request, cancellationToken).ConfigureAwait(false);
        if (existing != null)
        {
            // Same occurrence already recorded: still advance NextRunAtUtc when finished, otherwise
            // the job stays stuck on a past Next (UI shows stale time; scheduler keeps reclaiming).
            if (request.TriggerSource == WorkflowTriggerSource.Scheduler
                && IsTerminalRunStatus(existing.Status))
            {
                await AfterRunJobAsync(connectionString, request, cancellationToken).ConfigureAwait(false);
            }

            onFinished?.Invoke();
            return existing;
        }

        var runId = Guid.NewGuid();
        var identity = new AppClientIdentity
        {
            SessionId = ServerContext.InternalApplcationSessionTokenValue,
            UserId = 0,
            CurrentWorkingCompanyId = request.CompanyId,
            DataSourceId = dataSource.DataSourceId,
            CurrentUserDbConnectionString = connectionString,
            CurrentUserDataBaseName = dataSource.DatabaseName,
            CurrentLoginUserType = (int)EmAppUserType.CompanyWinScheduleUser,
            IsCallingFromBrowser = false,
            IsExternalApp = false,
            TimeZoneKey = TimeZoneInfo.Utc.Id
        };

        await InsertRunAsync(connectionString, runId, request, cancellationToken).ConfigureAwait(false);

        if (!waitForCompletion)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await ExecuteRegisteredRunAsync(connectionString, runId, request, identity, onFinished)
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // Already persisted as Failed inside ExecuteRegisteredRunAsync; avoid unobserved task crash.
                    _logger.LogError(ex, "Background workflow run {RunId} ended with an error.", runId);
                }
            });
            return new WorkflowRunAcceptedDto
            {
                RunId = runId,
                JobId = request.JobId,
                Status = WorkflowRunStatus.Running,
                WorkflowTransactionId = request.WorkflowTransactionId,
                WorkflowRevision = "LatestPublished",
                WorkflowHash = null,
                CorrelationId = request.CorrelationId,
                WasExistingRun = false
            };
        }

        return await ExecuteRegisteredRunAsync(connectionString, runId, request, identity, onFinished)
            .ConfigureAwait(false);
    }

    private async Task<WorkflowRunAcceptedDto> ExecuteRegisteredRunAsync(
        string connectionString,
        Guid runId,
        WorkflowRunStartRequestDto request,
        AppClientIdentity identity,
        Action? onFinished)
    {
        try
        {
            ServerContext.OverrideThreadIdentity(identity);

            // Match manual Create + Start: each schedule/Run Now gets a new AppWorkflowAutomation row
            // unless the job explicitly pins WorkflowTransactionRId (re-run that instance).
            var result = string.IsNullOrWhiteSpace(request.WorkflowTransactionRId)
                ? AppTransactionCommandBL.CreateWorkflowInstanceByIdAndExecute(request.WorkflowTransactionId)
                : AppTransactionCommandBL.ExecuteWorkflowById(
                    request.WorkflowTransactionId,
                    request.WorkflowTransactionRId);

            var failureMessage = result.IsSuccessful
                ? null
                : FormatWorkflowFailureMessage(result);

            var accepted = new WorkflowRunAcceptedDto
            {
                RunId = runId,
                JobId = request.JobId,
                Status = result.IsSuccessful ? WorkflowRunStatus.Succeeded : WorkflowRunStatus.Failed,
                WorkflowTransactionId = request.WorkflowTransactionId,
                WorkflowRevision = "LatestPublished",
                WorkflowHash = null,
                CorrelationId = request.CorrelationId,
                WasExistingRun = false
            };

            await CompleteRunAsync(connectionString, runId, accepted.Status, failureMessage, CancellationToken.None)
                .ConfigureAwait(false);
            await AfterRunJobAsync(connectionString, request, CancellationToken.None).ConfigureAwait(false);
            return accepted;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Workflow run {RunId} failed for company {CompanyId}.", runId, request.CompanyId);
            await CompleteRunAsync(connectionString, runId, WorkflowRunStatus.Failed, ex.Message, CancellationToken.None)
                .ConfigureAwait(false);
            await AfterRunJobAsync(connectionString, request, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        finally
        {
            ServerContext.OverrideThreadIdentity(null);
            onFinished?.Invoke();
        }
    }

    private static void Validate(WorkflowRunStartRequestDto request)
    {
        if (request.CompanyId <= 0) throw new ArgumentException("CompanyId must be positive.");
        if (request.WorkflowTransactionId <= 0) throw new ArgumentException("WorkflowTransactionId must be positive.");
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey)) throw new ArgumentException("IdempotencyKey is required.");
        if (request.IdempotencyKey.Length > 500) throw new ArgumentException("IdempotencyKey is too long.");
    }

    private static bool IsTerminalRunStatus(WorkflowRunStatus status) =>
        status is WorkflowRunStatus.Succeeded
            or WorkflowRunStatus.Failed
            or WorkflowRunStatus.Cancelled
            or WorkflowRunStatus.TimedOut
            or WorkflowRunStatus.Blocked
            or WorkflowRunStatus.Unknown
            or WorkflowRunStatus.ReconciliationRequired;

    private static string FormatWorkflowFailureMessage(OperationCallResult<TransactionCommandActionResultDto> result)
    {
        var items = result?.ValidationResult?.Items;
        if (items == null || items.Count == 0)
            return "Workflow runtime returned an unsuccessful result.";

        var messages = items
            .Select(item => item?.Message)
            .Where(message => !string.IsNullOrWhiteSpace(message))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return messages.Count > 0
            ? string.Join(" | ", messages)
            : "Workflow runtime returned an unsuccessful result.";
    }

    private static async Task ValidateAndNormalizeScheduledJobAsync(
        string connectionString,
        WorkflowRunStartRequestDto request,
        CancellationToken cancellationToken)
    {
        const string sql = @"
SELECT TenantId, CompanyId, WorkflowTransactionId, WorkflowTransactionRId,
       JobStatus, RequestedExecutionIdentity
FROM dbo.AppWorkflowScheduleJob
WHERE JobId = @JobId;";

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@JobId", request.JobId!.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException($"Scheduled job {request.JobId.Value} was not found in the tenant database.");

        var tenantId = reader.GetInt32(0);
        var companyId = reader.GetInt32(1);
        var workflowTransactionId = reader.GetInt32(2);
        var workflowTransactionRId = reader.IsDBNull(3) ? null : reader.GetString(3);
        var jobStatus = reader.GetInt32(4);

        if (jobStatus != (int)WorkflowScheduleJobStatus.Active)
            throw new InvalidOperationException($"Scheduled job {request.JobId.Value} is not active.");
        if (request.CompanyId != companyId || request.TenantId != tenantId)
            throw new InvalidOperationException("The run request tenant context does not match the durable schedule job.");
        if (request.WorkflowTransactionId != workflowTransactionId
            || !string.Equals(request.WorkflowTransactionRId ?? string.Empty, workflowTransactionRId ?? string.Empty, StringComparison.Ordinal))
            throw new InvalidOperationException("The run request Workflow does not match the durable schedule job.");

        request.TenantId = tenantId;
        request.CompanyId = companyId;
        request.WorkflowTransactionId = workflowTransactionId;
        request.WorkflowTransactionRId = workflowTransactionRId;
    }

    private static async Task InsertRunAsync(
        string connectionString,
        Guid runId,
        WorkflowRunStartRequestDto request,
        CancellationToken cancellationToken)
    {
        // Run Now must not stack concurrent executions for the same job (UI reopen can bypass client locks).
        // Lock the job row, expire stale in-flight rows, then reject if another active run remains.
        var exclusiveRunNow = request.TriggerSource == WorkflowTriggerSource.RunNow
            && request.JobId.HasValue
            && request.JobId.Value > 0;

        const string insertSql = @"
INSERT INTO dbo.AppWorkflowRun
    (RunId, JobId, TenantId, CompanyId, WorkflowTransactionId, WorkflowTransactionRId,
     TriggerSource, TriggerOccurrenceId, IdempotencyKey, CorrelationId, Status, WorkflowRevision, RequestedExecutionIdentity, StartedAtUtc)
VALUES
    (@RunId, @JobId, @TenantId, @CompanyId, @WorkflowTransactionId, @WorkflowTransactionRId,
     @TriggerSource, @TriggerOccurrenceId, @IdempotencyKey, @CorrelationId, @Status, N'LatestPublished', @RequestedExecutionIdentity, SYSUTCDATETIME());";

        const string exclusiveSql = @"
BEGIN TRANSACTION;
SELECT JobId FROM dbo.AppWorkflowScheduleJob WITH (UPDLOCK, HOLDLOCK) WHERE JobId = @JobId;
-- Previous process crash / restart: those rows cannot still be executing.
UPDATE dbo.AppWorkflowRun
SET Status = @TimedOutStatus,
    ErrorMessage = N'Run marked timed out after host restart (was still in progress).',
    CompletedAtUtc = SYSUTCDATETIME()
WHERE JobId = @JobId
  AND Status IN (@Requested, @Accepted, @Queued, @Running)
  AND StartedAtUtc < @ProcessStartedUtc
  AND CompletedAtUtc IS NULL;
IF EXISTS (
    SELECT 1
    FROM dbo.AppWorkflowRun WITH (UPDLOCK, HOLDLOCK)
    WHERE JobId = @JobId
      AND Status IN (@Requested, @Accepted, @Queued, @Running)
      AND CompletedAtUtc IS NULL)
BEGIN
    ROLLBACK TRANSACTION;
    THROW 50002, 'A run is already in progress for this schedule job. Wait for it to finish, then try Run Now again.', 1;
END
INSERT INTO dbo.AppWorkflowRun
    (RunId, JobId, TenantId, CompanyId, WorkflowTransactionId, WorkflowTransactionRId,
     TriggerSource, TriggerOccurrenceId, IdempotencyKey, CorrelationId, Status, WorkflowRevision, RequestedExecutionIdentity, StartedAtUtc)
VALUES
    (@RunId, @JobId, @TenantId, @CompanyId, @WorkflowTransactionId, @WorkflowTransactionRId,
     @TriggerSource, @TriggerOccurrenceId, @IdempotencyKey, @CorrelationId, @Status, N'LatestPublished', @RequestedExecutionIdentity, SYSUTCDATETIME());
COMMIT TRANSACTION;";

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(exclusiveRunNow ? exclusiveSql : insertSql, connection);
        command.Parameters.AddWithValue("@RunId", runId);
        command.Parameters.AddWithValue("@JobId", (object?)request.JobId ?? DBNull.Value);
        command.Parameters.AddWithValue("@TenantId", request.TenantId);
        command.Parameters.AddWithValue("@CompanyId", request.CompanyId);
        command.Parameters.AddWithValue("@WorkflowTransactionId", request.WorkflowTransactionId);
        command.Parameters.AddWithValue("@WorkflowTransactionRId", (object?)request.WorkflowTransactionRId ?? DBNull.Value);
        command.Parameters.AddWithValue("@TriggerSource", (int)request.TriggerSource);
        command.Parameters.AddWithValue("@TriggerOccurrenceId", (object?)request.TriggerOccurrenceId ?? DBNull.Value);
        command.Parameters.AddWithValue("@IdempotencyKey", request.IdempotencyKey);
        command.Parameters.AddWithValue("@CorrelationId", request.CorrelationId);
        command.Parameters.AddWithValue("@Status", (int)WorkflowRunStatus.Running);
        command.Parameters.AddWithValue("@RequestedExecutionIdentity", (object?)request.RequestedExecutionIdentity ?? DBNull.Value);
        if (exclusiveRunNow)
        {
            command.Parameters.AddWithValue("@TimedOutStatus", (int)WorkflowRunStatus.TimedOut);
            command.Parameters.AddWithValue("@Requested", (int)WorkflowRunStatus.Requested);
            command.Parameters.AddWithValue("@Accepted", (int)WorkflowRunStatus.Accepted);
            command.Parameters.AddWithValue("@Queued", (int)WorkflowRunStatus.Queued);
            command.Parameters.AddWithValue("@Running", (int)WorkflowRunStatus.Running);
            command.Parameters.AddWithValue("@ProcessStartedUtc", ProcessStartedUtc);
        }
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<WorkflowRunAcceptedDto?> FindExistingRunAsync(
        string connectionString,
        WorkflowRunStartRequestDto request,
        CancellationToken cancellationToken)
    {
        const string sql = @"
SELECT TOP 1 RunId, JobId, Status, WorkflowTransactionId, WorkflowRevision, WorkflowHash, CorrelationId
FROM dbo.AppWorkflowRun
WHERE TenantId = @TenantId AND IdempotencyKey = @IdempotencyKey;";

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@TenantId", request.TenantId);
        command.Parameters.AddWithValue("@IdempotencyKey", request.IdempotencyKey);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return null;

        return new WorkflowRunAcceptedDto
        {
            RunId = reader.GetGuid(0),
            JobId = reader.IsDBNull(1) ? null : reader.GetInt64(1),
            Status = (WorkflowRunStatus)reader.GetInt32(2),
            WorkflowTransactionId = reader.GetInt32(3),
            WorkflowRevision = reader.IsDBNull(4) ? null : reader.GetString(4),
            WorkflowHash = reader.IsDBNull(5) ? null : reader.GetString(5),
            CorrelationId = reader.GetString(6),
            WasExistingRun = true
        };
    }

    private static async Task CompleteRunAsync(
        string connectionString,
        Guid runId,
        WorkflowRunStatus status,
        string? errorMessage,
        CancellationToken cancellationToken)
    {
        const string sql = @"
UPDATE dbo.AppWorkflowRun
SET Status = @Status, ErrorMessage = @ErrorMessage, CompletedAtUtc = SYSUTCDATETIME()
WHERE RunId = @RunId;";

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@RunId", runId);
        command.Parameters.AddWithValue("@Status", (int)status);
        command.Parameters.AddWithValue("@ErrorMessage", (object?)errorMessage ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task AfterRunJobAsync(
        string connectionString,
        WorkflowRunStartRequestDto request,
        CancellationToken cancellationToken)
    {
        if (!request.JobId.HasValue || request.JobId.Value <= 0)
            return;

        // Run Now / API triggers must not rewrite the durable schedule's next occurrence.
        if (request.TriggerSource != WorkflowTriggerSource.Scheduler)
        {
            await TouchJobLastRunAsync(connectionString, request.JobId.Value, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        await AdvanceJobAsync(
                connectionString,
                request.JobId,
                request.ScheduledForUtc ?? DateTimeOffset.UtcNow,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task TouchJobLastRunAsync(
        string connectionString,
        long jobId,
        CancellationToken cancellationToken)
    {
        const string sql = @"
UPDATE dbo.AppWorkflowScheduleJob
SET LastRunAtUtc = SYSUTCDATETIME(),
    ModifiedAtUtc = SYSUTCDATETIME()
WHERE JobId = @JobId;";
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@JobId", jobId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task AdvanceJobAsync(
        string connectionString,
        long? jobId,
        DateTimeOffset scheduledForUtc,
        CancellationToken cancellationToken)
    {
        if (!jobId.HasValue)
            return;

        const string selectSql = @"
SELECT ScheduleType, StartAtLocal, EndAtLocal, TimeZoneId, RepeatEvery, WeekDaysCsv, MonthDaysCsv
FROM dbo.AppWorkflowScheduleJob
WHERE JobId = @JobId;";
        WorkflowScheduleDefinition? schedule = null;
        await using (var connection = new SqlConnection(connectionString))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = new SqlCommand(selectSql, connection);
            command.Parameters.AddWithValue("@JobId", jobId.Value);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                schedule = new WorkflowScheduleDefinition
                {
                    ScheduleType = (WorkflowScheduleType)reader.GetInt32(0),
                    StartAtLocal = reader.GetDateTime(1),
                    EndAtLocal = reader.IsDBNull(2) ? null : reader.GetDateTime(2),
                    TimeZoneId = reader.GetString(3),
                    RepeatEvery = reader.GetInt32(4),
                    WeekDays = ParseWeekDays(reader.IsDBNull(5) ? null : reader.GetString(5)),
                    MonthDays = ParseIntegers(reader.IsDBNull(6) ? null : reader.GetString(6))
                };
            }
        }

        DateTime? nextRunAtUtc = null;
        if (schedule != null)
        {
            var next = WorkflowScheduleCalculator.GetNextOccurrences(schedule, scheduledForUtc, 1)
                .Select(item => item.UtcDateTime).FirstOrDefault();
            nextRunAtUtc = next == default ? null : next;
        }

        const string updateSql = @"
UPDATE dbo.AppWorkflowScheduleJob
SET LastRunAtUtc = SYSUTCDATETIME(),
    NextRunAtUtc = @NextRunAtUtc,
    LeaseId = NULL,
    LeaseOwner = NULL,
    LeaseUntilUtc = NULL,
    ModifiedAtUtc = SYSUTCDATETIME()
WHERE JobId = @JobId;";
        await using var updateConnection = new SqlConnection(connectionString);
        await updateConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var update = new SqlCommand(updateSql, updateConnection);
        update.Parameters.AddWithValue("@JobId", jobId.Value);
        update.Parameters.AddWithValue("@NextRunAtUtc", (object?)nextRunAtUtc ?? DBNull.Value);
        await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static List<DayOfWeek> ParseWeekDays(string? value) =>
        ParseIntegers(value).Where(item => item is >= 0 and <= 6).Select(item => (DayOfWeek)item).ToList();

    private static List<int> ParseIntegers(string? value) =>
        (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(item => int.TryParse(item, out var number) ? number : -1)
            .Where(item => item >= 0)
            .ToList();
}
