namespace UpdateAgent.Shared.Models;

/// <summary>Windows Update 분류.</summary>
public enum UpdateCategory
{
    Other = 0,
    Security = 1,
    Critical = 2,
    Important = 3,
    Moderate = 4,
    Low = 5,
    Unspecified = 6,
    Definition = 7,
    Driver = 8,
    FeaturePack = 9,
    ServicePack = 10,
    Upgrade = 11,
}

/// <summary>업데이트 작업의 상태. LabManager가 원본이며 에이전트 로컬 저장소는 캐시다.</summary>
public enum UpdateJobState
{
    Pending = 0,
    Preflight = 1,
    Scanning = 2,
    Downloading = 3,
    Installing = 4,
    PendingReboot = 5,
    Rebooting = 6,
    Paused = 7,
    Completed = 8,
    Failed = 9,
    Cancelled = 10,
}

/// <summary>에이전트가 대시보드에 보고하는 현재 상태.</summary>
public enum AgentState
{
    Offline = 0,
    Online = 1,
    Idle = 2,
    Busy = 3,
    Paused = 4,
    Rebooting = 5,
    NeedsAttention = 6,
    Error = 7,
}

public enum CommandType
{
    Ping = 0,
    StartJob = 1,
    PauseJob = 2,
    ResumeJob = 3,
    CancelJob = 4,
    ScanNow = 5,
    Reboot = 6,
    UnlockInput = 7,
    Shutdown = 8,
    Wake = 9,
    ApplyPolicy = 10,
    RefreshInventory = 11,
    // 아래 값은 기존 숫자 값을 바꾸지 않고 뒤에 추가한다(DB commands.type 호환).
    ApplyPowerSchedule = 12,
    ClearPowerSchedule = 13,
    UpdateAgent = 14,
    // 설치된 업데이트 목록 확인/제거. 구버전 에이전트는 지원 목록으로 게이트한다.
    ListInstalledUpdates = 15,
    RemoveInstalledUpdates = 16,
    // Windows 자체 업데이트 일시중지/재개. 작업 일시중지와는 별개로 기기 설정을 바꾼다.
    PauseWindowsUpdate = 17,
    ResumeWindowsUpdate = 18,
    // Windows 부팅 자동 로그온(Winlogon) 설정/해제. 암호는 LSA 비밀 + DPAPI로만 보관한다.
    ConfigureAutoLogon = 19,
    ClearAutoLogon = 20,
    // 에이전트 서비스 재시작과 진단 수집. 구버전 에이전트는 지원 목록으로 게이트한다.
    RestartAgentService = 21,
    CollectDiagnostics = 22,
}

public enum CommandStatus
{
    Pending = 0,
    Delivered = 1,
    Succeeded = 2,
    Failed = 3,
    Expired = 4,
    Rejected = 5,
}

/// <summary>일시중지 이유. 사용자가 로그온했거나 교사가 수동으로 멈춘 경우를 구분한다.</summary>
public enum PauseReason
{
    None = 0,
    UserLoggedOn = 1,
    Manual = 2,
    WuBusy = 3,
    RestoreRisk = 4,
    PreflightBlocked = 5,
    WaitingForNetwork = 6,
    /// <summary>유지보수 창이 종료되어 서버가 자동으로 일시정지했다. 교사가 재개할 때까지 유지한다.</summary>
    MaintenanceWindow = 7,
}

public enum PreflightStatus
{
    Pass = 0,
    Warn = 1,
    Block = 2,
}

public enum MaestroVerificationStatus
{
    Unknown = 0,
    NotInstalled = 1,
    ManualConfirmationRequired = 2,
    Confirmed = 3,
    MarkerVerified = 4,
    VerificationFailed = 5,
}

public enum UpdateItemState
{
    Pending = 0,
    Downloading = 1,
    Downloaded = 2,
    Installing = 3,
    Installed = 4,
    Failed = 5,
    Skipped = 6,
    Cancelled = 7,
}

public enum RebootPolicy
{
    Auto = 0,
    Never = 1,
}

public enum OverlayMode
{
    /// <summary>전체화면 검은 오버레이 + 중앙 진행바 (기본). 마우스/키보드를 차단한다.</summary>
    FullOverlay = 0,

    /// <summary>오버레이 없이 트레이/원격으로만 진행 표시.</summary>
    Hidden = 1,

    /// <summary>화면을 잠그지 않고 오른쪽 위에 큰 진행 알림판만 표시. 입력은 막지 않는다.</summary>
    NotificationPanel = 2,
}
