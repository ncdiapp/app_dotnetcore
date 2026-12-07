using System;
using System.Collections.Generic;
using System.Linq;
using APP.Components.Dto.WorkflowScheduler;

namespace App.BL.WorkflowScheduler;

/// <summary>
/// Validates and calculates logical Workflow schedule occurrences.
/// The scheduler stores local wall-clock intent plus a time-zone ID and converts
/// each occurrence to UTC only after the local occurrence has been selected.
/// </summary>
public static class WorkflowScheduleCalculator
{
    public static WorkflowSchedulePreviewDto Preview(
        WorkflowScheduleDefinition schedule,
        DateTimeOffset fromUtc,
        int count = 5)
    {
        var result = new WorkflowSchedulePreviewDto();
        result.Errors.AddRange(Validate(schedule));
        if (result.Errors.Count > 0)
            return result;

        var zone = TimeZoneInfo.FindSystemTimeZoneById(schedule.TimeZoneId);
        result.NormalizedTimeZoneId = zone.Id;
        result.NextRunAtUtc.AddRange(GetNextOccurrences(schedule, fromUtc, count));
        result.IsValid = true;
        return result;
    }

    public static IReadOnlyList<string> Validate(WorkflowScheduleDefinition? schedule)
    {
        var errors = new List<string>();
        if (schedule == null)
        {
            errors.Add("Schedule is required.");
            return errors;
        }

        if (string.IsNullOrWhiteSpace(schedule.TimeZoneId))
        {
            errors.Add("TimeZoneId is required.");
        }
        else
        {
            try { _ = TimeZoneInfo.FindSystemTimeZoneById(schedule.TimeZoneId); }
            catch (TimeZoneNotFoundException) { errors.Add($"Unknown time zone: {schedule.TimeZoneId}."); }
            catch (InvalidTimeZoneException) { errors.Add($"Invalid time zone: {schedule.TimeZoneId}."); }
        }

        if (schedule.StartAtLocal == default)
            errors.Add("StartAtLocal is required.");

        if (schedule.EndAtLocal.HasValue && schedule.EndAtLocal.Value <= schedule.StartAtLocal)
            errors.Add("EndAtLocal must be later than StartAtLocal.");

        if (schedule.ScheduleType != WorkflowScheduleType.Once && schedule.RepeatEvery <= 0)
            errors.Add("RepeatEvery must be greater than zero.");

        if (schedule.ScheduleType == WorkflowScheduleType.Weekly && schedule.WeekDays.Count == 0)
            errors.Add("At least one weekday is required for a weekly schedule.");

        if (schedule.ScheduleType == WorkflowScheduleType.Monthly)
        {
            if (schedule.MonthDays.Count == 0)
                errors.Add("At least one month day is required for a monthly schedule.");
            else if (schedule.MonthDays.Any(day => day < 1 || day > 31))
                errors.Add("MonthDays must contain values from 1 through 31.");
        }

        if (schedule.OverlapPolicy == WorkflowOverlapPolicy.Reject)
            errors.Add("Reject overlap policy is not supported by the first scheduler worker implementation.");

        return errors;
    }

    public static IReadOnlyList<DateTimeOffset> GetNextOccurrences(
        WorkflowScheduleDefinition schedule,
        DateTimeOffset fromUtc,
        int count = 5)
    {
        if (count <= 0) return Array.Empty<DateTimeOffset>();
        var validation = Validate(schedule);
        if (validation.Count > 0) throw new ArgumentException(string.Join(" ", validation));

        var zone = TimeZoneInfo.FindSystemTimeZoneById(schedule.TimeZoneId);
        var fromLocal = TimeZoneInfo.ConvertTime(fromUtc, zone).DateTime;
        var results = new List<DateTimeOffset>(count);

        switch (schedule.ScheduleType)
        {
            case WorkflowScheduleType.Once:
                AddCandidate(schedule, zone, schedule.StartAtLocal, fromUtc, results, count);
                break;

            case WorkflowScheduleType.Minute:
            case WorkflowScheduleType.Hourly:
            case WorkflowScheduleType.Daily:
                AddFixedIntervalCandidates(schedule, zone, fromLocal, fromUtc, results, count);
                break;

            case WorkflowScheduleType.Weekly:
            case WorkflowScheduleType.Monthly:
                AddCalendarCandidates(schedule, zone, fromLocal, fromUtc, results, count);
                break;
        }

        return results.OrderBy(value => value).Take(count).ToList();
    }

    private static void AddFixedIntervalCandidates(
        WorkflowScheduleDefinition schedule,
        TimeZoneInfo zone,
        DateTime fromLocal,
        DateTimeOffset fromUtc,
        List<DateTimeOffset> results,
        int count)
    {
        var interval = schedule.ScheduleType switch
        {
            WorkflowScheduleType.Minute => TimeSpan.FromMinutes(schedule.RepeatEvery),
            WorkflowScheduleType.Hourly => TimeSpan.FromHours(schedule.RepeatEvery),
            _ => TimeSpan.FromDays(schedule.RepeatEvery)
        };

        var candidate = schedule.StartAtLocal;
        if (candidate < fromLocal)
        {
            var elapsed = fromLocal - candidate;
            var steps = (long)Math.Max(0, Math.Floor(elapsed.Ticks / (double)interval.Ticks));
            candidate = candidate.AddTicks(interval.Ticks * steps);
            while (candidate < fromLocal) candidate = candidate.Add(interval);
        }

        for (var i = 0; i < count * 3 && results.Count < count; i++)
        {
            if (schedule.EndAtLocal.HasValue && candidate > schedule.EndAtLocal.Value) break;
            AddCandidate(schedule, zone, candidate, fromUtc, results, count);
            candidate = candidate.Add(interval);
        }
    }

    private static void AddCalendarCandidates(
        WorkflowScheduleDefinition schedule,
        TimeZoneInfo zone,
        DateTime fromLocal,
        DateTimeOffset fromUtc,
        List<DateTimeOffset> results,
        int count)
    {
        var day = schedule.StartAtLocal.Date;
        var maxDays = schedule.ScheduleType == WorkflowScheduleType.Weekly ? 366 * schedule.RepeatEvery : 366 * 5;

        for (var offset = 0; offset <= maxDays && results.Count < count; offset++)
        {
            var date = day.AddDays(offset);
            if (schedule.EndAtLocal.HasValue && date > schedule.EndAtLocal.Value.Date) break;

            if (schedule.ScheduleType == WorkflowScheduleType.Weekly)
            {
                var weeks = (date.Date - schedule.StartAtLocal.Date).Days / 7;
                if (weeks % schedule.RepeatEvery != 0 || !schedule.WeekDays.Contains(date.DayOfWeek)) continue;
            }
            else
            {
                var months = (date.Year - schedule.StartAtLocal.Year) * 12 + date.Month - schedule.StartAtLocal.Month;
                if (months < 0 || months % schedule.RepeatEvery != 0 || !schedule.MonthDays.Contains(date.Day)) continue;
            }

            AddCandidate(schedule, zone, date.Date + schedule.StartAtLocal.TimeOfDay, fromUtc, results, count);
        }
    }

    private static void AddCandidate(
        WorkflowScheduleDefinition schedule,
        TimeZoneInfo zone,
        DateTime candidateLocal,
        DateTimeOffset fromUtc,
        List<DateTimeOffset> results,
        int count)
    {
        if (results.Count >= count) return;
        if (candidateLocal < schedule.StartAtLocal) return;
        if (schedule.EndAtLocal.HasValue && candidateLocal > schedule.EndAtLocal.Value) return;
        candidateLocal = DateTime.SpecifyKind(candidateLocal, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(candidateLocal)) return;

        var candidateUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(candidateLocal, zone));
        if (candidateUtc <= fromUtc) return;
        if (!results.Contains(candidateUtc)) results.Add(candidateUtc);
    }
}
