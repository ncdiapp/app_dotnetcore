/**
 * Backend (Web Hosted) Workflow schedule panel.
 * Layout mirrors Workflow Tasks / Command editor: left job list, right edit form.
 */

import React, { useCallback, useEffect, useMemo, useState } from 'react';
import { createPortal } from 'react-dom';
import {
  workflowSchedulerService,
  WorkflowMisfirePolicy,
  WorkflowOverlapPolicy,
  WorkflowRetryPolicy,
  WorkflowRunStatus,
  WorkflowScheduleJobStatus,
  WorkflowScheduleType,
  type WorkflowScheduleDefinition,
  type WorkflowScheduleJobDto,
  type WorkflowSchedulePreviewDto,
  type WorkflowScheduleRunDto,
} from '../../webapi/workflowSchedulerSvc';

const SCHEDULE_TYPE_OPTIONS: { value: WorkflowScheduleType; label: string }[] = [
  { value: WorkflowScheduleType.Once, label: 'ONCE' },
  { value: WorkflowScheduleType.Minute, label: 'MINUTE' },
  { value: WorkflowScheduleType.Hourly, label: 'HOURLY' },
  { value: WorkflowScheduleType.Daily, label: 'DAILY' },
  { value: WorkflowScheduleType.Weekly, label: 'WEEKLY' },
  { value: WorkflowScheduleType.Monthly, label: 'MONTHLY' },
];

const WEEKDAY_OPTIONS: { value: number; label: string }[] = [
  { value: 0, label: 'SUN' },
  { value: 1, label: 'MON' },
  { value: 2, label: 'TUE' },
  { value: 3, label: 'WED' },
  { value: 4, label: 'THU' },
  { value: 5, label: 'FRI' },
  { value: 6, label: 'SAT' },
];

const MONTH_DAY_OPTIONS = Array.from({ length: 31 }, (_, i) => i + 1);

type ThemeTokens = {
  mainContentSection: string;
  title: string;
  label: string;
  inputBox: string;
  button_default: string;
};

export type WorkflowBackendSchedulePopupProps = {
  isOpen: boolean;
  workflowTransactionId: number;
  defaultJobName: string;
  theme: ThemeTokens;
  borderClass: string;
  onClose: () => void;
  onError: (message: string) => void;
  onInfo: (message: string) => void;
};

type JobFormState = {
  JobId: number;
  JobName: string;
  ScheduleType: WorkflowScheduleType;
  StartAtLocal: string;
  EndAtLocal: string;
  TimeZoneId: string;
  RepeatEvery: number;
  WeekDays: number[];
  MonthDays: number[];
};

function pad2(n: number): string {
  return String(n).padStart(2, '0');
}

function toLocalInputValue(d: Date): string {
  return `${d.getFullYear()}-${pad2(d.getMonth() + 1)}-${pad2(d.getDate())}T${pad2(d.getHours())}:${pad2(d.getMinutes())}`;
}

function defaultStartLocal(): string {
  const d = new Date();
  d.setMinutes(d.getMinutes() + 2);
  d.setSeconds(0);
  d.setMilliseconds(0);
  return toLocalInputValue(d);
}

function guessTimeZoneId(): string {
  try {
    return Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC';
  } catch {
    return 'UTC';
  }
}

function resolveApiTimeZoneId(preferred?: string | null): string {
  const raw = (preferred || guessTimeZoneId()).trim();
  if (!raw) return 'UTC';
  if (raw === 'UTC' || raw.includes(' ')) return raw;
  const ianaToWindows: Record<string, string> = {
    'America/Toronto': 'Eastern Standard Time',
    'America/New_York': 'Eastern Standard Time',
    'America/Chicago': 'Central Standard Time',
    'America/Denver': 'Mountain Standard Time',
    'America/Los_Angeles': 'Pacific Standard Time',
    'America/Vancouver': 'Pacific Standard Time',
    'Europe/London': 'GMT Standard Time',
    'Europe/Paris': 'Romance Standard Time',
    'Asia/Shanghai': 'China Standard Time',
    'Asia/Hong_Kong': 'China Standard Time',
    'Asia/Tokyo': 'Tokyo Standard Time',
  };
  return ianaToWindows[raw] || 'UTC';
}

function createEmptyForm(jobName: string): JobFormState {
  return {
    JobId: 0,
    JobName: jobName || 'Workflow Schedule',
    ScheduleType: WorkflowScheduleType.Once,
    StartAtLocal: defaultStartLocal(),
    EndAtLocal: '',
    TimeZoneId: resolveApiTimeZoneId(),
    RepeatEvery: 1,
    WeekDays: [1],
    MonthDays: [1],
  };
}

function jobStatusLabel(status: WorkflowScheduleJobStatus): string {
  switch (status) {
    case WorkflowScheduleJobStatus.Active:
      return 'Auto-run On';
    case WorkflowScheduleJobStatus.Paused:
      return 'Auto-run Off';
    case WorkflowScheduleJobStatus.Draft:
      return 'Draft';
    case WorkflowScheduleJobStatus.Disabled:
      return 'Disabled';
    case WorkflowScheduleJobStatus.Error:
      return 'Error';
    case WorkflowScheduleJobStatus.NotDeployed:
      return 'Not Deployed';
    case WorkflowScheduleJobStatus.Provisioning:
      return 'Provisioning';
    case WorkflowScheduleJobStatus.Deleted:
      return 'Deleted';
    default:
      return String(status);
  }
}

function isJobAutoRunOn(status: WorkflowScheduleJobStatus): boolean {
  return status === WorkflowScheduleJobStatus.Active;
}

function runStatusLabel(status: WorkflowRunStatus): string {
  switch (status) {
    case WorkflowRunStatus.Succeeded:
      return 'Succeeded';
    case WorkflowRunStatus.Failed:
      return 'Failed';
    case WorkflowRunStatus.Running:
      return 'Running';
    case WorkflowRunStatus.Queued:
      return 'Queued';
    case WorkflowRunStatus.Accepted:
      return 'Accepted';
    case WorkflowRunStatus.Requested:
      return 'Requested';
    case WorkflowRunStatus.Cancelled:
      return 'Cancelled';
    case WorkflowRunStatus.TimedOut:
      return 'TimedOut';
    case WorkflowRunStatus.Blocked:
      return 'Blocked';
    default:
      return String(status);
  }
}

/** Display server UTC timestamps in the browser's local time. */
function formatLocal(value?: string | null): string {
  if (!value) return '—';
  try {
    const d = new Date(value);
    if (Number.isNaN(d.getTime())) return value;
    return d.toLocaleString(undefined, {
      year: 'numeric',
      month: '2-digit',
      day: '2-digit',
      hour: '2-digit',
      minute: '2-digit',
      second: '2-digit',
    });
  } catch {
    return value;
  }
}

function scheduleTypeLabel(type: WorkflowScheduleType): string {
  return SCHEDULE_TYPE_OPTIONS.find((o) => o.value === type)?.label ?? String(type);
}

function toScheduleDefinition(form: JobFormState): WorkflowScheduleDefinition {
  return {
    ScheduleType: form.ScheduleType,
    StartAtLocal: form.StartAtLocal.length === 16 ? `${form.StartAtLocal}:00` : form.StartAtLocal,
    EndAtLocal: form.EndAtLocal
      ? form.EndAtLocal.length === 16
        ? `${form.EndAtLocal}:00`
        : form.EndAtLocal
      : null,
    TimeZoneId: form.TimeZoneId || 'UTC',
    RepeatEvery: Number(form.RepeatEvery) || 1,
    WeekDays: form.ScheduleType === WorkflowScheduleType.Weekly ? [...form.WeekDays] : [],
    MonthDays: form.ScheduleType === WorkflowScheduleType.Monthly ? [...form.MonthDays] : [],
    OverlapPolicy: WorkflowOverlapPolicy.QueueOne,
    MisfirePolicy: WorkflowMisfirePolicy.RunOnce,
  };
}

function formFromJob(job: WorkflowScheduleJobDto): JobFormState {
  const start = job.Schedule?.StartAtLocal
    ? String(job.Schedule.StartAtLocal).slice(0, 16)
    : defaultStartLocal();
  const end = job.Schedule?.EndAtLocal ? String(job.Schedule.EndAtLocal).slice(0, 16) : '';
  return {
    JobId: job.JobId,
    JobName: job.JobName,
    ScheduleType: job.Schedule?.ScheduleType ?? WorkflowScheduleType.Once,
    StartAtLocal: start,
    EndAtLocal: end,
    TimeZoneId: job.Schedule?.TimeZoneId || resolveApiTimeZoneId(),
    RepeatEvery: job.Schedule?.RepeatEvery || 1,
    WeekDays: job.Schedule?.WeekDays?.length ? [...job.Schedule.WeekDays] : [1],
    MonthDays: job.Schedule?.MonthDays?.length ? [...job.Schedule.MonthDays] : [1],
  };
}

export default function WorkflowBackendSchedulePopup({
  isOpen,
  workflowTransactionId,
  defaultJobName,
  theme,
  borderClass,
  onClose,
  onError,
  onInfo,
}: WorkflowBackendSchedulePopupProps) {
  const [form, setForm] = useState<JobFormState>(() => createEmptyForm(defaultJobName));
  const [preview, setPreview] = useState<WorkflowSchedulePreviewDto | null>(null);
  const [jobs, setJobs] = useState<WorkflowScheduleJobDto[]>([]);
  const [selectedJobId, setSelectedJobId] = useState<number | null>(null);
  const [isCreatingNew, setIsCreatingNew] = useState(false);
  const [runs, setRuns] = useState<WorkflowScheduleRunDto[]>([]);
  const [busy, setBusy] = useState(false);
  const [busyLabel, setBusyLabel] = useState<string | null>(null);
  const [runNowJobId, setRunNowJobId] = useState<number | null>(null);
  /** Track a specific AppWorkflowRun until Succeeded/Failed (manual Start Run poll pattern). */
  const [watchingRunId, setWatchingRunId] = useState<string | null>(null);

  const showRepeatEvery = form.ScheduleType !== WorkflowScheduleType.Once;
  const showWeekday = form.ScheduleType === WorkflowScheduleType.Weekly;
  const showMonthDay = form.ScheduleType === WorkflowScheduleType.Monthly;

  const unitLabel = useMemo(() => {
    switch (form.ScheduleType) {
      case WorkflowScheduleType.Minute:
        return 'Minute(s)';
      case WorkflowScheduleType.Hourly:
        return 'Hour(s)';
      case WorkflowScheduleType.Daily:
        return 'Day(s)';
      case WorkflowScheduleType.Weekly:
        return 'Week(s)';
      case WorkflowScheduleType.Monthly:
        return 'Month(s)';
      default:
        return '';
    }
  }, [form.ScheduleType]);

  const selectedJob = useMemo(
    () => (selectedJobId != null ? jobs.find((j) => j.JobId === selectedJobId) ?? null : null),
    [jobs, selectedJobId],
  );

  const hasActiveServerRun = useMemo(
    () =>
      runs.some(
        (r) =>
          r.Status === WorkflowRunStatus.Requested ||
          r.Status === WorkflowRunStatus.Accepted ||
          r.Status === WorkflowRunStatus.Queued ||
          r.Status === WorkflowRunStatus.Running,
      ),
    [runs],
  );

  const isRunNowBlocked = busy || hasActiveServerRun || runNowJobId != null || watchingRunId != null;

  const isTerminalRunStatus = useCallback((status: WorkflowRunStatus) => {
    return (
      status === WorkflowRunStatus.Succeeded ||
      status === WorkflowRunStatus.Failed ||
      status === WorkflowRunStatus.Cancelled ||
      status === WorkflowRunStatus.TimedOut ||
      status === WorkflowRunStatus.Blocked
    );
  }, []);

  const patchForm = useCallback((patch: Partial<JobFormState>) => {
    setForm((prev) => ({ ...prev, ...patch }));
    setPreview(null);
  }, []);

  const loadJobIntoEditor = useCallback((job: WorkflowScheduleJobDto) => {
    setIsCreatingNew(false);
    setSelectedJobId(job.JobId);
    setForm(formFromJob(job));
    setPreview(null);
  }, []);

  const startNewJob = useCallback(() => {
    setIsCreatingNew(true);
    setSelectedJobId(null);
    setForm(createEmptyForm(defaultJobName));
    setPreview(null);
    setRuns([]);
  }, [defaultJobName]);

  const refreshJobs = useCallback(async () => {
    if (!workflowTransactionId) return [] as WorkflowScheduleJobDto[];
    const list = await workflowSchedulerService.ListJobs(workflowTransactionId);
    setJobs(list);
    return list;
  }, [workflowTransactionId]);

  const refreshRuns = useCallback(async (jobId: number) => {
    const list = await workflowSchedulerService.ListRuns(jobId, 20);
    setRuns(list);
  }, []);

  useEffect(() => {
    if (!isOpen) return;
    setPreview(null);
    setRuns([]);
    setRunNowJobId(null);
    setWatchingRunId(null);
    setBusy(true);
    setBusyLabel('Loading jobs…');
    void refreshJobs()
      .then((list) => {
        if (list.length > 0) {
          loadJobIntoEditor(list[0]);
        } else {
          startNewJob();
        }
      })
      .catch((e: any) => onError(e?.message || 'Failed to load schedule jobs'))
      .finally(() => {
        setBusy(false);
        setBusyLabel(null);
      });
  }, [isOpen, refreshJobs, loadJobIntoEditor, startNewJob, onError]);

  useEffect(() => {
    if (!isOpen || selectedJobId == null || isCreatingNew) {
      if (isCreatingNew || selectedJobId == null) setRuns([]);
      return;
    }
    setBusy(true);
    setBusyLabel('Loading runs…');
    void refreshRuns(selectedJobId)
      .catch((e: any) => onError(e?.message || 'Failed to load runs'))
      .finally(() => {
        setBusy(false);
        setBusyLabel(null);
      });
  }, [isOpen, selectedJobId, isCreatingNew, refreshRuns, onError]);

  // Same cadence as WorkflowExecutionMonitor / manual Start Run: refresh every 2s until done.
  useEffect(() => {
    if (!isOpen || selectedJobId == null || isCreatingNew) return;
    const shouldPoll = hasActiveServerRun || runNowJobId != null || watchingRunId != null;
    if (!shouldPoll) return;
    const timer = window.setInterval(() => {
      void refreshRuns(selectedJobId).catch(() => undefined);
    }, 2000);
    return () => window.clearInterval(timer);
  }, [
    isOpen,
    selectedJobId,
    isCreatingNew,
    hasActiveServerRun,
    runNowJobId,
    watchingRunId,
    refreshRuns,
  ]);

  // When the watched run reaches a terminal status, clear Busy and report result.
  useEffect(() => {
    if (!watchingRunId) return;
    const watched = runs.find((r) => String(r.RunId) === String(watchingRunId));
    if (!watched || !isTerminalRunStatus(watched.Status)) return;
    const err = watched.ErrorMessage ? ` — ${watched.ErrorMessage}` : '';
    onInfo(`Run Now finished. Status ${runStatusLabel(watched.Status)}${err}`);
    setWatchingRunId(null);
    setRunNowJobId(null);
    setBusyLabel(null);
    void refreshJobs().catch(() => undefined);
  }, [watchingRunId, runs, isTerminalRunStatus, onInfo, refreshJobs]);

  const handlePreview = useCallback(async () => {
    setBusy(true);
    setBusyLabel('Working…');
    try {
      const result = await workflowSchedulerService.Preview(toScheduleDefinition(form));
      setPreview(result);
      if (!result.IsValid) {
        onError(result.Errors?.join(' ') || 'Schedule preview is invalid.');
      }
    } catch (e: any) {
      onError(e?.message || 'Preview failed');
    } finally {
      setBusy(false);
      setBusyLabel(null);
    }
  }, [form, onError]);

  const handleSave = useCallback(async () => {
    if (!workflowTransactionId) {
      onError('Save the Workflow before creating a schedule.');
      return;
    }
    setBusy(true);
    setBusyLabel('Saving…');
    try {
      const schedule = toScheduleDefinition(form);
      const previewResult = await workflowSchedulerService.Preview(schedule);
      setPreview(previewResult);
      if (!previewResult.IsValid) {
        onError(previewResult.Errors?.join(' ') || 'Schedule is invalid.');
        return;
      }
      if (!previewResult.NextRunAtUtc?.length) {
        onError('No next run time. Choose a future start time.');
        return;
      }
      const saved = await workflowSchedulerService.SetupJob({
        JobId: form.JobId > 0 ? form.JobId : 0,
        JobName: form.JobName.trim() || defaultJobName || 'Workflow Schedule',
        WorkflowTransactionId: workflowTransactionId,
        Schedule: schedule,
        RetryPolicy: WorkflowRetryPolicy.ManualOnly,
        ParameterSnapshotJson: '{}',
      });
      onInfo(`Schedule job ${saved.JobId} saved (Active). Next: ${formatLocal(saved.NextRunAtUtc)}`);
      const list = await refreshJobs();
      const updated = list.find((j) => j.JobId === saved.JobId) ?? saved;
      loadJobIntoEditor(updated);
      await refreshRuns(saved.JobId);
    } catch (e: any) {
      onError(e?.message || 'Failed to save schedule job');
    } finally {
      setBusy(false);
      setBusyLabel(null);
    }
  }, [form, workflowTransactionId, defaultJobName, onError, onInfo, refreshJobs, refreshRuns, loadJobIntoEditor]);

  const handlePauseResume = useCallback(
    async (job: WorkflowScheduleJobDto, e?: React.MouseEvent) => {
      e?.stopPropagation();
      setBusy(true);
      setBusyLabel('Updating job…');
      try {
        const next =
          job.Status === WorkflowScheduleJobStatus.Active
            ? WorkflowScheduleJobStatus.Paused
            : WorkflowScheduleJobStatus.Active;
        const updated = await workflowSchedulerService.SetJobStatus(job.JobId, next);
        onInfo(
          `Job ${updated.JobId}: ${jobStatusLabel(updated.Status)}${
            isJobAutoRunOn(updated.Status) ? ' — scheduler will auto-run.' : ' — scheduler will skip this job.'
          }`,
        );
        const list = await refreshJobs();
        if (selectedJobId === job.JobId) {
          const current = list.find((j) => j.JobId === job.JobId);
          if (current) loadJobIntoEditor(current);
          await refreshRuns(job.JobId);
        }
      } catch (err: any) {
        onError(err?.message || 'Failed to update job status');
      } finally {
        setBusy(false);
        setBusyLabel(null);
      }
    },
    [onError, onInfo, refreshJobs, refreshRuns, selectedJobId, loadJobIntoEditor],
  );

  const handleRunNow = useCallback(
    async (job: WorkflowScheduleJobDto, e?: React.MouseEvent) => {
      e?.stopPropagation();
      if (busy || runNowJobId != null || watchingRunId != null) return;
      if (selectedJobId === job.JobId && hasActiveServerRun) {
        onError('A run is already in progress for this job. Wait for it to finish.');
        return;
      }
      setBusy(true);
      setRunNowJobId(job.JobId);
      setBusyLabel(`Starting Run Now for Job ${job.JobId}…`);
      try {
        // API returns Running immediately; workflow continues server-side while we poll ListRuns.
        const accepted = await workflowSchedulerService.RunNow(job.JobId);
        setWatchingRunId(String(accepted.RunId));
        setBusyLabel(`Run in progress for Job ${job.JobId}…`);
        onInfo(`Run Now started for Job ${job.JobId}. Updating status every 2s…`);
        if (!isCreatingNew && selectedJobId !== job.JobId) {
          loadJobIntoEditor(job);
        }
        await refreshRuns(job.JobId);
        await refreshJobs();
      } catch (err: any) {
        onError(err?.message || 'Run Now failed');
        setWatchingRunId(null);
        setRunNowJobId(null);
        setBusyLabel(null);
        try {
          await refreshRuns(job.JobId);
        } catch {
          /* ignore */
        }
      } finally {
        setBusy(false);
      }
    },
    [
      busy,
      runNowJobId,
      watchingRunId,
      hasActiveServerRun,
      selectedJobId,
      onError,
      onInfo,
      refreshJobs,
      refreshRuns,
      isCreatingNew,
      loadJobIntoEditor,
    ],
  );

  const handleDelete = useCallback(
    async (job: WorkflowScheduleJobDto, e?: React.MouseEvent) => {
      e?.stopPropagation();
      if (!window.confirm(`Delete schedule job #${job.JobId} "${job.JobName}"?\nFuture triggers will stop. Run history is kept.`))
        return;
      setBusy(true);
      setBusyLabel('Deleting…');
      try {
        await workflowSchedulerService.DeleteJob(job.JobId);
        onInfo(`Job ${job.JobId} deleted.`);
        const list = await refreshJobs();
        if (list.length > 0) {
          loadJobIntoEditor(list[0]);
        } else {
          startNewJob();
        }
      } catch (err: any) {
        onError(err?.message || 'Failed to delete job');
      } finally {
        setBusy(false);
        setBusyLabel(null);
      }
    },
    [onError, onInfo, refreshJobs, loadJobIntoEditor, startNewJob],
  );

  const handleRefresh = useCallback(() => {
    setBusy(true);
    setBusyLabel('Refreshing…');
    void refreshJobs()
      .then(async (list) => {
        if (isCreatingNew) return;
        if (selectedJobId != null) {
          const current = list.find((j) => j.JobId === selectedJobId);
          if (current) {
            loadJobIntoEditor(current);
            await refreshRuns(selectedJobId);
          } else if (list.length > 0) {
            loadJobIntoEditor(list[0]);
          } else {
            startNewJob();
          }
        }
      })
      .catch((e: any) => onError(e?.message || 'Refresh failed'))
      .finally(() => {
        setBusy(false);
        setBusyLabel(null);
      });
  }, [
    refreshJobs,
    refreshRuns,
    isCreatingNew,
    selectedJobId,
    loadJobIntoEditor,
    startNewJob,
    onError,
  ]);

  if (!isOpen || typeof document === 'undefined') return null;

  const editorTitle = isCreatingNew
    ? 'New Schedule Job'
    : selectedJob
      ? `Edit Job ${selectedJob.JobId}`
      : 'Schedule Job';

  return createPortal(
    <div
      className="fixed inset-0 flex items-center justify-center bg-black/40 px-4"
      style={{ zIndex: 10050 }}
      role="dialog"
      aria-modal="true"
      aria-labelledby="workflow-backend-schedule-title"
    >
      <div
        className={`flex w-full max-w-[1100px] h-[min(90vh,680px)] min-h-[480px] flex-col overflow-hidden rounded-md border shadow-2xl ${theme.mainContentSection} ${borderClass}`}
        onMouseDown={(e) => e.stopPropagation()}
      >
        {/* Header */}
        <div
          className={`flex shrink-0 items-center justify-between border-b px-3 py-2.5 ${theme.mainContentSection} ${borderClass}`}
        >
          <div className="flex min-w-0 items-center gap-3">
            <span id="workflow-backend-schedule-title" className={`text-sm font-semibold ${theme.title}`}>
              Schedule
            </span>
            {busyLabel || hasActiveServerRun || watchingRunId ? (
              <span className={`truncate text-xs ${theme.label}`} role="status" aria-live="polite">
                <i className="fa-solid fa-spinner fa-spin mr-1" aria-hidden />
                {busyLabel || 'Run in progress — status updates every 2s…'}
              </span>
            ) : null}
          </div>
          <div className="flex items-center gap-2">
            <button
              type="button"
              className={`rounded-[4px] px-3 py-1.5 text-sm ${theme.button_default}`}
              onClick={handleRefresh}
              disabled={busy}
            >
              <i className="fa-solid fa-rotate mr-1" aria-hidden /> Refresh
            </button>
            <button
              type="button"
              className={`rounded-[4px] px-3 py-1.5 text-sm ${theme.button_default}`}
              onClick={() => void handleSave()}
              disabled={busy}
            >
              <i className="fa-solid fa-floppy-disk mr-1" aria-hidden /> Save
            </button>
            <button
              type="button"
              className={`rounded-[4px] px-3 py-1.5 text-sm ${theme.button_default}`}
              onClick={() => void handlePreview()}
              disabled={busy}
              title="List upcoming run times for the current schedule (does not save)"
            >
              List Upcoming Run Times
            </button>
            <button
              type="button"
              className={`shrink-0 rounded-[4px] p-1.5 ${theme.button_default}`}
              onClick={onClose}
              aria-label="Close"
            >
              <i className="fa-solid fa-xmark" aria-hidden />
            </button>
          </div>
        </div>

        {/* Body: left list + right editor */}
        <div className="flex h-1 min-h-0 flex-auto flex-row overflow-hidden">
          {/* Left: job list */}
          <div className={`flex w-[320px] shrink-0 flex-col border-r overflow-hidden ${borderClass}`}>
            <div
              className={`flex shrink-0 items-center justify-between gap-2 border-b px-2 py-1.5 ${borderClass}`}
            >
              <span className={`text-sm font-semibold ${theme.title}`}>Jobs</span>
              <button
                type="button"
                className={`rounded-[4px] px-2 py-1 text-xs ${theme.button_default}`}
                onClick={startNewJob}
                disabled={busy}
              >
                <i className="fa-solid fa-plus mr-1" aria-hidden /> New Job
              </button>
            </div>
            <div className="h-1 min-h-0 flex-auto overflow-auto">
              {jobs.length === 0 && !isCreatingNew ? (
                <div className={`px-3 py-4 text-xs ${theme.label}`}>
                  No schedule jobs yet. Click New Job to create one.
                </div>
              ) : null}
              {isCreatingNew ? (
                <button
                  type="button"
                  className={`w-full border-b px-3 py-2 text-left text-xs ${borderClass} ${theme.mainContentSection}`}
                  style={{ fontWeight: 600 }}
                >
                  <div className={`font-semibold ${theme.title}`}>New Job (unsaved)</div>
                  <div className={`mt-0.5 ${theme.label}`}>Fill the form on the right, then Save.</div>
                </button>
              ) : null}
              {jobs.map((job) => {
                const active = !isCreatingNew && selectedJobId === job.JobId;
                const jobRunNowBlocked =
                  busy ||
                  runNowJobId != null ||
                  watchingRunId != null ||
                  (job.JobId === selectedJobId && hasActiveServerRun);
                const jobRunNowBusy =
                  runNowJobId === job.JobId ||
                  (job.JobId === selectedJobId && (hasActiveServerRun || watchingRunId != null));
                return (
                  <div
                    key={job.JobId}
                    role="button"
                    tabIndex={0}
                    className={`w-full border-b px-3 py-2 text-left text-xs cursor-pointer ${borderClass} ${
                      active ? 'font-semibold' : ''
                    }`}
                    onClick={() => loadJobIntoEditor(job)}
                    onKeyDown={(e) => {
                      if (e.key === 'Enter' || e.key === ' ') {
                        e.preventDefault();
                        loadJobIntoEditor(job);
                      }
                    }}
                  >
                    <div className={`truncate ${theme.title}`}>
                      {job.JobName || `Job ${job.JobId}`}
                    </div>
                    <div className={`mt-0.5 flex flex-wrap items-center gap-x-2 gap-y-0.5 ${theme.label}`}>
                      <span>#{job.JobId}</span>
                      <span>{scheduleTypeLabel(job.Schedule?.ScheduleType)}</span>
                      <span
                        className={
                          isJobAutoRunOn(job.Status) ? 'font-semibold text-green-700' : 'font-semibold text-amber-700'
                        }
                        title={
                          isJobAutoRunOn(job.Status)
                            ? 'Scheduler will auto-run this job'
                            : 'Scheduler will not auto-run until turned on'
                        }
                      >
                        {jobStatusLabel(job.Status)}
                      </span>
                    </div>
                    <div className={`mt-0.5 ${theme.label}`}>
                      {isJobAutoRunOn(job.Status)
                        ? `Next ${formatLocal(job.NextRunAtUtc)}`
                        : 'Next — (auto-run off)'}
                    </div>
                    <div className="mt-1.5 flex flex-wrap gap-1">
                      <button
                        type="button"
                        className={`rounded-[4px] px-2 py-0.5 text-xs ${theme.button_default}`}
                        onClick={(e) => void handleRunNow(job, e)}
                        disabled={jobRunNowBlocked}
                        title={
                          jobRunNowBusy
                            ? 'A run is already in progress for this job'
                            : 'Run this Workflow now'
                        }
                      >
                        {jobRunNowBusy ? (
                          <>
                            <i className="fa-solid fa-spinner fa-spin mr-1" aria-hidden />
                            Busy
                          </>
                        ) : (
                          'Run Now'
                        )}
                      </button>
                      <button
                        type="button"
                        className={`rounded-[4px] px-2 py-0.5 text-xs ${theme.button_default}`}
                        onClick={(e) => void handlePauseResume(job, e)}
                        disabled={
                          busy ||
                          (job.Status !== WorkflowScheduleJobStatus.Active &&
                            job.Status !== WorkflowScheduleJobStatus.Paused)
                        }
                        title={
                          isJobAutoRunOn(job.Status)
                            ? 'Turn off automatic scheduled runs (Run Now still works)'
                            : 'Turn on automatic scheduled runs'
                        }
                      >
                        {isJobAutoRunOn(job.Status) ? 'Auto-run Off' : 'Auto-run On'}
                      </button>
                      <button
                        type="button"
                        className={`rounded-[4px] px-2 py-0.5 text-xs ${theme.button_default}`}
                        onClick={(e) => void handleDelete(job, e)}
                        disabled={busy}
                        title="Delete schedule job"
                      >
                        <i className="fa-solid fa-trash" aria-hidden />
                      </button>
                    </div>
                  </div>
                );
              })}
            </div>
          </div>

          {/* Right: editor */}
          <div className="flex w-1 min-w-0 flex-auto flex-col overflow-hidden">
            <div
              className={`flex shrink-0 items-center justify-between border-b px-3 py-1.5 ${borderClass}`}
            >
              <span className={`text-sm font-semibold ${theme.title}`}>{editorTitle}</span>
              {selectedJob && !isCreatingNew ? (
                <div className="flex flex-wrap items-center gap-2">
                  <span
                    className={`text-xs font-semibold ${
                      isJobAutoRunOn(selectedJob.Status) ? 'text-green-700' : 'text-amber-700'
                    }`}
                  >
                    {jobStatusLabel(selectedJob.Status)}
                  </span>
                  <span className={`text-xs ${theme.label}`}>
                    · Last {formatLocal(selectedJob.LastRunAtUtc)}
                  </span>
                  <button
                    type="button"
                    className={`rounded-[4px] px-2 py-1 text-xs ${theme.button_default}`}
                    onClick={() => void handlePauseResume(selectedJob)}
                    disabled={
                      busy ||
                      (selectedJob.Status !== WorkflowScheduleJobStatus.Active &&
                        selectedJob.Status !== WorkflowScheduleJobStatus.Paused)
                    }
                    title={
                      isJobAutoRunOn(selectedJob.Status)
                        ? 'Turn off automatic scheduled runs (Run Now still works)'
                        : 'Turn on automatic scheduled runs'
                    }
                  >
                    {isJobAutoRunOn(selectedJob.Status) ? 'Turn Auto-run Off' : 'Turn Auto-run On'}
                  </button>
                  <button
                    type="button"
                    className={`rounded-[4px] px-2 py-1 text-xs ${theme.button_default}`}
                    onClick={() => void handleRunNow(selectedJob)}
                    disabled={isRunNowBlocked}
                    title={
                      isRunNowBlocked
                        ? 'A run is already in progress for this job'
                        : 'Run this Workflow now'
                    }
                  >
                    {runNowJobId === selectedJob.JobId || hasActiveServerRun || watchingRunId ? (
                      <>
                        <i className="fa-solid fa-spinner fa-spin mr-1" aria-hidden />
                        Busy
                      </>
                    ) : (
                      'Run Now'
                    )}
                  </button>
                  <button
                    type="button"
                    className={`rounded-[4px] px-2 py-1 text-xs ${theme.button_default}`}
                    onClick={() => void handleDelete(selectedJob)}
                    disabled={busy}
                  >
                    <i className="fa-solid fa-trash mr-1" aria-hidden /> Delete
                  </button>
                </div>
              ) : null}
            </div>

            <div className="h-1 min-h-0 flex-auto overflow-auto px-3 py-3">
              <div className="flex flex-col gap-3">
                <div className="min-w-0">
                  <label className={`mb-1 block text-xs ${theme.label}`}>Job Name</label>
                  <input
                    type="text"
                    autoComplete="off"
                    value={form.JobName}
                    onChange={(e) => patchForm({ JobName: e.target.value })}
                    className={`h-7 w-full px-2 text-xs border box-border ${theme.inputBox}`}
                  />
                </div>

                <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                  <div className="min-w-0">
                    <label className={`mb-1 block text-xs ${theme.label}`}>Schedule Type</label>
                    <select
                      value={form.ScheduleType}
                      onChange={(e) => {
                        const scheduleType = Number(e.target.value) as WorkflowScheduleType;
                        const patch: Partial<JobFormState> = { ScheduleType: scheduleType };
                        if (scheduleType === WorkflowScheduleType.Weekly && form.WeekDays.length === 0)
                          patch.WeekDays = [1];
                        if (scheduleType === WorkflowScheduleType.Monthly && form.MonthDays.length === 0)
                          patch.MonthDays = [1];
                        patchForm(patch);
                      }}
                      className={`h-7 w-full px-2 text-xs border box-border ${theme.inputBox}`}
                    >
                      {SCHEDULE_TYPE_OPTIONS.map((opt) => (
                        <option key={opt.value} value={opt.value}>
                          {opt.label}
                        </option>
                      ))}
                    </select>
                  </div>

                  {showRepeatEvery ? (
                    <div className="min-w-0">
                      <label className={`mb-1 block text-xs ${theme.label}`}>Repeat Every</label>
                      <div className="flex items-center gap-2">
                        <input
                          type="number"
                          min={1}
                          value={form.RepeatEvery}
                          onChange={(e) => patchForm({ RepeatEvery: Number(e.target.value) || 1 })}
                          className={`h-7 w-1 min-w-0 flex-auto px-2 text-xs border box-border ${theme.inputBox}`}
                        />
                        {unitLabel ? (
                          <span className={`shrink-0 text-xs ${theme.label}`}>{unitLabel}</span>
                        ) : null}
                      </div>
                    </div>
                  ) : null}
                </div>

                {showWeekday ? (
                  <div className="min-w-0">
                    <label className={`mb-1 block text-xs ${theme.label}`}>Weekdays</label>
                    <div className="flex flex-wrap gap-2">
                      {WEEKDAY_OPTIONS.map((d) => {
                        const checked = form.WeekDays.includes(d.value);
                        return (
                          <label key={d.value} className={`flex items-center gap-1 text-xs ${theme.label}`}>
                            <input
                              type="checkbox"
                              checked={checked}
                              onChange={() => {
                                const next = checked
                                  ? form.WeekDays.filter((x) => x !== d.value)
                                  : [...form.WeekDays, d.value];
                                patchForm({ WeekDays: next.length ? next : [d.value] });
                              }}
                            />
                            {d.label}
                          </label>
                        );
                      })}
                    </div>
                  </div>
                ) : null}

                {showMonthDay ? (
                  <div className="min-w-0">
                    <label className={`mb-1 block text-xs ${theme.label}`}>Days of Month</label>
                    <select
                      multiple
                      value={form.MonthDays.map(String)}
                      onChange={(e) => {
                        const values = Array.from(e.target.selectedOptions).map((o) => Number(o.value));
                        patchForm({ MonthDays: values.length ? values : [1] });
                      }}
                      className={`h-24 w-full px-2 text-xs border box-border ${theme.inputBox}`}
                    >
                      {MONTH_DAY_OPTIONS.map((d) => (
                        <option key={d} value={d}>
                          {d}
                        </option>
                      ))}
                    </select>
                  </div>
                ) : null}

                <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                  <div className="min-w-0">
                    <label className={`mb-1 block text-xs ${theme.label}`}>Start (local)</label>
                    <input
                      type="datetime-local"
                      value={form.StartAtLocal}
                      onChange={(e) => patchForm({ StartAtLocal: e.target.value })}
                      className={`h-7 w-full px-2 text-xs border box-border ${theme.inputBox}`}
                    />
                  </div>
                  <div className="min-w-0">
                    <label className={`mb-1 block text-xs ${theme.label}`}>End (local, optional)</label>
                    <input
                      type="datetime-local"
                      value={form.EndAtLocal}
                      onChange={(e) => patchForm({ EndAtLocal: e.target.value })}
                      className={`h-7 w-full px-2 text-xs border box-border ${theme.inputBox}`}
                    />
                  </div>
                </div>

                <div className="min-w-0">
                  <label className={`mb-1 block text-xs ${theme.label}`}>Time Zone</label>
                  <input
                    type="text"
                    autoComplete="off"
                    value={form.TimeZoneId}
                    onChange={(e) => patchForm({ TimeZoneId: e.target.value })}
                    className={`h-7 w-full px-2 text-xs border box-border ${theme.inputBox}`}
                    placeholder="Eastern Standard Time or UTC"
                  />
                  <div className={`mt-1 text-xs ${theme.label}`}>
                    Windows id (e.g. Eastern Standard Time) or UTC.
                  </div>
                </div>

                {preview ? (
                  <div className={`rounded border px-2 py-2 text-xs ${borderClass}`}>
                    <div className={`mb-1 font-semibold ${theme.title}`}>
                      Upcoming Run Times {preview.IsValid ? '' : '(invalid)'}
                    </div>
                    {preview.Errors?.length ? (
                      <div className={`mb-1 ${theme.label}`}>{preview.Errors.join(' ')}</div>
                    ) : null}
                    {preview.NextRunAtUtc?.length ? (
                      <ul className="list-disc pl-4">
                        {preview.NextRunAtUtc.map((t) => (
                          <li key={t}>{formatLocal(t)}</li>
                        ))}
                      </ul>
                    ) : (
                      <div>No upcoming occurrences.</div>
                    )}
                  </div>
                ) : null}

                {!isCreatingNew && selectedJobId != null ? (
                  <div className="min-w-0">
                    <div className={`mb-1 text-xs font-semibold ${theme.title}`}>
                      Recent runs for Job {selectedJobId}
                    </div>
                    <div className={`overflow-auto rounded border ${borderClass}`}>
                      <table className="w-full border-collapse text-xs">
                        <thead>
                          <tr className={`border-b text-left ${borderClass}`}>
                            <th className="px-2 py-1.5">Status</th>
                            <th className="px-2 py-1.5">Created</th>
                            <th className="px-2 py-1.5">Completed</th>
                            <th className="px-2 py-1.5">Error</th>
                          </tr>
                        </thead>
                        <tbody>
                          {runs.length === 0 ? (
                            <tr>
                              <td className="px-2 py-2" colSpan={4}>
                                No runs yet.
                              </td>
                            </tr>
                          ) : (
                            runs.map((run) => (
                              <tr key={run.RunId} className={`border-b ${borderClass}`}>
                                <td className="px-2 py-1.5">{runStatusLabel(run.Status)}</td>
                                <td className="px-2 py-1.5 whitespace-nowrap">
                                  {formatLocal(run.CreatedAtUtc)}
                                </td>
                                <td className="px-2 py-1.5 whitespace-nowrap">
                                  {formatLocal(run.CompletedAtUtc)}
                                </td>
                                <td
                                  className="px-2 py-1.5 max-w-[200px] truncate"
                                  title={run.ErrorMessage || ''}
                                >
                                  {run.ErrorMessage || '—'}
                                </td>
                              </tr>
                            ))
                          )}
                        </tbody>
                      </table>
                    </div>
                  </div>
                ) : null}
              </div>
            </div>
          </div>
        </div>
      </div>
    </div>,
    document.body,
  );
}
