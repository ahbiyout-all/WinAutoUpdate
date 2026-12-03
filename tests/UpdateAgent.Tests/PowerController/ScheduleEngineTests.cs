using WinAutoUpdate.PowerController.Core.Models;
using WinAutoUpdate.PowerController.Core.Scheduling;

namespace UpdateAgent.Tests.PowerController;

public class ScheduleEngineTests
{
    [Fact]
    public void DailyAndWeekly_MatchStoredDayNumbers()
    {
        var now = new DateTime(2026, 11, 29, 18, 30, 0); // 일요일
        var idle = TimeSpan.Zero;

        var daily = new ScheduleRule { Type = "daily", Time = "18:30" };
        Assert.True(ScheduleEngine.Matches(daily, now, idle));

        var weekly = new ScheduleRule { Type = "weekly", Time = "18:30", Days = [0, 3] };
        Assert.True(ScheduleEngine.Matches(weekly, now, idle));

        var weekdayOnly = new ScheduleRule { Type = "weekly", Time = "18:30", Days = [1, 2, 3, 4, 5] };
        Assert.False(ScheduleEngine.Matches(weekdayOnly, now, idle));

        var inactive = new ScheduleRule { Type = "daily", Time = "18:30", IsActive = false };
        Assert.False(ScheduleEngine.Matches(inactive, now, idle));
    }

    [Fact]
    public void OnceAndInterval_UseCreatedAt()
    {
        var now = new DateTime(2026, 11, 29, 9, 0, 0);
        var created = "2026-11-29T08:00:00";

        Assert.True(ScheduleEngine.Matches(
            new ScheduleRule { Type = "once", Time = "09:00", CreatedAt = created }, now, TimeSpan.Zero));

        Assert.True(ScheduleEngine.Matches(
            new ScheduleRule { Type = "interval", Time = "09:00", CreatedAt = created, IntervalMinutes = 60 },
            now, TimeSpan.Zero));

        Assert.False(ScheduleEngine.Matches(
            new ScheduleRule { Type = "interval", Time = "09:00", CreatedAt = created, IntervalMinutes = 45 },
            now, TimeSpan.Zero));
    }

    [Fact]
    public void Interval_IgnoresTimeAndUsesFloorMinutesLikePython()
    {
        var rule = new ScheduleRule
        {
            Type = "interval", Time = "09:00",
            CreatedAt = "2026-11-29T08:00:00", IntervalMinutes = 60
        };

        // 원본은 diff_seconds//60으로 판정하므로 해당 분 안의 초는 모두 발화한다.
        Assert.True(ScheduleEngine.Matches(rule, new DateTime(2026, 11, 29, 10, 0, 30), TimeSpan.Zero));
        Assert.False(ScheduleEngine.Matches(rule, new DateTime(2026, 11, 29, 10, 1, 0), TimeSpan.Zero));

        var emptyTime = new ScheduleRule
        {
            Type = "interval", Time = "",
            CreatedAt = "2026-11-29T08:00:00", IntervalMinutes = 60
        };
        Assert.True(ScheduleEngine.Matches(emptyTime, new DateTime(2026, 11, 29, 10, 0, 0), TimeSpan.Zero));
        Assert.Equal(new DateTime(2026, 11, 29, 11, 0, 0),
            ScheduleEngine.GetSoonestTrigger([emptyTime], new DateTime(2026, 11, 29, 10, 0, 30)));
    }

    [Fact]
    public void IdleGate_UsesMinutesWithMinimumOneMinute()
    {
        var rule = new ScheduleRule { IdleOnly = true, IdleMinutes = 15 };

        Assert.False(ScheduleEngine.PassesIdleGate(rule, TimeSpan.FromMinutes(14)));
        Assert.True(ScheduleEngine.PassesIdleGate(rule, TimeSpan.FromMinutes(15)));

        var zero = new ScheduleRule { IdleOnly = true, IdleMinutes = 0 };
        Assert.False(ScheduleEngine.PassesIdleGate(zero, TimeSpan.FromSeconds(30)));
        Assert.True(ScheduleEngine.PassesIdleGate(zero, TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void SoonestTrigger_SkipsPastTimes()
    {
        var rules = new[]
        {
            new ScheduleRule { Type = "daily", Time = "01:00" },
            new ScheduleRule { Type = "daily", Time = "23:30" }
        };
        var now = new DateTime(2026, 11, 29, 12, 0, 0);

        var soonest = ScheduleEngine.GetSoonestTrigger(rules, now);

        Assert.Equal(new DateTime(2026, 11, 29, 23, 30, 0), soonest);
    }
}
