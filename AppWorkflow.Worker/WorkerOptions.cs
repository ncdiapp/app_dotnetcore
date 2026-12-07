namespace AppWorkflow.Worker;

public sealed class WorkflowSchedulerWorkerOptions
{
    public bool Enabled { get; set; }
    public string ApiBaseUrl { get; set; } = string.Empty;
    public string InternalRunnerKey { get; set; } = string.Empty;
    public string HostId { get; set; } = Environment.MachineName;
    public int PollIntervalSeconds { get; set; } = 5;
    public int MaxItemsPerPoll { get; set; } = 20;
    public int MaxQueuedRunsPerJob { get; set; } = 1;
    public int MaxQueuedRunsPerTenant { get; set; } = 100;
    public int MaxQueuedRunsPerHost { get; set; } = 500;

    public TimeSpan PollInterval => TimeSpan.FromSeconds(Math.Clamp(PollIntervalSeconds, 1, 300));
}
