import { endpoints } from './endpoints';
import { getHeaders } from '../helper/apiServiceHelper';

/** Matches APP.Components.Dto.WorkflowScheduler enums / DTOs (PascalCase JSON). */

export enum WorkflowScheduleType {
  Once = 0,
  Minute = 1,
  Hourly = 2,
  Daily = 3,
  Weekly = 4,
  Monthly = 5,
}

export enum WorkflowScheduleJobStatus {
  Draft = 0,
  Provisioning = 1,
  Active = 2,
  Paused = 3,
  Disabled = 4,
  NotDeployed = 5,
  Error = 6,
  Deleted = 7,
}

export enum WorkflowRunStatus {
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
  ReconciliationRequired = 11,
}

export enum WorkflowOverlapPolicy {
  QueueOne = 0,
  Skip = 1,
  Reject = 2,
}

export enum WorkflowMisfirePolicy {
  RunOnce = 0,
  Skip = 1,
  FailJob = 2,
}

export enum WorkflowRetryPolicy {
  ManualOnly = 0,
  AutomaticIfSafe = 1,
}

export type WorkflowScheduleDefinition = {
  ScheduleType: WorkflowScheduleType;
  StartAtLocal: string;
  EndAtLocal?: string | null;
  TimeZoneId: string;
  RepeatEvery: number;
  WeekDays: number[];
  MonthDays: number[];
  OverlapPolicy: WorkflowOverlapPolicy;
  MisfirePolicy: WorkflowMisfirePolicy;
};

export type WorkflowScheduleJobDto = {
  JobId: number;
  TenantId: number;
  CompanyId: number;
  WorkflowTransactionId: number;
  WorkflowTransactionRId?: string | null;
  JobName: string;
  Status: WorkflowScheduleJobStatus;
  Schedule: WorkflowScheduleDefinition;
  WorkflowRevisionPolicy?: string;
  RetryPolicy: WorkflowRetryPolicy;
  ParameterSnapshotJson: string;
  RequestedExecutionIdentity?: string | null;
  NextRunAtUtc?: string | null;
  LastRunAtUtc?: string | null;
};

export type WorkflowSchedulePreviewDto = {
  IsValid: boolean;
  Errors: string[];
  Warnings: string[];
  NextRunAtUtc: string[];
  NormalizedTimeZoneId: string;
};

export type WorkflowScheduleRunDto = {
  RunId: string;
  JobId?: number | null;
  WorkflowTransactionId: number;
  Status: WorkflowRunStatus;
  TriggerSource: number;
  TriggerOccurrenceId?: string | null;
  CorrelationId: string;
  RequestedExecutionIdentity?: string | null;
  ErrorMessage?: string | null;
  CreatedAtUtc: string;
  StartedAtUtc?: string | null;
  CompletedAtUtc?: string | null;
};

async function readError(response: Response): Promise<string> {
  try {
    const body = await response.json();
    if (body?.Error) return String(body.Error);
    if (body?.message) return String(body.message);
    if (body?.Message) return String(body.Message);
    if (typeof body === 'string') return body;
  } catch {
    /* ignore */
  }
  return `Request failed (${response.status})`;
}

const BASE = `${endpoints.BASE_URL}/webapi/WorkflowScheduler`;

export const workflowSchedulerService = {
  async Preview(schedule: WorkflowScheduleDefinition): Promise<WorkflowSchedulePreviewDto> {
    const response = await fetch(`${BASE}/Preview`, {
      method: 'POST',
      headers: getHeaders(),
      body: JSON.stringify(schedule),
    });
    if (!response.ok) throw new Error(await readError(response));
    return response.json();
  },

  async SetupJob(job: Partial<WorkflowScheduleJobDto> & {
    JobName: string;
    WorkflowTransactionId: number;
    Schedule: WorkflowScheduleDefinition;
  }): Promise<WorkflowScheduleJobDto> {
    const response = await fetch(`${BASE}/SetupJob`, {
      method: 'POST',
      headers: getHeaders(),
      body: JSON.stringify({
        JobId: job.JobId ?? 0,
        WorkflowTransactionId: job.WorkflowTransactionId,
        JobName: job.JobName,
        Schedule: job.Schedule,
        RetryPolicy: job.RetryPolicy ?? WorkflowRetryPolicy.ManualOnly,
        ParameterSnapshotJson: job.ParameterSnapshotJson ?? '{}',
      }),
    });
    if (!response.ok) throw new Error(await readError(response));
    return response.json();
  },

  async ListJobs(workflowTransactionId: number): Promise<WorkflowScheduleJobDto[]> {
    const response = await fetch(
      `${BASE}/ListJobs?workflowTransactionId=${workflowTransactionId || ''}`,
      { headers: getHeaders() },
    );
    if (!response.ok) throw new Error(await readError(response));
    const data = await response.json();
    return Array.isArray(data) ? data : [];
  },

  async GetJob(jobId: number): Promise<WorkflowScheduleJobDto> {
    const response = await fetch(`${BASE}/GetJob?jobId=${jobId || ''}`, {
      headers: getHeaders(),
    });
    if (!response.ok) throw new Error(await readError(response));
    return response.json();
  },

  async SetJobStatus(jobId: number, status: WorkflowScheduleJobStatus): Promise<WorkflowScheduleJobDto> {
    const response = await fetch(`${BASE}/SetJobStatus`, {
      method: 'POST',
      headers: getHeaders(),
      body: JSON.stringify({ JobId: jobId, Status: status }),
    });
    if (!response.ok) throw new Error(await readError(response));
    return response.json();
  },

  async ListRuns(jobId: number, take = 20): Promise<WorkflowScheduleRunDto[]> {
    const response = await fetch(
      `${BASE}/ListRuns?jobId=${jobId || ''}&take=${take || 20}`,
      { headers: getHeaders() },
    );
    if (!response.ok) throw new Error(await readError(response));
    const data = await response.json();
    return Array.isArray(data) ? data : [];
  },

  async RunNow(jobId: number): Promise<{ RunId: string; Status: WorkflowRunStatus; JobId?: number | null }> {
    const response = await fetch(`${BASE}/RunNow`, {
      method: 'POST',
      headers: getHeaders(),
      body: JSON.stringify({ JobId: jobId }),
    });
    if (!response.ok) throw new Error(await readError(response));
    return response.json();
  },

  async DeleteJob(jobId: number): Promise<void> {
    const response = await fetch(`${BASE}/DeleteJob`, {
      method: 'POST',
      headers: getHeaders(),
      body: JSON.stringify({ JobId: jobId }),
    });
    if (!response.ok) throw new Error(await readError(response));
  },
};
