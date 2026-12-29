using System.Text.Json;
using UpdateAgent.LabManager.Services;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.LabManager.Models;

/// <summary>여러 PC에 동시에 업데이트 작업을 배정한다.</summary>
public sealed record StartJobsRequest
{
    public IReadOnlyList<string> AgentIds { get; init; } = [];

    /// <summary>JSON 본문이 null이어도 500 대신 명확한 400으로 거부할 수 있게 한다.</summary>
    public bool HasTargets => AgentIds is { Count: > 0 };

    /// <summary>비어 있으면 서버에 저장된 기본 정책을 사용한다.</summary>
    public UpdatePolicy? Policy { get; init; }

    /// <summary>교사가 Maestro 복원 보호 해제를 확인했는지.</summary>
    public bool MaestroConfirmed { get; init; }

    public string ConfirmedBy { get; init; } = "teacher";
    public string? Note { get; init; }

    /// <summary>전달한 정책을 선택한 PC의 기본값으로 저장할지 여부.</summary>
    public bool SaveAsAgentPolicy { get; init; }

    /// <summary>
    /// 예약 시작 시각(UTC 오프셋 포함 ISO 8601). null이면 기존처럼 즉시 시작한다.
    /// 미래 시각이어야 하며, 유지보수 창이 설정된 정책이면 그 창 안의 시각이어야 한다.
    /// 첫 배치를 포함한 모든 StartJob을 이 시각부터 서버가 발급한다.
    /// </summary>
    public DateTimeOffset? ScheduledStartAt { get; init; }

    /// <summary>
    /// 작업 추적용 상관관계 ID. 비어 있거나 형식이 잘못되면 서버가 발급한다.
    /// 토큰이 아니라 임의의 식별자이므로 명령 payload와 감사 로그에만 사용한다.
    /// </summary>
    public string? CorrelationId { get; init; }
}

public sealed record StartJobsResponse
{
    public IReadOnlyList<string> JobIds { get; init; } = [];
    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>OS에 맞지 않아 자동으로 조정된 옵션 설명.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>전체 배치 수. 배치 옵션을 쓰지 않으면 1이다.</summary>
    public int TotalBatches { get; init; } = 1;

    /// <summary>요청 즉시 명령이 발급된 배치 수.</summary>
    public int DispatchedBatches { get; init; } = 1;

    /// <summary>서버가 이후에 전송할 예약 배치 수.</summary>
    public int PendingBatches { get; init; }

    /// <summary>예약 시작으로 등록된 경우 그 시작 시각(UTC). 즉시 시작이면 null.</summary>
    public DateTimeOffset? ScheduledStartAt { get; init; }

    /// <summary>요청 전체에 부여한 상관관계 ID. 실패 응답에는 비어 있다.</summary>
    public string CorrelationId { get; init; } = "";

    /// <summary>생성된 작업별 상관관계 ID. 작업 ID와 1:1이다.</summary>
    public IReadOnlyList<JobCorrelation> JobCorrelations { get; init; } = [];
}

/// <summary>작업 ID와 상관관계 ID의 짝.</summary>
public sealed record JobCorrelation(string JobId, string CorrelationId);

/// <summary>PC별로 저장된 업데이트 옵션의 현재 상태.</summary>
public sealed record AgentPolicyResponse
{
    public required string AgentId { get; init; }
    public required UpdatePolicy Policy { get; init; }
    public bool HasOverride { get; init; }
    public string Source { get; init; } = "기본 정책";
    public OsInfo? Os { get; init; }
}

public sealed record AgentPolicySummary
{
    public required string AgentId { get; init; }
    public bool HasOverride { get; init; }
    public string Source { get; init; } = "기본 정책";
}

public sealed record UpdateAgentPolicyRequest
{
    public required UpdatePolicy Policy { get; init; }
}

public sealed record CommandRequest
{
    public CommandType Type { get; init; }
    public JsonElement? Payload { get; init; }
}

/// <summary>
/// 교사 PC에서 Windows 자동 로그온 계정/암호를 입력받아 에이전트로 한 번만 전달한다.
/// 서버는 암호를 평문으로 저장하지 않고 DPAPI 보호 payload로 배달 전까지만 보관한다.
/// </summary>
public sealed record ConfigureAutoLogonRequest
{
    public string? UserName { get; init; }
    public string? Domain { get; init; }
    public string? Password { get; init; }

    /// <summary>
    /// 이미 자동 로그온이 설정된 PC에서 계정이 같으면 암호 입력을 생략한다.
    /// 계정이 다르거나 아직 설정되지 않은 PC에는 여전히 암호가 필요하다.
    /// </summary>
    public bool SkipIfConfigured { get; init; }
}

public sealed record RebootRequest
{
    public int DelaySeconds { get; init; } = 60;
    public string Reason { get; init; } = "교사 요청에 의한 재부팅";
}

public sealed record ShutdownRequest
{
    public int DelaySeconds { get; init; } = 60;
    public string Reason { get; init; } = "교사 요청에 의한 종료";
}

public sealed record MaestroRestoreRequest
{
    public bool StateSaved { get; init; }
    public bool ProtectionRestored { get; init; }
}

public sealed record OverviewResponse
{
    public int AgentCount { get; init; }
    public int OnlineCount { get; init; }
    public int BusyCount { get; init; }
    public int ActiveJobs { get; init; }
    public int CompletedJobs { get; init; }
    public int FailedJobs { get; init; }
    public DateTimeOffset ServerTime { get; init; } = UtcTimestamps.Now;
    /// <summary>오래됨 판정의 기준 시각. 구 버전 서버는 보내지 않는다.</summary>
    public DateTimeOffset? SnapshotAt { get; init; }
    /// <summary>마지막 체크인이 기준 간격을 초과한 에이전트 수.</summary>
    public int StaleCount { get; init; }
    /// <summary>오래됨 판정에 사용한 기준 간격(초). 서버 설정이 단일 출처다.</summary>
    public int StaleThresholdSeconds { get; init; } = UpdateAgent.LabManager.Live.LiveSnapshot.StaleThresholdSeconds;
}

public sealed record WakeResponse
{
    public required IReadOnlyList<Services.WakeResult> Results { get; init; }
}

/// <summary>선택한 에이전트에 원격 업데이트를 지시하는 요청.</summary>
public sealed record AgentUpdateRequest
{
    public IReadOnlyList<string> AgentIds { get; init; } = [];

    /// <summary>
    /// 에이전트 설치 전에 로그온 사용자에게 확인할지 여부.
    /// null이면 확인을 요구하고, false를 명시한 경우에만 무인 설치를 지시한다.
    /// </summary>
    public bool? RequireUserConfirmation { get; init; }
}

/// <summary>에이전트 원격 업데이트 발급 결과.</summary>
public sealed record AgentUpdateResponse
{
    public string LatestVersion { get; init; } = "";
    public string? AssetName { get; init; }
    public IReadOnlyList<AgentUpdateResult> Results { get; init; } = [];
}

/// <summary>PC 한 대의 원격 업데이트 발급 결과.</summary>
public sealed record AgentUpdateResult
{
    public required string AgentId { get; init; }
    public string? MachineName { get; init; }
    /// <summary>queued(발급됨) 또는 skipped(건너뜀).</summary>
    public required string Status { get; init; }
    public string Message { get; init; } = "";
    public string? CommandId { get; init; }
}

/// <summary>선택된 학생 PC에 예약 전원 규칙을 배포한다.</summary>
public sealed record PowerScheduleRequest
{
    public IReadOnlyList<PowerScheduleRule> Rules { get; init; } = [];

    /// <summary>
    /// true면 기존 규칙을 교체하고 false면 병합한다. 교실 프리셋과 같은 기본값(true)을
    /// 사용해 API 소비자가 병합/교체를 혼동하지 않게 한다.
    /// </summary>
    public bool Overwrite { get; init; } = true;
}

/// <summary>교실 프리셋을 적용한다. AgentIds가 비면 등록된 모든 에이전트에 적용한다.</summary>
public sealed record PowerProfileRequest
{
    public string Profile { get; init; } = "";
    public IReadOnlyList<string> AgentIds { get; init; } = [];
    public bool Overwrite { get; init; } = true;
}

/// <summary>명단 CSV의 각 행에 있는 MAC으로 깨우기 패킷을 전송한다.</summary>
public sealed record RosterWakeRequest
{
    public string Csv { get; init; } = "";
}
