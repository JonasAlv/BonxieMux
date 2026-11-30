using Skua.Core.Models;
using System;
using System.Collections.Generic;

namespace Skua.Manager.Avalonia.Services.Scheduler;

/// <summary>
/// Pure, deterministic trigger time calculator for scheduled jobs (Once, Interval,
/// Daily, Weekly, DailyResetSync, WeeklyResetSync).
/// </summary>
public static class ScheduleTriggerCalculator
{
    public static DateTime CalculateNextRun(ScheduleTriggerConfig trigger, DateTime fromLocal)
    {
        switch (trigger.TriggerType)
        {
            case ScheduleTriggerType.Once:
                return trigger.SpecificDateTime?.LocalDateTime ?? fromLocal;

            case ScheduleTriggerType.Interval:
                int interval = Math.Max(1, trigger.IntervalMinutes);
                return fromLocal.AddMinutes(interval);

            case ScheduleTriggerType.Daily:
                DateTime todayRun = fromLocal.Date.Add(trigger.TimeOfDay);
                return todayRun > fromLocal ? todayRun : todayRun.AddDays(1);

            case ScheduleTriggerType.Weekly:
                List<DayOfWeek> days = trigger.DaysOfWeek.Count > 0
                    ? trigger.DaysOfWeek
                    : new List<DayOfWeek> { fromLocal.DayOfWeek };
                for (int i = 0; i <= 7; i++)
                {
                    DateTime cand = fromLocal.Date.AddDays(i).Add(trigger.TimeOfDay);
                    if (cand > fromLocal && days.Contains(cand.DayOfWeek))
                        return cand;
                }
                return fromLocal.Date.AddDays(1).Add(trigger.TimeOfDay);

            case ScheduleTriggerType.DailyResetSync:
            {
                TimeZoneInfo estZone = GetAqwTimeZone();
                DateTime nowEst = TimeZoneInfo.ConvertTime(fromLocal, estZone);
                DateTime resetEstToday = nowEst.Date.AddMinutes(trigger.ServerResetOffsetMinutes);
                DateTime nextResetEst = resetEstToday > nowEst ? resetEstToday : resetEstToday.AddDays(1);
                return TimeZoneInfo.ConvertTime(nextResetEst, estZone, TimeZoneInfo.Local);
            }

            case ScheduleTriggerType.WeeklyResetSync:
            {
                TimeZoneInfo estZone = GetAqwTimeZone();
                DateTime nowEst = TimeZoneInfo.ConvertTime(fromLocal, estZone);
                int daysUntilFriday = ((int)DayOfWeek.Friday - (int)nowEst.DayOfWeek + 7) % 7;
                DateTime resetEstFriday = nowEst.Date.AddDays(daysUntilFriday).AddMinutes(trigger.ServerResetOffsetMinutes);
                if (resetEstFriday <= nowEst)
                    resetEstFriday = resetEstFriday.AddDays(7);
                return TimeZoneInfo.ConvertTime(resetEstFriday, estZone, TimeZoneInfo.Local);
            }

            default:
                return fromLocal.AddHours(1);
        }
    }

    public static TimeZoneInfo GetAqwTimeZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        }
        catch
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
            }
            catch
            {
                return TimeZoneInfo.CreateCustomTimeZone("EST", TimeSpan.FromHours(-5), "EST", "EST");
            }
        }
    }
}
