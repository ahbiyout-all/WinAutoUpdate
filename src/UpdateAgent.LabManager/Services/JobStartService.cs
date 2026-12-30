using Microsoft.AspNetCore.Http;
using UpdateAgent.Guards;
using UpdateAgent.LabManager.Live;
using UpdateAgent.LabManager.Models;
using UpdateAgent.LabManager.Observability;
using UpdateAgent.LabManager.Storage;
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;

namespace UpdateAgent.LabManager.Services;

/// <summary>작업 시작 요청의 처리 결과. HTTP 상태와 응답 본문을 분리해 테스트한다.</summary>
public sealed record JobStartOutcome(
    int StatusCode,
    StartJobsResponse? Response = null,
    IReadOnlyList<string> Errors = null!);

/// <summary>
/// /api/admin/jobs/start의 본문을 담당한다. 유지보수 창/설정 검증을 작업 생성 전에 수행하고,
/// 배치 예약은 저장소에 남긴 뒤 첫 배치만 즉시 명령화한다.
/// </summary>
public sealed class JobStartService
{
    private readonly LabStore _store;
    private readonly AgentPolicyService _policies;
    private readonly LiveEventBus _liveEvents;
    private readonly JsonLineLogWriter? _observability;

    public JobStartService(
        LabStore store,
        AgentPolicyService policies,
        LiveEventBus liveEvents,
        JsonLineLogWriter? observability = null)
    {
        _store = store;
        _policies = policies;
        _liveEvents = liveEvents;
        _observability = observability;
    }

    /// <summary>실제 요청 경로. 유지보수 창 판정에는 서버 지역 시간을 사용한다.</summary>
    public Task<JobStartOutcome> StartAsync(
        StartJobsRequest request,
        CancellationToken cancellationToken) =>
        StartAsync(request, DateTimeOffset.Now, UtcClock.Now, cancellationToken);

    /// <summary>테스트에서 시각을 고정할 수 있는 오버로드.</summary>
    public async Task<JobStartOutcome> StartAsync(
        StartJobsRequest request,
        DateTimeOffset localNow,
        DateTimeOffset utcNow,
        CancellationToken cancellationToken)
    {
        if (request is null || !request.HasTargets)
            return Reject("대상 PC를 선택하세요.");

        // 상관관계 ID는 토큰이 아니라 임의 식별자다. 형식이 잘못됐거나 토큰/암호처럼
        // 보이는 값은 받지 않고 서버가 새로 발급해 로그·감사·명령 payload가 같은 값을 공유하게 한다.
        var suppliedCorrelation = request.CorrelationId;
        var candidate = TextGuard.IsSafeIdentifier(suppliedCorrelation)
            ? ObservabilityEvent.Sanitize(suppliedCorrelation)
            : null;
        var correlationId = candidate is not null &&
                            string.Equals(candidate, suppliedCorrelation, StringComparison.Ordinal)
            ? candidate
            : Guid.NewGuid().ToString("N");

        // 예약 시작은 미래 시각만 허용한다. 현재 시각과 같거나 과거면 거부한다.
        var scheduledUtc = request.ScheduledStartAt?.ToUniversalTime();
        var isScheduled = scheduledUtc is not null;
        if (isScheduled && scheduledUtc <= utcNow)
        {
            return Reject("예약 시작 시각은 현재 시각보다 미래여야 합니다.");
        }

        // 요청 정책이 없으면 서버 기본 정책에서 롤아웃 설정을 읽는다.
        // PC별 정책의 롤아웃 값은 일괄 시작 범위가 아니므로 사용하지 않는다.
        var rolloutPolicy = request.Policy ?? await _policies.GetDefaultAsync(cancellationToken);
        if (!RolloutConfiguration.TryCreate(rolloutPolicy, out var rollout, out var configErrors))
            return Reject(configErrors);

        var scheduledLocal = localNow;
        if (isScheduled)
        {
            // 현재 오프셋을 그대로 더하면 예약 시각까지 DST(서머타임)가 바뀌는 경우 로컬 시각이
            // 어긋난다. 서버 로컬 시간대라면 예약 시점의 실제 오프셋으로 변환하고, 테스트처럼
            // 임의 오프셋이 주어지면 전달된 localNow 오프셋을 사용한다.
            try
            {
                var localZone = TimeZoneInfo.Local;
                scheduledLocal = localNow.Offset == localZone.GetUtcOffset(localNow)
                    ? TimeZoneInfo.ConvertTime(scheduledUtc!.Value, localZone)
                    : localNow + (scheduledUtc!.Value - utcNow);
            }
            catch (ArgumentOutOfRangeException)
            {
                return Reject("예약 시작 시각이 범위를 벗어났습니다.");
            }

            if (!rollout.IsWithinWindow(scheduledLocal))
            {
                return Reject(
                    $"예약 시작 시각({scheduledLocal:HH:mm})은 유지보수 시간({rollout.WindowLabel})이 아닙니다. " +
                    "유지보수 시간 안의 시각을 선택하세요.");
            }
        }
        else if (!rollout.IsWithinWindow(localNow))
        {
            return Reject(
                $"현재 시간({localNow:HH:mm})은 유지보수 시간({rollout.WindowLabel})이 아닙니다. " +
                "유지보수 시간 안에 다시 요청하세요.");
        }

        var targets = request.AgentIds
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var confirmedBy = TextGuard.Truncate(request.ConfirmedBy, TextGuard.MaxLabelLength);
        var batchCount = rollout.BatchCount(targets.Count);

        // 오버플로로 일부 작업만 생성되는 것을 막기 위해 모든 예약 시각을 먼저 계산한다.
        // 예약 시작이면 첫 배치도 즉시가 아니라 예약 시각부터 시작한다.
        var startBaseUtc = scheduledUtc ?? utcNow;
        DateTimeOffset[] dueTimes;
        try
        {
            dueTimes = targets.Select((_, index) =>
            {
                var batch = rollout.BatchIndexOf(index);
                var seconds = (long)(batch - 1) * rollout.IntervalSeconds;
                return startBaseUtc.Add(TimeSpan.FromSeconds(seconds));
            }).ToArray();
        }
        catch (ArgumentOutOfRangeException)
        {
            return Reject("배치 예약 시간이 범위를 벗어났습니다. 배치 간격을 줄이세요.");
        }

        var jobIds = new List<string>();
        var jobCorrelations = new List<JobCorrelation>();
        var errors = new List<string>();
        var warnings = new List<string>();
        var dispatchedBatchIndexes = new HashSet<int>();
        var scheduledBatchIndexes = new HashSet<int>();

        for (var i = 0; i < targets.Count; i++)
        {
            var agentId = targets[i];
            string? createdJobId = null;
            string? compensationMachineName = null;
            var commandPersisted = false;
            int? compensationBatch = null;
            try
            {
            var agent = await _store.GetAgentAsync(agentId, cancellationToken);
            if (agent is null)
            {
                errors.Add($"{agentId}: 등록되지 않은 PC");
                continue;
            }
            compensationMachineName = agent.Agent.MachineName;

            // Maestro가 설치된 PC와 감지 자체가 실패한 PC는 모두 보호 해제 확인을 건너뛸 수 없다.
            if (AgentPolicyService.RequiresMaestroConfirmation(agent) && !request.MaestroConfirmed)
            {
                errors.Add($"{agent.Agent.MachineName}: Maestro 보호 해제 확인이 필요합니다.");
                continue;
            }

            // 체크인 경로와 같은 상한을 사용한다. 배치로 나눠도 대기 작업은 전부 활성 작업이다.
            if (!await _store.CanAcceptNewJobAsync(agentId, cancellationToken))
            {
                errors.Add($"{agent.Agent.MachineName}: 활성 작업 {LabStore.MaxActiveJobs}건 상한에 도달했습니다.");
                continue;
            }

            // 정책 저장은 실제 발급 성공 뒤로 미룬다. 오프라인/실패한 대상의 정책이
            // 미리 저장돼 다음 시작에 영향을 주지 않게 한다.
            var resolved = await _policies.ResolveForStartAsync(
                agentId,
                agent.Agent.Os,
                request.Policy,
                saveAsPolicy: false,
                agent.Agent.MachineName,
                cancellationToken);
            warnings.AddRange(resolved.Warnings);

            if (!agent.Online)
            {
                errors.Add($"{agent.Agent.MachineName}: 오프라인 (WoL 후 다시 시도)");
                continue;
            }

            var policy = rollout.ApplyTo(resolved.Policy);

            // 업데이트 범위가 하나도 없으면 실제로 설치할 것이 없으므로 작업을 만들지 않는다.
            if (!policy.HasAnyUpdateCategory)
            {
                errors.Add($"{agent.Agent.MachineName}: 업데이트 범위가 선택되지 않았습니다.");
                continue;
            }

            var batch = rollout.BatchIndexOf(i);
            compensationBatch = batch;
            var jobId = JobIdGuard.Create(utcNow, Guid.NewGuid());
            createdJobId = jobId;

            var initialPhase = isScheduled ? "예약 시작 대기" : "명령 전달 대기";
            var initialMessage = isScheduled
                ? $"{scheduledLocal:yyyy-MM-dd HH:mm} 예약 시작 대기"
                : "교사가 업데이트 작업을 배정했습니다.";

            await _store.SaveJobSummaryAsync(new JobSummary
            {
                JobId = jobId,
                AgentId = agentId,
                AgentName = agent.Agent.MachineName,
                State = UpdateJobState.Pending,
                Phase = initialPhase,
                Message = initialMessage,
                StartedAt = utcNow,
                UpdatedAt = utcNow,
                ReportedAt = utcNow,
                MaxRebootCount = policy.MaxRebootCount,
                RequiresMaestroAttention = policy.RequireMaestroManualConfirmation,
            }, agent.Agent.MachineName, cancellationToken, correlationId, policy);

            await _store.AddJobTransitionAsync(new JobTransition
            {
                JobId = jobId,
                Timestamp = utcNow,
                Event = "created",
                FromState = null,
                ToState = UpdateJobState.Pending.ToString(),
                Phase = initialPhase,
                Message = isScheduled
                    ? "교사가 업데이트 작업을 예약했습니다."
                    : "교사가 업데이트 작업을 배정했습니다.",
                Actor = "teacher",
                CorrelationId = correlationId,
                DedupeKey = $"created:{jobId}",
            }, cancellationToken);

            if (isScheduled)
            {
                await _store.AddJobTransitionAsync(new JobTransition
                {
                    JobId = jobId,
                    Timestamp = utcNow,
                    Event = "start-scheduled",
                    FromState = UpdateJobState.Pending.ToString(),
                    ToState = null,
                    Phase = "예약 시작 대기",
                    Message = $"예약 시작 시각 {scheduledLocal:yyyy-MM-dd HH:mm} 등록",
                    Actor = "teacher",
                    CorrelationId = correlationId,
                    DedupeKey = $"scheduled:{jobId}",
                }, cancellationToken);
            }

            await _store.SaveChecklistAsync(new MaestroChecklist
            {
                JobId = jobId,
                ProtectionSuspendedConfirmed = request.MaestroConfirmed,
                ProtectionSuspendedConfirmedAt = request.MaestroConfirmed ? utcNow : null,
                ConfirmedBy = request.MaestroConfirmed ? confirmedBy : null,
                RequiresManualConfirmation = policy.RequireMaestroManualConfirmation,
            }, cancellationToken);

            var payload = UpdateAgentJson.Serialize(new StartJobCommandPayload
            {
                JobId = jobId,
                Policy = policy,
                MaestroConfirmed = request.MaestroConfirmed,
                ConfirmedBy = confirmedBy,
                CorrelationId = correlationId,
            });

            // 배치 옵션이 없고 예약 시작도 아니면 예약 상태를 만들지 않고 기존과 같이 바로 명령을 발급한다.
            // 배치 옵션이 있으면 첫 배치만 즉시 명령화하고 나머지는 저장된 예약을 읽어 발급한다.
            // 예약 시작이면 첫 배치도 저장된 예약으로 남겨 두고 예약 시각에 서버가 발급한다.
            AgentCommand? firstCommand;
            if (rollout.BatchSize <= 0 && !isScheduled)
            {
                firstCommand = NewStartCommand(agentId, payload, utcNow);
                await _store.AddCommandAsync(firstCommand, cancellationToken);
                commandPersisted = true;
            }
            else
            {
                firstCommand = !isScheduled && batch == 1
                    ? NewStartCommand(agentId, payload, utcNow)
                    : null;
                await _store.SaveRolloutScheduleAsync(new JobRolloutSchedule
                {
                    JobId = jobId,
                    AgentId = agentId,
                    MachineName = agent.Agent.MachineName,
                    BatchIndex = batch,
                    BatchCount = batchCount,
                    IntervalSeconds = rollout.IntervalSeconds,
                    DueAt = dueTimes[i],
                    PayloadJson = payload,
                }, firstCommand, cancellationToken);
                commandPersisted = true;
                if (firstCommand is null) scheduledBatchIndexes.Add(batch);
            }

            // 실제로 즉시 발급/예약된 배치만 응답에 반영한다(앞선 배치가 전부 실패할 수 있음).
            if (firstCommand is not null)
            {
                dispatchedBatchIndexes.Add(batch);
                await _store.AddJobTransitionAsync(new JobTransition
                {
                    JobId = jobId,
                    Timestamp = firstCommand.CreatedAt,
                    Event = "command-issued",
                    FromState = UpdateJobState.Pending.ToString(),
                    ToState = null,
                    Phase = "명령 전달",
                    Message = "첫 StartJob 명령 발급",
                    Actor = "teacher",
                    CorrelationId = correlationId,
                    DedupeKey = $"command:{firstCommand.CommandId}",
                }, cancellationToken);
            }

            var auditDetail = !string.IsNullOrWhiteSpace(request.Note)
                ? request.Note
                : isScheduled
                    ? $"예약 시작 등록({scheduledLocal:yyyy-MM-dd HH:mm})"
                    : "업데이트 작업 시작";
            await _store.AddAuditAsync(
                "teacher",
                "job-start",
                $"{agent.Agent.MachineName}/{jobId}",
                auditDetail,
                cancellationToken,
                correlationId);

            if (request.SaveAsAgentPolicy && request.Policy is not null)
            {
                await _policies.SaveAsync(agentId, request.Policy, agent.Agent.Os, cancellationToken);
            }

            jobIds.Add(jobId);
            jobCorrelations.Add(new JobCorrelation(jobId, correlationId));
            _observability?.Write(new ObservabilityEvent(
                UtcTimestamps.Now, "Information", "job-created", jobId, agentId, correlationId));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await CompensateIssuanceAsync(
                    createdJobId, compensationMachineName, commandPersisted, compensationBatch,
                    jobIds, jobCorrelations, dispatchedBatchIndexes, scheduledBatchIndexes, correlationId);
                throw;
            }
            catch (Exception ex)
            {
                errors.Add($"{agentId}: {TextGuard.Truncate(ex.Message, TextGuard.MaxAuditTextLength)}");
                await CompensateIssuanceAsync(
                    createdJobId, compensationMachineName, commandPersisted, compensationBatch,
                    jobIds, jobCorrelations, dispatchedBatchIndexes, scheduledBatchIndexes, correlationId);
            }
        }

        var dispatchedBatches = dispatchedBatchIndexes.Count;
        var pendingBatches = scheduledBatchIndexes.Count;
        var createdBatches = dispatchedBatches + pendingBatches;
        if (isScheduled && jobIds.Count > 0)
        {
            var intervalText = rollout.IntervalSeconds == 0
                ? "바로"
                : $"{rollout.IntervalSeconds}초 간격으로";
            warnings.Add(createdBatches > 1
                ? $"{jobIds.Count}대 작업을 {scheduledLocal:yyyy-MM-dd HH:mm} 예약 시작으로 등록했습니다. " +
                  $"{createdBatches}개 배치를 {intervalText} 전송합니다."
                : $"{jobIds.Count}대 작업을 {scheduledLocal:yyyy-MM-dd HH:mm} 예약 시작으로 등록했습니다.");
            warnings.Add($"{pendingBatches}/{createdBatches}개 배치가 서버에 대기 중입니다.");
        }
        else if (createdBatches > 1 && jobIds.Count > 0)
        {
            var intervalText = rollout.IntervalSeconds == 0
                ? "바로"
                : $"{rollout.IntervalSeconds}초 간격으로";
            warnings.Add(dispatchedBatches > 0
                ? $"{jobIds.Count}대를 {createdBatches}개 배치로 예약했습니다. " +
                  $"첫 배치는 즉시 시작하고 나머지는 {intervalText} 전송합니다."
                : $"{jobIds.Count}대를 {createdBatches}개 배치로 예약했습니다. " +
                  $"예약 배치를 {intervalText} 전송합니다.");
            warnings.Add($"{pendingBatches}/{createdBatches}개 배치가 서버에 대기 중입니다.");
        }

        if (!string.IsNullOrWhiteSpace(suppliedCorrelation) && suppliedCorrelation != correlationId)
        {
            warnings.Add("상관관계 ID 형식이 올바르지 않아 서버가 새로 발급했습니다.");
        }

        _liveEvents.Signal();
        return new JobStartOutcome(
            StatusCodes.Status200OK,
            new StartJobsResponse
            {
                JobIds = jobIds,
                Errors = errors,
                Warnings = warnings.Distinct(StringComparer.Ordinal).ToList(),
                TotalBatches = createdBatches,
                DispatchedBatches = dispatchedBatches,
                PendingBatches = pendingBatches,
                ScheduledStartAt = scheduledUtc,
                CorrelationId = correlationId,
                JobCorrelations = jobCorrelations,
            },
            errors);
    }

    /// <summary>
    /// 발급 도중 실패한 대상을 보상한다. 명령이 저장됐으면 작업 ID를 응답에 포함해
    /// 교사가 이미 발급된 작업을 알 수 있게 하고, 저장 전 실패면 Pending 작업을 실패로 정리해
    /// 명령 없는 고아 작업을 남기지 않는다. 취소 중에도 best-effort로 시도한다.
    /// </summary>
    private async Task CompensateIssuanceAsync(
        string? jobId,
        string? machineName,
        bool commandPersisted,
        int? batch,
        List<string> jobIds,
        List<JobCorrelation> jobCorrelations,
        HashSet<int> dispatchedBatchIndexes,
        HashSet<int> scheduledBatchIndexes,
        string correlationId)
    {
        if (jobId is null) return;
        try
        {
            if (commandPersisted)
            {
                if (!jobIds.Contains(jobId))
                {
                    jobIds.Add(jobId);
                    jobCorrelations.Add(new JobCorrelation(jobId, correlationId));
                    // 저장까지 끝난 배치는 이후 감사/정책 저장 실패로 응답에서 누락되지 않게 한다.
                    if (batch is { } persistedBatch &&
                        !dispatchedBatchIndexes.Contains(persistedBatch))
                    {
                        scheduledBatchIndexes.Add(persistedBatch);
                    }
                }

                return;
            }

            var existing = await _store.GetJobAsync(jobId, CancellationToken.None);
            if (existing is null || existing.Summary.IsTerminal) return;

            var failedAt = UtcClock.Now;
            var failed = existing.Summary with
            {
                State = UpdateJobState.Failed,
                Phase = "시작 실패",
                Message = "작업 발급 중 오류가 발생했습니다.",
                LastError = "작업 발급 중 오류가 발생했습니다.",
                UpdatedAt = failedAt,
                ReportedAt = failedAt,
                CompletedAt = failedAt,
            };
            await _store.SaveJobSummaryAsync(
                failed, machineName ?? existing.MachineName, CancellationToken.None, correlationId);
            await _store.AddJobTransitionAsync(new JobTransition
            {
                JobId = jobId,
                Timestamp = failedAt,
                Event = "job-failed",
                FromState = existing.Summary.State.ToString(),
                ToState = UpdateJobState.Failed.ToString(),
                Phase = failed.Phase,
                Message = failed.Message,
                Actor = "system",
                CorrelationId = correlationId,
                DedupeKey = $"issue-failed:{jobId}",
            }, CancellationToken.None);
            await _store.AddAuditAsync(
                "system", "job-failed", $"{machineName ?? existing.MachineName}/{jobId}",
                "작업 발급 실패 보상", CancellationToken.None, correlationId);
        }
        catch
        {
            // 보상 실패가 원래 오류/취소를 가리지 않는다.
        }
    }

    private static AgentCommand NewStartCommand(
        string agentId,
        string payloadJson,
        DateTimeOffset issuedAt) => new()
    {
        CommandId = Guid.NewGuid().ToString("N"),
        AgentId = agentId,
        Type = CommandType.StartJob,
        PayloadJson = payloadJson,
        Status = CommandStatus.Pending,
        IssuedBy = "teacher",
        CreatedAt = issuedAt,
        ExpiresAt = CommandPolicy.ExpiresAt(CommandType.StartJob, issuedAt),
    };

    private static JobStartOutcome Reject(string error) => Reject([error]);

    private static JobStartOutcome Reject(IEnumerable<string> errors)
    {
        var messages = errors.Distinct(StringComparer.Ordinal).ToList();
        return new JobStartOutcome(
            StatusCodes.Status400BadRequest,
            Errors: messages.Count > 0 ? messages : ["작업 시작 요청이 올바르지 않습니다."]);
    }
}
