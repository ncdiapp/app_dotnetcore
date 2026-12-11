using System;
using System.Collections.Generic;

namespace APP.Components.Dto.WorkflowScheduler;

public enum WorkflowScheduleType
{
    Once = 0,
    Minute = 1,
    Hourly = 2,
    Daily = 3,
    Weekly = 4,
    Monthly = 5
}

public enum WorkflowScheduleJobStatus
{
    Draft = 0,
    Provisioning = 1,
    Active = 2,
    Paused = 3,
    Disabled = 4,
    NotDeployed = 5,
    Error = 6,
    Deleted = 7
}

public enum WorkflowRunStatus
{
    Requested = 0,
    Accepted = 1,
    Queued = 2,
    Running = 3,
    Succeeded = 4,
    Failed = 5,
    CancelRequested = 6,
    Cancelled = 7,
    TimedOut = 8,
    Blocked = 9,
    Unknown = 10,
    ReconciliationRequired = 11
}

public enum WorkflowTriggerSource
{
    Scheduler = 0,
    RunNow = 1,
    Api = 2,
    Webhook = 3,
    MigratedApplicationTrigger = 4
}

public enum WorkflowRetryPolicy
{
    ManualOnly = 0,
    AutomaticIfSafe = 1
}

public enum WorkflowOverlapPolicy
{
    QueueOne = 0,
    Skip = 1,
    Reject = 2
}

public enum WorkflowMisfirePolicy
{
    RunOnce = 0,
    Skip = 1,
    FailJob = 2
}

public sealed class WorkflowScheduleDefinition
{
    public WorkflowScheduleType ScheduleType { get; set; }
    public DateTime StartAtLocal { get; set; }
    public DateTime? EndAtLocal { get; set; }
    public string TimeZoneId { get; set; } = TimeZoneInfo.Utc.Id;
    public int RepeatEvery { get; set; } = 1;
    public List<DayOfWeek> WeekDays { get; set; } = new();
    public List<int> MonthDays { get; set; } = new();
    public WorkflowOverlapPolicy OverlapPolicy { get; set; } = WorkflowOverlapPolicy.QueueOne;
    public WorkflowMisfirePolicy MisfirePolicy { get; set; } = WorkflowMisfirePolicy.RunOnce;
}

public sealed class WorkflowScheduleJobDto
{
    public long JobId { get; set; }
    public int TenantId { get; set; }
    public int CompanyId { get; set; }
    public int WorkflowTransactionId { get; set; }
    public string? WorkflowTransactionRId { get; set; }
    public string JobName { get; set; } = string.Empty;
    public WorkflowScheduleJobStatus Status { get; set; }
    /// <summary>
    /// When true (default), the web-hosted scheduler may auto-run this job.
    /// Maps to <see cref="WorkflowScheduleJobStatus.Active"/> / <see cref="WorkflowScheduleJobStatus.Paused"/>.
    /// </summary>
    public bool IsActive { get; set; } = true;
    public WorkflowScheduleDefinition Schedule { get; set; } = new();
    public string WorkflowRevisionPolicy { get; set; } = "LatestPublished";
    public string? LastResolvedWorkflowRevision { get; set; }
    public string? LastResolvedWorkflowHash { get; set; }
    public WorkflowRetryPolicy RetryPolicy { get; set; } = WorkflowRetryPolicy.ManualOnly;
    public string ParameterSnapshotJson { get; set; } = "{}";
    public string? RequestedExecutionIdentity { get; set; }
    public int? CreatedByUserId { get; set; }
    public int? CreatedByCompanyId { get; set; }
    public DateTimeOffset? NextRunAtUtc { get; set; }
    public DateTimeOffset? LastRunAtUtc { get; set; }
}

public sealed class WorkflowRunStartRequestDto
{
    public long? JobId { get; set; }
    public int TenantId { get; set; }
    public int CompanyId { get; set; }
    public int WorkflowTransactionId { get; set; }
    public string? WorkflowTransactionRId { get; set; }
    public WorkflowTriggerSource TriggerSource { get; set; }
    public string? TriggerOccurrenceId { get; set; }
    public string IdempotencyKey { get; set; } = string.Empty;
    public string ParameterOverridesJson { get; set; } = "{}";
    public string CorrelationId { get; set; } = Guid.NewGuid().ToString("N");
    public string? RequestedExecutionIdentity { get; set; }
    public DateTimeOffset? ScheduledForUtc { get; set; }
}

public sealed class WorkflowRunAcceptedDto
{
    public Guid RunId { get; set; }
    public long? JobId { get; set; }
    public WorkflowRunStatus Status { get; set; }
    public int WorkflowTransactionId { get; set; }
    public string? WorkflowRevision { get; set; }
    public string? WorkflowHash { get; set; }
    public string CorrelationId { get; set; } = string.Empty;
    public bool WasExistingRun { get; set; }
}

public sealed class WorkflowScheduleLeaseDto
{
    public long JobId { get; set; }
    public int TenantId { get; set; }
    public int CompanyId { get; set; }
    public int WorkflowTransactionId { get; set; }
    public string? WorkflowTransactionRId { get; set; }
    public string TriggerOccurrenceId { get; set; } = string.Empty;
    public DateTimeOffset ScheduledForUtc { get; set; }
    public string? RequestedExecutionIdentity { get; set; }
    public WorkflowScheduleDefinition Schedule { get; set; } = new();
}

public sealed class WorkflowScheduleLeaseRequestDto
{
    public string HostId { get; set; } = string.Empty;
    public int MaxItems { get; set; }
    public int MaxQueuedRunsPerJob { get; set; }
    public int MaxQueuedRunsPerTenant { get; set; }
    public int MaxQueuedRunsPerHost { get; set; }
    public DateTimeOffset AsOfUtc { get; set; }
}

public sealed class WorkflowSchedulePreviewDto
{
    public bool IsValid { get; set; }
    public List<string> Errors { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public List<DateTimeOffset> NextRunAtUtc { get; set; } = new();
    public string NormalizedTimeZoneId { get; set; } = string.Empty;
}

public sealed class WorkflowSchedulerCapabilityDto
{
    public string HostType { get; set; } = "WindowsService";
    public string AdapterType { get; set; } = "WindowsServiceSchedulerAdapter";
    public string? ServiceVersion { get; set; }
    public bool IsHealthy { get; set; }
    public bool IsReady { get; set; }
    public bool DatabaseReachable { get; set; }
    public bool TenantIdentityReady { get; set; }
    public int MaxQueuedRunsPerJob { get; set; }
    public int MaxQueuedRunsPerTenant { get; set; }
    public int MaxQueuedRunsPerHost { get; set; }
    public string? Diagnostic { get; set; }
}

public sealed class WinScheduleUserSmokeTestRequestDto
{
    public int DelaySeconds { get; set; } = 60;
}

public sealed class WinScheduleUserSmokeTestResponseDto
{
    public int WorkflowTransactionId { get; set; }
    public long JobId { get; set; }
    public DateTimeOffset ScheduledForUtc { get; set; }
    public string ExecutionIdentity { get; set; } = string.Empty;
    public string WorkflowKind { get; set; } = "Root-only no-op workflow";
}

public sealed class WorkflowScheduleSetJobStatusRequestDto
{
    public long JobId { get; set; }
    public WorkflowScheduleJobStatus Status { get; set; }
}

public sealed class WorkflowScheduleJobIdRequestDto
{
    public long JobId { get; set; }
}

public sealed class WorkflowScheduleRunDto
{
    public Guid RunId { get; set; }
    public long? JobId { get; set; }
    public int WorkflowTransactionId { get; set; }
    public WorkflowRunStatus Status { get; set; }
    public WorkflowTriggerSource TriggerSource { get; set; }
    public string? TriggerOccurrenceId { get; set; }
    public string CorrelationId { get; set; } = string.Empty;
    public string? RequestedExecutionIdentity { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? StartedAtUtc { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
}
