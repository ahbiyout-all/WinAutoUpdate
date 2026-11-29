using WinAutoUpdate.PowerController.Core.Models;

namespace WinAutoUpdate.PowerController.Core.Networking;

/// <summary>한/영 전원 명령 별칭을 와이어 값으로 정규화합니다.</summary>
public static class PowerCommandAliases
{
    private static readonly Dictionary<string, PowerActionKind> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["shutdown"] = PowerActionKind.Shutdown,
        ["shutdown_now"] = PowerActionKind.Shutdown,
        ["종료"] = PowerActionKind.Shutdown,
        ["전원종료"] = PowerActionKind.Shutdown,
        ["reboot"] = PowerActionKind.Reboot,
        ["restart"] = PowerActionKind.Reboot,
        ["다시시작"] = PowerActionKind.Reboot,
        ["다시 시작"] = PowerActionKind.Reboot,
        ["sleep"] = PowerActionKind.Sleep,
        ["절전"] = PowerActionKind.Sleep,
        ["hibernate"] = PowerActionKind.Hibernate,
        ["최대절전"] = PowerActionKind.Hibernate,
        ["screenoff"] = PowerActionKind.ScreenOff,
        ["screen_off"] = PowerActionKind.ScreenOff,
        ["화면끄기"] = PowerActionKind.ScreenOff,
        ["화면 끄기"] = PowerActionKind.ScreenOff,
        ["lock"] = PowerActionKind.Lock,
        ["화면잠금"] = PowerActionKind.Lock,
        ["화면 잠금"] = PowerActionKind.Lock,
        ["logout"] = PowerActionKind.Logout,
        ["logoff"] = PowerActionKind.Logout,
        ["signout"] = PowerActionKind.Logout,
        ["sign_out"] = PowerActionKind.Logout,
        ["로그아웃"] = PowerActionKind.Logout,
        ["alarm"] = PowerActionKind.Alarm,
        ["알람"] = PowerActionKind.Alarm,
        ["긴급알람"] = PowerActionKind.Alarm
    };

    public static PowerActionKind Normalize(string? command)
    {
        var value = (command ?? "").Trim();
        return Map.TryGetValue(value, out var kind) ? kind : PowerActionKind.Shutdown;
    }

    public static string ToWire(PowerActionKind kind) => kind switch
    {
        PowerActionKind.Reboot => "reboot",
        PowerActionKind.Sleep => "sleep",
        PowerActionKind.Hibernate => "hibernate",
        PowerActionKind.ScreenOff => "screenoff",
        PowerActionKind.Lock => "lock",
        PowerActionKind.Logout => "logout",
        PowerActionKind.Alarm => "alarm",
        _ => "shutdown"
    };
}
