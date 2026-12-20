using UpdateAgent.Shared.Models;

namespace UpdateAgent.Shared.Compatibility;

/// <summary>
/// 에이전트가 실제로 실행할 수 있는 명령 타입을 서버가 확인하는 규칙.
/// 새 명령 타입을 추가할 때는 <see cref="RequiresCapability"/>에 반드시 등록한다.
/// 구버전 에이전트는 목록을 보내지 않으므로 새 타입은 발급하지 않는다.
/// </summary>
public static class CommandCapabilities
{
    /// <summary>현재 빌드가 지원하는 모든 명령 타입.</summary>
    public static IReadOnlyList<CommandType> All { get; } = Enum.GetValues<CommandType>();

    /// <summary>에이전트 지원 목록 확인이 필요한 명령 타입.</summary>
    public static IReadOnlyList<CommandType> Gated { get; } =
        All.Where(RequiresCapability).ToArray();

    /// <summary>
    /// 에이전트 버전/기능 확인이 필요한 명령인지. 기존 숫자 값만 유지한 명령은
    /// 구버전도 이해하므로 여기에 넣지 않는다.
    /// </summary>
    public static bool RequiresCapability(CommandType type) =>
        type is CommandType.ApplyPowerSchedule or CommandType.ClearPowerSchedule or CommandType.UpdateAgent
            or CommandType.ListInstalledUpdates or CommandType.RemoveInstalledUpdates
            or CommandType.PauseWindowsUpdate or CommandType.ResumeWindowsUpdate
            or CommandType.ConfigureAutoLogon or CommandType.ClearAutoLogon
            or CommandType.RestartAgentService or CommandType.CollectDiagnostics;

    /// <summary>에이전트가 보낸 지원 목록에 해당 명령이 있는지 확인한다.</summary>
    public static bool Supports(AgentInfo? agent, CommandType type)
    {
        if (!RequiresCapability(type)) return true;
        if (agent?.SupportedCommandTypes is not { } supported) return false;
        return supported.Contains(type);
    }

    /// <summary>
    /// 이 에이전트가 지원하지 않는 기능 게이트 명령. 목록이 없으면 전부 반환한다.
    /// 체크인 시 남아 있던 미전달 명령을 거부하는 데 사용한다.
    /// </summary>
    public static IReadOnlyList<CommandType> UnsupportedBy(AgentInfo? agent)
    {
        if (agent?.SupportedCommandTypes is not { } supported) return Gated;
        return Gated.Where(type => !supported.Contains(type)).ToArray();
    }
}
