using System.Text.Json.Serialization;
using UpdateAgent.Guards;

namespace UpdateAgent.Shared.Models;

/// <summary>
/// 예약 전원 규칙. PowerController C# 포트의 와이어 필드명(snake_case)을 그대로 사용하지만,
/// WinAutoUpdate 체크인 명령 페이로드로 전달되는 DTO는 여기에 정의한다.
/// </summary>
public sealed class PowerScheduleRule
{
    [JsonPropertyName("id")] public string Id { get; set; } = Guid.NewGuid().ToString("N");
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "daily";
    [JsonPropertyName("mode")] public string Mode { get; set; } = "shutdown";
    [JsonPropertyName("time")] public string Time { get; set; } = "18:30";
    [JsonPropertyName("days")] public List<int> Days { get; set; } = [0, 1, 2, 3, 4, 5, 6];
    [JsonPropertyName("interval_min")] public int IntervalMin { get; set; }
    [JsonPropertyName("interval_minutes")] public int IntervalMinutes { get; set; } = 30;
    [JsonPropertyName("force_close")] public bool ForceClose { get; set; } = true;
    [JsonPropertyName("warning_beep")] public bool WarningBeep { get; set; } = true;
    [JsonPropertyName("grace_period_sec")] public int GracePeriodSec { get; set; } = 10;
    [JsonPropertyName("warning_message")] public string WarningMessage { get; set; } = "";
    [JsonPropertyName("allow_delay")] public bool AllowDelay { get; set; } = true;
    [JsonPropertyName("idle_only")] public bool IdleOnly { get; set; }
    [JsonPropertyName("idle_minutes")] public int IdleMinutes { get; set; } = 15;
    [JsonPropertyName("clean_temp")] public bool CleanTemp { get; set; }
    [JsonPropertyName("pre_command")] public string PreCommand { get; set; } = "";
    [JsonPropertyName("is_active")] public bool IsActive { get; set; } = true;
    [JsonPropertyName("created_at")] public string CreatedAt { get; set; } = "";
    [JsonPropertyName("last_executed")] public string LastExecuted { get; set; } = "";
}

/// <summary>applyPowerSchedule 명령의 페이로드. 결과/ack는 기존 체크인 경로를 그대로 사용한다.</summary>
public sealed class PowerSchedulePayload
{
    public string PolicyId { get; set; } = "";
    public bool Overwrite { get; set; }
    public List<PowerScheduleRule> Rules { get; set; } = [];
}

/// <summary>
/// WinAutoUpdate 서비스(세션 0)에서 안전하게 실행할 수 있는 동작만 통과시키는 선별 규칙.
/// lock/logout/screen-off/alarm은 사용자 세션 UI가 필요하므로 통합 경로에서 제외한다.
/// </summary>
public static class PowerScheduleRules
{
    public const int MaxRules = 200;

    public static readonly string[] AllowedModes = ["shutdown", "reboot"];
    public static readonly string[] AllowedTypes = ["daily", "weekly", "once", "interval"];

    public static bool IsAllowedMode(string? mode) =>
        mode is not null && AllowedModes.Contains(mode, StringComparer.OrdinalIgnoreCase);

    /// <summary>원격 규칙을 정규화하고 허용 목록/시간/요일/개수를 검사한다. 실패 시 빈 목록과 사유를 반환한다.</summary>
    public static List<PowerScheduleRule> Validate(IEnumerable<PowerScheduleRule>? source, out string error)
    {
        var result = new List<PowerScheduleRule>();
        error = "";
        if (source is null)
        {
            error = "예약 규칙이 없습니다.";
            return result;
        }

        foreach (var item in source)
        {
            if (item is null) continue;
            if (result.Count >= MaxRules)
            {
                error = $"예약 규칙은 최대 {MaxRules}개까지 등록할 수 있습니다.";
                return [];
            }

            var rule = new PowerScheduleRule
            {
                Id = string.IsNullOrWhiteSpace(item.Id) ? Guid.NewGuid().ToString("N") : item.Id.Trim(),
                Label = (item.Label ?? "").Trim(),
                Type = (item.Type ?? "").Trim().ToLowerInvariant(),
                Mode = (item.Mode ?? "").Trim().ToLowerInvariant(),
                Time = (item.Time ?? "").Trim(),
                Days = (item.Days ?? []).Where(day => day is >= 0 and <= 6).Distinct().Order().ToList(),
                IntervalMin = item.IntervalMin,
                IntervalMinutes = Math.Clamp(item.IntervalMinutes, 1, 1440),
                ForceClose = item.ForceClose,
                WarningBeep = item.WarningBeep,
                GracePeriodSec = Math.Clamp(item.GracePeriodSec, 0, 3600),
                WarningMessage = item.WarningMessage ?? "",
                AllowDelay = item.AllowDelay,
                IdleOnly = item.IdleOnly,
                IdleMinutes = Math.Clamp(item.IdleMinutes, 0, 1440),
                CleanTemp = item.CleanTemp,
                PreCommand = "", // 세션 0에서 임의 명령을 실행하지 않는다. 필드만 와이어 호환용으로 유지.
                IsActive = item.IsActive,
                CreatedAt = string.IsNullOrWhiteSpace(item.CreatedAt) ? UtcClock.FormatNow() : item.CreatedAt.Trim(),
                LastExecuted = item.LastExecuted ?? "",
            };

            if (!AllowedTypes.Contains(rule.Type, StringComparer.Ordinal))
            {
                error = $"지원하지 않는 예약 형식입니다: {rule.Type}";
                return [];
            }
            if (!IsAllowedMode(rule.Mode))
            {
                error = $"지원하지 않는 전원 동작입니다: {rule.Mode} (허용: {string.Join(", ", AllowedModes)})";
                return [];
            }
            if (!IsValidTime(rule.Time))
            {
                error = $"잘못된 예약 시각입니다: {rule.Time}";
                return [];
            }
            if (rule.Days.Count == 0) rule.Days = [0, 1, 2, 3, 4, 5, 6];
            result.Add(rule);
        }

        if (result.Count == 0) error = "유효한 예약 규칙이 없습니다.";
        return result;
    }

    private static bool IsValidTime(string value)
    {
        var parts = value.Split(':');
        return parts.Length == 2
            && int.TryParse(parts[0], out var hour) && hour is >= 0 and <= 23
            && int.TryParse(parts[1], out var minute) && minute is >= 0 and <= 59;
    }
}
