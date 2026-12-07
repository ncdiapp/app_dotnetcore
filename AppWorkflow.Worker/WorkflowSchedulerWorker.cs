using Microsoft.Extensions.Options;

namespace AppWorkflow.Worker;

public sealed class WorkflowSchedulerWorker : BackgroundService
{
    private readonly WorkflowRunStartClient _client;
    private readonly IOptionsMonitor<WorkflowSchedulerWorkerOptions> _options;
    private readonly ILogger<WorkflowSchedulerWorker> _logger;

    public WorkflowSchedulerWorker(
        WorkflowRunStartClient client,
        IOptionsMonitor<WorkflowSchedulerWorkerOptions> options,
        ILogger<WorkflowSchedulerWorker> logger)
    {
        _client = client;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Workflow scheduler worker started on host {HostId}.", _options.CurrentValue.HostId);

        while (!stoppingToken.IsCancellationRequested)
        {
            var options = _options.CurrentValue;
            try
            {
                if (options.Enabled)
                {
                    var leases = await _client.ClaimDueAsync(DateTimeOffset.UtcNow, stoppingToken)
                        .ConfigureAwait(false);
                    foreach (var lease in leases)
                    {
                        try
                        {
                            var accepted = await _client.StartRunAsync(lease, stoppingToken).ConfigureAwait(false);
                            _logger.LogInformation(
                                "Submitted workflow occurrence {OccurrenceId} for job {JobId}; run {RunId}; status {Status}.",
                                lease.TriggerOccurrenceId, lease.JobId, accepted?.RunId, accepted?.Status);
                        }
                        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                        {
                            // The lease API owns retry/reconciliation state. The worker records the
                            // failed submission and continues processing other tenants/jobs.
                            _logger.LogError(ex,
                                "Could not submit workflow occurrence {OccurrenceId} for job {JobId}.",
                                lease.TriggerOccurrenceId, lease.JobId);
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Workflow scheduler poll failed.");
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

        _logger.LogInformation("Workflow scheduler worker stopped.");
    }
}
