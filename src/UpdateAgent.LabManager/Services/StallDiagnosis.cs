using UpdateAgent.Guards;
using UpdateAgent.LabManager.Storage;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.LabManager.Services;

/// <summary>정체 원인 진단의 심각도. 정렬은 심각한 항목이 먼저 오도록 이 순서를 쓴다.</summary>
public enum DiagnosisSeverity
{
    Info = 0,
    Warning = 1,
    Critical = 2,
}

/// <summary>교사에게 보여줄 진단 항목 한 건.</summary>
public sealed record DiagnosisFinding
{
    public required string Code { get; init; }
    public DiagnosisSeverity Severity { get; init; }

    /// <summary>한 줄 제목. 화면에서 강조한다.</summary>
    public required string Title { get; init; }

    /// <summary>왜 그렇게 판단했는지에 대한 근거(수치·시각 포함).</summary>
    public required string Detail { get; init; }

    /// <summary>교사가 다음에 할 일. 없으면 null.</summary>
    public string? Action { get; init; }
}

/// <summary>
/// "이 PC의 작업이 왜 멈췄는가"를 서버에 이미 있는 데이터(체크인, 작업 요약, 명령)만으로
/// 판정한다. 추측을 줄이기 위해 확인할 수 없는 값은 진단하지 않고, 확인된 사실만 남긴다.
/// </summary>
public static class StallDiagnosis
{
    /// <summary>체크인 주기(30초)의 두 배가 넘으면 연결이 끊긴 것으로 본다.</summary>
    public static readonly TimeSpan OfflineThreshold = TimeSpan.FromMinutes(2);

    /// <summary>진행 단계가 이 시간 넘게 갱신되지 않으면 주의로 표시한다.</summary>
    public static readonly TimeSpan StaleJobWarning = TimeSpan.FromMinutes(20);

    /// <summary>한 시간 넘게 갱신이 없으면 심각으로 표시한다.</summary>
    public static readonly TimeSpan StaleJobCritical = TimeSpan.FromMinutes(60);

    /// <summary>대기 명령이 이 시간 넘게 전달되지 않으면 체크인 경로를 의심한다.</summary>
    public static readonly TimeSpan PendingCommandWarning = TimeSpan.FromMinutes(5);

    /// <summary>전달된 명령의 결과가 이 시간 넘게 없으면 실행 정체를 의심한다.</summary>
    public static readonly TimeSpan DeliveredCommandWarning = TimeSpan.FromMinutes(30);

    public static IReadOnlyList<DiagnosisFinding> Analyze(
        AgentRecord agent,
        LabJobRecord? job,
        IReadOnlyList<AgentCommand> commands,
        DateTimeOffset now)
    {
        var findings = new List<DiagnosisFinding>();
        var summary = job?.Summary;
        var active = summary is not null && !summary.IsTerminal;
        var policy = job?.Detail?.Policy ?? UpdatePolicy.Default;
        var telemetry = agent.Telemetry;

        var sinceSeen = NonNegative(now - agent.LastSeen);
        if (!agent.Online || sinceSeen > OfflineThreshold)
        {
            findings.Add(new DiagnosisFinding
            {
                Code = "agent-offline",
                Severity = active ? DiagnosisSeverity.Critical : DiagnosisSeverity.Warning,
                Title = active ? "작업 중 에이전트 연결 끊김" : "에이전트 오프라인",
                Detail = $"마지막 체크인이 {Humanize(sinceSeen)} 전입니다(기준 {Humanize(OfflineThreshold)}).",
                Action = "PC 전원·네트워크·UpdateAgentService 상태를 확인하고, 필요하면 진단을 수집하세요.",
            });
        }
        else if (agent.Agent.ServiceAlive == false)
        {
            findings.Add(new DiagnosisFinding
            {
                Code = "service-stopped",
                Severity = DiagnosisSeverity.Critical,
                Title = "에이전트 서비스 중지 신호",
                Detail = "체크인은 도착했지만 서비스가 살아 있지 않다고 보고했습니다.",
                Action = "서비스 재시작 명령을 보내거나 PC에서 UpdateAgentService 상태를 확인하세요.",
            });
        }

        if (telemetry.FreeDiskMb >= 0 && policy.MinimumFreeDiskMb > 0 &&
            telemetry.FreeDiskMb < policy.MinimumFreeDiskMb)
        {
            findings.Add(new DiagnosisFinding
            {
                Code = "disk-low",
                Severity = active ? DiagnosisSeverity.Critical : DiagnosisSeverity.Warning,
                Title = "디스크 여유 공간 부족",
                Detail = $"여유 공간 {telemetry.FreeDiskMb / 1024.0:F1} GB, 정책 최소 {policy.MinimumFreeDiskMb / 1024.0:F1} GB.",
                Action = "Windows Update 임시 파일과 오래된 설치 파일을 정리한 뒤 다시 시작하세요.",
            });
        }

        if (telemetry.WindowsUpdatePausedUntil is { } pausedUntil && pausedUntil > now)
        {
            findings.Add(new DiagnosisFinding
            {
                Code = "windows-update-paused",
                Severity = DiagnosisSeverity.Info,
                Title = "Windows Update 일시중지 중",
                Detail = $"{pausedUntil.ToLocalTime():yyyy-MM-dd HH:mm}까지 Windows Update가 일시중지되어 있습니다.",
                Action = "업데이트를 지금 받아야 하면 대시보드에서 WU 재개를 실행하세요.",
            });
        }

        AddCommandFindings(findings, commands, now);

        if (summary is null)
        {
            findings.Add(new DiagnosisFinding
            {
                Code = "no-job",
                Severity = DiagnosisSeverity.Info,
                Title = "진행 중인 작업 없음",
                Detail = "이 PC에 배정된 작업 기록이 없습니다.",
            });
            return Sort(findings);
        }

        if (!active)
        {
            findings.Add(new DiagnosisFinding
            {
                Code = "job-finished",
                Severity = DiagnosisSeverity.Info,
                Title = $"최근 작업 {summary.StateLabel}",
                Detail = $"{summary.Phase} · {TimeText(summary.UpdatedAt)} 갱신" +
                    (summary.CompletedAt is { } completed ? $" · {TimeText(completed)} 종료" : ""),
            });
            return Sort(findings);
        }

        if (summary.State == UpdateJobState.Paused)
        {
            findings.Add(new DiagnosisFinding
            {
                Code = "job-paused",
                Severity = DiagnosisSeverity.Warning,
                Title = "작업 일시중지",
                Detail = $"사유: {PauseReasonLabel(summary.PauseReason)}" +
                    (summary.PauseUntil is { } until ? $" · 재개 예정 {TimeText(until)}" : "") +
                    $" · {Humanize(NonNegative(now - summary.UpdatedAt))}째 유지",
                Action = "의도한 일시중지가 아니면 작업을 재개하세요.",
            });
        }

        if (summary.State is UpdateJobState.PendingReboot or UpdateJobState.Rebooting)
        {
            if (summary.RebootCount >= summary.MaxRebootCount && summary.MaxRebootCount > 0)
            {
                findings.Add(new DiagnosisFinding
                {
                    Code = "reboot-exhausted",
                    Severity = DiagnosisSeverity.Critical,
                    Title = "최대 재부팅 횟수 도달",
                    Detail = $"재부팅 {summary.RebootCount}/{summary.MaxRebootCount}회. 더 이상 자동 재부팅하지 않습니다.",
                    Action = "남은 업데이트를 확인하고 필요하면 정책의 최대 재부팅 횟수를 늘리세요.",
                });
            }

            if (!summary.PowerActionScheduled)
            {
                findings.Add(new DiagnosisFinding
                {
                    Code = "reboot-not-scheduled",
                    Severity = DiagnosisSeverity.Warning,
                    Title = "재부팅이 예약되지 않음",
                    Detail = "이 작업이 shutdown.exe로 예약한 재부팅이 없습니다. 다른 도구가 예약했거나 예약이 취소됐을 수 있습니다.",
                    Action = "PC의 재부팅 예약 상태를 확인하고, 필요하면 재부팅 명령을 보내세요.",
                });
            }
        }
        else if (summary.State is UpdateJobState.Preflight or UpdateJobState.Scanning
                 or UpdateJobState.Downloading or UpdateJobState.Installing)
        {
            var idle = NonNegative(now - summary.UpdatedAt);
            if (idle > StaleJobWarning)
            {
                findings.Add(new DiagnosisFinding
                {
                    Code = "job-stale",
                    Severity = idle > StaleJobCritical ? DiagnosisSeverity.Critical : DiagnosisSeverity.Warning,
                    Title = "작업 상태 갱신 정체",
                    Detail = $"{Humanize(idle)}째 갱신이 없습니다. 마지막 단계: {summary.Phase}" +
                        (summary.CurrentKb is { Length: > 0 } kb ? $" · {kb}" : ""),
                    Action = "에이전트 로그와 WUA 상태를 확인하고, 필요하면 진단을 수집하세요.",
                });
            }
        }

        if (policy.MaxRuntimeHours > 0 && summary.State != UpdateJobState.Paused)
        {
            var elapsed = NonNegative(now - summary.StartedAt);
            if (elapsed > TimeSpan.FromHours(policy.MaxRuntimeHours))
            {
                findings.Add(new DiagnosisFinding
                {
                    Code = "runtime-exceeded",
                    Severity = DiagnosisSeverity.Critical,
                    Title = "최대 실행 시간 초과",
                    Detail = $"{Humanize(elapsed)} 경과, 정책 상한 {policy.MaxRuntimeHours}시간.",
                    Action = "작업을 중단하고 원인을 확인한 뒤 다시 시작하세요.",
                });
            }
        }

        if (telemetry.WuBusy)
        {
            findings.Add(new DiagnosisFinding
            {
                Code = "wu-busy",
                Severity = DiagnosisSeverity.Warning,
                Title = "Windows Update가 다른 작업 중",
                Detail = "PC의 Windows Update가 사용 중이라 이 작업이 대기하고 있을 수 있습니다.",
                Action = "다른 업데이트가 끝날 때까지 기다리거나, 필요하면 작업을 일시중지하세요.",
            });
        }
        else if (telemetry.WuBusyProbeFailed)
        {
            findings.Add(new DiagnosisFinding
            {
                Code = "wu-busy-unknown",
                Severity = DiagnosisSeverity.Info,
                Title = "Windows Update 상태 확인 불가",
                Detail = "WUA 사용 여부를 조회하지 못했습니다. 정체 원인을 단정할 수 없습니다.",
            });
        }

        if (telemetry.RebootPending &&
            summary.State is not (UpdateJobState.PendingReboot or UpdateJobState.Rebooting))
        {
            findings.Add(new DiagnosisFinding
            {
                Code = "reboot-pending",
                Severity = DiagnosisSeverity.Warning,
                Title = "PC가 재부팅을 기다리는 중",
                Detail = "Windows가 재부팅 대기 상태라 설치가 진행되지 않을 수 있습니다.",
                Action = "작업을 재개하거나 재부팅한 뒤 다시 확인하세요.",
            });
        }

        if (!string.IsNullOrWhiteSpace(summary.LastError))
        {
            findings.Add(new DiagnosisFinding
            {
                Code = "last-error",
                Severity = DiagnosisSeverity.Warning,
                Title = "마지막 오류 기록",
                Detail = summary.LastError!,
                Action = "오류가 반복되면 진단을 수집해 로그를 확인하세요.",
            });
        }

        if (summary.RequiresMaestroAttention)
        {
            findings.Add(new DiagnosisFinding
            {
                Code = "maestro-attention",
                Severity = DiagnosisSeverity.Warning,
                Title = "Maestro 확인 필요",
                Detail = "작업은 끝났지만 Maestro 보호 상태 확인이 남아 있습니다.",
                Action = "작업 상세의 Maestro 확인 항목을 완료하세요.",
            });
        }

        if (summary.IsDryRun)
        {
            findings.Add(new DiagnosisFinding
            {
                Code = "dry-run",
                Severity = DiagnosisSeverity.Info,
                Title = "DRY RUN 작업",
                Detail = "실제 설치 없이 흐름만 검증하는 작업입니다.",
            });
        }

        if (findings.All(finding => finding.Severity == DiagnosisSeverity.Info))
        {
            findings.Add(new DiagnosisFinding
            {
                Code = "no-stall",
                Severity = DiagnosisSeverity.Info,
                Title = "현재 정체 징후 없음",
                Detail = $"마지막 갱신 {Humanize(NonNegative(now - summary.UpdatedAt))} 전 · 단계 {summary.Phase}.",
            });
        }

        return Sort(findings);
    }

    private static void AddCommandFindings(
        List<DiagnosisFinding> findings,
        IReadOnlyList<AgentCommand> commands,
        DateTimeOffset now)
    {
        var pending = commands
            .Where(command => command.Status == CommandStatus.Pending &&
                NonNegative(now - command.CreatedAt) > PendingCommandWarning)
            .ToList();
        if (pending.Count > 0)
        {
            var oldest = pending.Min(command => command.CreatedAt);
            findings.Add(new DiagnosisFinding
            {
                Code = "command-not-delivered",
                Severity = DiagnosisSeverity.Warning,
                Title = "명령이 에이전트에 전달되지 않음",
                Detail = $"대기 명령 {pending.Count}개, 가장 오래된 명령 {Humanize(NonNegative(now - oldest))} 경과.",
                Action = "에이전트 체크인 상태를 확인하고, 필요하면 명령을 취소한 뒤 다시 보내세요.",
            });
        }

        var delivered = commands
            .Where(command => command.Status == CommandStatus.Delivered &&
                NonNegative(now - command.CreatedAt) > DeliveredCommandWarning)
            .ToList();
        if (delivered.Count > 0)
        {
            var oldest = delivered.Min(command => command.CreatedAt);
            findings.Add(new DiagnosisFinding
            {
                Code = "command-result-missing",
                Severity = DiagnosisSeverity.Warning,
                Title = "명령 결과가 돌아오지 않음",
                Detail = $"전달된 명령 {delivered.Count}개, 가장 오래된 명령 {Humanize(NonNegative(now - oldest))} 경과.",
                Action = "에이전트 로그를 확인하세요. 이미 실행 중인 명령은 취소할 수 없습니다.",
            });
        }
    }

    private static IReadOnlyList<DiagnosisFinding> Sort(List<DiagnosisFinding> findings) =>
        findings.OrderByDescending(finding => finding.Severity).ToList();

    private static TimeSpan NonNegative(TimeSpan value) =>
        value < TimeSpan.Zero ? TimeSpan.Zero : value;

    private static string TimeText(DateTimeOffset value) =>
        value.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    private static string PauseReasonLabel(PauseReason reason) => reason switch
    {
        PauseReason.UserLoggedOn => "사용자 로그온",
        PauseReason.Manual => "교사가 일시중지",
        PauseReason.WuBusy => "Windows Update 사용 중",
        PauseReason.RestoreRisk => "복원 위험",
        PauseReason.PreflightBlocked => "사전 점검 차단",
        PauseReason.WaitingForNetwork => "네트워크 대기",
        PauseReason.MaintenanceWindow => "유지보수 시간 종료",
        _ => "알 수 없음",
    };

    /// <summary>경과 시간을 교사가 읽기 쉬운 한국어로 표시한다.</summary>
    public static string Humanize(TimeSpan value)
    {
        if (value < TimeSpan.FromMinutes(1)) return "1분 미만";
        if (value < TimeSpan.FromHours(1)) return $"{(int)value.TotalMinutes}분";
        if (value < TimeSpan.FromDays(1))
        {
            return $"{(int)value.TotalHours}시간 {(int)(value.TotalMinutes % 60)}분";
        }

        return $"{(int)value.TotalDays}일 {(int)(value.TotalHours % 24)}시간";
    }
}
