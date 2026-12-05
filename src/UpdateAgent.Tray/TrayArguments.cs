using System.Diagnostics;
using Microsoft.Win32;

namespace UpdateAgent.Tray;

/// <summary>트레이 앱이 감시할 대상 역할.</summary>
internal enum TrayMode
{
    Agent,
    LabManager
}

/// <summary>명령줄 모드는 화이트리스트로만 허용한다(fail-closed).</summary>
internal static class TrayArguments
{
    public const string ModePrefix = "--mode=";

    public static bool TryParse(string[] args, out TrayMode mode, out string error)
    {
        mode = default;
        error = string.Empty;

        string? value = null;
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i] ?? string.Empty;
            if (arg.StartsWith(ModePrefix, StringComparison.OrdinalIgnoreCase))
            {
                if (value is not null)
                {
                    error = "--mode was specified more than once.";
                    return false;
                }

                value = arg[ModePrefix.Length..];
                continue;
            }

            if (arg.Equals("--mode", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length)
                {
                    error = "--mode requires a value.";
                    return false;
                }

                if (value is not null)
                {
                    error = "--mode was specified more than once.";
                    return false;
                }

                value = args[++i];
                continue;
            }

            error = $"Unknown argument: {arg}";
            return false;
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            error = "Missing --mode=agent or --mode=labmanager.";
            return false;
        }

        if (value.Equals("agent", StringComparison.OrdinalIgnoreCase))
        {
            mode = TrayMode.Agent;
            return true;
        }

        if (value.Equals("labmanager", StringComparison.OrdinalIgnoreCase))
        {
            mode = TrayMode.LabManager;
            return true;
        }

        error = "Mode must be 'agent' or 'labmanager'.";
        return false;
    }
}

/// <summary>
/// 서비스는 Session 0에서 실행되므로 아이콘은 사용자 세션에서만 의미가 있다.
/// Server Core/헤드리스에서는 조용히 종료한다.
/// </summary>
internal static class TrayEnvironment
{
    public static bool CanShowTray
    {
        get
        {
            using var current = Process.GetCurrentProcess();
            var sessionId = current.SessionId;
            if (!Environment.UserInteractive || sessionId == 0 || IsServerCore())
            {
                return false;
            }

            // 다른 세션의 explorer가 있어도 현재 세션에 껍데기가 없으면 트레이를 띄우지 않는다.
            foreach (var process in Process.GetProcessesByName("explorer"))
            {
                using var candidate = process;
                try
                {
                    if (candidate.SessionId == sessionId) return true;
                }
                catch (InvalidOperationException)
                {
                    // 로그온 중 explorer가 종료되는 경합은 건너뛴다.
                }
            }

            return false;
        }
    }

    internal static bool IsServerCore()
    {
        using var key = Registry.LocalMachine.OpenSubKey(
            @"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        var installationType = key?.GetValue("InstallationType") as string;
        return string.Equals(installationType, "Server Core", StringComparison.OrdinalIgnoreCase);
    }

    internal static string MutexName(TrayMode mode)
    {
        using var current = Process.GetCurrentProcess();
        return $@"Local\UpdateAgent.Tray.{mode}.{current.SessionId}";
    }
}
