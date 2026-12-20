using System.Diagnostics;

namespace UpdateAgent.Core.Windows;

/// <summary>
/// 에이전트 서비스의 원격 재시작. 서비스는 실행 중인 자기 프로세스를 멈출 수 없으므로
/// (SCM이 프로세스를 종료함) 분리된 cmd 프로세스가 지연 후 중지·시작을 수행한다.
/// </summary>
public static class AgentServiceRestart
{
    public const int DefaultDelaySeconds = 5;

    // 서비스 이름은 상수지만, 명령줄에 넣기 전에 허용 문자만 남겨 주입을 막는다.
    internal static string NormalizeServiceName(string? serviceName)
    {
        var name = new string((serviceName ?? "")
            .Where(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-')
            .ToArray());
        return string.IsNullOrWhiteSpace(name) ? "UpdateAgentService" : name;
    }

    /// <summary>
    /// 지연 후 서비스를 중지하고 시작하는 cmd.exe 인수. 중지는 비동기 요청이므로 잠시
    /// 기다린 뒤 시작하고, 일시 실패에 대비해 시작을 한 번 더 시도한다.
    /// </summary>
    public static string BuildArguments(string? serviceName, int delaySeconds = DefaultDelaySeconds)
    {
        var name = NormalizeServiceName(serviceName);
        var delay = Math.Clamp(delaySeconds, 1, 60);
        // ping은 대기 용도로만 쓴다(timeout.exe는 창이 필요할 수 있다).
        var beforeStop = $"ping -n {delay + 1} 127.0.0.1 >nul";
        var afterStop = "ping -n 11 127.0.0.1 >nul";
        var betweenStarts = "ping -n 6 127.0.0.1 >nul";
        return $"/c {beforeStop} & sc.exe stop {name} & {afterStop} " +
               $"& sc.exe start {name} & {betweenStarts} & sc.exe start {name}";
    }

    public static Process Start(string? serviceName, int delaySeconds = DefaultDelaySeconds)
    {
        var startInfo = new ProcessStartInfo("cmd.exe", BuildArguments(serviceName, delaySeconds))
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        return Process.Start(startInfo)
               ?? throw new InvalidOperationException("서비스 재시작 프로세스를 시작하지 못했습니다.");
    }
}
