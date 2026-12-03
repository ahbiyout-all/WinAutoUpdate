using WinAutoUpdate.PowerController.Core.Models;

namespace WinAutoUpdate.PowerController.Core.Scheduling;

/// <summary>유휴 시간 공급자. 테스트에서는 대체 구현을 주입합니다.</summary>
public interface IIdleTimeProvider
{
    TimeSpan GetIdleTime();
}

/// <summary>
/// 파이썬 check_advanced_schedules의 판정 로직을 옮긴 순수 계층입니다.
/// 요일은 저장 포맷과 동일하게 일요일=0 ... 토요일=6을 사용합니다(C# DayOfWeek와 동일).
/// </summary>
public static class ScheduleEngine
{
    public static bool Matches(ScheduleRule rule, DateTime now, TimeSpan idleTime)
    {
        if (!rule.IsActive) return false;

        // interval은 Time을 보지 않는다. 원본은 diff_seconds//60 분 단위로 위상을 계산하므로
        // 10:00:30처럼 해당 분 안의 어느 초에도 발화할 수 있다.
        if (rule.Type.Equals("interval", StringComparison.OrdinalIgnoreCase))
        {
            if (!DateTime.TryParse(rule.CreatedAt, out var created)) return false;
            var interval = Math.Max(1, rule.IntervalMinutes > 0
                ? rule.IntervalMinutes
                : (rule.IntervalMin > 0 ? rule.IntervalMin : 30));
            var minutes = Math.Floor((now - created).TotalMinutes);
            return minutes > 0 && (long)minutes % interval == 0;
        }

        if (!TryParseTime(rule.Time, out var hour, out var minute)) return false;
        if (now.Hour != hour || now.Minute != minute) return false;

        switch (rule.Type)
        {
            case "once":
                return true; // 호출자가 is_active=false로 전환하고 저장합니다.
            case "daily":
                return true;
            case "weekly":
                return rule.Days.Contains((int)now.DayOfWeek);
            default:
                return false;
        }
    }

    public static bool PassesIdleGate(ScheduleRule rule, TimeSpan idleTime)
        => !rule.IdleOnly || idleTime.TotalSeconds >= Math.Max(1, rule.IdleMinutes) * 60;

    public static DateTime? GetSoonestTrigger(IEnumerable<ScheduleRule> rules, DateTime now)
    {
        DateTime? best = null;
        foreach (var rule in rules.Where(r => r.IsActive))
        {
            DateTime candidate;
            if (rule.Type.Equals("interval", StringComparison.OrdinalIgnoreCase))
            {
                if (!DateTime.TryParse(rule.CreatedAt, out var created)) continue;
                var interval = Math.Max(1, rule.IntervalMinutes > 0
                    ? rule.IntervalMinutes
                    : (rule.IntervalMin > 0 ? rule.IntervalMin : 30));
                var elapsed = Math.Floor((now - created).TotalMinutes);
                candidate = created.AddMinutes((elapsed / interval + 1) * interval);
            }
            else
            {
                if (!TryParseTime(rule.Time, out var hour, out var minute)) continue;
                candidate = new DateTime(now.Year, now.Month, now.Day, hour, minute, 0);
                if (rule.Type == "weekly")
                {
                    for (var offset = 0; offset <= 7; offset++)
                    {
                        var day = now.Date.AddDays(offset);
                        if (!rule.Days.Contains((int)day.DayOfWeek)) continue;
                        candidate = new DateTime(day.Year, day.Month, day.Day, hour, minute, 0);
                        if (candidate > now) break;
                    }
                }
                else if (candidate <= now)
                {
                    candidate = candidate.AddDays(1);
                }
            }

            if (candidate > now && (best is null || candidate < best)) best = candidate;
        }
        return best;
    }

    private static bool TryParseTime(string value, out int hour, out int minute)
    {
        hour = minute = 0;
        var parts = (value ?? "").Split(':');
        return parts.Length == 2
            && int.TryParse(parts[0], out hour) && hour is >= 0 and <= 23
            && int.TryParse(parts[1], out minute) && minute is >= 0 and <= 59;
    }
}
