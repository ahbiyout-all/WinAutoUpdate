using WinAutoUpdate.PowerController.Core.Models;

namespace WinAutoUpdate.PowerController.Core.Data;

/// <summary>교실 4종 프리셋 번들. 첫 규칙은 overwrite, 나머지는 append로 배포합니다.</summary>
public static class LabProfiles
{
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<ScheduleRule>> Profiles =
        new Dictionary<string, IReadOnlyList<ScheduleRule>>
        {
            ["profile_standard_day"] =
            [
                Rule("08:50", "alarm", "등교 알람", [1, 2, 3, 4, 5], grace: 5, allowDelay: false),
                Rule("12:30", "reboot", "점심 재부팅", [1, 2, 3, 4, 5], grace: 15, cleanTemp: true),
                Rule("17:30", "shutdown", "하교 종료", [1, 2, 3, 4, 5], grace: 30, cleanTemp: true)
            ],
            ["profile_afterschool_eco"] =
            [
                Rule("18:00", "sleep", "방과후 절전", [1, 2, 3, 4, 5], grace: 10, idleOnly: true, idleMinutes: 20),
                Rule("21:30", "shutdown", "야간 종료", [0, 1, 2, 3, 4, 5, 6], grace: 30, cleanTemp: true)
            ],
            ["profile_exam_focus"] =
            [
                Rule("11:45", "alarm", "시험 알람", [1, 2, 3, 4, 5], grace: 5, allowDelay: false),
                Rule("11:50", "lock", "시험 화면잠금", [1, 2, 3, 4, 5], grace: 5, allowDelay: false)
            ],
            ["profile_weekend_maint"] =
            [
                Rule("04:00", "reboot", "일요일 재부팅", [0], grace: 15, cleanTemp: true),
                Rule("04:30", "shutdown", "일요일 종료", [0], grace: 15)
            ]
        };

    public static IReadOnlyList<ScheduleRule>? Get(string name)
        => Profiles.TryGetValue(name, out var rules) ? rules : null;

    private static ScheduleRule Rule(
        string time, string mode, string label, int[] days,
        int grace = 10, bool cleanTemp = false, bool allowDelay = true,
        bool idleOnly = false, int idleMinutes = 15) => new()
    {
        Label = label,
        Type = "weekly",
        Mode = mode,
        Time = time,
        Days = [.. days],
        GracePeriodSec = grace,
        CleanTemp = cleanTemp,
        AllowDelay = allowDelay,
        IdleOnly = idleOnly,
        IdleMinutes = idleMinutes
    };
}
