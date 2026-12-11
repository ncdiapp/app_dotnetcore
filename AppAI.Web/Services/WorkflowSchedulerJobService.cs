using System.Collections.Concurrent;
using App.BL;
using App.BL.WorkflowScheduler;
using APP.Components.Dto;
using APP.Components.Dto.WorkflowScheduler;

namespace AppAI.Web.Services;

public sealed class WorkflowSchedulerJobService
{
    private static readonly ConcurrentDictionary<long, byte> RunNowInFlightByJobId = new();

    private readonly WorkflowRuntimeRunStartService _runStartService;

    public WorkflowSchedulerJobService(WorkflowRuntimeRunStartService runStartService)
    {
        _runStartService = runStartService;
        WorkflowScheduleJobBL.ProcessStartedUtc = WorkflowRuntimeRunStartService.ProcessStartedUtc;
    }

    public Task<WorkflowScheduleJobDto> SetupJobAsync(
        WorkflowScheduleJobDto request,
        AppClientIdentity currentIdentity,
        CancellationToken cancellationToken)
        => WorkflowScheduleJobBL.SetupJobAsync(request, currentIdentity, cancellationToken);

    public Task<IReadOnlyList<WorkflowScheduleJobDto>> ListJobsAsync(
        int workflowTransactionId,
        AppClientIdentity currentIdentity,
        CancellationToken cancellationToken)
        => WorkflowScheduleJobBL.ListJobsAsync(workflowTransactionId, currentIdentity, cancellationToken);

    public Task<WorkflowScheduleJobDto> GetJobAsync(
        long jobId,
        AppClientIdentity currentIdentity,
        CancellationToken cancellationToken)
        => WorkflowScheduleJobBL.GetJobAsync(jobId, currentIdentity, cancellationToken);

    public Task<WorkflowScheduleJobDto> SetJobStatusAsync(
        WorkflowScheduleSetJobStatusRequestDto request,
        AppClientIdentity currentIdentity,
        CancellationToken cancellationToken)
        => WorkflowScheduleJobBL.SetJobStatusAsync(request, currentIdentity, cancellationToken);

    public Task<IReadOnlyList<WorkflowScheduleRunDto>> ListRunsAsync(
        long jobId,
        int take,
        AppClientIdentity currentIdentity,
        CancellationToken cancellationToken)
        => WorkflowScheduleJobBL.ListRunsAsync(jobId, take, currentIdentity, cancellationToken);

    public Task DeleteJobAsync(
        long jobId,
        AppClientIdentity currentIdentity,
        CancellationToken cancellationToken)
        => WorkflowScheduleJobBL.DeleteJobAsync(jobId, currentIdentity, cancellationToken);

    public async Task<WorkflowRunAcceptedDto> RunNowAsync(
        long jobId,
        AppClientIdentity currentIdentity,
        CancellationToken cancellationToken)
    {
        if (jobId <= 0)
            throw new ArgumentException("jobId must be positive.");

        var job = await WorkflowScheduleJobBL.GetJobAsync(jobId, currentIdentity, cancellationToken)
            .ConfigureAwait(false);
        if (job.Status == WorkflowScheduleJobStatus.Deleted)
            throw new InvalidOperationException("The schedule job was deleted.");

        if (!RunNowInFlightByJobId.TryAdd(jobId, 0))
            throw new InvalidOperationException(
                "A run is already in progress for this schedule job. Wait for it to finish, then try Run Now again.");

        try
        {
            var occurrenceId = $"runnow:{jobId}:{Guid.NewGuid():N}";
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
}
