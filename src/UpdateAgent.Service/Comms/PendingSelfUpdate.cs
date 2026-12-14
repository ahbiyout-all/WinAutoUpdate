using UpdateAgent.Guards;

namespace UpdateAgent.Service.Comms;

/// <summary>
/// 설치 프로그램이 서비스를 재시작하기 전에 남기는 셀프 업데이트 진행 표시.
/// 서비스가 다시 시작된 뒤 현재 버전과 비교해 성공/실패를 확정한다.
/// </summary>
public sealed record PendingSelfUpdate
{
    public required string CommandId { get; init; }
    public required string AgentId { get; init; }
    public required string TargetVersion { get; init; }
    public DateTimeOffset StartedAt { get; init; } = UtcClock.Now;
    public int Attempts { get; init; }
    public string InstallerPath { get; init; } = "";
}

public enum SelfUpdateOutcome
{
    /// <summary>설치 프로그램이 아직 실행 중이거나 결과 확인 유예 시간이 지나지 않았다.</summary>
    Pending,

    /// <summary>재시작 후 버전이 대상 버전과 같다.</summary>
    Succeeded,

    /// <summary>설치 프로그램이 끝났는데도 버전이 바뀌지 않았거나 제한 시간을 넘겼다.</summary>
    Failed,
}

/// <summary>
/// 셀프 업데이트 설치 결과 판정 규칙. 서비스 재시작 시점과 백그라운드 확인에서 함께 쓴다.
/// </summary>
public static class SelfUpdateResolver
{
    /// <summary>설치 프로그램이 서비스를 멈추기 전에 실패로 단정하지 않기 위한 유예 시간.</summary>
    public static readonly TimeSpan StartupGrace = TimeSpan.FromSeconds(60);

    /// <summary>설치 프로그램이 응답 없이 남아 있을 때 실패로 확정하는 상한.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(30);

    public static SelfUpdateOutcome Resolve(
        string currentVersion,
        PendingSelfUpdate pending,
        bool installerRunning,
        DateTimeOffset now,
        out string message)
    {
        if (VersionsEqual(currentVersion, pending.TargetVersion))
        {
            message = $"에이전트 업데이트 완료: {Display(pending.TargetVersion)}.";
            return SelfUpdateOutcome.Succeeded;
        }

        var elapsed = now - pending.StartedAt;
        if (elapsed > Timeout)
        {
            message =
                $"에이전트 업데이트가 {Timeout.TotalMinutes:0}분 안에 완료되지 않았습니다. " +
                $"현재 {Display(currentVersion)}, 대상 {Display(pending.TargetVersion)}.";
            return SelfUpdateOutcome.Failed;
        }

        if (installerRunning)
        {
            message = "에이전트 업데이트 설치 프로그램이 아직 실행 중입니다.";
            return SelfUpdateOutcome.Pending;
        }

        // 서비스가 설치 프로그램과 무관한 이유로 잠깐 재시작됐을 수 있다.
        // 설치 프로그램이 서비스를 멈추기 전에 실패로 보고하지 않도록 잠시 기다린다.
        if (elapsed < StartupGrace)
        {
            message = "에이전트 업데이트 설치 결과를 확인하는 중입니다.";
            return SelfUpdateOutcome.Pending;
        }

        message =
            "에이전트 업데이트 후 버전이 바뀌지 않았습니다. " +
            $"현재 {Display(currentVersion)}, 대상 {Display(pending.TargetVersion)}. " +
            "설치 로그를 확인한 뒤 다시 시도하세요.";
        return SelfUpdateOutcome.Failed;
    }

    public static bool VersionsEqual(string? left, string? right)
    {
        if (VersionGuard.TryParse(left, out var leftVersion) &&
            VersionGuard.TryParse(right, out var rightVersion))
        {
            return leftVersion == rightVersion;
        }

        var normalizedLeft = Normalize(left);
        var normalizedRight = Normalize(right);
        return normalizedLeft is not null &&
               normalizedRight is not null &&
               string.Equals(normalizedLeft, normalizedRight, StringComparison.OrdinalIgnoreCase);
    }

    private static string Display(string? version)
    {
        var normalized = Normalize(version);
        if (normalized is not null) return normalized;
        return string.IsNullOrWhiteSpace(version) ? "알 수 없음" : version;
    }

    private static string? Normalize(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return null;
        var normalized = VersionGuard.Normalize(version);
        return string.IsNullOrWhiteSpace(normalized) ? null : normalized;
    }
}
