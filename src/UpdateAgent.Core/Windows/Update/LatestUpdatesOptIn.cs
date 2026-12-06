using Microsoft.Win32;

namespace UpdateAgent.Core.Windows.Update;

/// <summary>
/// Windows의 "최신 업데이트가 제공되는 즉시 받기" 등록을 적용한다.
/// 설정 끔은 건드리지 않는다(사용자가 직접 켠 상태를 이 도구가 되돌리지 않기 위함).
/// </summary>
public static class LatestUpdatesOptIn
{
    public const string SettingsKeyPath = @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings";
    public const string ValueName = "IsContinuousInnovationOptedIn";

    /// <summary>현재 등록 여부를 읽는다. 값을 읽을 수 없으면 false이다.</summary>
    public static bool IsOptedIn()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(SettingsKeyPath);
            return key?.GetValue(ValueName) is int value && value != 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>등록을 켠다. 실패하면 false를 돌려주며 예외를 올리지 않는다.</summary>
    public static bool EnsureOptedIn()
    {
        try
        {
            using var key = Registry.LocalMachine.CreateSubKey(SettingsKeyPath, writable: true);
            if (key is null) return false;
            key.SetValue(ValueName, 1, RegistryValueKind.DWord);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
