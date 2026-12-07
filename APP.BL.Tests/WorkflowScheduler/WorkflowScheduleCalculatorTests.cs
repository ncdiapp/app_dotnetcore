using System;
using System.Linq;
using APP.Components.Dto.WorkflowScheduler;
using App.BL.WorkflowScheduler;

namespace APP.BL.Tests.WorkflowScheduler;

public sealed class WorkflowScheduleCalculatorTests
{
    [Fact]
    public void WeeklyScheduleRequiresAtLeastOneDay()
    {
        var schedule = new WorkflowScheduleDefinition
        {
            ScheduleType = WorkflowScheduleType.Weekly,
            StartAtLocal = new DateTime(2026, 12, 7, 9, 0, 0),
            TimeZoneId = TimeZoneInfo.Utc.Id
        };

        var errors = WorkflowScheduleCalculator.Validate(schedule);

        Assert.Contains(errors, error => error.Contains("weekday", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DailyScheduleReturnsFutureOccurrencesInUtc()
    {
        var schedule = new WorkflowScheduleDefinition
        {
            ScheduleType = WorkflowScheduleType.Daily,
            StartAtLocal = new DateTime(2026, 12, 4, 9, 0, 0),
            RepeatEvery = 1,
            TimeZoneId = TimeZoneInfo.Utc.Id
        };

        var results = WorkflowScheduleCalculator.GetNextOccurrences(
            schedule,
            new DateTimeOffset(2026, 12, 4, 8, 0, 0, TimeSpan.Zero),
            3);

        Assert.Equal(3, results.Count);
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero), results[0]);
        Assert.Equal(new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero), results[2]);
    }

    [Fact]
    public void WeeklyScheduleFiltersSelectedWeekdays()
    {
        var schedule = new WorkflowScheduleDefinition
        {
            ScheduleType = WorkflowScheduleType.Weekly,
            StartAtLocal = new DateTime(2026, 12, 1, 10, 30, 0),
            RepeatEvery = 1,
            WeekDays = { DayOfWeek.Monday, DayOfWeek.Wednesday },
            TimeZoneId = TimeZoneInfo.Utc.Id
        };

        var results = WorkflowScheduleCalculator.GetNextOccurrences(
            schedule,
            new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
            2);

        Assert.Equal(2, results.Count);
        Assert.All(results, result => Assert.Contains(result.DayOfWeek, new[] { DayOfWeek.Monday, DayOfWeek.Wednesday }));
        Assert.Equal(DayOfWeek.Wednesday, results[0].DayOfWeek);
        Assert.Equal(DayOfWeek.Monday, results[1].DayOfWeek);
    }

    [Fact]
    public void OnceScheduleDoesNotReturnAnAlreadyElapsedOccurrence()
    {
        var schedule = new WorkflowScheduleDefinition
        {
            ScheduleType = WorkflowScheduleType.Once,
            StartAtLocal = new DateTime(2026, 12, 4, 9, 0, 0),
            TimeZoneId = TimeZoneInfo.Utc.Id
        };

        var results = WorkflowScheduleCalculator.GetNextOccurrences(
            schedule,
            new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero),
            1);

        Assert.Empty(results);
    }
}
