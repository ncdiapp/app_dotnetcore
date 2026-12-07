using System.Data.SqlClient;
using System.Text.Json;
using App.BL;
using App.BL.WorkflowScheduler;
using APP.Components.Dto;
using APP.Components.Dto.WorkflowScheduler;
using APP.Framework;

namespace AppAI.Web.Services;

public sealed class WorkflowSchedulerJobService
{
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

        var dataSource = AppDataSourceRegisterBL.RetrievAppDataSourceRegisterEntityByCompanyId(request.CompanyId);
        if (dataSource == null || string.IsNullOrWhiteSpace(dataSource.ConnectionString))
            throw new InvalidOperationException($"No company-master data source is registered for company {request.CompanyId}.");
        if (dataSource.DataSourceId != currentIdentity.DataSourceId)
            throw new InvalidOperationException("The authenticated tenant data source does not match the company-master registry.");

        var previousIdentity = ServerContext.Instance.CurrnetClientIdentity;
        try
        {
            ServerContext.OverrideThreadIdentity(currentIdentity);
            var workflow = AppTransactionBL.GetHierarchyTranscationFromDatabase(request.WorkflowTransactionId, null);
            if (workflow == null || workflow.BusinessScopeId != (int)EmAppTransactionScopeUsage.WorkflowAutomation)
                throw new InvalidOperationException("The Workflow does not belong to the authenticated tenant or is not a Workflow Automation definition.");
        }
        finally
        {
            ServerContext.OverrideThreadIdentity(previousIdentity);
        }

        var connectionString = AppConnectionStringEncryptionBL.Decrypt(dataSource.ConnectionString);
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
    WHERE JobId = @JobId;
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
        request.NextRunAtUtc = nextRun;
        return request;
    }

    private static int? TryConvertInt(object? value)
    {
        if (value == null) return null;
        return int.TryParse(Convert.ToString(value), out var result) && result > 0 ? result : null;
    }
}
