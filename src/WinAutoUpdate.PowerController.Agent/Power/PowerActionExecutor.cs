using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using WinAutoUpdate.PowerController.Core.Models;
using WinAutoUpdate.PowerController.Core.Networking;

namespace WinAutoUpdate.PowerController.Agent.Power;

/// <summary>
/// PowerExecNative.dll 우선, 없으면 Windows CLI로 폴백하는 전원 동작 실행기입니다.
/// 네이티브 DLL이 없어도 모든 동작이 동작하도록 managed fallback을 유지합니다.
/// </summary>
public sealed class PowerActionExecutor
{
    private readonly ILogger<PowerActionExecutor> _logger;

    public PowerActionExecutor(ILogger<PowerActionExecutor> logger) => _logger = logger;

    public Task<(bool Ok, string Message)> ExecuteAsync(string command, bool force = true, int timeoutSec = 2)
    {
        var kind = PowerCommandAliases.Normalize(command);
        try
        {
            var native = TryNative(kind, force, timeoutSec);
            if (native is not null && native.Value) return Task.FromResult((true, $"Executed {kind} via native bridge"));
            return Task.FromResult(ManagedFallback(kind, force));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Native power action failed; using managed fallback");
            return Task.FromResult(ManagedFallback(kind, force));
        }
    }

    private bool? TryNative(PowerActionKind kind, bool force, int timeoutSec)
    {
        try
        {
            return kind switch
            {
                PowerActionKind.Shutdown => NativeMethods.NativeExecuteSystemShutdown(false, force, (uint)timeoutSec, "WinAutoUpdate Power Controller"),
                PowerActionKind.Reboot => NativeMethods.NativeExecuteSystemShutdown(true, force, (uint)timeoutSec, "WinAutoUpdate Power Controller"),
                PowerActionKind.Sleep => NativeMethods.NativeExecuteSuspendState(false, force),
                PowerActionKind.Hibernate => NativeMethods.NativeExecuteSuspendState(true, force),
                PowerActionKind.Logout => NativeMethods.NativeExecuteLogoff(force),
                PowerActionKind.Lock => NativeMethods.LockWorkStation(),
                PowerActionKind.ScreenOff => NativeMethods.SendMonitorPowerOff(),
                _ => null
            };
        }
        catch (DllNotFoundException) { return null; }
        catch (EntryPointNotFoundException) { return null; }
        catch (BadImageFormatException) { return null; }
    }

    private (bool Ok, string Message) ManagedFallback(PowerActionKind kind, bool force)
    {
        var suffix = force ? " /f" : "";
        var (file, args) = kind switch
        {
            PowerActionKind.Shutdown => ("shutdown.exe", $"/s{suffix} /t 2"),
            PowerActionKind.Reboot => ("shutdown.exe", $"/r{suffix} /t 2"),
            PowerActionKind.Sleep => ("rundll32.exe", "powrprof.dll,SetSuspendState 0,1,0"),
            PowerActionKind.Hibernate => ("shutdown.exe", "/h"),
            PowerActionKind.Lock => ("rundll32.exe", "user32.dll,LockWorkStation"),
            PowerActionKind.ScreenOff => ("powershell.exe", "-NoProfile -Command \"Add-Type -Namespace W -Name U -MemberDefinition '[DllImport(\"user32.dll\")] public static extern int SendMessage(int h,int m,int w,int l);'; [W.U]::SendMessage(-1,0x0112,0xF170,2)\""),
            PowerActionKind.Logout => ("shutdown.exe", $"/l{suffix}"),
            PowerActionKind.Alarm => ("", ""),
            _ => ("", "")
        };

        if (kind == PowerActionKind.Alarm) return (true, "Alarm requires the desktop UI; service recorded the trigger");
        if (string.IsNullOrEmpty(file)) return (false, $"Unsupported power action: {kind}");

        try
        {
            var start = new ProcessStartInfo(file, args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            Process.Start(start);
            return (true, $"Executed {kind} via {file}");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to execute power action {Kind}", kind);
            return (false, ex.Message);
        }
    }
}

internal static class NativeMethods
{
    private const string PowerExec = "PowerExecNative.dll";
    private const string User32 = "user32.dll";

    [DllImport(PowerExec, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool NativeExecuteSystemShutdown(
        [MarshalAs(UnmanagedType.Bool)] bool reboot,
        [MarshalAs(UnmanagedType.Bool)] bool force,
        uint timeoutSec,
        [MarshalAs(UnmanagedType.LPWStr)] string? reason);

    [DllImport(PowerExec, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool NativeExecuteSuspendState(
        [MarshalAs(UnmanagedType.Bool)] bool hibernate,
        [MarshalAs(UnmanagedType.Bool)] bool forceCritical);

    [DllImport(PowerExec, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool NativeExecuteLogoff([MarshalAs(UnmanagedType.Bool)] bool force);

    [DllImport(User32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool LockWorkStation();

    internal static bool SendMonitorPowerOff() => SendMessage(new IntPtr(-1), 0x0112, (IntPtr)0xF170, (IntPtr)2) == IntPtr.Zero;

    [DllImport(User32)]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}
