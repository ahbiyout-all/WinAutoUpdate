using System.Globalization;
using Microsoft.Win32;
using UpdateAgent.Guards;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Core.Windows.Update;

/// <summary>
/// Windows 자체 업데이트 일시중지(설정 화면의 "업데이트 일시중지")를 적용한다.
/// UX 설정 키에 시작/종료 시각(UTC ISO 문자열)을 쓰고, 재개 시 그 값들을 지운다.
/// 우리 작업의 일시중지와는 별개로 Windows Update 오퍼 자체를 멈추는 장치 설정이다.
/// </summary>
public static class WindowsUpdatePause
{
    public const string SettingsKeyPath = @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings";

    /// <summary>Windows 설정 화면이 참조하는 숨은 최대 일시중지 일수 값.</summary>
    public const string MaxPauseDaysValueName = "FlightSettingsMaxPauseDays";

    /// <summary>비정상적으로 큰 값이 들어와도 날짜 계산이 넘치지 않게 하는 상한.</summary>
    public const int AbsoluteMaxPauseDays = 3650;

    private static readonly string[] PauseValueNames =
    [
        "PauseFeatureUpdatesStartTime",
        "PauseFeatureUpdatesEndTime",
        "PauseQualityUpdatesStartTime",
        "PauseQualityUpdatesEndTime",
        "PauseUpdatesStartTime",
        "PauseUpdatesExpiryTime",
    ];

    private const string ExpiryValueName = "PauseUpdatesExpiryTime";

    /// <summary>
    /// 이 PC에서 실제로 적용 가능한 최대 일시중지 일수.
    /// Windows가 쓰는 숨은 값(FlightSettingsMaxPauseDays)이 있으면 그 값을 우선하고,
    /// 없으면 OS 버전/에디션 기본 상한을 쓴다.
    /// </summary>
    public static int GetMaxPauseDays(OsInfo os) =>
        ResolveMaxPauseDays(os, ReadConfiguredMaxPauseDays());

    /// <summary>숨은 값과 OS 기본값 중 실제 적용할 최대 일수를 고른다(테스트 가능한 순수 규칙).</summary>
    public static int ResolveMaxPauseDays(OsInfo os, int? configuredDays)
    {
        var fallback = Math.Clamp(os.MaxPauseDays, 1, AbsoluteMaxPauseDays);
        if (configuredDays is not { } days || days <= 0) return fallback;
        return Math.Clamp(days, 1, AbsoluteMaxPauseDays);
    }

    private static int? ReadConfiguredMaxPauseDays()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(SettingsKeyPath);
            var value = key?.GetValue(MaxPauseDaysValueName);
            return value switch
            {
                int i => i,
                long l when l is > 0 and <= int.MaxValue => (int)l,
                string text when int.TryParse(text, out var parsed) => parsed,
                _ => null,
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>일시중지 시작/종료 시각을 계산한다(초 단위로 절삭해 설정 화면 표기와 맞춘다).</summary>
    public static (DateTimeOffset Start, DateTimeOffset End) ComputeWindow(
        DateTimeOffset now, TimeSpan duration)
    {
        var start = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second, now.Offset);
        return (start, start + duration);
    }

    /// <summary>레지스트리 시각 문자열(UTC ISO8601) 형식으로 바꾼다.</summary>
    public static string FormatTimestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>레지스트리 시각 문자열을 해석한다. 실패하면 null이다.</summary>
    public static DateTimeOffset? ParseTimestamp(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return DateTimeOffset.TryParse(
            value.Trim(), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;
    }

    /// <summary>
    /// Windows 업데이트를 지정 일수만큼 일시중지한다. days가 0 이하이면 OS별 숨은 최대 일수를 쓴다.
    /// </summary>
    public static bool TryPause(OsInfo os, int days, out int appliedDays, out DateTimeOffset? pausedUntil, out string? error)
    {
        var maxDays = GetMaxPauseDays(os);
        appliedDays = days <= 0 ? maxDays : Math.Clamp(days, 1, maxDays);
        return TryPause(TimeSpan.FromDays(appliedDays), out pausedUntil, out error);
    }

    /// <summary>Windows 업데이트를 지정 기간만큼 일시중지한다.</summary>
    public static bool TryPause(TimeSpan duration, out DateTimeOffset? pausedUntil, out string? error)
    {
        pausedUntil = null;
        error = null;
        var (start, end) = ComputeWindow(UtcClock.Now, duration);
        try
        {
            using var key = Registry.LocalMachine.CreateSubKey(SettingsKeyPath, writable: true);
            if (key is null)
            {
                error = "Windows Update 설정 키를 열 수 없습니다.";
                return false;
            }

            var startText = FormatTimestamp(start);
            var endText = FormatTimestamp(end);
            key.SetValue("PauseFeatureUpdatesStartTime", startText, RegistryValueKind.String);
            key.SetValue("PauseFeatureUpdatesEndTime", endText, RegistryValueKind.String);
            key.SetValue("PauseQualityUpdatesStartTime", startText, RegistryValueKind.String);
            key.SetValue("PauseQualityUpdatesEndTime", endText, RegistryValueKind.String);
            key.SetValue("PauseUpdatesStartTime", startText, RegistryValueKind.String);
            key.SetValue(ExpiryValueName, endText, RegistryValueKind.String);
            pausedUntil = end;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Windows 업데이트 일시중지를 해제한다(일시중지 값들을 지운다).</summary>
    public static bool TryResume(out string? error)
    {
        error = null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(SettingsKeyPath, writable: true);
            if (key is null) return true;
            foreach (var name in PauseValueNames)
            {
                try { key.DeleteValue(name, throwOnMissingValue: false); }
                catch { /* 이미 없는 값은 무시한다. */ }
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>현재 일시중지 종료 시각. 일시중지가 아니거나 지났으면 null이다.</summary>
    public static DateTimeOffset? GetPausedUntil()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(SettingsKeyPath);
            var expiry = ParseTimestamp(key?.GetValue(ExpiryValueName) as string);
            if (expiry is { } value && value > UtcClock.Now) return value;
            return null;
        }
        catch
        {
            return null;
        }
    }
}
