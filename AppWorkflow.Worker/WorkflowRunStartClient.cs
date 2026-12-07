using System.Net.Http.Json;
using System.Text.Json;
using APP.Components.Dto.WorkflowScheduler;

namespace AppWorkflow.Worker;

public sealed class WorkflowRunStartClient
{
    private readonly HttpClient _httpClient;
    private readonly WorkflowSchedulerWorkerOptions _options;
    private readonly ILogger<WorkflowRunStartClient> _logger;

    public WorkflowRunStartClient(
        HttpClient httpClient,
        Microsoft.Extensions.Options.IOptions<WorkflowSchedulerWorkerOptions> options,
        ILogger<WorkflowRunStartClient> logger)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _logger = logger;

        if (!string.IsNullOrWhiteSpace(_options.ApiBaseUrl))
            _httpClient.BaseAddress = new Uri(_options.ApiBaseUrl, UriKind.Absolute);
        _httpClient.Timeout = TimeSpan.FromSeconds(60);
    }

    public async Task<IReadOnlyList<WorkflowScheduleLeaseDto>> ClaimDueAsync(
        DateTimeOffset asOfUtc,
        CancellationToken cancellationToken)
    {
        EnsureConfigured();
        using var request = CreateRequest(HttpMethod.Post, "internal/workflow-scheduler/leases/claim");
        request.Content = JsonContent.Create(new WorkflowScheduleLeaseRequestDto
        {
            HostId = _options.HostId,
            MaxItems = Math.Max(1, _options.MaxItemsPerPoll),
            MaxQueuedRunsPerJob = _options.MaxQueuedRunsPerJob,
            MaxQueuedRunsPerTenant = _options.MaxQueuedRunsPerTenant,
            MaxQueuedRunsPerHost = _options.MaxQueuedRunsPerHost,
            AsOfUtc = asOfUtc
        });

        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException($"Scheduler lease claim failed ({(int)response.StatusCode}): {body}");
        }

        return await response.Content.ReadFromJsonAsync<List<WorkflowScheduleLeaseDto>>(
            cancellationToken: cancellationToken).ConfigureAwait(false) ?? [];
    }

    public async Task<WorkflowRunAcceptedDto?> StartRunAsync(
        WorkflowScheduleLeaseDto lease,
        CancellationToken cancellationToken)
    {
        EnsureConfigured();
        var requestBody = new WorkflowRunStartRequestDto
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
        };

        using var request = CreateRequest(HttpMethod.Post, "internal/workflow-runtime/runs/start");
        request.Content = JsonContent.Create(requestBody);
        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException($"Workflow run start failed ({(int)response.StatusCode}): {body}");
        }

        return await response.Content.ReadFromJsonAsync<WorkflowRunAcceptedDto>(
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, path);
        if (!string.IsNullOrWhiteSpace(_options.InternalRunnerKey))
            request.Headers.Add("X-App-Workflow-Runner-Key", _options.InternalRunnerKey);
        request.Headers.Add("X-App-Workflow-Host", _options.HostId);
        return request;
    }

    private void EnsureConfigured()
    {
        if (string.IsNullOrWhiteSpace(_options.ApiBaseUrl))
            throw new InvalidOperationException("WorkflowScheduler:ApiBaseUrl is not configured.");
        if (string.IsNullOrWhiteSpace(_options.InternalRunnerKey))
            throw new InvalidOperationException("WorkflowScheduler:InternalRunnerKey is not configured.");
    }
}
