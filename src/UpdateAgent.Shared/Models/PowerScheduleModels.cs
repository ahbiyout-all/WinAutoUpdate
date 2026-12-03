using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using UpdateAgent.Guards;

namespace UpdateAgent.Shared.Models;

/// <summary>
/// 예약 전원 규칙. PowerController C# 포트의 와이어 필드명(snake_case)을 그대로 사용하지만,
/// WinAutoUpdate 체크인 명령 페이로드로 전달되는 DTO는 여기에 정의한다.
/// </summary>
public sealed class PowerScheduleRule
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "daily";
    [JsonPropertyName("mode")] public string Mode { get; set; } = "shutdown";
    [JsonPropertyName("time")] public string Time { get; set; } = "18:30";
    [JsonPropertyName("days")] public List<int> Days { get; set; } = [0, 1, 2, 3, 4, 5, 6];
    [JsonPropertyName("interval_min")] public int IntervalMin { get; set; }
    // 0은 "미지정"을 뜻한다. 이때 interval_min으로 폴백하고, 둘 다 없으면 30분을 사용한다.
    [JsonPropertyName("interval_minutes")] public int IntervalMinutes { get; set; }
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
    /// <summary>마지막으로 실행을 확정한 슬롯. 재시작 후 같은 분/구간 중복 실행을 막는다.</summary>
    [JsonPropertyName("fired_slot")] public string FiredSlot { get; set; } = "";

    /// <summary>
    /// 정규화 시 created_at이 없어 자동 생성된 경우 표시한다. 같은 규칙 재전송에서
    /// 새 위상이 생겨 이미 발화한 슬롯이 초기화되는 것을 막기 위해 사용한다.
    /// </summary>
    [JsonIgnore] public bool CreatedAtWasGenerated { get; set; }
}

/// <summary>applyPowerSchedule 명령의 페이로드. 결과/ack는 기존 체크인 경로를 그대로 사용한다.</summary>
public sealed class PowerSchedulePayload
{
    // 서버는 항상 이 값을 명시해 보낸다. 필드가 없는 구버전 페이로드는
    // 기존 규칙을 지우지 않는 병합(false)으로 해석한다.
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
    public const int DefaultIntervalMinutes = 30;

    public static readonly string[] AllowedModes = ["shutdown", "reboot"];
    public static readonly string[] AllowedTypes = ["daily", "weekly", "once", "interval"];

    public static bool IsAllowedMode(string? mode) =>
        mode is not null && AllowedModes.Contains(mode, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 원격 규칙을 정규화하고 허용 목록/시간/요일/개수/ID 중복을 검사한다.
    /// tolerant=true는 디스크 복원용으로, 잘못된 항목만 건너뛴다.
    /// </summary>
    public static List<PowerScheduleRule> Validate(
        IEnumerable<PowerScheduleRule>? source,
        out string error,
        bool tolerant = false)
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
            if (result.Count >= MaxRules)
            {
                error = $"예약 규칙은 최대 {MaxRules}개까지 등록할 수 있습니다.";
                if (tolerant) break;
                return [];
            }

            if (!TryNormalize(item, out var rule, out var itemError))
            {
                if (!tolerant)
                {
                    error = itemError;
                    return [];
                }
                continue;
            }

            var duplicate = result.FirstOrDefault(existing =>
                existing.Id.Equals(rule.Id, StringComparison.OrdinalIgnoreCase));
            if (duplicate is not null)
            {
                // 같은 내용의 재전송은 멱등하게 무시하고, 같은 ID에 다른 동작은 거부한다.
                if (Fingerprint(duplicate) == Fingerprint(rule)) continue;
                error = $"예약 규칙 ID가 중복되었습니다: {rule.Id}";
                if (tolerant) continue;
                return [];
            }

            result.Add(rule);
        }

        if (result.Count == 0 && error.Length == 0) error = "유효한 예약 규칙이 없습니다.";
        return result;
    }

    private static bool TryNormalize(PowerScheduleRule? item, out PowerScheduleRule rule, out string error)
    {
        rule = new PowerScheduleRule();
        error = "";
        if (item is null)
        {
            error = "빈 예약 규칙이 있습니다.";
            return false;
        }

        var interval = item.IntervalMinutes > 0
            ? item.IntervalMinutes
            : (item.IntervalMin > 0 ? item.IntervalMin : DefaultIntervalMinutes);
        var createdAtGenerated = string.IsNullOrWhiteSpace(item.CreatedAt);

        rule = new PowerScheduleRule
        {
            // 원격 규칙 텍스트도 입력이다. 명령 페이로드/에이전트 JSON 파일이
            // 비정상적으로 커지지 않도록 표시 문자열에 상한을 둔다.
            Id = TextGuard.Truncate(item.Id?.Trim(), TextGuard.MaxIdentifierLength),
            Label = TextGuard.Truncate((item.Label ?? "").Trim(), TextGuard.MaxLabelLength),
            Type = TextGuard.Truncate((item.Type ?? "").Trim().ToLowerInvariant(), 32),
            Mode = TextGuard.Truncate((item.Mode ?? "").Trim().ToLowerInvariant(), 32),
            Time = TextGuard.Truncate((item.Time ?? "").Trim(), 16),
            Days = (item.Days ?? []).Where(day => day is >= 0 and <= 6).Distinct().Order().ToList(),
            IntervalMin = Math.Clamp(item.IntervalMin, 0, 1440),
            IntervalMinutes = Math.Clamp(interval, 1, 1440),
            ForceClose = item.ForceClose,
            WarningBeep = item.WarningBeep,
            GracePeriodSec = Math.Clamp(item.GracePeriodSec, 0, 3600),
            WarningMessage = TextGuard.Truncate(item.WarningMessage, TextGuard.MaxAuditTextLength),
            AllowDelay = item.AllowDelay,
            IdleOnly = item.IdleOnly,
            IdleMinutes = Math.Clamp(item.IdleMinutes, 0, 1440),
            CleanTemp = item.CleanTemp,
            PreCommand = "", // 세션 0에서 임의 명령을 실행하지 않는다. 필드만 와이어 호환용으로 유지.
            IsActive = item.IsActive,
            CreatedAt = string.IsNullOrWhiteSpace(item.CreatedAt)
                ? UtcClock.FormatNow()
                : TextGuard.Truncate(item.CreatedAt.Trim(), 64),
            LastExecuted = TextGuard.Truncate(item.LastExecuted, 64),
            FiredSlot = TextGuard.Truncate(item.FiredSlot, 64),
            CreatedAtWasGenerated = createdAtGenerated,
        };

        if (!AllowedTypes.Contains(rule.Type, StringComparer.Ordinal))
        {
            error = $"지원하지 않는 예약 형식입니다: {rule.Type}";
            return false;
        }
        if (!IsAllowedMode(rule.Mode))
        {
            error = $"지원하지 않는 전원 동작입니다: {rule.Mode} (허용: {string.Join(", ", AllowedModes)})";
            return false;
        }
        // 원본 PowerController는 interval 규칙의 time을 비워 둔다. 워커가 Time을 보지 않으므로
        // interval에서는 시각 검사를 생략한다(와이어 호환).
        var isInterval = rule.Type.Equals("interval", StringComparison.Ordinal);
        if (!isInterval && !IsValidTime(rule.Time))
        {
            error = $"잘못된 예약 시각입니다: {rule.Time}";
            return false;
        }
        if (isInterval && !DateTimeOffset.TryParse(rule.CreatedAt, out _))
        {
            error = $"잘못된 예약 생성 시각입니다: {rule.CreatedAt}";
            return false;
        }
        if (rule.Days.Count == 0) rule.Days = [0, 1, 2, 3, 4, 5, 6];
        if (string.IsNullOrWhiteSpace(rule.Id)) rule.Id = StableId(rule);
        return true;
    }

    /// <summary>
    /// ID를 생략한 규칙도 서버/에이전트가 같은 ID를 만들도록 내용 기반으로 결정한다.
    /// 실행 상태(FiredSlot/LastExecuted/IsActive)와 CreatedAt은 제외해 재전송이 멱등하게 유지된다.
    /// interval의 위상은 CreatedAt으로 정해지므로 서로 다른 위상을 쓰려면 명시적 ID/라벨을 사용한다.
    /// </summary>
    internal static string StableId(PowerScheduleRule rule)
    {
        var canonical = string.Join("|",
            rule.Label, rule.Type, rule.Mode, rule.Time,
            string.Join(",", rule.Days), rule.IntervalMinutes, rule.GracePeriodSec,
            rule.ForceClose, rule.WarningBeep, rule.WarningMessage, rule.AllowDelay,
            rule.IdleOnly, rule.IdleMinutes, rule.CleanTemp);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return "s-" + Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }

    /// <summary>
    /// 같은 ID의 규칙이 실제로 바뀌었는지 비교하기 위한 지문. 실행 상태는 제외한다.
    /// interval은 생성 시각이 슬롯 번호의 기준이므로 CreatedAt도 포함한다.
    /// </summary>
    public static string Fingerprint(PowerScheduleRule rule)
    {
        var created = rule.Type.Equals("interval", StringComparison.Ordinal) ? rule.CreatedAt : "";
        return string.Join("|",
            rule.Label, rule.Type, rule.Mode, rule.Time, string.Join(",", rule.Days),
            rule.IntervalMinutes, rule.GracePeriodSec, rule.ForceClose, rule.WarningBeep,
            rule.WarningMessage, rule.AllowDelay, rule.IdleOnly, rule.IdleMinutes,
            rule.CleanTemp, created);
    }

    private static bool IsValidTime(string value)
    {
        var parts = value.Split(':');
        return parts.Length == 2
            && int.TryParse(parts[0], out var hour) && hour is >= 0 and <= 23
            && int.TryParse(parts[1], out var minute) && minute is >= 0 and <= 59;
    }
}
