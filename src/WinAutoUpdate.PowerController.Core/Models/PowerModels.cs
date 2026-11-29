using System.Text.Json.Serialization;

namespace WinAutoUpdate.PowerController.Core.Models;

/// <summary>전원 동작 종류. 문자열 값은 기존 와이어 프로토콜과 동일합니다.</summary>
public enum PowerActionKind
{
    Shutdown,
    Reboot,
    Sleep,
    Hibernate,
    ScreenOff,
    Lock,
    Logout,
    Alarm
}

public enum ScheduleRuleKind
{
    Daily,
    Weekly,
    Once,
    Interval
}

/// <summary>예약 규칙. JSON 필드명은 파이썬 구현과 동일하게 유지합니다.</summary>
public sealed class ScheduleRule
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

/// <summary>에이전트 설정. 키 목록과 기본값은 파이썬 구현과 동일합니다.</summary>
public sealed class PowerTimerSettings
{
    [JsonPropertyName("always_on_top")] public bool AlwaysOnTop { get; set; } = true;
    [JsonPropertyName("minimize_to_tray")] public bool MinimizeToTray { get; set; } = true;
    [JsonPropertyName("boot_to_tray")] public bool BootToTray { get; set; } = true;
    [JsonPropertyName("main_opacity")] public int MainOpacity { get; set; } = 100;
    [JsonPropertyName("widget_opacity")] public int WidgetOpacity { get; set; } = 95;
    [JsonPropertyName("show_current_time_compact")] public bool ShowCurrentTimeCompact { get; set; }
    [JsonPropertyName("widget_design")] public string WidgetDesign { get; set; } = "standard";
    [JsonPropertyName("widget_width")] public int WidgetWidth { get; set; } = 260;
    [JsonPropertyName("widget_height")] public int WidgetHeight { get; set; } = 135;
    [JsonPropertyName("clock_font_size")] public int ClockFontSize { get; set; } = 13;
    [JsonPropertyName("timer_font_size")] public int TimerFontSize { get; set; } = 20;
    [JsonPropertyName("hourly_chime_enabled")] public bool HourlyChimeEnabled { get; set; } = true;
    [JsonPropertyName("startup_alert_enabled")] public bool StartupAlertEnabled { get; set; } = true;
    [JsonPropertyName("selected_font")] public string SelectedFont { get; set; } = "font-sans";
    [JsonPropertyName("selected_font_weight")] public string SelectedFontWeight { get; set; } = "normal";
    [JsonPropertyName("network_receive_enabled")] public bool NetworkReceiveEnabled { get; set; }
    [JsonPropertyName("network_auth_token")] public string NetworkAuthToken { get; set; } = "";
    [JsonPropertyName("force_close_enabled")] public bool ForceCloseEnabled { get; set; } = true;
    [JsonPropertyName("idle_lock_enabled")] public bool IdleLockEnabled { get; set; }
    [JsonPropertyName("idle_lock_minutes")] public int IdleLockMinutes { get; set; } = 5;
    [JsonPropertyName("grace_seconds")] public int GraceSeconds { get; set; } = 10;
    [JsonPropertyName("lang")] public string Language { get; set; } = "ko";
    [JsonPropertyName("sound_theme")] public string SoundTheme { get; set; } = "classic";
    [JsonPropertyName("sound_volume")] public int SoundVolume { get; set; } = 80;
    [JsonPropertyName("sound_feedback_enabled")] public bool SoundFeedbackEnabled { get; set; } = true;
    [JsonPropertyName("power_mode_display")] public string PowerModeDisplay { get; set; } = "dropdown";
}

/// <summary>스케줄러가 표시하는 원격 PC 정보.</summary>
public sealed class LabDevice
{
    public string Ip { get; set; } = "";
    public string SeatNo { get; set; } = "";
    public string Hostname { get; set; } = "";
    public string Mac { get; set; } = "";
    public string Group { get; set; } = "";
    public int Row { get; set; }
    public int Col { get; set; }
    public string Memo { get; set; } = "";
    public string Status { get; set; } = "offline";
    public int? LatencyMs { get; set; }
    public int RulesCount { get; set; }
    public bool? TimerRunning { get; set; }
    public bool? TimerPaused { get; set; }
    public int? RemainingSeconds { get; set; }
    public string? ActiveMode { get; set; }
    public string? LastAck { get; set; }
    public string? LastError { get; set; }
    public int BypassPort { get; set; } = PowerControllerConstants.BypassReceivePort;
    public DateTime LastSeen { get; set; }
}

/// <summary>재시도 버튼에 표시하기 위한 연산별 실패 항목.</summary>
public sealed class FailureEntry
{
    public string Label { get; set; } = "";
    public string Desc { get; set; } = "";
    public string WorkerKey { get; set; } = "";
    public string LastError { get; set; } = "";
    public string Timestamp { get; set; } = "";
}
