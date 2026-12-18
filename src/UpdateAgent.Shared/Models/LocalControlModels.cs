namespace UpdateAgent.Shared.Models;

/// <summary>학생용 앱이 서비스에 보내는 로컬 제어 요청 종류.</summary>
public static class LocalControlActions
{
    public const string StartUpdate = "start-update";

    /// <summary>오버레이 긴급 중단 단축키가 서비스에 보내는 요청.</summary>
    public const string CancelUpdate = "cancel-update";

    /// <summary>CLI가 서비스 러너에 협력적 취소를 요청할 때 사용하는 액션(예약 재부팅까지 지우는 강제 중단과 구분).</summary>
    public const string RequestCancel = "request-cancel";

    /// <summary>CLI가 서비스 러너에 수동 일시중지를 요청할 때 사용하는 액션.</summary>
    public const string PauseUpdate = "pause-update";

    /// <summary>학생용 앱/트레이가 서비스 러너에 수동 재개를 요청할 때 사용하는 액션.</summary>
    public const string ResumeUpdate = "resume-update";

    /// <summary>Windows 자체 업데이트를 OS별 숨은 최대 기간까지 일시중지한다.</summary>
    public const string PauseWindowsUpdate = "pause-windows-update";

    /// <summary>Windows 자체 업데이트 일시중지를 해제한다.</summary>
    public const string ResumeWindowsUpdate = "resume-windows-update";

    /// <summary>상태 앱에서 Windows 자동 로그온 계정/암호를 설정한다.</summary>
    public const string ConfigureAutoLogon = "configure-auto-logon";

    /// <summary>상태 앱에서 Windows 자동 로그온 설정을 해제한다.</summary>
    public const string ClearAutoLogon = "clear-auto-logon";

    /// <summary>상태 앱/트레이가 LabManager 연결 상태를 조회하는 읽기 전용 요청.</summary>
    public const string GetStatus = "get-status";

    /// <summary>트레이가 셀프 업데이트 확인 요청에 대한 사용자 답변을 서비스에 전달한다.</summary>
    public const string AnswerSelfUpdate = "answer-self-update";

    /// <summary>트레이에서 LabManager 서버 주소를 설정한다. 빈 주소는 서버 연결 해제(로컬 전용)를 뜻한다.</summary>
    public const string SetLabManagerUrl = "set-labmanager-url";

    /// <summary>에이전트 설치 로그와 서비스 로그를 제거한다. target이 비어 있으면 모든 로그를 제거한다.</summary>
    public const string ClearLogs = "clear-logs";

    /// <summary>앱(에이전트) 자동 업데이트 승인 옵션을 설정한다. 기본값은 승인이다.</summary>
    public const string SetAutoApproveAppUpdate = "set-auto-approve-app-update";

    /// <summary>작업 상태를 바꾸지 않는 읽기 전용 요청인지 확인한다(불필요한 즉시 체크인 방지).</summary>
    public static bool IsReadOnly(string action) =>
        string.Equals(action, GetStatus, StringComparison.OrdinalIgnoreCase);
}

/// <summary>LabManager 체크인 연결 상태 종류.</summary>
public enum LabManagerConnectionState
{
    Unknown,
    /// <summary>체크인이 꺼져 있거나 URL이 없어 서버와 통신하지 않는다.</summary>
    LocalOnly,
    /// <summary>URL은 있지만 아직 첫 체크인 성공 전이다.</summary>
    Waiting,
    /// <summary>최근 체크인이 성공했다.</summary>
    Connected,
    /// <summary>최근 체크인이 실패했거나 URL이 올바르지 않다.</summary>
    Offline,
}

/// <summary>서비스가 보고하는 LabManager 연결 상태 스냅샷.</summary>
public sealed record LabManagerConnectionStatus
{
    public LabManagerConnectionState State { get; init; } = LabManagerConnectionState.Unknown;
    public bool CheckInEnabled { get; init; }
    public string? LabManagerUrl { get; init; }
    public DateTimeOffset? LastSuccess { get; init; }
    public DateTimeOffset? LastFailureAt { get; init; }
    public int ConsecutiveFailures { get; init; }
    public string? LastError { get; init; }
}

/// <summary>연결 상태 판정 규칙. OS/네트워크에 의존하지 않아 테스트에서 같은 결과를 낸다.</summary>
public static class LabManagerConnectionResolver
{
    public static LabManagerConnectionState Resolve(
        bool checkInEnabled,
        bool hasConfiguredUrl,
        bool hasValidUrl,
        DateTimeOffset? lastSuccess,
        int consecutiveFailures,
        DateTimeOffset? now = null,
        int staleSeconds = 90)
    {
        if (!checkInEnabled || !hasConfiguredUrl) return LabManagerConnectionState.LocalOnly;
        if (!hasValidUrl || consecutiveFailures > 0) return LabManagerConnectionState.Offline;
        if (lastSuccess is null) return LabManagerConnectionState.Waiting;
        if (now.HasValue && staleSeconds > 0 && now.Value - lastSuccess.Value >= TimeSpan.FromSeconds(staleSeconds))
        {
            return LabManagerConnectionState.Offline;
        }

        return LabManagerConnectionState.Connected;
    }
}

/// <summary>학생용 상태 앱 → 서비스 로컬 제어 요청.</summary>
public sealed record LocalControlRequest
{
    public string Action { get; init; } = "";

    /// <summary>Maestro를 수동 복구 모드로 전환하고 학생이 확인했는지.</summary>
    public bool MaestroConfirmed { get; init; }

    /// <summary>
    /// 학생이 수동 시작 전 선택한 옵션. 없으면 서비스에 캐시된 정책을 그대로 사용한다.
    /// </summary>
    public ManualUpdateOptions? Options { get; init; }

    /// <summary>AnswerSelfUpdate 요청의 대상 확인 요청 ID.</summary>
    public string? SelfUpdateRequestId { get; init; }

    /// <summary>AnswerSelfUpdate 요청의 사용자 승인 여부.</summary>
    public bool SelfUpdateApproved { get; init; }

    /// <summary>ConfigureAutoLogon 요청의 계정/암호. 서비스는 저장 후 응답에 암호를 싣지 않는다.</summary>
    public AutoLogonCommandPayload? AutoLogon { get; init; }

    /// <summary>SetLabManagerUrl 요청의 새 LabManager 주소. null/빈 문자열이면 서버 연결 해제(로컬 전용).</summary>
    public string? LabManagerUrl { get; init; }

    /// <summary>ClearLogs 요청의 제거 대상. "agent" 또는 "installer" 또는 비어 있음(모든 로그).</summary>
    public string? LogTarget { get; init; }

    /// <summary>SetAutoApproveAppUpdate 요청의 새 값. 앱 자동 업데이트를 승인할지.</summary>
    public bool? AutoApproveAppUpdate { get; init; }
}

/// <summary>서비스 → 학생용 상태 앱 로컬 제어 응답.</summary>
public sealed record LocalControlResponse
{
    public bool Success { get; init; }
    public string Message { get; init; } = "";
    public string? JobId { get; init; }

    /// <summary>GetStatus 응답에서만 채워지는 LabManager 연결 상태.</summary>
    public LabManagerConnectionStatus? Connection { get; init; }

    /// <summary>
    /// GetStatus 응답에서만 채워지는 보류 중인 셀프 업데이트 확인 요청.
    /// 트레이가 이를 보고 사용자에게 확인을 묻는다.
    /// </summary>
    public SelfUpdateConfirmationInfo? SelfUpdateConfirmation { get; init; }

    /// <summary>GetStatus 응답에서만 채워지는 현재 작업 상태 이름. 작업이 없으면 null이다.</summary>
    public string? ActiveJobState { get; init; }

    /// <summary>GetStatus 응답에서만 채워지는 Windows 자체 업데이트 일시중지 종료 시각.</summary>
    public DateTimeOffset? WindowsUpdatePausedUntil { get; init; }

    /// <summary>GetStatus 응답에서만 채워지는 이 PC의 숨은 최대 일시중지 일수.</summary>
    public int? WindowsUpdateMaxPauseDays { get; init; }

    /// <summary>현재 Windows 자동 로그온 설정 상태. 비밀번호는 포함하지 않는다.</summary>
    public AutoLogonInfo? AutoLogon { get; init; }

    /// <summary>GetStatus 응답에서만 채워지는 앱 자동 업데이트 승인 옵션의 현재 값.</summary>
    public bool? AutoApproveAppUpdate { get; init; }

    /// <summary>
    /// 클라이언트 파이프 연결 자체가 실패했음을 나타낸다. 서버 응답 시간 초과와 구분해
    /// 호출자가 "서비스 없음"으로 폴백해도 되는지 판단할 수 있게 한다.
    /// </summary>
    public bool ConnectionFailed { get; init; }
}

/// <summary>서비스가 사용자에게 확인을 기다리는 셀프 업데이트 요청.</summary>
public sealed record SelfUpdateConfirmationInfo
{
    public required string RequestId { get; init; }
    public string Version { get; init; } = "";
    public DateTimeOffset IssuedAt { get; init; } = UpdateAgent.Guards.UtcClock.Now;

    /// <summary>이 시각까지 응답이 없으면 업데이트를 보류한다.</summary>
    public DateTimeOffset ExpiresAt { get; init; }
}
