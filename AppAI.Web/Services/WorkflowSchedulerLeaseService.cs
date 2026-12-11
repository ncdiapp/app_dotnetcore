using System.Data.SqlClient;
using System.Globalization;
using App.BL;
using APP.Components.Dto.WorkflowScheduler;

namespace AppAI.Web.Services;

public sealed class WorkflowSchedulerLeaseService
{
    private readonly ILogger<WorkflowSchedulerLeaseService> _logger;

    public WorkflowSchedulerLeaseService(ILogger<WorkflowSchedulerLeaseService> logger)
    {
        _logger = logger;
    }

    public async Task<IReadOnlyList<WorkflowScheduleLeaseDto>> ClaimDueAsync(
        WorkflowScheduleLeaseRequestDto request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.HostId))
            throw new ArgumentException("HostId is required.");

        var maxItems = Math.Min(
            Math.Clamp(request.MaxItems, 1, 500),
            Math.Clamp(request.MaxQueuedRunsPerHost, 1, 500));
        var maxQueuedRunsPerJob = Math.Clamp(request.MaxQueuedRunsPerJob, 1, 100000);
        var maxQueuedRunsPerTenant = Math.Clamp(request.MaxQueuedRunsPerTenant, 1, 1000000);
        var asOfUtc = request.AsOfUtc.UtcDateTime;
        var leases = new List<WorkflowScheduleLeaseDto>();

        foreach (var tenant in AppDataSourceRegisterBL.RetrieveAllAppDataSourceRegisterEntity()
                     .Where(item => item.IsCompanyMasterDb == true && item.DataSourceOwnerCompanyId.HasValue))
        {
            if (string.IsNullOrWhiteSpace(tenant.ConnectionString))
                continue;

            try
            {
                var connectionString = AppConnectionStringEncryptionBL.Decrypt(tenant.ConnectionString);
                leases.AddRange(await ClaimFromTenantAsync(
                    connectionString,
                    tenant.DataSourceOwnerCompanyId!.Value,
                    request.HostId,
                    maxItems - leases.Count,
                    maxQueuedRunsPerJob,
                    maxQueuedRunsPerTenant,
                    asOfUtc,
                    cancellationToken).ConfigureAwait(false));

                if (leases.Count >= maxItems)
                    break;
            }
            catch (SqlException ex) when (ex.Number == 208)
            {
                _logger.LogWarning("Tenant database {DataSourceId} does not have the workflow scheduler migration yet.", tenant.DataSourceId);
            }
        }

        return leases;
    }

    private static async Task<IReadOnlyList<WorkflowScheduleLeaseDto>> ClaimFromTenantAsync(
        string connectionString,
        int companyId,
        string hostId,
        int maxItems,
        int maxQueuedRunsPerJob,
        int maxQueuedRunsPerTenant,
        DateTime asOfUtc,
        CancellationToken cancellationToken)
    {
        if (maxItems <= 0)
            return [];

        const string sql = @"
DECLARE @LeaseId UNIQUEIDENTIFIER = NEWID();
;WITH due AS
(
    SELECT TOP (@MaxItems) *
    FROM dbo.AppWorkflowScheduleJob AS job WITH (UPDLOCK, READPAST, ROWLOCK)
    WHERE job.JobStatus = 2
      AND job.NextRunAtUtc IS NOT NULL
      AND job.NextRunAtUtc <= @AsOfUtc
      -- Lease without an in-flight run is orphaned after host restart; allow reclaim.
      AND (
            job.LeaseUntilUtc IS NULL
         OR job.LeaseUntilUtc <= @AsOfUtc
         OR NOT EXISTS (
                SELECT 1 FROM dbo.AppWorkflowRun r
                WHERE r.JobId = job.JobId AND r.Status IN (1, 2, 3, 6))
          )
      AND (SELECT COUNT_BIG(1) FROM dbo.AppWorkflowRun r
           WHERE r.JobId = job.JobId AND r.Status IN (1, 2, 3, 6)) < @MaxQueuedRunsPerJob
      AND (SELECT COUNT_BIG(1) FROM dbo.AppWorkflowRun r
           WHERE r.TenantId = job.TenantId AND r.Status IN (1, 2, 3, 6)) < @MaxQueuedRunsPerTenant
    ORDER BY job.NextRunAtUtc, job.JobId
)
UPDATE due
SET LeaseId = @LeaseId,
    LeaseOwner = @HostId,
    LeaseUntilUtc = DATEADD(MINUTE, 10, @AsOfUtc),
    ModifiedAtUtc = SYSUTCDATETIME()
OUTPUT inserted.JobId, inserted.TenantId, inserted.CompanyId,
       inserted.WorkflowTransactionId, inserted.WorkflowTransactionRId,
       inserted.NextRunAtUtc, inserted.TimeZoneId, inserted.ScheduleType,
       inserted.StartAtLocal, inserted.EndAtLocal, inserted.RepeatEvery,
       inserted.WeekDaysCsv, inserted.MonthDaysCsv, inserted.RequestedExecutionIdentity;";

        var results = new List<WorkflowScheduleLeaseDto>();
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@MaxItems", maxItems);
        command.Parameters.AddWithValue("@AsOfUtc", asOfUtc);
        command.Parameters.AddWithValue("@HostId", hostId);
        command.Parameters.AddWithValue("@MaxQueuedRunsPerJob", maxQueuedRunsPerJob);
        command.Parameters.AddWithValue("@MaxQueuedRunsPerTenant", maxQueuedRunsPerTenant);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var jobId = reader.GetInt64(0);
            var scheduledFor = reader.GetDateTime(5);
            var weekDaysCsv = reader.IsDBNull(11) ? null : reader.GetString(11);
            var monthDaysCsv = reader.IsDBNull(12) ? null : reader.GetString(12);
            results.Add(new WorkflowScheduleLeaseDto
            {
                JobId = jobId,
                TenantId = reader.GetInt32(1),
                CompanyId = reader.GetInt32(2),
                WorkflowTransactionId = reader.GetInt32(3),
                WorkflowTransactionRId = reader.IsDBNull(4) ? null : reader.GetString(4),
                TriggerOccurrenceId = $"{jobId}:{scheduledFor.ToUniversalTime():O}",
                ScheduledForUtc = new DateTimeOffset(DateTime.SpecifyKind(scheduledFor, DateTimeKind.Utc)),
                Schedule = new WorkflowScheduleDefinition
                {
                    ScheduleType = (WorkflowScheduleType)reader.GetInt32(7),
                    StartAtLocal = reader.GetDateTime(8),
                    EndAtLocal = reader.IsDBNull(9) ? null : reader.GetDateTime(9),
                    TimeZoneId = reader.GetString(6),
                    RepeatEvery = reader.GetInt32(10),
                    WeekDays = ParseWeekDays(weekDaysCsv),
                    MonthDays = ParseIntegers(monthDaysCsv)
                }
            });
        }

        return results;
    }

    private static List<DayOfWeek> ParseWeekDays(string? value) =>
        ParseIntegers(value).Where(item => item is >= 0 and <= 6).Select(item => (DayOfWeek)item).ToList();

    private static List<int> ParseIntegers(string? value) =>
        (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(item => int.TryParse(item, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : -1)
            .Where(item => item >= 0)
            .ToList();
}
