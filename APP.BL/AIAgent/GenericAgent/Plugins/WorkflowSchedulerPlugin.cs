using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using App.BL.AIAgent.GenericAgent.ApiProvider;
using App.BL.WorkflowScheduler;
using APP.Components.Dto;
using APP.Components.Dto.WorkflowScheduler;
using APP.Framework.Plugin;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent.Plugins
{
    /// <summary>
    /// Backend Workflow Scheduler tools for the Workflow Configurator Agent.
    /// Creates/updates AppWorkflowScheduleJob (Web Hosted / Windows Service path), not OS schtasks.
    /// Writes use Preview → ask_user → confirmed=true (same pattern as api_cfg_*).
    /// </summary>
    public class WorkflowSchedulerPlugin
    {
        [AgentTool("workflow_get_scheduler",
            "Read backend scheduler state for ONE Workflow. section: jobs (default; list jobs) | job (needs jobId) | " +
            "preview (needs scheduleJson; next run times, no write) | runs (needs jobId; recent AppWorkflowRun rows). " +
            "Omit workflowTransactionId inside the editor to use the open Workflow. Read-only; does not start a run.")]
        public async Task<string> GetScheduler(
            AgentToolContext context = null,
            [AgentParam("jobs | job | preview | runs (default jobs).")] string section = null,
            [AgentParam("Workflow TransactionId; omit = Workflow open in this chat/editor.")] int? workflowTransactionId = null,
            [AgentParam("Job id for section=job or section=runs.")] long? jobId = null,
            [AgentParam("JSON schedule for section=preview: scheduleType, startAtLocal, timeZoneId, repeatEvery?, weekDays?, monthDays?, endAtLocal?.")] string scheduleJson = null,
            [AgentParam("Max runs for section=runs (default 10, max 50).")] int take = 10)
        {
            try
            {
                var sec = string.IsNullOrWhiteSpace(section) ? "jobs" : section.Trim().ToLowerInvariant();
                var identity = WorkflowScheduleJobBL.RequireCurrentIdentity();

                if (sec == "preview")
                {
                    if (string.IsNullOrWhiteSpace(scheduleJson))
                        return ApiIntegrationConfigBL.Fail("scheduleJson is required for section=preview.");
                    if (!TryParseSchedule(scheduleJson, out var schedule, out var parseErr))
                        return ApiIntegrationConfigBL.Fail(parseErr);
                    var preview = WorkflowScheduleCalculator.Preview(schedule, DateTimeOffset.UtcNow, 5);
                    return ApiIntegrationConfigBL.Ok(new
                    {
                        section = "preview",
                        isValid = preview.IsValid,
                        errors = preview.Errors,
                        warnings = preview.Warnings,
                        normalizedTimeZoneId = preview.NormalizedTimeZoneId,
                        nextRunAtUtc = preview.NextRunAtUtc.Select(t => FormatUtc(t)).ToList(),
                        schedule = SummarizeSchedule(schedule)
                    });
                }

                if (sec == "job" || sec == "runs")
                {
                    if (!jobId.HasValue || jobId.Value <= 0)
                        return ApiIntegrationConfigBL.Fail("jobId is required for section=" + sec + ".");
                    var job = await WorkflowScheduleJobBL.GetJobAsync(jobId.Value, identity).ConfigureAwait(false);
                    if (!WorkflowConfigPlugin.TryResolveWorkflow(context, workflowTransactionId ?? job.WorkflowTransactionId, out var tid, out _, out var err)
                        || tid != job.WorkflowTransactionId)
                        return ApiIntegrationConfigBL.Fail(err ?? "Job does not belong to the resolved Workflow.");

                    if (sec == "job")
                        return ApiIntegrationConfigBL.Ok(new { section = "job", job = SummarizeJob(job) });

                    take = Math.Clamp(take <= 0 ? 10 : take, 1, 50);
                    var runs = await WorkflowScheduleJobBL.ListRunsAsync(jobId.Value, take, identity).ConfigureAwait(false);
                    return ApiIntegrationConfigBL.Ok(new
                    {
                        section = "runs",
                        jobId = job.JobId,
                        workflowTransactionId = tid,
                        count = runs.Count,
                        runs = runs.Select(SummarizeRun).ToList()
                    });
                }

                if (sec != "jobs")
                    return ApiIntegrationConfigBL.Fail("section must be jobs | job | preview | runs.");

                if (!WorkflowConfigPlugin.TryResolveWorkflow(context, workflowTransactionId, out var wfId, out _, out var wfErr))
                    return ApiIntegrationConfigBL.Fail(wfErr);
                var jobs = await WorkflowScheduleJobBL.ListJobsAsync(wfId, identity).ConfigureAwait(false);
                return ApiIntegrationConfigBL.Ok(new
                {
                    section = "jobs",
                    workflowTransactionId = wfId,
                    count = jobs.Count,
                    jobs = jobs.Select(SummarizeJob).ToList(),
                    hint = jobs.Count == 0
                        ? "No backend schedule jobs. Use workflow_setup_scheduler to create one (Preview → ask_user → confirmed=true)."
                        : "Use workflow_setup_scheduler(jobId=...) to update, workflow_set_scheduler_status for auto-run on/off, workflow_run_scheduler_now for a test run."
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("workflow_setup_scheduler",
            "Create or update a BACKEND schedule job for the current or a specified Workflow (AppWorkflowScheduleJob). " +
            "Not Windows Task Scheduler / schtasks. scheduleType: ONCE|MINUTE|HOURLY|DAILY|WEEKLY|MONTHLY. " +
            "startAtLocal: yyyy-MM-ddTHH:mm (local wall clock in timeZoneId). activateNow=true (default) turns auto-run ON (Active); false saves Paused. " +
            "Pass jobId to update an existing job. First call returns preview only; ask_user then call again with confirmed=true. " +
            "Saving does NOT Run Now — after save, ask whether to turn auto-run on (if paused) and/or call workflow_run_scheduler_now for a test.")]
        public async Task<string> SetupScheduler(
            AgentToolContext context = null,
            [AgentParam("Workflow TransactionId; omit = Workflow open in this chat/editor.")] int? workflowTransactionId = null,
            [AgentParam("Existing job id to update; omit/0 to create.")] long? jobId = null,
            [AgentParam("Job display name.")] string jobName = null,
            [AgentParam("ONCE | MINUTE | HOURLY | DAILY | WEEKLY | MONTHLY", isRequired: true)] string scheduleType = null,
            [AgentParam("Local start: yyyy-MM-ddTHH:mm or yyyy-MM-dd HH:mm", isRequired: true)] string startAtLocal = null,
            [AgentParam("Windows or IANA time zone id, e.g. Eastern Standard Time or UTC. Default: local server zone.")] string timeZoneId = null,
            [AgentParam("Interval for the schedule type (default 1).")] int? repeatEvery = null,
            [AgentParam("WEEKLY: comma weekdays 0=Sun..6=Sat or Mon,Tue,...")] string weekDays = null,
            [AgentParam("MONTHLY: comma days 1-31.")] string monthDays = null,
            [AgentParam("Optional local end: yyyy-MM-ddTHH:mm")] string endAtLocal = null,
            [AgentParam("true = Active (scheduler auto-runs); false = Paused. Default true.")] bool? activateNow = null,
            [AgentParam("true after ask_user approved the preview.")] bool? confirmed = null,
            [AgentParam("true = preview only.")] bool? dryRun = null)
        {
            try
            {
                if (!WorkflowConfigPlugin.TryResolveWorkflow(context, workflowTransactionId, out var tid, out var dto, out var err))
                    return ApiIntegrationConfigBL.Fail(err);

                if (!TryBuildSchedule(scheduleType, startAtLocal, timeZoneId, repeatEvery, weekDays, monthDays, endAtLocal,
                        out var schedule, out var scheduleErr))
                    return ApiIntegrationConfigBL.Fail(scheduleErr);

                var preview = WorkflowScheduleCalculator.Preview(schedule, DateTimeOffset.UtcNow, 5);
                if (!preview.IsValid)
                    return ApiIntegrationConfigBL.Fail(string.Join(" ", preview.Errors));

                var identity = WorkflowScheduleJobBL.RequireCurrentIdentity();
                var isUpdate = jobId.HasValue && jobId.Value > 0;
                WorkflowScheduleJobDto existing = null;
                if (isUpdate)
                {
                    existing = await WorkflowScheduleJobBL.GetJobAsync(jobId.Value, identity).ConfigureAwait(false);
                    if (existing.WorkflowTransactionId != tid)
                        return ApiIntegrationConfigBL.Fail($"Job {jobId} belongs to Workflow {existing.WorkflowTransactionId}, not {tid}.");
                }

                var name = (jobName ?? "").Trim();
                if (name.Length == 0)
                    name = existing?.JobName
                           ?? ((dto?.TransactionName ?? "Workflow") + " Schedule");
                if (name.Length > 200) name = name.Substring(0, 200);

                var activate = activateNow ?? true;
                var proposed = new
                {
                    action = isUpdate ? "update" : "create",
                    workflowTransactionId = tid,
                    workflowName = dto?.TransactionName,
                    jobId = isUpdate ? jobId : null,
                    jobName = name,
                    activateNow = activate,
                    autoRun = activate ? "On (Active)" : "Off (Paused)",
                    schedule = SummarizeSchedule(schedule),
                    nextRunAtUtc = preview.NextRunAtUtc.Select(t => FormatUtc(t)).ToList(),
                    note = "This saves a durable backend job. It does not mean Run Now. After save you may ask to activate auto-run and/or call workflow_run_scheduler_now."
                };

                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                    return ApiIntegrationConfigBL.Preview(proposed,
                        "Preview only. Show the schedule and next runs to the user, ask_user to confirm create/update, then call again with confirmed=true.");

                var request = new WorkflowScheduleJobDto
                {
                    JobId = isUpdate ? jobId.Value : 0,
                    WorkflowTransactionId = tid,
                    JobName = name,
                    Schedule = schedule,
                    IsActive = activate,
                    Status = activate ? WorkflowScheduleJobStatus.Active : WorkflowScheduleJobStatus.Paused,
                    RetryPolicy = WorkflowRetryPolicy.ManualOnly,
                    ParameterSnapshotJson = existing?.ParameterSnapshotJson ?? "{}"
                };

                var saved = await WorkflowScheduleJobBL.SetupJobAsync(request, identity).ConfigureAwait(false);
                return ApiIntegrationConfigBL.Ok(new
                {
                    saved = true,
                    job = SummarizeJob(saved),
                    nextStep = activate
                        ? "Schedule is Active (auto-run on). Ask the user if they also want a one-off test via workflow_run_scheduler_now(jobId=" + saved.JobId + ", confirmed=true after ask_user)."
                        : "Schedule is Paused (auto-run off). Ask the user: (1) turn auto-run on with workflow_set_scheduler_status(jobId=" + saved.JobId + ", enabled=true, confirmed=true), and/or (2) test with workflow_run_scheduler_now(jobId=" + saved.JobId + ", confirmed=true)."
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("workflow_set_scheduler_status",
            "Turn backend schedule auto-run On (Active) or Off (Paused) for an existing job. " +
            "Paused jobs are skipped by the scheduler; Run Now still works. Preview → ask_user → confirmed=true.")]
        public async Task<string> SetSchedulerStatus(
            AgentToolContext context = null,
            [AgentParam("Schedule job id.", isRequired: true)] long? jobId = null,
            [AgentParam("true = Active (auto-run on); false = Paused.", isRequired: true)] bool? enabled = null,
            [AgentParam("true after ask_user.")] bool? confirmed = null,
            [AgentParam("true = preview only.")] bool? dryRun = null)
        {
            try
            {
                if (!jobId.HasValue || jobId.Value <= 0)
                    return ApiIntegrationConfigBL.Fail("jobId is required.");
                if (!enabled.HasValue)
                    return ApiIntegrationConfigBL.Fail("enabled is required (true=Active, false=Paused).");

                var identity = WorkflowScheduleJobBL.RequireCurrentIdentity();
                var job = await WorkflowScheduleJobBL.GetJobAsync(jobId.Value, identity).ConfigureAwait(false);
                if (!WorkflowConfigPlugin.TryResolveWorkflow(context, job.WorkflowTransactionId, out _, out _, out var err))
                    return ApiIntegrationConfigBL.Fail(err);

                var nextStatus = enabled.Value
                    ? WorkflowScheduleJobStatus.Active
                    : WorkflowScheduleJobStatus.Paused;
                var proposed = new
                {
                    jobId = job.JobId,
                    jobName = job.JobName,
                    workflowTransactionId = job.WorkflowTransactionId,
                    from = job.Status.ToString(),
                    to = nextStatus.ToString(),
                    autoRun = enabled.Value ? "On" : "Off"
                };

                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                    return ApiIntegrationConfigBL.Preview(proposed,
                        "Preview only. ask_user then confirmed=true to change auto-run.");

                var updated = await WorkflowScheduleJobBL.SetJobStatusAsync(
                    new WorkflowScheduleSetJobStatusRequestDto { JobId = job.JobId, Status = nextStatus },
                    identity).ConfigureAwait(false);

                return ApiIntegrationConfigBL.Ok(new
                {
                    updated = true,
                    job = SummarizeJob(updated),
                    nextStep = enabled.Value
                        ? "Auto-run is On. Optional: workflow_run_scheduler_now for an immediate test."
                        : "Auto-run is Off. Scheduler will skip this job; Run Now still works."
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        [AgentTool("workflow_run_scheduler_now",
            "Start ONE on-demand backend run for an existing schedule job (TriggerSource=RunNow). " +
            "Does not wait for completion; returns RunId. Use after workflow_setup_scheduler when the user wants a test run. " +
            "Pass jobId, or omit and pass/resolve workflowTransactionId to use the latest job for that Workflow. " +
            "Preview → ask_user → confirmed=true. Does not change Active/Paused.")]
        public async Task<string> RunSchedulerNow(
            AgentToolContext context = null,
            [AgentParam("Schedule job id. Prefer this when known.")] long? jobId = null,
            [AgentParam("Workflow TransactionId when jobId omitted; omit = open Workflow.")] int? workflowTransactionId = null,
            [AgentParam("true after ask_user.")] bool? confirmed = null,
            [AgentParam("true = preview only.")] bool? dryRun = null)
        {
            try
            {
                var identity = WorkflowScheduleJobBL.RequireCurrentIdentity();
                WorkflowScheduleJobDto job;
                if (jobId.HasValue && jobId.Value > 0)
                {
                    job = await WorkflowScheduleJobBL.GetJobAsync(jobId.Value, identity).ConfigureAwait(false);
                    if (!WorkflowConfigPlugin.TryResolveWorkflow(context, workflowTransactionId ?? job.WorkflowTransactionId, out var tid, out _, out var err)
                        || tid != job.WorkflowTransactionId)
                        return ApiIntegrationConfigBL.Fail(err ?? "Job does not belong to the resolved Workflow.");
                }
                else
                {
                    if (!WorkflowConfigPlugin.TryResolveWorkflow(context, workflowTransactionId, out var tid, out _, out var err))
                        return ApiIntegrationConfigBL.Fail(err);
                    var jobs = await WorkflowScheduleJobBL.ListJobsAsync(tid, identity).ConfigureAwait(false);
                    job = jobs.FirstOrDefault();
                    if (job == null)
                        return ApiIntegrationConfigBL.Fail(
                            "No schedule job for this Workflow. Call workflow_setup_scheduler first, then Run Now.");
                }

                var proposed = new
                {
                    action = "run_now",
                    jobId = job.JobId,
                    jobName = job.JobName,
                    workflowTransactionId = job.WorkflowTransactionId,
                    currentAutoRun = job.IsActive ? "On" : "Off",
                    note = "Starts one backend run immediately. Does not wait for finish. Does not change auto-run status."
                };

                if (ApiIntegrationConfigBL.NeedsConfirm(confirmed, dryRun))
                    return ApiIntegrationConfigBL.Preview(proposed,
                        "Preview only. ask_user to confirm the test run, then confirmed=true.");

                var accepted = await WorkflowScheduleAgentBridge.RunNowOrThrowAsync(job.JobId).ConfigureAwait(false);
                return ApiIntegrationConfigBL.Ok(new
                {
                    started = true,
                    runId = accepted.RunId,
                    jobId = accepted.JobId ?? job.JobId,
                    status = accepted.Status.ToString(),
                    correlationId = accepted.CorrelationId,
                    wasExistingRun = accepted.WasExistingRun,
                    nextStep = "Poll with workflow_get_scheduler(section=runs, jobId=" + job.JobId + ") or open the Schedule Monitor / workflow_open(view=monitor)."
                });
            }
            catch (Exception ex) { return ApiIntegrationConfigBL.Fail(ex.Message); }
        }

        // ── helpers ────────────────────────────────────────────────────────────

        static object SummarizeJob(WorkflowScheduleJobDto job) => new
        {
            jobId = job.JobId,
            workflowTransactionId = job.WorkflowTransactionId,
            jobName = job.JobName,
            status = job.Status.ToString(),
            autoRun = job.Status == WorkflowScheduleJobStatus.Active ? "On" : "Off",
            nextRunAtUtc = FormatUtc(job.NextRunAtUtc),
            lastRunAtUtc = FormatUtc(job.LastRunAtUtc),
            schedule = SummarizeSchedule(job.Schedule),
            executionIdentity = job.RequestedExecutionIdentity
        };

        static object SummarizeRun(WorkflowScheduleRunDto run) => new
        {
            runId = run.RunId,
            jobId = run.JobId,
            status = run.Status.ToString(),
            triggerSource = run.TriggerSource.ToString(),
            correlationId = run.CorrelationId,
            errorMessage = Trunc(run.ErrorMessage, 240),
            createdAtUtc = FormatUtc(run.CreatedAtUtc),
            startedAtUtc = FormatUtc(run.StartedAtUtc),
            completedAtUtc = FormatUtc(run.CompletedAtUtc)
        };

        static object SummarizeSchedule(WorkflowScheduleDefinition s)
        {
            if (s == null) return null;
            return new
            {
                scheduleType = s.ScheduleType.ToString().ToUpperInvariant(),
                startAtLocal = s.StartAtLocal.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture),
                endAtLocal = s.EndAtLocal?.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture),
                timeZoneId = s.TimeZoneId,
                repeatEvery = s.RepeatEvery,
                weekDays = s.WeekDays?.Select(d => d.ToString()).ToList(),
                monthDays = s.MonthDays,
                overlapPolicy = s.OverlapPolicy.ToString(),
                misfirePolicy = s.MisfirePolicy.ToString()
            };
        }

        static string FormatUtc(DateTimeOffset? value) =>
            value.HasValue
                ? value.Value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture)
                : null;

        static string FormatUtc(DateTimeOffset value) =>
            value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture);

        static string Trunc(string s, int max)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= max) return s;
            return s.Substring(0, max) + "…";
        }

        static bool TryParseSchedule(string scheduleJson, out WorkflowScheduleDefinition schedule, out string error)
        {
            schedule = null;
            error = null;
            try
            {
                var jo = JObject.Parse(scheduleJson);
                var typeRaw = (jo["scheduleType"] ?? jo["ScheduleType"])?.ToString();
                var startRaw = (jo["startAtLocal"] ?? jo["StartAtLocal"])?.ToString();
                var tz = (jo["timeZoneId"] ?? jo["TimeZoneId"])?.ToString();
                int? repeat = (jo["repeatEvery"] ?? jo["RepeatEvery"])?.Value<int?>();
                var week = (jo["weekDays"] ?? jo["WeekDays"])?.ToString();
                if (week == null && jo["weekDays"] is JArray wa)
                    week = string.Join(",", wa);
                var month = (jo["monthDays"] ?? jo["MonthDays"])?.ToString();
                if (month == null && jo["monthDays"] is JArray ma)
                    month = string.Join(",", ma);
                var endRaw = (jo["endAtLocal"] ?? jo["EndAtLocal"])?.ToString();
                return TryBuildSchedule(typeRaw, startRaw, tz, repeat, week, month, endRaw, out schedule, out error);
            }
            catch (Exception ex)
            {
                error = "Invalid scheduleJson: " + ex.Message;
                return false;
            }
        }

        static bool TryBuildSchedule(
            string scheduleType,
            string startAtLocal,
            string timeZoneId,
            int? repeatEvery,
            string weekDays,
            string monthDays,
            string endAtLocal,
            out WorkflowScheduleDefinition schedule,
            out string error)
        {
            schedule = null;
            error = null;
            if (!TryParseScheduleType(scheduleType, out var type))
            {
                error = "scheduleType must be ONCE, MINUTE, HOURLY, DAILY, WEEKLY or MONTHLY.";
                return false;
            }
            if (!TryParseLocalDateTime(startAtLocal, out var start))
            {
                error = "startAtLocal is required as yyyy-MM-ddTHH:mm (or yyyy-MM-dd HH:mm).";
                return false;
            }

            DateTime? end = null;
            if (!string.IsNullOrWhiteSpace(endAtLocal))
            {
                if (!TryParseLocalDateTime(endAtLocal, out var endVal))
                {
                    error = "endAtLocal must be yyyy-MM-ddTHH:mm when provided.";
                    return false;
                }
                end = endVal;
            }

            var tz = string.IsNullOrWhiteSpace(timeZoneId)
                ? TimeZoneInfo.Local.Id
                : timeZoneId.Trim();

            var weeks = ParseWeekDays(weekDays, out var weekErr);
            if (weekErr != null) { error = weekErr; return false; }
            var months = ParseMonthDays(monthDays, out var monthErr);
            if (monthErr != null) { error = monthErr; return false; }

            schedule = new WorkflowScheduleDefinition
            {
                ScheduleType = type,
                StartAtLocal = start,
                EndAtLocal = end,
                TimeZoneId = tz,
                RepeatEvery = repeatEvery is > 0 ? repeatEvery.Value : 1,
                WeekDays = weeks,
                MonthDays = months,
                OverlapPolicy = WorkflowOverlapPolicy.QueueOne,
                MisfirePolicy = WorkflowMisfirePolicy.RunOnce
            };
            return true;
        }

        static bool TryParseScheduleType(string raw, out WorkflowScheduleType type)
        {
            type = WorkflowScheduleType.Once;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            var s = raw.Trim().ToUpperInvariant();
            switch (s)
            {
                case "ONCE": case "0": type = WorkflowScheduleType.Once; return true;
                case "MINUTE": case "MINUTES": case "1": type = WorkflowScheduleType.Minute; return true;
                case "HOURLY": case "HOUR": case "2": type = WorkflowScheduleType.Hourly; return true;
                case "DAILY": case "DAY": case "3": type = WorkflowScheduleType.Daily; return true;
                case "WEEKLY": case "WEEK": case "4": type = WorkflowScheduleType.Weekly; return true;
                case "MONTHLY": case "MONTH": case "5": type = WorkflowScheduleType.Monthly; return true;
                default:
                    return Enum.TryParse(raw.Trim(), true, out type);
            }
        }

        static bool TryParseLocalDateTime(string raw, out DateTime value)
        {
            value = default;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            var s = raw.Trim().Replace(' ', 'T');
            string[] formats =
            {
                "yyyy-MM-ddTHH:mm",
                "yyyy-MM-ddTHH:mm:ss",
                "yyyy-MM-dd'T'HH:mm",
                "yyyy-MM-dd HH:mm",
                "yyyy-MM-dd"
            };
            if (DateTime.TryParseExact(s, formats, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out value))
            {
                value = DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
                return true;
            }
            if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out value))
            {
                value = DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
                return true;
            }
            return false;
        }

        static List<DayOfWeek> ParseWeekDays(string raw, out string error)
        {
            error = null;
            var list = new List<DayOfWeek>();
            if (string.IsNullOrWhiteSpace(raw)) return list;
            foreach (var part in raw.Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var p = part.Trim();
                if (int.TryParse(p, out var n) && n is >= 0 and <= 6)
                {
                    list.Add((DayOfWeek)n);
                    continue;
                }
                if (Enum.TryParse(p, true, out DayOfWeek dow))
                {
                    list.Add(dow);
                    continue;
                }
                // Common abbreviations
                switch (p.ToUpperInvariant())
                {
                    case "SUN": list.Add(DayOfWeek.Sunday); break;
                    case "MON": list.Add(DayOfWeek.Monday); break;
                    case "TUE": case "TUES": list.Add(DayOfWeek.Tuesday); break;
                    case "WED": list.Add(DayOfWeek.Wednesday); break;
                    case "THU": case "THUR": case "THURS": list.Add(DayOfWeek.Thursday); break;
                    case "FRI": list.Add(DayOfWeek.Friday); break;
                    case "SAT": list.Add(DayOfWeek.Saturday); break;
                    default:
                        error = $"Unknown weekday '{p}'. Use 0-6 or Sun..Sat.";
                        return list;
                }
            }
            return list.Distinct().ToList();
        }

        static List<int> ParseMonthDays(string raw, out string error)
        {
            error = null;
            var list = new List<int>();
            if (string.IsNullOrWhiteSpace(raw)) return list;
            foreach (var part in raw.Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!int.TryParse(part.Trim(), out var d) || d < 1 || d > 31)
                {
                    error = $"Invalid month day '{part}'. Use 1-31.";
                    return list;
                }
                list.Add(d);
            }
            return list.Distinct().OrderBy(x => x).ToList();
        }
    }
}
