using UpdateAgent.Shared.Models;

namespace UpdateAgent.LabManager.Services;

/// <summary>
/// 명령 타입별 유효 시간과 보존 정책. 즉시성 명령이 몇 시간 뒤 늦게 실행되거나,
/// 예약 전원 명령이 12시간 뒤 사라지는 문제를 막는다.
/// </summary>
public static class CommandPolicy
{
    /// <summary>일반 명령의 기본 유효 시간.</summary>
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromHours(12);

    /// <summary>재부팅/종료/입력 해제처럼 즉시성이 중요한 명령의 유효 시간.</summary>
    public static readonly TimeSpan ImmediateTtl = TimeSpan.FromMinutes(10);

    /// <summary>에이전트가 오프라인이어도 다음 체크인까지 유지해야 하는 명령인지.</summary>
    public static bool IsDurable(CommandType type) =>
        type is CommandType.ApplyPowerSchedule or CommandType.ClearPowerSchedule;

    /// <summary>명령 발급 시각 기준 만료 시각. 영속 명령은 만료되지 않는다.</summary>
    public static DateTimeOffset ExpiresAt(CommandType type, DateTimeOffset issuedAt) =>
        type switch
        {
            CommandType.Reboot or CommandType.Shutdown or CommandType.UnlockInput =>
                issuedAt.Add(ImmediateTtl),
            CommandType.ApplyPowerSchedule or CommandType.ClearPowerSchedule =>
                DateTimeOffset.MaxValue,
            _ => issuedAt.Add(DefaultTtl),
        };
}
