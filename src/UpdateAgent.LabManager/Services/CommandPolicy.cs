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

    /// <summary>명령 발급 시각 기준 만료 시각. 영속 명령은 만료되지 않는다.</summary>
    public static DateTimeOffset ExpiresAt(CommandType type, DateTimeOffset issuedAt) =>
        type switch
        {
            CommandType.Reboot or CommandType.Shutdown or CommandType.UnlockInput =>
                issuedAt.Add(ImmediateTtl),
            // 설치 목록 확인은 늦게 실행돼도 피해가 없지만 오래된 요청을 쌓지 않는다.
            CommandType.ListInstalledUpdates => issuedAt.AddMinutes(30),
            // Windows 일시중지/재개는 기기 설정을 바꾸므로 늦게 도착한 명령이 오래된 기간을 적용하지 않게 짧게 둔다.
            CommandType.PauseWindowsUpdate or CommandType.ResumeWindowsUpdate => issuedAt.AddMinutes(30),
            // 자동 로그온 명령은 암호를 포함하므로 오프라인 PC에 오래 대기하지 않게 짧게 둔다.
            CommandType.ConfigureAutoLogon => issuedAt.Add(ImmediateTtl),
            // 제거는 되돌리기 어려운 동작이라 PC가 오래 오프라인인 동안의 늦은 실행을 막는다.
            CommandType.RemoveInstalledUpdates => issuedAt.AddHours(2),
            CommandType.ApplyPowerSchedule or CommandType.ClearPowerSchedule =>
                DateTimeOffset.MaxValue,
            _ => issuedAt.Add(DefaultTtl),
        };
}
