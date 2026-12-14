using UpdateAgent.Guards;
using UpdateAgent.LabManager.Live;
using UpdateAgent.LabManager.Storage;
using UpdateAgent.Shared.Compatibility;
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;

namespace UpdateAgent.LabManager.Services;

/// <summary>체크인 처리 결과. 상태 코드와 응답 본문을 분리해 테스트에서도 확인할 수 있다.</summary>
public sealed record CheckInProcessingResult(
    int StatusCode,
    AgentCheckInResponse? Response = null,
    string? Error = null);

/// <summary>
/// /api/agents/checkin의 본문 처리. 거부된 명령 결과가 있어도 200으로 응답하고
/// 제출된 모든 명령 ID의 수락 여부를 돌려준다. 에이전트는 이를 ack로 사용한다.
/// </summary>
public static class AgentCheckInHandler
{
    private const int MaxCommandsPerCheckIn = 20;
    private const int MaxCommandResultsPerCheckIn = 100;
    private const int MaxRejectedAuditRowsPerCheckIn = 20;
    private const int MaxKnownAgents = 200;

    private static readonly object InvalidIdAuditGate = new();
    private static readonly Dictionary<string, DateTimeOffset> LastInvalidIdAuditAt =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, DateTimeOffset> LastThrottledAuditAt =
        new(StringComparer.OrdinalIgnoreCase);

    public static async Task<CheckInProcessingResult> ProcessAsync(
        AgentCheckInRequest request,
        LabStore labStore,
        AgentPolicyService agentPolicies,
        LiveEventBus liveEvents,
        CheckinGateRegistry gates,
        CancellationToken cancellationToken,
        AgentIntegrityService? integrity)
    {
        // JSON null/누락 본문은 모델 바인딩을 통과할 수 있으므로 여기서 먼저 거부한다.
        if (request is null || request.Agent is null || request.Telemetry is null)
        {
            return new CheckInProcessingResult(
                StatusCodes.Status400BadRequest, Error: "체크인 본문이 올바르지 않습니다.");
        }

        // 인증 없는 체크인에서 임의 ID를 무한 생성해 DB/메모리를 오염시키지 않는다.
        // 모든 서버 경로가 같은 정규화 ID를 쓰도록 체크인 진입점에서 한 번만 정규화한다.
        var agentId = AgentIdGuard.Canonical(request.Agent.AgentId);
        // 원본 텔레메트리 ID를 덮어쓰기 전에 보관한다. 뒤의 불일치 검사가 실제로 동작하게 한다.
        var originalTelemetryAgentId = AgentIdGuard.Canonical(request.Telemetry.AgentId);
        // 표시/감사/DB에 쓰이는 클라이언트 문자열은 저장 전에 길이를 제한한다.
        request = request with
        {
            Agent = request.Agent with
            {
                AgentId = agentId,
                MachineName = TextGuard.Truncate(request.Agent.MachineName, TextGuard.MaxLabelLength),
                AgentVersion = TextGuard.Truncate(request.Agent.AgentVersion, 32),
                // null/중복/과도한 목록이 저장되거나 Supports()에서 예외가 나지 않게 정규화한다.
                SupportedCommandTypes = (request.Agent.SupportedCommandTypes ?? [])
                    .Distinct()
                    .Take(64)
                    .ToList(),
                IpAddress = request.Agent.IpAddress is null
                    ? null
                    : TextGuard.Truncate(request.Agent.IpAddress, 64),
                MacAddresses = (request.Agent.MacAddresses ?? [])
                    .Where(mac => !string.IsNullOrWhiteSpace(mac))
                    .Take(32)
                    .Select(mac => TextGuard.Truncate(mac, 64))
                    .ToList(),
                ConfigFingerprint = request.Agent.ConfigFingerprint is null
                    ? null
                    : TextGuard.Truncate(request.Agent.ConfigFingerprint, 128),
                Os = request.Agent.Os is { } osInfo
                    ? osInfo with
                    {
                        ProductName = TextGuard.Truncate(osInfo.ProductName, TextGuard.MaxLabelLength),
                        EditionId = TextGuard.Truncate(osInfo.EditionId, TextGuard.MaxLabelLength),
                        DisplayVersion = TextGuard.Truncate(osInfo.DisplayVersion, TextGuard.MaxLabelLength),
                        BuildLab = TextGuard.Truncate(osInfo.BuildLab, TextGuard.MaxLabelLength),
                        Architecture = TextGuard.Truncate(osInfo.Architecture, TextGuard.MaxLabelLength),
                    }
                    : null,
            },
            Telemetry = request.Telemetry with
            {
                AgentId = agentId,
                Maestro = request.Telemetry.Maestro is { } maestroInfo
                    ? maestroInfo with
                    {
                        ProductName = TextGuard.Truncate(maestroInfo.ProductName, TextGuard.MaxLabelLength),
                        Evidence = TruncateList(maestroInfo.Evidence),
                        Services = TruncateList(maestroInfo.Services),
                        Processes = TruncateList(maestroInfo.Processes),
                        InstallPaths = TruncateList(maestroInfo.InstallPaths),
                    }
                    : null,
                CurrentPhase = TextGuard.Truncate(request.Telemetry.CurrentPhase, TextGuard.MaxLabelLength),
                InstalledUpdates = InstalledUpdatesGuard.Sanitize(
                    agentId, request.Telemetry.InstalledUpdates),
                LastError = request.Telemetry.LastError is null
                    ? null
                    : TextGuard.Truncate(request.Telemetry.LastError, TextGuard.MaxAuditTextLength),
                CurrentJob = request.Telemetry.CurrentJob is { } currentJob
                    ? currentJob with
                    {
                        AgentName = TextGuard.Truncate(currentJob.AgentName, TextGuard.MaxLabelLength),
                        Phase = TextGuard.Truncate(currentJob.Phase, TextGuard.MaxLabelLength),
                        Message = TextGuard.Truncate(currentJob.Message, TextGuard.MaxAuditTextLength),
                        LastError = currentJob.LastError is null
                            ? null
                            : TextGuard.Truncate(currentJob.LastError, TextGuard.MaxAuditTextLength),
                        CurrentKb = currentJob.CurrentKb is null
                            ? null
                            : TextGuard.Truncate(currentJob.CurrentKb, 64),
                        ProgressPercent = Math.Clamp(currentJob.ProgressPercent, 0, 100),
                        TotalItems = Math.Max(0, currentJob.TotalItems),
                        CompletedItems = Math.Max(0, currentJob.CompletedItems),
                        InstalledItems = Math.Max(0, currentJob.InstalledItems),
                        FailedItems = Math.Max(0, currentJob.FailedItems),
                        RebootCount = Math.Max(0, currentJob.RebootCount),
                        MaxRebootCount = Math.Clamp(currentJob.MaxRebootCount, 0, 1000),
                        RecheckCount = Math.Max(0, currentJob.RecheckCount),
                        AutoRetryCount = Math.Max(0, currentJob.AutoRetryCount),
                        PassesWithoutProgress = Math.Max(0, currentJob.PassesWithoutProgress),
                    }
                    : null,
                CurrentJobDetail = request.Telemetry.CurrentJobDetail is { } sanitizedDetail
                    ? JobDetailGuard.Sanitize(sanitizedDetail)
                    : null,
            },
        };
        if (!TextGuard.IsSafeIdentifier(agentId))
        {
            if (ShouldAuditInvalidId(agentId))
            {
                await labStore.AddAuditAsync(
                    "agent", "checkin-rejected", request.Agent.MachineName,
                    "잘못된 에이전트 ID 형식", cancellationToken);
            }
            return new CheckInProcessingResult(
                StatusCodes.Status400BadRequest, Error: "에이전트 ID 형식이 올바르지 않습니다.");
        }

        using var lease = await gates.TryAcquireAsync(agentId, cancellationToken);
        if (lease is null)
        {
            return new CheckInProcessingResult(
                StatusCodes.Status429TooManyRequests, Error: "동시 체크인 요청이 많습니다.");
        }

        var receivedAt = UtcTimestamps.Now;

        var summary = request.Telemetry.CurrentJob;
        // 배열 안의 null 원소가 이후 속성 접근에서 500을 만들지 않게 걸러낸다.
        // 같은 명령 ID의 중복 결과는 첫 번째만 남긴다. 성공 뒤 실패를 같은 ID로 다시 보내면
        // 이미 성공한 시작 작업이 실패로 뒤집힐 수 있다.
        var commandResults = (request.CommandResults ?? [])
            .OfType<CommandResult>()
            .Where(r => !string.IsNullOrWhiteSpace(r.CommandId))
            .GroupBy(r => r.CommandId, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();

        if (originalTelemetryAgentId.Length > 0 &&
            !JobStateGuard.AgentIdsMatch(agentId, originalTelemetryAgentId))
        {
            if (ShouldAuditThrottled($"{agentId}|job-state-rejected|telemetry-mismatch"))
            {
                await labStore.AddAuditAsync(
                    "agent", "job-state-rejected",
                    $"{request.Agent.MachineName}/{originalTelemetryAgentId}",
                    "에이전트 정보와 텔레메트리의 에이전트 ID 불일치", cancellationToken);
            }
            return new CheckInProcessingResult(
                StatusCodes.Status400BadRequest, Error: "에이전트 ID가 일치하지 않습니다.");
        }

        if (summary is not null && !TextGuard.IsSafeIdentifier(summary.JobId))
        {
            if (ShouldAuditThrottled($"{agentId}|job-state-rejected|invalid-job-id"))
            {
                await labStore.AddAuditAsync(
                    "agent", "job-state-rejected",
                    $"{request.Agent.MachineName}/{summary.JobId}",
                    "잘못된 작업 ID 형식", cancellationToken);
            }
            return new CheckInProcessingResult(
                StatusCodes.Status400BadRequest, Error: "작업 ID 형식이 올바르지 않습니다.");
        }

        // 거부/오버사이즈 응답에도 정책을 함께 돌려줘야 학생 PC가 서버 정책을 캐시할 수 있다.
        var effective = await agentPolicies.GetEffectiveAsync(
            agentId, request.Agent.Os, cancellationToken);

        // 거부 응답에도 모든 결과 ID를 ack로 돌려줘야 에이전트 큐가 영구히 막히지 않는다.
        if (commandResults.Count > MaxCommandResultsPerCheckIn)
        {
            if (ShouldAuditThrottled($"{agentId}|command-result-batch-rejected"))
            {
                await labStore.AddAuditAsync(
                    "agent", "command-result-batch-rejected", request.Agent.MachineName,
                    $"명령 결과 {commandResults.Count}건이 상한 {MaxCommandResultsPerCheckIn}건을 초과",
                    cancellationToken);
            }
            return AcknowledgeAll(
                receivedAt, commandResults, "명령 결과 배치가 너무 큽니다.", effective);
        }

        var foreignResults = commandResults
            .Where(r => !string.Equals(r.AgentId, agentId, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (foreignResults.Count > 0)
        {
            if (ShouldAuditThrottled($"{agentId}|command-result-rejected"))
            {
                await labStore.AddAuditAsync(
                    "agent", "command-result-rejected",
                    $"{request.Agent.MachineName}/{foreignResults.Count}",
                    "다른 에이전트의 명령 결과 제출", cancellationToken);
            }
            return AcknowledgeAll(
                receivedAt, commandResults, "자신의 명령 결과만 제출할 수 있습니다.", effective);
        }

        // 검증을 통과한 체크인만 에이전트 정보를 갱신한다.
        // 유효한 ID를 계속 새로 만들어 DB를 채우는 것도 막는다.
        var existing = await labStore.GetAgentAsync(agentId, cancellationToken);
        if (existing is null &&
            await labStore.CountAgentsAsync(cancellationToken) >= MaxKnownAgents)
        {
            if (ShouldAuditThrottled("agent-cap"))
            {
                await labStore.AddAuditAsync(
                    "agent", "checkin-rejected", request.Agent.MachineName,
                    "등록 가능한 에이전트 수 상한 초과", cancellationToken);
            }
            return new CheckInProcessingResult(
                StatusCodes.Status429TooManyRequests, Error: "등록 가능한 PC 수를 초과했습니다.");
        }

        // 같은 ID로 다른 컴퓨터 이름이 보고되면 이미지 복제/sysprep 누락 가능성을 감사에 남긴다.
        if (existing is not null &&
            !string.Equals(existing.Agent.MachineName, request.Agent.MachineName, StringComparison.OrdinalIgnoreCase))
        {
            if (ShouldAuditThrottled($"{agentId}|agent-name-changed"))
            {
                await labStore.AddAuditAsync(
                    "agent", "agent-name-changed", request.Agent.MachineName,
                    $"이전 컴퓨터 이름: {TextGuard.Truncate(existing.Agent.MachineName, TextGuard.MaxLabelLength)}",
                    cancellationToken);
            }
        }

        await labStore.UpsertAgentAsync(request.Agent, request.Telemetry, cancellationToken);

        // 설치 목록 스냅샷은 별도 표에 보관하고, 저장된 확인 시각을 응답에 실어 보낸다.
        // 에이전트는 그 시각을 확정받으면 대기 중인 사본을 지운다.
        DateTimeOffset? installedSnapshotAck = null;
        if (request.Telemetry.InstalledUpdates is { ScannedAt: not null } snapshot)
        {
            installedSnapshotAck = await labStore.SaveInstalledUpdatesSnapshotAsync(
                agentId, snapshot, cancellationToken);
        }

        // 무결성 관찰은 탐지 보조 기능이므로 실패해도 체크인/명령 흐름을 막지 않는다.
        // 실패하면 기준선이 없으므로 화면에는 확인 불가로 표시된다.
        if (integrity is not null)
        {
            try
            {
                await integrity.ObserveAsync(agentId, request.Agent, cancellationToken);
            }
            catch
            {
                // 지문 원문을 남기지 않고 조용히 확인 불가로 처리한다.
            }
        }

        IReadOnlyList<CommandResultOutcome> outcomes = [];
        if (commandResults.Count > 0)
        {
            var accepted = await labStore.CompleteCommandResultsAsync(
                agentId, commandResults, cancellationToken);
            var resultOutcomes = new List<CommandResultOutcome>(commandResults.Count);
            var rejectedAuditRows = 0;
            var rejectedTotal = 0;

            foreach (var result in commandResults)
            {
                var isAccepted = accepted.Contains(result.CommandId);
                resultOutcomes.Add(new CommandResultOutcome
                {
                    CommandId = result.CommandId,
                    Accepted = isAccepted,
                });

                if (!isAccepted)
                {
                    rejectedTotal++;
                    // 거부 결과가 대량으로 들어와도 감사 테이블을 채우지 않는다.
                    // ID는 위 outcomes에 모두 남기므로 에이전트 ack에는 영향이 없다.
                    if (rejectedAuditRows < MaxRejectedAuditRowsPerCheckIn &&
                        ShouldAuditThrottled($"{agentId}|cmd-rejected|{result.CommandId}"))
                    {
                        await labStore.AddAuditAsync(
                            "agent",
                            "command-result-rejected",
                            $"{request.Agent.MachineName}/{result.CommandId}",
                            "알 수 없거나 이미 완료/만료된 명령 결과",
                            cancellationToken);
                        rejectedAuditRows++;
                    }
                    continue;
                }

                await labStore.AddAuditAsync(
                    "agent",
                    result.Success ? "command-ok" : "command-fail",
                    $"{request.Agent.MachineName}/{result.CommandId}",
                    TextGuard.Truncate(result.Message, TextGuard.MaxAuditTextLength),
                    cancellationToken);
            }

            if (rejectedTotal > rejectedAuditRows)
            {
                await labStore.AddAuditAsync(
                    "agent",
                    "command-result-audit-truncated",
                    request.Agent.MachineName,
                    $"거부된 명령 결과 {rejectedTotal}건 중 {rejectedAuditRows}건만 감사 로그에 기록",
                    cancellationToken);
            }

            outcomes = resultOutcomes;

            // StartJob 명령이 실패하면 서버 작업이 Pending에 남지 않도록 실패로 정리한다.
            // 텔레메트리보다 먼저 처리해야 학생이 보낸 상충하는 완료 보고가 실패 상태를 덮지 않는다.
            foreach (var result in commandResults.Where(r => !r.Success && accepted.Contains(r.CommandId)))
            {
                await FailJobForRejectedCommandAsync(
                    labStore, agentId, result, receivedAt, cancellationToken);
            }

            // 재시도: 첫 제출이 커밋됐지만 응답 전에 끊긴 경우 명령은 이미 Failed다.
            // 이때도 실패 정리를 다시 시도한다(Pending/소유자/중복 검사로 멱등하다).
            foreach (var result in commandResults.Where(r => !r.Success && !accepted.Contains(r.CommandId)))
            {
                var storedCommand = await labStore.GetCommandAsync(result.CommandId, cancellationToken);
                if (storedCommand is { Type: CommandType.StartJob, Status: CommandStatus.Failed })
                {
                    await FailJobForRejectedCommandAsync(
                        labStore, agentId, result, receivedAt, cancellationToken);
                }
            }
        }

        JobSummary? displayCurrentJob = summary;
        var displayDetailValid = true;
        if (summary is not null)
        {
            var previous = await labStore.GetJobAsync(summary.JobId, cancellationToken);
            if (!JobStateGuard.CanAccept(previous?.Summary, summary, agentId, receivedAt))
            {
                displayCurrentJob = previous?.Summary;
                displayDetailValid = false;
                if (ShouldAuditThrottled($"{agentId}|job-state-rejected|state-validation"))
                {
                    await labStore.AddAuditAsync(
                        "agent", "job-state-rejected",
                        $"{request.Agent.MachineName}/{summary.JobId}",
                        $"소유자/종료 상태/시간 순서 검증 실패: {summary.State} ({summary.Phase})",
                        cancellationToken);
                }
            }
            else if (request.Telemetry.CurrentJobDetail is { } mismatchedDetail &&
                     !JobStateGuard.DetailSummaryMatches(summary, mismatchedDetail.Summary))
            {
                displayCurrentJob = previous?.Summary;
                displayDetailValid = false;
                if (ShouldAuditThrottled($"{agentId}|job-state-rejected|detail-mismatch"))
                {
                    await labStore.AddAuditAsync(
                        "agent", "job-state-rejected",
                        $"{request.Agent.MachineName}/{summary.JobId}",
                        $"작업 상세 요약 불일치: {mismatchedDetail.Summary.State}",
                        cancellationToken);
                }
            }
            else
            {
                var validated = JobStateGuard.Normalize(summary, receivedAt, previous?.Summary);
                displayCurrentJob = validated;
                var activeLimitReached = previous is null && !validated.IsTerminal &&
                    !await labStore.CanAcceptNewJobAsync(agentId, cancellationToken);

                if (activeLimitReached)
                {
                    displayCurrentJob = previous?.Summary;
                    displayDetailValid = false;
                    // 새 작업 ID를 무한 생성해 SSE 스냅샷을 키우는 것을 막는다.
                    // 저장하지 않았으므로 대시보드에는 해당 작업을 "확인 불가"로 표시한다.
                    if (ShouldAuditThrottled($"{agentId}|job-active-cap-rejected"))
                    {
                        await labStore.AddAuditAsync(
                            "agent", "job-active-cap-rejected",
                            $"{request.Agent.MachineName}/{validated.JobId}",
                            $"비종료 작업 {LabStore.MaxActiveJobs}건 상한으로 새 작업은 저장하지 않음(확인 불가)",
                            cancellationToken);
                    }
                }
                else
                {
                    bool saved;
                    if (request.Telemetry.CurrentJobDetail is { } detail)
                    {
                        // 상세의 요약은 검증된 요약으로 교체해 별도로 위조된 값이 저장되지 않게 한다.
                        var detailToSave = detail with { Summary = validated };
                        saved = previous is null
                            ? await labStore.TrySaveNewJobAsync(detailToSave, request.Agent.MachineName, cancellationToken)
                            : await labStore.TrySaveJobDetailIfStateAsync(
                                detailToSave, request.Agent.MachineName, previous.Summary.State, cancellationToken);
                    }
                    else
                    {
                        saved = previous is null
                            ? await labStore.TrySaveNewJobSummaryAsync(validated, request.Agent.MachineName, cancellationToken)
                            : await labStore.TrySaveJobSummaryIfStateAsync(
                                validated, request.Agent.MachineName, previous.Summary.State, cancellationToken);
                    }

                    if (!saved)
                    {
                        // 그 사이 교사 취소/상태 변경이 끼어들었거나 상한에 닿았다. 덮어쓰지 않는다.
                        displayDetailValid = false;
                        if (previous is null)
                        {
                            displayCurrentJob = null;
                            if (ShouldAuditThrottled($"{agentId}|job-active-cap-rejected"))
                            {
                                await labStore.AddAuditAsync(
                                    "agent", "job-active-cap-rejected",
                                    $"{request.Agent.MachineName}/{validated.JobId}",
                                    $"비종료 작업 {LabStore.MaxActiveJobs}건 상한으로 새 작업은 저장하지 않음(확인 불가)",
                                    cancellationToken);
                            }
                        }
                        else
                        {
                            var fresh = await labStore.GetJobAsync(summary.JobId, cancellationToken);
                            displayCurrentJob = fresh?.Summary;
                            if (ShouldAuditThrottled($"{agentId}|job-state-rejected|concurrent"))
                            {
                                await labStore.AddAuditAsync(
                                    "agent", "job-state-rejected",
                                    $"{request.Agent.MachineName}/{summary.JobId}",
                                    "동시 상태 변경으로 저장 거부",
                                    cancellationToken);
                            }
                        }
                    }
                    else
                    {

                    if (validated.RequiresMaestroAttention &&
                        await labStore.GetChecklistAsync(summary.JobId, cancellationToken) is null)
                    {
                        // 학생용 앱에서 시작한 작업은 체크인으로 처음 발견된다.
                        // 서비스가 학생 확인을 받아 시작한 작업이므로 보호 해제 확인을 기록해
                        // 대시보드에서 재부팅 후 Maestro 단계를 계속 관리할 수 있게 한다.
                        await labStore.SaveChecklistAsync(new MaestroChecklist
                        {
                            JobId = summary.JobId,
                            ProtectionSuspendedConfirmed = true,
                            ProtectionSuspendedConfirmedAt = receivedAt,
                            ConfirmedBy = "student",
                            RequiresManualConfirmation = true,
                        }, cancellationToken);
                    }

                    if (previous is null || previous.Summary.State != validated.State)
                    {
                        var fromState = previous?.Summary.State.ToString();
                        await labStore.AddAuditAsync(
                            "agent", "job-state",
                            $"{request.Agent.MachineName}/{validated.JobId}",
                            $"{fromState ?? "없음"} → {validated.State} ({validated.Phase})",
                            cancellationToken,
                            previous?.CorrelationId);
                        await labStore.AddJobTransitionAsync(new JobTransition
                        {
                            JobId = validated.JobId,
                            Timestamp = validated.UpdatedAt,
                            Event = "agent-state",
                            FromState = fromState,
                            ToState = validated.State.ToString(),
                            Phase = validated.Phase,
                            Message = validated.Message,
                            Actor = "agent",
                            CorrelationId = previous?.CorrelationId,
                            DedupeKey = $"agent-state:{validated.JobId}:{fromState}:{validated.State}:" +
                                        UtcTimestamps.Format(validated.UpdatedAt),
                        }, cancellationToken);
                    }
                    }
                }
            }
        }

        if (summary is not null && (!Equals(displayCurrentJob, summary) || !displayDetailValid))
        {
            // 거부됐거나 정규화된 요약만 에이전트 행(telemetry)에도 남긴다. 원본 요약이 그대로
            // 현재 작업으로 표시되면 거부된 상태가 화면에 실제 진행처럼 보인다.
            await labStore.UpsertAgentAsync(
                request.Agent,
                request.Telemetry with
                {
                    CurrentJob = displayCurrentJob,
                    CurrentJobDetail = displayDetailValid &&
                                       request.Telemetry.CurrentJobDetail is { } acceptedDetail &&
                                       displayCurrentJob is not null
                        ? acceptedDetail with { Summary = displayCurrentJob }
                        : null,
                },
                cancellationToken);
        }

        // 만료된 명령을 확정하고, 연결된 시작 작업을 실패로 정리한다(오프라인 장기화 시 Pending 잔류 방지).
        // 텔레메트리 처리 뒤에 두어, 이미 시작한 작업(Installing 등)은 시작 명령이 만료됐다고
        // 실패 처리하지 않는다. 시작 명령 거부는 FailJobForRejectedCommandAsync에서 Pending인
        // 작업만 실패로 정리한다.
        var expiredCommands = await labStore.ExpireStaleCommandsAsync(receivedAt, cancellationToken: cancellationToken);
        foreach (var expired in expiredCommands.Where(c => c.Type == CommandType.StartJob))
        {
            await FailJobForRejectedCommandAsync(
                labStore,
                expired.AgentId,
                new CommandResult
                {
                    CommandId = expired.CommandId,
                    AgentId = expired.AgentId,
                    Success = false,
                    Message = "명령 유효 시간이 지났습니다.",
                },
                receivedAt,
                cancellationToken);
        }

        // 에이전트가 지원하지 않는 새 명령이 남아 있으면 먼저 거부한다.
        // 그대로 전달하면 구버전 에이전트가 체크인 응답 전체를 역직렬화하지 못해
        // Ping 같은 기존 명령까지 영구히 받지 못할 수 있다.
        var unsupportedTypes = CommandCapabilities.UnsupportedBy(request.Agent);
        if (unsupportedTypes.Count > 0)
        {
            var rejectedUnsupported = await labStore.RejectPendingCommandsAsync(
                agentId,
                unsupportedTypes,
                "에이전트가 지원하지 않는 명령",
                cancellationToken);
            if (rejectedUnsupported > 0)
            {
                await labStore.AddAuditAsync(
                    "agent", "command-unsupported", request.Agent.MachineName,
                    $"지원하지 않는 명령 {rejectedUnsupported}건 거부: " +
                    string.Join(", ", unsupportedTypes),
                    cancellationToken);
            }
        }

        var commands = await labStore.TakePendingCommandsAsync(
            agentId,
            MaxCommandsPerCheckIn,
            cancellationToken);

        // PC별 저장 정책이 있으면 그것을, 없으면 서버 기본 정책을 사용한다.
        var policy = effective.Policy;

        // 체크인으로 에이전트/작업 상태가 바뀌었음을 모니터에 알린다.
        liveEvents.Signal();

        return new CheckInProcessingResult(
            StatusCodes.Status200OK,
            new AgentCheckInResponse
            {
                ServerTime = receivedAt,
                Commands = commands,
                Policy = policy,
                MaestroManualConfirmationRequired = policy.RequireMaestroManualConfirmation,
                CommandResultOutcomes = outcomes,
                InstalledUpdatesSnapshotScannedAt = installedSnapshotAck,
            });
    }

    private static CheckInProcessingResult AcknowledgeAll(
        DateTimeOffset serverTime,
        IReadOnlyList<CommandResult> results,
        string notice,
        EffectivePolicy effective) =>
        new(StatusCodes.Status200OK,
            new AgentCheckInResponse
            {
                ServerTime = serverTime,
                CommandResultOutcomes = results
                    .Select(r => new CommandResultOutcome
                    {
                        CommandId = r.CommandId,
                        Accepted = false,
                    })
                    .ToList(),
                Notice = notice,
                Policy = effective.Policy,
                MaestroManualConfirmationRequired = effective.Policy.RequireMaestroManualConfirmation,
            });

    private static IReadOnlyList<string> TruncateList(IReadOnlyList<string>? values) =>
        (values ?? [])
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Take(20)
            .Select(value => TextGuard.Truncate(value, 256))
            .ToList();

    /// <summary>반복 거부 감사 쓰기를 키당 1분 1건으로 제한한다(감사 증폭 방지).</summary>
    private static bool ShouldAuditThrottled(string key)
    {
        var now = UtcTimestamps.Now;
        lock (InvalidIdAuditGate)
        {
            if (LastThrottledAuditAt.TryGetValue(key, out var last) && now - last < TimeSpan.FromMinutes(1))
            {
                return false;
            }

            if (LastThrottledAuditAt.Count >= 1000)
            {
                // 전체를 비우지 않고 가장 오래된 항목 하나만 제거한다.
                var oldestKey = LastThrottledAuditAt.MinBy(pair => pair.Value).Key;
                LastThrottledAuditAt.Remove(oldestKey);
            }

            LastThrottledAuditAt[key] = now;
            return true;
        }
    }

    /// <summary>잘못된 ID 감사 쓰기를 ID당 1분 1건으로 제한한다(감사 증폭 방지).</summary>
    private static bool ShouldAuditInvalidId(string agentId)
    {
        var now = UtcTimestamps.Now;
        var key = TextGuard.Truncate(agentId, 64);
        lock (InvalidIdAuditGate)
        {
            if (LastInvalidIdAuditAt.TryGetValue(key, out var last) && now - last < TimeSpan.FromMinutes(1))
            {
                return false;
            }

            if (LastInvalidIdAuditAt.Count >= 1000)
            {
                var oldestKey = LastInvalidIdAuditAt.MinBy(pair => pair.Value).Key;
                LastInvalidIdAuditAt.Remove(oldestKey);
            }

            LastInvalidIdAuditAt[key] = now;
            return true;
        }
    }

    private static async Task FailJobForRejectedCommandAsync(
        LabStore store,
        string reportingAgentId,
        CommandResult result,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var command = await store.GetCommandAsync(result.CommandId, cancellationToken);
        if (command is null || command.Type != CommandType.StartJob) return;
        if (!string.Equals(command.AgentId, reportingAgentId, StringComparison.OrdinalIgnoreCase)) return;

        var payload = UpdateAgentJson.Deserialize<StartJobCommandPayload>(command.PayloadJson);
        if (payload?.JobId is not { Length: > 0 } jobId) return;

        var job = await store.GetJobAsync(jobId, cancellationToken);
        if (job is null || job.Summary.IsTerminal) return;
        // 이미 시작된 작업은 시작 명령의 거부/만료로 실패 처리하지 않는다.
        if (job.Summary.State != UpdateJobState.Pending) return;
        if (!string.Equals(job.Summary.AgentId, reportingAgentId, StringComparison.OrdinalIgnoreCase)) return;

        var failed = job.Summary with
        {
            State = UpdateJobState.Failed,
            Phase = "시작 실패",
            Message = TextGuard.Truncate(result.Message, TextGuard.MaxAuditTextLength),
            LastError = TextGuard.Truncate(result.Message, TextGuard.MaxAuditTextLength),
            UpdatedAt = now,
            ReportedAt = now,
            CompletedAt = now,
        };

        if (!await store.TrySaveJobSummaryIfStateAsync(
                failed, job.MachineName, job.Summary.State, cancellationToken, job.CorrelationId))
        {
            // 그 사이 상태가 바뀐 작업은 실패로 덮어쓰지 않는다.
            return;
        }
        await store.AddAuditAsync(
            "system",
            "job-failed",
            $"{job.MachineName}/{jobId}",
            $"시작 명령 거부: {TextGuard.Truncate(result.Message, TextGuard.MaxAuditTextLength)}",
            cancellationToken,
            job.CorrelationId);
        await store.AddJobTransitionAsync(new JobTransition
        {
            JobId = jobId,
            Timestamp = now,
            Event = "job-failed",
            FromState = job.Summary.State.ToString(),
            ToState = UpdateJobState.Failed.ToString(),
            Phase = failed.Phase,
            Message = failed.Message,
            Actor = "system",
            CorrelationId = job.CorrelationId,
            DedupeKey = $"job-failed:{jobId}:{result.CommandId}",
        }, cancellationToken);
    }
}
