namespace UpdateAgent.Shared.Models;

/// <summary>대시보드/오버레이가 표시하는 작업 요약.</summary>
public sealed record JobSummary
{
    public required string JobId { get; init; }
    public string AgentId { get; init; } = "";
    public string AgentName { get; init; } = "";
    public UpdateJobState State { get; init; } = UpdateJobState.Pending;

    /// <summary>사용자에게 표시할 현재 단계 (한국어).</summary>
    public string Phase { get; init; } = "대기";

    public int ProgressPercent { get; init; }
    public int TotalItems { get; init; }
    public int CompletedItems { get; init; }
    public int InstalledItems { get; init; }
    public int FailedItems { get; init; }

    /// <summary>재부팅 후 WUA에서 다시 검색되어(롤백) 재설치한 항목 수.</summary>
    public int RolledBackItems { get; init; }

    /// <summary>
    /// 완료됐지만 실패/제외된 항목이 있어 교사 확인이 필요한지.
    /// 대시보드가 초록 "완료"만 표시해 부분 실패를 놓치지 않도록 한 곳에서 판정한다.
    /// </summary>
    public bool HasWarnings => State == UpdateJobState.Completed && FailedItems > 0;

    public int RebootCount { get; init; }
    public int MaxRebootCount { get; init; } = 5;

    /// <summary>업데이트 완료 후 다시 확인을 위해 수행한 추가 재부팅 횟수.</summary>
    public int RecheckCount { get; init; }

    /// <summary>
    /// 재부팅 직후 검색이 완료 후 재확인 회차인지. 재개 시 새 업데이트가 없으면 반복을 멈추는 데 사용한다.
    /// </summary>
    public bool RecheckPending { get; init; }

    /// <summary>
    /// 이 작업이 shutdown.exe로 예약한 재부팅이 아직 유효한지. 이미 다른 도구가 예약한
    /// 재부팅(1190)을 그대로 사용한 경우에는 false라서 취소 대상으로 삼지 않는다.
    /// </summary>
    public bool PowerActionScheduled { get; init; }

    /// <summary>
    /// 재부팅 후 이전에 설치된 항목이 WUA에서 다시 검색되는지(롤백) 확인해야 하는지.
    /// 재부팅 직후 첫 검색에서만 사용하고 소비한다.
    /// </summary>
    public bool RollbackCheckPending { get; init; }

    /// <summary>진행 없이 검색을 반복한 횟수. 작업 재시작 후에도 유지한다.</summary>
    public int PassesWithoutProgress { get; init; }

    /// <summary>
    /// 일시 오류로 작업 전체를 자동 재시도한 횟수. 재시작 후에도 유지해
    /// 같은 실패를 무한히 반복하지 않게 한다.
    /// </summary>
    public int AutoRetryCount { get; init; }

    public string? CurrentKb { get; init; }
    public string Message { get; init; } = "";

    /// <summary>
    /// 실제 설치가 아닌 시뮬레이션(--dry-run) 작업인지. 대시보드가 설치 완료로 오인하지 않게 표시한다.
    /// </summary>
    public bool IsDryRun { get; init; }

    public PauseReason PauseReason { get; init; }
    public DateTimeOffset? PauseUntil { get; init; }
    public DateTimeOffset StartedAt { get; init; } = UpdateAgent.Guards.UtcClock.Now;
    public DateTimeOffset UpdatedAt { get; init; } = UpdateAgent.Guards.UtcClock.Now;

    /// <summary>
    /// 에이전트가 보고한 원본 UpdatedAt. 서버 수신 시각으로 UpdatedAt을 덮어쓴 뒤에도
    /// 시간 순서 검증을 같은 시계로 수행하기 위해 보관한다.
    /// </summary>
    public DateTimeOffset? ReportedAt { get; init; }

    public DateTimeOffset? CompletedAt { get; init; }
    public string? LastError { get; init; }

    /// <summary>재부팅 후 복원 마커 검증을 통과했는지.</summary>
    public bool RestoreVerified { get; init; }

    /// <summary>완료 후 Maestro "현재 상태 저장 → 보호 시작" 확인이 필요한 상태인지.</summary>
    public bool RequiresMaestroAttention { get; init; }

    public bool IsTerminal =>
        UpdateAgent.Guards.JobStateRules.IsTerminal(State.ToString());

    public string StateLabel => State switch
    {
        UpdateJobState.Pending => "대기",
        UpdateJobState.Preflight => "사전 점검",
        UpdateJobState.Scanning => "검색 중",
        UpdateJobState.Downloading => "다운로드 중",
        UpdateJobState.Installing => "설치 중",
        UpdateJobState.PendingReboot => "재부팅 대기",
        UpdateJobState.Rebooting => "재부팅 중",
        UpdateJobState.Paused => "일시중지",
        UpdateJobState.Completed => "완료",
        UpdateJobState.Failed => "실패",
        UpdateJobState.Cancelled => "취소됨",
        _ => State.ToString(),
    };
}

/// <summary>작업 상세 (항목 포함).</summary>
public sealed record JobDetail
{
    public required JobSummary Summary { get; init; }
    public IReadOnlyList<JobItem> Items { get; init; } = [];
    public UpdatePolicy Policy { get; init; } = UpdatePolicy.Default;
    public IReadOnlyList<PreflightCheck> PreflightChecks { get; init; } = [];
    public MarkerVerificationResult? MarkerVerification { get; init; }
}

/// <summary>에이전트가 등록/체크인할 때 보내는 정보.</summary>
public sealed record AgentInfo
{
    public required string AgentId { get; init; }
    public string MachineName { get; init; } = Environment.MachineName;
    public string AgentVersion { get; init; } = UpdateAgentConstants.AgentVersion;

    /// <summary>
    /// 이 에이전트가 실행할 수 있는 명령 타입. 구버전 에이전트는 보내지 않으므로
    /// 서버는 새 명령 타입을 이 목록으로만 허용한다.
    /// </summary>
    public IReadOnlyList<CommandType> SupportedCommandTypes { get; init; } = [];

    public string? IpAddress { get; init; }
    public IReadOnlyList<string> MacAddresses { get; init; } = [];
    public OsInfo? Os { get; init; }
    public DateTimeOffset FirstSeen { get; init; } = UpdateAgent.Guards.UtcClock.Now;
    public DateTimeOffset LastSeen { get; init; } = UpdateAgent.Guards.UtcClock.Now;
    public AgentState State { get; init; } = AgentState.Online;
    public bool MaestroInstalled { get; init; }

    /// <summary>감지 오류로 설치 여부를 확인하지 못했는지. false를 "미설치"로 단정하지 않는다.</summary>
    public bool MaestroDetectionFailed { get; init; }

    public bool IsLaptop { get; init; }

    /// <summary>노트북 여부 조회 실패 여부.</summary>
    public bool LaptopDetectionFailed { get; init; }

    public bool HasBattery { get; init; }
    public int FreeDiskMb { get; init; }

    /// <summary>
    /// 허용 목록에 있는 비밀성이 없는 설정만으로 계산한 구성 지문.
    /// 설정을 읽거나 파싱하지 못하면 null이며 서버는 이를 확인 불가로 취급한다.
    /// </summary>
    public string? ConfigFingerprint { get; init; }

    /// <summary>
    /// 구성 지문을 신뢰할 수 없는 경우. 이 필드를 보내지 않는 이전 에이전트도
    /// 확인 불가로 취급되도록 기본값은 true이다.
    /// </summary>
    public bool ConfigFingerprintUnavailable { get; init; } = true;

    /// <summary>
    /// 체크인을 직접 보낼 수 있는 실행 중 서비스의 자체 표시. 체크인이 없으면
    /// 서버가 오래됨(이탈)으로 판단하며, 이 필드로 정지 신호를 위조하지 않는다.
    /// </summary>
    public bool? ServiceAlive { get; init; }
}

/// <summary>에이전트의 주기적 상태 보고.</summary>
public sealed record AgentTelemetry
{
    public required string AgentId { get; init; }
    public DateTimeOffset Timestamp { get; init; } = UpdateAgent.Guards.UtcClock.Now;
    public AgentState State { get; init; } = AgentState.Online;
    public JobSummary? CurrentJob { get; init; }
    public JobDetail? CurrentJobDetail { get; init; }
    public string? CurrentPhase { get; init; }
    public bool UserLoggedOn { get; init; }

    /// <summary>WTS 세션 조회 실패 여부. false를 "사용자 없음"으로 단정하지 않는다.</summary>
    public bool UserSessionProbeFailed { get; init; }

    public IReadOnlyList<string> LoggedOnUsers { get; init; } = [];
    public bool WuBusy { get; init; }

    /// <summary>WUA 사용 중 여부를 확인하지 못했는지. false를 "유휴"로 단정하지 않는다.</summary>
    public bool WuBusyProbeFailed { get; init; }

    public bool RebootPending { get; init; }

    /// <summary>재부팅 대기 여부를 확인하지 못했는지. false를 "대기 아님"으로 단정하지 않는다.</summary>
    public bool RebootPendingProbeFailed { get; init; }

    /// <summary>Windows 자체 업데이트 일시중지 종료 시각. 일시중지가 아니면 null이다.</summary>
    public DateTimeOffset? WindowsUpdatePausedUntil { get; init; }

    /// <summary>이 PC의 Windows가 허용하는 숨은 최대 일시중지 일수.</summary>
    public int? WindowsUpdateMaxPauseDays { get; init; }

    /// <summary>Windows 부팅 자동 로그온 설정 상태. 비밀번호는 보고하지 않는다.</summary>
    public AutoLogonInfo? AutoLogon { get; init; }

    public MaestroDetectionResult? Maestro { get; init; }

    /// <summary>
    /// 방금 확인한 설치 업데이트 스냅샷. 매 체크인에 싣지 않고 서버가 수령을 확정하면
    /// 에이전트가 지우므로 이 값은 한 번만 전달되는 것이 원칙이다.
    /// </summary>
    public InstalledUpdatesSnapshot? InstalledUpdates { get; init; }
    public int FreeDiskMb { get; init; }
    public bool OnAcPower { get; init; } = true;
    public string? LastError { get; init; }
}

/// <summary>LabManager가 발급하는 원격 명령.</summary>
public sealed record AgentCommand
{
    public required string CommandId { get; init; }
    public required string AgentId { get; init; }
    public CommandType Type { get; init; }
    public string PayloadJson { get; init; } = "{}";
    public CommandStatus Status { get; init; } = CommandStatus.Pending;
    public string IssuedBy { get; init; } = "system";
    public DateTimeOffset CreatedAt { get; init; } = UpdateAgent.Guards.UtcClock.Now;
    public DateTimeOffset ExpiresAt { get; init; } = UpdateAgent.Guards.UtcClock.Now.AddHours(24);
    public string? ResultMessage { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
}

/// <summary>명령 실행 결과.</summary>
public sealed record CommandResult
{
    public required string CommandId { get; init; }
    public required string AgentId { get; init; }
    public bool Success { get; init; }
    public string Message { get; init; } = "";
    public DateTimeOffset CompletedAt { get; init; } = UpdateAgent.Guards.UtcClock.Now;
}

/// <summary>에이전트 → LabManager 체크인 요청.</summary>
public sealed record AgentCheckInRequest
{
    public required AgentInfo Agent { get; init; }
    public required AgentTelemetry Telemetry { get; init; }
    public IReadOnlyList<CommandResult> CommandResults { get; init; } = [];
    public DateTimeOffset SentAt { get; init; } = UpdateAgent.Guards.UtcClock.Now;
}

/// <summary>
/// 서버가 명령 결과를 각각 수락했는지 알려주는 응답 항목.
/// 거부된 결과도 에이전트 큐에서 제거해야 중복 재전송으로 명령 대기열이 막히지 않는다.
/// </summary>
public sealed record CommandResultOutcome
{
    public required string CommandId { get; init; }
    public bool Accepted { get; init; }
}

/// <summary>LabManager → 에이전트 체크인 응답.</summary>
public sealed record AgentCheckInResponse
{
    public DateTimeOffset ServerTime { get; init; } = UpdateAgent.Guards.UtcClock.Now;
    public IReadOnlyList<AgentCommand> Commands { get; init; } = [];
    public UpdatePolicy? Policy { get; init; }
    public bool MaestroManualConfirmationRequired { get; init; } = true;
    public string? Notice { get; init; }

    /// <summary>
    /// 결과 ID별 서버 처리 여부. 이전 서버는 보내지 않으므로 기본값은 빈 목록이다.
    /// 비어 있으면 제출한 결과 전체를 ack 처리한다.
    /// </summary>
    public IReadOnlyList<CommandResultOutcome> CommandResultOutcomes { get; init; } = [];

    /// <summary>
    /// 서버가 저장한 설치 업데이트 스냅샷의 확인 시각. 에이전트는 이 값 이상을 확정하면
    /// 대기 중인 스냅샷을 지운다. 이전 서버는 보내지 않으므로 null이다.
    /// </summary>
    public DateTimeOffset? InstalledUpdatesSnapshotScannedAt { get; init; }
}

/// <summary>StartJob 명령의 payload.</summary>
public sealed record StartJobCommandPayload
{
    /// <summary>LabManager가 미리 발급한 작업 ID. 비어 있으면 에이전트가 생성한다.</summary>
    public string? JobId { get; init; }

    public UpdatePolicy Policy { get; init; } = UpdatePolicy.Default;
    public bool MaestroConfirmed { get; init; }
    public string ConfirmedBy { get; init; } = "teacher";

    /// <summary>작업 추적용 상관관계 ID. 에이전트는 무시해도 된다.</summary>
    public string? CorrelationId { get; init; }
}

/// <summary>
/// 작업 일시정지 명령 본문. reason이 maintenanceWindow면 유지보수 창 종료로 인한
/// 서버 자동 일시정지다. 기존 서버가 보내는 빈 본문({})은 교사 수동 일시정지로 해석한다.
/// </summary>
public sealed record PauseJobCommandPayload
{
    public PauseReason Reason { get; init; } = PauseReason.Manual;

    /// <summary>작업 추적용 상관관계 ID. 에이전트는 무시해도 된다.</summary>
    public string? CorrelationId { get; init; }
}

/// <summary>작업 중단 명령 본문. Force=true면 예약 재부팅·남은 업데이트·오버레이 잠금을 즉시 해제한다.</summary>
public sealed record CancelJobCommandPayload
{
    public bool Force { get; init; }

    /// <summary>작업 추적용 상관관계 ID. 에이전트는 무시해도 된다.</summary>
    public string? CorrelationId { get; init; }
}

public sealed record RebootCommandPayload
{
    public int DelaySeconds { get; init; } = 60;
    public string Reason { get; init; } = "교사 요청에 의한 재부팅";
}

public sealed record ShutdownCommandPayload
{
    public int DelaySeconds { get; init; } = 60;
    public string Reason { get; init; } = "교사 요청에 의한 종료";
}

/// <summary>서버가 최신 에이전트 설치 파일 설치를 지시하는 원격 업데이트 payload.</summary>
public sealed record AgentUpdateCommandPayload
{
    /// <summary>적용할 에이전트 버전(v 접두사 없음).</summary>
    public required string Version { get; init; }

    /// <summary>
    /// 설치 전에 로그온한 사용자에게 확인을 받을지 여부. true면 승인 후에만 설치하고,
    /// 거절/미응답이면 보류한다. 로그온 사용자가 없으면 확인 없이 설치한다.
    /// </summary>
    public bool RequireUserConfirmation { get; init; }

    /// <summary>GitHub 릴리스 에이전트 Setup 설치 파일 다운로드 주소.</summary>
    public required string DownloadUrl { get; init; }

    /// <summary>설치 파일 SHA-256(16진수). 서버가 릴리스 자산을 아는 경우에만 보낸다.</summary>
    public string? Sha256 { get; init; }

    /// <summary>설치 파일 크기(바이트). 있으면 다운로드 후 검증한다.</summary>
    public long? SizeBytes { get; init; }
}
