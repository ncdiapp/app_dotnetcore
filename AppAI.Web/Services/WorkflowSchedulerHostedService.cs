using APP.Components.Dto.WorkflowScheduler;
using Microsoft.Extensions.Configuration;

namespace AppAI.Web.Services;

/// <summary>
/// Durable scheduler hosted inside AppAI.Web. It only claims persisted jobs;
/// the database lease is the source of truth when multiple web instances run.
/// </summary>
public sealed class WorkflowSchedulerHostedService : BackgroundService
{
    private readonly IConfiguration _configuration;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<WorkflowSchedulerHostedService> _logger;
    private readonly string _defaultHostId =
        $"web:{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";

    public WorkflowSchedulerHostedService(
        IConfiguration configuration,
        IServiceScopeFactory scopeFactory,
        ILogger<WorkflowSchedulerHostedService> logger)
    {
        _configuration = configuration;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Web-hosted workflow scheduler started as {HostId}.", HostId());

        while (!stoppingToken.IsCancellationRequested)
        {
            var options = ReadOptions();
            try
            {
                if (options.Enabled)
                    await ProcessDueJobsAsync(options, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Web-hosted workflow scheduler poll failed.");
            }

            try
            {
                await Task.Delay(options.PollInterval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        _logger.LogInformation("Web-hosted workflow scheduler stopped.");
    }

    private async Task ProcessDueJobsAsync(
        WorkflowSchedulerHostedOptions options,
        CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var leaseService = scope.ServiceProvider.GetRequiredService<WorkflowSchedulerLeaseService>();
        var runStartService = scope.ServiceProvider.GetRequiredService<WorkflowRuntimeRunStartService>();

        var leases = await leaseService.ClaimDueAsync(new WorkflowScheduleLeaseRequestDto
        {
            HostId = options.HostId,
            MaxItems = options.MaxItemsPerPoll,
            MaxQueuedRunsPerJob = options.MaxQueuedRunsPerJob,
            MaxQueuedRunsPerTenant = options.MaxQueuedRunsPerTenant,
            MaxQueuedRunsPerHost = options.MaxQueuedRunsPerHost,
            AsOfUtc = DateTimeOffset.UtcNow
        }, cancellationToken).ConfigureAwait(false);

        foreach (var lease in leases)
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            try
            {
                var accepted = await runStartService.StartAsync(new WorkflowRunStartRequestDto
                {
                    JobId = lease.JobId,
                    TenantId = lease.TenantId,
                    CompanyId = lease.CompanyId,
                    WorkflowTransactionId = lease.WorkflowTransactionId,
                    WorkflowTransactionRId = lease.WorkflowTransactionRId,
                    TriggerSource = WorkflowTriggerSource.Scheduler,
                    TriggerOccurrenceId = lease.TriggerOccurrenceId,
                    IdempotencyKey = $"scheduler:{lease.JobId}:{lease.TriggerOccurrenceId}",
                    RequestedExecutionIdentity = lease.RequestedExecutionIdentity,
                    ScheduledForUtc = lease.ScheduledForUtc
                }, cancellationToken).ConfigureAwait(false);

                _logger.LogInformation(
                    "Started scheduled workflow occurrence {OccurrenceId} for tenant {CompanyId}; run {RunId}; status {Status}.",
                    lease.TriggerOccurrenceId, lease.CompanyId, accepted.RunId, accepted.Status);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // The lease remains durable until it expires and can then be reclaimed.
                _logger.LogError(ex,
                    "Could not start scheduled workflow occurrence {OccurrenceId} for tenant {CompanyId}.",
                    lease.TriggerOccurrenceId, lease.CompanyId);
            }
        }
    }

    private WorkflowSchedulerHostedOptions ReadOptions()
    {
        var prefix = "WorkflowScheduler:WebHosted";
        var configuredHostId = _configuration[$"{prefix}:HostId"];
        return new WorkflowSchedulerHostedOptions
        {
            Enabled = _configuration.GetValue<bool>($"{prefix}:Enabled"),
            HostId = string.IsNullOrWhiteSpace(configuredHostId) ? _defaultHostId : configuredHostId,
            PollInterval = TimeSpan.FromSeconds(Math.Clamp(
                _configuration.GetValue($"{prefix}:PollIntervalSeconds", 5), 1, 300)),
            MaxItemsPerPoll = Math.Clamp(_configuration.GetValue($"{prefix}:MaxItemsPerPoll", 20), 1, 500),
            MaxQueuedRunsPerJob = Math.Clamp(_configuration.GetValue($"{prefix}:MaxQueuedRunsPerJob", 1), 1, 100000),
            MaxQueuedRunsPerTenant = Math.Clamp(_configuration.GetValue($"{prefix}:MaxQueuedRunsPerTenant", 100), 1, 1000000),
            MaxQueuedRunsPerHost = Math.Clamp(_configuration.GetValue($"{prefix}:MaxQueuedRunsPerHost", 500), 1, 1000000)
        };
    }

    private string HostId()
    {
        var configuredHostId = _configuration["WorkflowScheduler:WebHosted:HostId"];
        return string.IsNullOrWhiteSpace(configuredHostId) ? _defaultHostId : configuredHostId;
    }

    private sealed class WorkflowSchedulerHostedOptions
    {
        public bool Enabled { get; init; }
        public string HostId { get; init; } = string.Empty;
        public TimeSpan PollInterval { get; init; }
        public int MaxItemsPerPoll { get; init; }
        public int MaxQueuedRunsPerJob { get; init; }
        public int MaxQueuedRunsPerTenant { get; init; }
        public int MaxQueuedRunsPerHost { get; init; }
    }
}
