using Skua.Core.Models;
using Skua.Manager.Avalonia.Services.Scheduler;
using System;
using Xunit;

namespace Skua.Tests;

public sealed class ScheduleTriggerCalculatorTests
{
    [Fact]
    public void IntervalTriggerAddsAtLeastOneMinute()
    {
        var now = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Local);
        var trigger = new ScheduleTriggerConfig
        {
            TriggerType = ScheduleTriggerType.Interval,
            IntervalMinutes = 0
        };

        DateTime next = ScheduleTriggerCalculator.CalculateNextRun(trigger, now);
        Assert.Equal(now.AddMinutes(1), next);
    }

    [Fact]
    public void DailyTriggerWrapsToNextDayWhenTimePassed()
    {
        var now = new DateTime(2026, 12, 1, 14, 30, 0, DateTimeKind.Local);
        var trigger = new ScheduleTriggerConfig
        {
            TriggerType = ScheduleTriggerType.Daily,
            TimeOfDay = new TimeSpan(9, 0, 0)
        };

        DateTime next = ScheduleTriggerCalculator.CalculateNextRun(trigger, now);
        Assert.Equal(new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Local), next);
    }

    [Fact]
    public void WeeklyTriggerFindsNextMatchingDay()
    {
        // 2026-12-01 is Tuesday
        var now = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Local);
        var trigger = new ScheduleTriggerConfig
        {
            TriggerType = ScheduleTriggerType.Weekly,
            TimeOfDay = new TimeSpan(8, 0, 0),
            DaysOfWeek = [DayOfWeek.Thursday]
        };

        DateTime next = ScheduleTriggerCalculator.CalculateNextRun(trigger, now);
        Assert.Equal(new DateTime(2026, 12, 3, 8, 0, 0, DateTimeKind.Local), next);
    }
}
