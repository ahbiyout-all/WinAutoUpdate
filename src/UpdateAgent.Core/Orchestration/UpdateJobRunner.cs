using Microsoft.Extensions.Logging;
using UpdateAgent.Guards;
using UpdateAgent.Core.Maestro;
using UpdateAgent.Core.Policy;
using UpdateAgent.Core.Preflight;
using UpdateAgent.Core.Reboot;
using UpdateAgent.Core.Sessions;
using UpdateAgent.Core.Storage;
using UpdateAgent.Core.Windows;
using UpdateAgent.Core.Windows.Update;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Core.Orchestration;

public sealed class UpdateJobRunnerOptions
{
    public string AgentId { get; init; } = AgentIdentity.GetAgentId();
    public string AgentName { get; init; } = Environment.MachineName;
    public bool DryRun { get; init; }
    public OsInfo? OsOverride { get; init; }

    /// <summary>일시 오류로 작업이 실패했을 때 같은 실행에서 자동 재시도할 최대 횟수.</summary>
    public int MaxAutoRetries { get; init; } = 1;

    /// <summary>자동 재시도 전 대기 시간. Windows Update가 정착할 시간을 준다.</summary>
    public TimeSpan AutoRetryDelay { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// 테스트 전용: 작업 시작 전 재부팅을 건너뛴다. 시작 전 재부팅 동작 자체는
    /// PreStartRebootTests가 검증하고, 다른 시나리오 테스트는 이 재부팅을 원하지 않는다.
    /// </summary>
    internal bool SkipPreStartReboot { get; init; }
}

public sealed record StartJobResult
{
    public bool Started { get; init; }
    public required PreflightResult Preflight { get; init; }
    public JobSummary? Job { get; init; }
    public string Message { get; init; } = "";
}

/// <summary>
/// 업데이트 작업 상태 머신.
/// 검색 → 다운로드 → 설치 → 재부팅 → 재개를 반복하며, 최대 재부팅 횟수와 실패 격리를 적용한다.
/// </summary>
public sealed class UpdateJobRunner : IAsyncDisposable
{
    private readonly IWuaClient _wua;
    private readonly IJobStore _store;
    private readonly IPreflightChecker _preflight;
    private readonly IRestorationProvider _maestro;
    private readonly IRebootManager _reboot;
    private readonly IUserSessionProbe _sessions;
    private readonly IJobProgressSink _sink;
    private readonly UpdateJobRunnerOptions _options;
    private readonly Action _ensureLatestOptIn;
    private readonly Action _ensureMicrosoftUpdateOptIn;
    private readonly ILogger<UpdateJobRunner> _logger;
    private readonly SemaphoreSlim _control = new(1, 1);
    private readonly SemaphoreSlim _persistLock = new(1, 1);

    private CancellationTokenSource? _runCts;
    private Task? _runTask;
    private JobContext? _activeContext;
    private JobDetail? _current;
    private OsInfo? _os;
    private volatile bool _isRunning;
    private volatile bool _manualPause;
    private volatile bool _cancelRequested;
    private volatile bool _forceCancelled;
    private volatile bool _shutdownRequested;
    private volatile bool _startupPauseRequested;
    private volatile bool _startupCancelRequested;
    private volatile PauseReason _pauseReason;
    private DateTimeOffset? _pausedSince;

    public UpdateJobRunner(
        IWuaClient wua,
        IJobStore store,
        IPreflightChecker preflight,
        IRestorationProvider maestro,
        IRebootManager reboot,
        IUserSessionProbe sessions,
        IJobProgressSink sink,
        ILogger<UpdateJobRunner> logger,
        UpdateJobRunnerOptions? options = null,
        Action? ensureLatestOptIn = null,
        Action? ensureMicrosoftUpdateOptIn = null)
    {
        _wua = wua;
        _store = store;
        _preflight = preflight;
        _maestro = maestro;
        _reboot = reboot;
        _sessions = sessions;
        _sink = sink;
        _logger = logger;
        _options = options ?? new UpdateJobRunnerOptions();
        _ensureLatestOptIn = ensureLatestOptIn ?? (() => LatestUpdatesOptIn.EnsureOptedIn());
        _ensureMicrosoftUpdateOptIn =
            ensureMicrosoftUpdateOptIn ?? (() => MicrosoftUpdateOptIn.EnsureRegistered());
    }

    public bool IsRunning => _isRunning;
    public JobDetail? Current => _current;
    public OsInfo? Os => _os;

    public event EventHandler<JobDetail>? ProgressChanged;
    public event EventHandler<JobSummary>? RebootScheduled;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _store.InitializeAsync(cancellationToken);
        _os = _options.OsOverride ?? WindowsOsInfoProvider.GetCurrent();
        _logger.LogInformation(
            "UpdateAgent 초기화: {Os}, agent={AgentId}, dryRun={DryRun}",
            _os.SupportSummary,
            _options.AgentId,
            _options.DryRun);
    }

    public async Task<PreflightResult> RunPreflightAsync(
        UpdatePolicy policy,
        bool maestroConfirmed,
        CancellationToken cancellationToken = default)
    {
        EnsureInitialized();
        var maestro = await _maestro.DetectAsync(cancellationToken);
        return await _preflight.CheckAsync(policy, _os!, maestro, maestroConfirmed, cancellationToken);
    }

    public async Task<ScanReport> ScanAsync(UpdatePolicy policy, CancellationToken cancellationToken = default)
    {
        EnsureInitialized();
        var scanner = new UpdateScanner(_wua, _os);
        // 검색 결과와 실제 실행이 같은 정책 규칙을 사용해야 한다.
        return await scanner.ScanAsync(policy.ForExecution(_os), cancellationToken);
    }

    public async Task<StartJobResult> StartAsync(
        UpdatePolicy policy,
        bool maestroConfirmed,
        string confirmedBy = "teacher",
        string? jobIdOverride = null,
        CancellationToken cancellationToken = default)
    {
        EnsureInitialized();
        // 서버가 정책을 잘못 전달하거나 구버전 에이전트 캐시가 남아 있어도
        // 실행 직전에 OS 안전 규칙을 한 번 더 적용한다.
        // 원격 StartJob 페이로드는 이 지점을 반드시 통과한다.
        policy = policy.ForExecution(_os);
        await _control.WaitAsync(cancellationToken);
        try
        {
            // 유지보수 창 자동 일시정지는 활성 작업이 없을 때 StartJob보다 먼저 도착할 수 있다.
            // 이 경우 다음 시작 루프가 창 밖 일시정지 상태를 이어받아야 한다(서버의 maintenance_paused_at 1회성 보장).
            // 수동 일시정지는 기존처럼 명시적 활성 작업이 없으면 no-op으로 처리되어 시작을 막지 않는다.
            var preserveMaintenancePause = _pauseReason == PauseReason.MaintenanceWindow && !_manualPause;
            _startupPauseRequested = false;
            _startupCancelRequested = false;
            if (!preserveMaintenancePause && _pauseReason == PauseReason.MaintenanceWindow && _manualPause)
            {
                _pauseReason = PauseReason.None;
                _pausedSince = null;
            }

            // _isRunning만으로는 부족하다. Paused/PendingReboot/Rebooting은 루프가 끝난 뒤에도
            // 비종료 상태로 남으므로, 이전 루프가 아직 끝나지 않았거나 현재/DB에 비종료 작업이
            // 있으면 새 작업을 시작하지 않고 기존 작업을 돌려준다.
            if (_runTask is { IsCompleted: false } || _current is { Summary.IsTerminal: false })
            {
                return new StartJobResult
                {
                    Started = false,
                    Preflight = new PreflightResult(),
                    Job = _current?.Summary,
                    Message = "이미 업데이트 작업이 진행 중입니다.",
                };
            }

            var activeInStore = await _store.GetActiveJobAsync(_options.AgentId, cancellationToken);
            if (activeInStore is not null)
            {
                _current = activeInStore;
                return new StartJobResult
                {
                    Started = false,
                    Preflight = new PreflightResult(),
                    Job = activeInStore.Summary,
                    Message = "이미 업데이트 작업이 진행 중입니다.",
                };
            }

            var detection = await _maestro.DetectAsync(cancellationToken);

            if (policy.RequireMaestroManualConfirmation && !maestroConfirmed)
            {
                return new StartJobResult
                {
                    Started = false,
                    Preflight = new PreflightResult
                    {
                        Checks =
                        [
                            PreflightCheck.Block(
                                "Maestro 복원 확인",
                                "Maestro 복원을 '매 부팅 자동 복구'에서 '수동 복구/해제'로 전환한 뒤 확인해야 합니다."),
                        ],
                    },
                    Message = "Maestro 수동 확인이 필요합니다.",
                };
            }

            var preflight = await _preflight.CheckAsync(
                policy, _os!, detection, maestroConfirmed, cancellationToken);

            if (!preflight.CanStart)
            {
                var reason = string.Join(" / ", preflight.BlockingChecks.Select(c => c.Message));
                _logger.LogWarning("사전 점검 차단: {Reason}", reason);
                return new StartJobResult
                {
                    Started = false,
                    Preflight = preflight,
                    Message = $"사전 점검 실패: {reason}",
                };
            }

            var jobId = string.IsNullOrWhiteSpace(jobIdOverride)
                ? JobIdGuard.Create(UtcClock.Now, Guid.NewGuid())
                : jobIdOverride;
            if (policy.RequireMaestroManualConfirmation)
            {
                await _maestro.ConfirmProtectionSuspendedAsync(jobId, confirmedBy, cancellationToken);
            }

            var context = new JobContext
            {
                JobId = jobId,
                AgentId = _options.AgentId,
                AgentName = _options.AgentName,
                Policy = policy,
                IsDryRun = _options.DryRun,
                PreflightChecks = preflight.Checks.ToList(),
                MaxRebootCount = policy.MaxRebootCount,
                State = UpdateJobState.Pending,
                Phase = "작업 준비",
                Message = "업데이트 작업을 시작합니다.",
                RequiresMaestroAttention = detection.Installed && policy.RequireMaestroManualConfirmation,
            };

            await PersistAsync(context, cancellationToken);
            // 저장 중 취소됐으면 런루프를 새로 만들지 않는다. 저장된 Pending 작업은
            // 다음 시작 때 ResumeIfNeeded가 이어받는다.
            cancellationToken.ThrowIfCancellationRequested();
            // 런루프가 시작되면 context.State가 곧 Scanning으로 바뀔 수 있다. 응답은
            // 시작 시점의 일관된 스냅샷을 반환해 호출자가 상태를 오판하지 않게 한다.
            var startedSummary = context.ToSummary();
            StartRunLoop(context);
            _logger.LogInformation("작업 시작: {JobId}", jobId);

            return new StartJobResult
            {
                Started = true,
                Preflight = preflight,
                Job = startedSummary,
                Message = "업데이트 작업을 시작했습니다.",
            };
        }
        finally
        {
            _control.Release();
        }
    }

    /// <summary>서비스 시작 시 호출. 재부팅/크래시 후 남은 작업을 재개한다.</summary>
    public async Task<JobSummary?> ResumeIfNeededAsync(CancellationToken cancellationToken = default)
    {
        EnsureInitialized();
        await _control.WaitAsync(cancellationToken);
        try
        {
            _startupPauseRequested = false;
            _startupCancelRequested = false;

            if (_isRunning) return _current?.Summary;

            var detail = await _store.GetActiveJobAsync(_options.AgentId, cancellationToken);
            if (detail is null) return null;

            if (detail.Summary.IsTerminal) return detail.Summary;

            var context = JobContext.FromDetail(detail);
            // 캐시된 정책이 오래된/OS 안전 규칙을 어기는 상태로 남아 있어도 재개 시 다시 정규화한다.
            context.Policy = context.Policy.ForExecution(_os);
            context.MaxRebootCount = context.Policy.MaxRebootCount;
            // 서비스가 다시 시작됐다는 것은 예약 카운트다운 단계를 벗어났다는 뜻이다.
            // 이 플래그는 실행 중인 작업이 건 예약만 취소하기 위한 소유권 표시이므로,
            // 재개 후에는 남아 있어도 다른 도구의 예약 전원을 취소하지 않도록 지운다.
            // 메모리에서만 지우면 재개 전에 도착한 취소가 DB의 남은 플래그를 보고
            // shutdown.exe /a로 다른 도구의 예약까지 취소할 수 있으므로 즉시 저장한다.
            if (context.PowerActionScheduled)
            {
                context.PowerActionScheduled = false;
                await PersistAsync(context, cancellationToken);
            }
            // 저장 직후의 캐시도 해소된 소유권을 반영해야 한다. 저장 전 스냅샷인 detail을
            // 다시 캐시에 넣으면 다음 취소가 오래된 플래그를 읽을 수 있다.
            _current = context.ToDetail();

            if (context.RebootCount > 0
                && !context.RestoreVerified
                && context.Policy.VerifyRestoreMarkerAfterReboot
                && context.State is UpdateJobState.Rebooting
                    or UpdateJobState.PendingReboot
                    or UpdateJobState.Downloading
                    or UpdateJobState.Installing
                    or UpdateJobState.Scanning
                    or UpdateJobState.Paused)
            {
                var verification = await _maestro.VerifyAfterRebootAsync(context.JobId, cancellationToken);
                context.MarkerVerification = verification;

                if (!verification.Verified)
                {
                    _logger.LogError("복원 마커 검증 실패: {Message}", verification.Message);
                    context.State = UpdateJobState.Failed;
                    context.Phase = "복원 위험";
                    context.PauseReason = PauseReason.RestoreRisk;
                    context.LastError = verification.Message;
                    context.Message = verification.Message;
                    context.RequiresMaestroAttention = true;
                    context.CompletedAt = UtcClock.Now;
                    await PersistAsync(context, CancellationToken.None);
                    _current = context.ToDetail();
                    return context.ToSummary();
                }

                context.RestoreVerified = true;
                context.Message = verification.Message;
                _logger.LogInformation("복원 마커 검증 통과: {Message}", verification.Message);
            }

            // 크래시/재부팅 직후 Downloading/Installing으로 남은 항목은 완료되었는지 알 수 없다.
            // 건너뛰면 작업이 100% 완료로 보고되므로 재시도 큐로 되돌린 뒤 저장한다.
            var requeued = 0;
            for (var i = 0; i < context.Items.Count; i++)
            {
                var item = context.Items[i];
                if (item.State is not (UpdateItemState.Downloading or UpdateItemState.Installing)) continue;

                context.Items[i] = item with
                {
                    State = UpdateItemState.Pending,
                    CompletedAt = null,
                };
                requeued++;
            }

            if (requeued > 0)
            {
                _logger.LogWarning("중단된 작업 항목 {Count}건을 재시도 큐로 되돌립니다.", requeued);
            }

            if (context.State != UpdateJobState.Paused)
            {
                // 재부팅/종료로 멈춘 구간은 실행 시간으로 세지 않는다.
                var downtime = UtcClock.Now - context.UpdatedAt;
                if (downtime > TimeSpan.Zero)
                {
                    context.StartedAt = context.StartedAt.Add(downtime);
                }
            }

            context.State = context.State == UpdateJobState.Paused ? UpdateJobState.Paused : UpdateJobState.Pending;
            context.Phase = context.State == UpdateJobState.Paused ? "일시중지" : "재개 준비";
            context.Message = "중단된 업데이트 작업을 재개합니다.";
            await PersistAsync(context, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            // StartRunLoop가 백그라운드에서 상태를 변경하기 전에 응답 스냅샷을 만든다.
            // 그렇지 않으면 재개 직후 반환 상태가 Pending/Scanning 사이에서 흔들린다.
            var resumedSummary = context.ToSummary();
            StartRunLoop(context);
            return resumedSummary;
        }
        finally
        {
            _control.Release();
        }
    }

    public async Task<JobSummary?> PauseAsync(
        PauseReason reason = PauseReason.Manual,
        CancellationToken cancellationToken = default)
    {
        // 시작(사전 점검)이 _control을 오래 쥐고 있어도 의도가 사라지지 않게 먼저 기록한다.
        if (reason == PauseReason.Manual) _startupPauseRequested = true;
        await _control.WaitAsync(cancellationToken);
        try
        {
            _pauseReason = reason;
            _manualPause = reason == PauseReason.Manual;
            _pausedSince ??= UtcClock.Now;
            var acted = false;

            if (_activeContext is not null && !_activeContext.IsTerminal)
            {
                acted = true;
                _activeContext.PauseReason = reason;
                // 마감 시각을 즉시 기록해 둔다. 체크포인트 전에 서비스가 종료돼도
                // 재시작 시 일시중지 기간이 처음부터 다시 늘어나지 않는다.
                // 유지보수 창 종료 일시정지는 교사가 직접 재개할 때까지 유지하므로 마감을 두지 않는다.
                _activeContext.PauseUntil = reason == PauseReason.MaintenanceWindow
                    ? null
                    : PauseDeadline(_activeContext.Policy);
                _activeContext.Message = PauseMessage(reason);
                // 재부팅이 이미 예약됐으면 상태만 Paused로 바꿔서는 막을 수 없다.
                // 이 작업이 직접 건 예약만 취소하고, 취소했으면 소모한 횟수도 되돌린다.
                if (_activeContext.State is UpdateJobState.PendingReboot or UpdateJobState.Rebooting
                    && _activeContext.PowerActionScheduled)
                {
                    await CancelScheduledRebootAsync();
                    RollBackScheduledReboot(_activeContext);
                    // 실행 루프가 방금 끝난 경우에도 취소/회계 되돌림이 DB에 남게 한다.
                    await PersistAsync(_activeContext, cancellationToken);
                }

                // 실행 중이면 현재 항목이 끝난 뒤 러너가 상태를 갱신한다.
                if (!_isRunning)
                {
                    _activeContext.State = UpdateJobState.Paused;
                    _activeContext.Phase = "일시중지";
                    _activeContext.PauseUntil = reason == PauseReason.MaintenanceWindow
                        ? null
                        : PauseDeadline(_activeContext.Policy);
                    await PersistAsync(_activeContext, cancellationToken);
                }
            }
            else
            {
                var detail = await _store.GetActiveJobAsync(_options.AgentId, cancellationToken);
                if (detail is not null)
                {
                    var context = JobContext.FromDetail(detail);
                    // 다른 도구가 예약한 재부팅은 이 작업의 소유가 아니므로 건드리지 않는다.
                    if (context.State is UpdateJobState.PendingReboot or UpdateJobState.Rebooting
                        && context.PowerActionScheduled)
                    {
                        await CancelScheduledRebootAsync();
                        RollBackScheduledReboot(context);
                    }

                    context.State = UpdateJobState.Paused;
                    context.Phase = "일시중지";
                    context.PauseReason = reason;
                    context.Message = PauseMessage(reason);
                    context.PauseUntil = reason == PauseReason.MaintenanceWindow
                        ? null
                        : PauseDeadline(context.Policy);
                    await PersistAsync(context, cancellationToken);
                    _current = context.ToDetail();
                    acted = true;
                }
            }

            // 실제로 일시중지한 작업이 없을 때 지난 종료 요약으로 성공을 보고하지 않는다.
            return acted ? _current?.Summary : null;
        }
        finally
        {
            _control.Release();
        }
    }

    public async Task<JobSummary?> ResumeFromPauseAsync(CancellationToken cancellationToken = default)
    {
        _startupPauseRequested = false;
        await _control.WaitAsync(cancellationToken);
        try
        {
            var pausedSince = _pausedSince;
            _manualPause = false;
            _pauseReason = PauseReason.None;
            _pausedSince = null;

            if (_isRunning)
            {
                if (_activeContext is not null && _activeContext.State == UpdateJobState.Paused)
                {
                    _activeContext.State = UpdateJobState.Pending;
                    _activeContext.Phase = "재개 준비";
                    _activeContext.PauseReason = PauseReason.None;
                    _activeContext.Message = "작업을 재개합니다.";
                    await PersistAsync(_activeContext, cancellationToken);
                }

                return _current?.Summary;
            }

            // 실행 중이 아닌 일시중지는 DB 상태가 Paused로 남아 있으면 ResumeIfNeeded가 다시 멈춘다.
            // 재개 의도를 먼저 확정하고, 일시중지 구간은 실행 시간에서 제외한다.
            var detail = _current ?? await _store.GetActiveJobAsync(_options.AgentId, cancellationToken);
            if (detail is not null && !detail.Summary.IsTerminal)
            {
                var context = JobContext.FromDetail(detail);
                if (pausedSince.HasValue)
                {
                    context.StartedAt = context.StartedAt.Add(UtcClock.Now - pausedSince.Value);
                }

                context.State = UpdateJobState.Pending;
                context.Phase = "재개 준비";
                context.PauseReason = PauseReason.None;
                context.PauseUntil = null;
                context.Message = "작업을 재개합니다.";
                await PersistAsync(context, cancellationToken);
            }
        }
        finally
        {
            _control.Release();
        }

        return await ResumeIfNeededAsync(cancellationToken);
    }

    /// <summary>기존 협력적 취소. 일반 "취소" 명령은 이 경로를 그대로 사용한다.</summary>
    public Task<JobSummary?> CancelAsync(CancellationToken cancellationToken = default) =>
        CancelAsync(false, cancellationToken);

    /// <summary>
    /// 작업 중단. force=true면 예약 재부팅·남은 업데이트를 취소하고 오버레이 잠금도 즉시 해제 대상으로 표시한다.
    /// 진행 중인 Windows Update 설치 자체는 안전한 체크포인트까지 기다린 뒤 멈춘다(설치 도중 강제 종료 불가).
    /// </summary>
    public async Task<JobSummary?> CancelAsync(bool force, CancellationToken cancellationToken = default)
    {
        // 시작 요청이 사전 점검/저장을 위해 _control을 쥐고 있는 동안 취소 플래그를 먼저 세팅하면
        // StartRunLoop가 플래그를 초기화해 중단 요청이 사라진다. 플래그 설정과 런루프 취소를
        // 시작과 같은 임계구역에서 수행해 이 경쟁을 막는다.
        // 다만 락 대기 중 호출자 시간 초과로 의도가 사라지지 않게 시작 전용 플래그를 먼저 기록한다.
        _startupCancelRequested = true;
        if (force) _forceCancelled = true;
        await _control.WaitAsync(cancellationToken);
        try
        {
            if (force) _forceCancelled = true;
            _cancelRequested = true;
            _manualPause = false;
            _pauseReason = PauseReason.None;

            if (force)
            {
                // shutdown.exe /a는 이 PC의 모든 예약 종료/재부팅을 취소한다.
                // 일반 취소는 이 작업이 소유한 예약만 취소해야 다른 도구의 예약을 지우지 않는다.
                try
                {
                    await _reboot.CancelRebootAsync(CancellationToken.None);
                }
                catch
                {
                    // 예약된 재부팅이 없으면 실패한다. 무시한다.
                }
            }

            try
            {
                _runCts?.Cancel();
            }
            catch
            {
                // ignore
            }

            var acted = false;
            if (_activeContext is not null && !_activeContext.IsTerminal)
            {
                acted = true;
                // 일반 취소라도 이 작업이 직접 예약한 재부팅은 남겨두면 안 된다.
                // 취소 후에는 소모한 재부팅/재확인 횟수도 되돌린다.
                if (!force && _activeContext.PowerActionScheduled)
                {
                    await CancelScheduledRebootAsync();
                    RollBackScheduledReboot(_activeContext);
                }

                // PendingReboot/Rebooting은 런루프가 이미 반환을 준비하는 단계라
                // 다음 취소 체크포인트가 없다. 여기서 바로 종료 상태를 확정한다.
                if (!_isRunning
                    || _activeContext.State is UpdateJobState.PendingReboot or UpdateJobState.Rebooting)
                {
                    MarkCancelled(_activeContext);
                    await PersistAsync(_activeContext, cancellationToken);
                }
                // 실행 중이면 런루프가 다음 체크포인트에서 MarkCancelled + 저장을 수행한다.
            }
            else
            {
                var detail = await _store.GetActiveJobAsync(_options.AgentId, cancellationToken);
                if (detail is not null)
                {
                    var context = JobContext.FromDetail(detail);
                    if (!force && context.PowerActionScheduled)
                    {
                        await CancelScheduledRebootAsync();
                        RollBackScheduledReboot(context);
                    }

                    MarkCancelled(context);
                    await PersistAsync(context, cancellationToken);
                    _current = context.ToDetail();
                    acted = true;
                }
            }

            // 실제로 취소한 작업이 없을 때 지난 종료 요약으로 성공을 보고하지 않는다.
            return acted ? _current?.Summary : null;
        }
        finally
        {
            _control.Release();
        }
    }

    private async Task CancelScheduledRebootAsync()
    {
        try
        {
            await _reboot.CancelRebootAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            // 예약된 재부팅이 없을 때도 shutdown.exe /a는 실패한다. 상태 표시는 그대로 둔다.
            _logger.LogDebug(ex, "일시중지 시 예약 재부팅 취소 실패");
        }
    }

    /// <summary>
    /// 이 작업이 예약한 재부팅을 취소한 뒤 소모한 횟수를 되돌린다.
    /// 실제로 재부팅하지 않았는데 RebootCount만 소모되어 최대 횟수에 일찍 도달하는 것을 막는다.
    /// </summary>
    private static void RollBackScheduledReboot(JobContext context)
    {
        if (!context.PowerActionScheduled) return;
        context.PowerActionScheduled = false;
        context.RebootCount = Math.Max(0, context.RebootCount - 1);
        if (context.RecheckPending)
        {
            context.RecheckPending = false;
            context.RecheckCount = Math.Max(0, context.RecheckCount - 1);
        }
    }

    private void MarkCancelled(JobContext context)
    {
        // 이 작업이 아직 소유한 예약 전원이 있으면 취소된 것으로 보고 횟수도 되돌린다.
        // 강제 중단 경로는 예약을 이미 취소했을 수 있지만, 플래그가 남아 있으면 여기서 정리한다.
        RollBackScheduledReboot(context);
        context.State = UpdateJobState.Cancelled;
        context.Phase = _forceCancelled ? "강제 중단됨" : "취소됨";
        context.Message = _forceCancelled
            ? "강제 중단 요청으로 업데이트를 중지했습니다. 설치 중이던 항목은 완료될 수 있습니다."
            : "교사가 작업을 취소했습니다.";
        context.CompletedAt = UtcClock.Now;
    }

    /// <summary>
    /// 서비스 종료로 인한 취소는 사용자 취소가 아니다. 완료 처리하지 않고 재개 가능한 상태로 남긴다.
    /// </summary>
    private void LeaveResumableOnShutdown(JobContext context)
    {
        context.CompletedAt = null;
        context.LastError = null;

        if (context.State == UpdateJobState.Paused || _pauseReason != PauseReason.None)
        {
            context.State = UpdateJobState.Paused;
            context.Phase = "일시중지";
            context.PauseReason = _pauseReason == PauseReason.None ? PauseReason.Manual : _pauseReason;
            if (_pauseReason != PauseReason.MaintenanceWindow)
            {
                context.PauseUntil ??= PauseDeadline(context.Policy);
            }
            context.Message = "서비스 종료로 중단되었습니다. 다시 시작하면 이어서 진행합니다.";
            return;
        }

        context.State = UpdateJobState.Pending;
        context.Phase = "재개 대기";
        context.PauseReason = PauseReason.None;
        context.PauseUntil = null;
        context.Message = "서비스 종료로 중단되었습니다. 다시 시작하면 이어서 진행합니다.";
    }

    private void StartRunLoop(JobContext context)
    {
        _activeContext = context;
        _current = context.ToDetail();
        _isRunning = true;
        // 시작(사전 점검) 중 도착한 취소/일시중지 의도는 루프 시작 시 지우지 않는다.
        // 유지보수 창 자동 일시정지는 StartJob보다 먼저 도착할 수 있으므로 보존한다.
        var pendingMaintenancePause = _pauseReason == PauseReason.MaintenanceWindow && !_manualPause;
        var startupCancel = _startupCancelRequested;
        var startupPause = _startupPauseRequested;
        _startupCancelRequested = false;
        _startupPauseRequested = false;
        _cancelRequested = startupCancel;
        if (!startupCancel) _forceCancelled = false;
        // 재부팅 복귀 후 재개된 일시정지 작업은 PauseUntil이 지나면 자동 재개한다.
        var resumePaused = context.State == UpdateJobState.Paused;
        _pauseReason = resumePaused
            ? context.PauseReason
            : startupPause
                ? PauseReason.Manual
                : pendingMaintenancePause
                    ? PauseReason.MaintenanceWindow
                    : PauseReason.None;
        // PauseUntil은 자동 재개 시각이지 일시정지 시작 시각이 아니다.
        // 재부팅 후 남은 일시정지 시간이 다시 연장되지 않도록 기존 pausedSince를 유지한다.
        _pausedSince = resumePaused
            ? context.PauseUntil.HasValue && EffectiveMaxPauseHours(context.Policy) > 0
                ? SubtractHoursSafely(context.PauseUntil.Value, EffectiveMaxPauseHours(context.Policy))
                : UtcClock.Now
            : (startupPause || pendingMaintenancePause)
                ? (_pausedSince ?? UtcClock.Now)
                : null;
        _manualPause = startupPause || (resumePaused && context.PauseReason == PauseReason.Manual);
        _runCts = new CancellationTokenSource();
        var token = _runCts.Token;
        _runTask = Task.Run(() => RunJobAsync(context, token), CancellationToken.None);
    }

    private async Task RunJobAsync(JobContext context, CancellationToken cancellationToken)
    {
        var installedThisRun = false;
        // 재부팅 후 재개된 작업은 이미 사전 재부팅을 거쳤으므로 같은 재부팅을 반복하지 않는다.
        var preStartRebootEvaluated = context.RebootCount > 0;
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_forceCancelled) throw new OperationCanceledException(cancellationToken);
                await WaitForResumeAsync(context, cancellationToken);
                if (_cancelRequested) throw new OperationCanceledException(cancellationToken);

                if (context.RebootCount > context.MaxRebootCount)
                {
                    throw new JobFailureException(
                        $"최대 재부팅 횟수({context.MaxRebootCount}회)를 초과했습니다. 남은 업데이트를 수동으로 확인하세요.",
                        retryable: false);
                }

                // 검색/설치 전에 항상 먼저 재부팅한다(교사 요청).
                // 재부팅이 예약되면 런루프를 끝내고, 부팅 후 ResumeIfNeeded가 이 작업을 이어받는다.
                if (!preStartRebootEvaluated)
                {
                    preStartRebootEvaluated = true;
                    if (await RebootBeforeScanAsync(context, cancellationToken))
                    {
                        return;
                    }
                }

                // 이번 검색이 "완료 후 재확인" 회차인지 기억하고 플래그를 소비한다.
                // 재확인 검색에서 새 업데이트가 없으면 더 재부팅하지 않고 완료한다.
                var isRecheckScan = context.RecheckPending;
                context.RecheckPending = false;

                context.State = UpdateJobState.Scanning;
                context.Phase = isRecheckScan ? "완료 후 재확인 중" : "업데이트 검색 중";
                context.CurrentKb = null;
                context.Message = isRecheckScan
                    ? "재부팅 후 새 업데이트가 있는지 다시 확인합니다."
                    : "Windows Update에서 설치 가능한 업데이트를 검색합니다.";
                await PersistAsync(context, cancellationToken);

                WuaScanResult scan = null!;
                if (context.Policy.GetLatestUpdatesImmediately)
                {
                    _ensureLatestOptIn();
                }
                if (context.Policy.ReceiveOtherMicrosoftProductUpdates)
                {
                    _ensureMicrosoftUpdateOptIn();
                }
                for (var scanAttempt = 0; ; scanAttempt++)
                {
                    try
                    {
                        // 드라이버 검색도 항상 수행하고 정책이 선별한다(제외 목록에 사유와 함께 표시).
                        scan = await _wua.ScanAsync(
                            includeDrivers: true,
                            includeOptional: context.Policy.GetLatestUpdatesImmediately,
                            cancellationToken);
                        break;
                    }
                    catch (WuaException ex) when (scanAttempt < 2 && IsRetryableScanError(ex))
                    {
                        // Microsoft WUA 네트워크/서비스 오류는 일시적인 경우가 많다.
                        // 재부팅 직후처럼 WU가 아직 준비되지 않았을 때도 작업 전체를 실패로 만들지 않고 다시 검색한다.
                        _logger.LogWarning(ex,
                            "업데이트 검색 실패({Attempt}회차, {HResult}). 재시도합니다: {Message}",
                            scanAttempt + 1,
                            ex.HResultHex,
                            ex.Message);
                        await WaitForResumeAsync(context, cancellationToken);
                        await Task.Delay(TimeSpan.FromSeconds(scanAttempt == 0 ? 5 : 15), cancellationToken);
                    }
                    catch (WuaException ex)
                    {
                        throw new JobFailureException(
                            $"업데이트 검색 실패 ({ex.HResultHex}): {ex.Message}");
                    }
                }

                var evaluation = UpdatePolicyEvaluator.Filter(scan.Updates, context.Policy);
                var selected = evaluation.Selected;
                MergeItems(context, selected.Select(u => u.Info).ToList());
                await PersistAsync(context, cancellationToken);

                var pending = context.Items
                    .Where(i => i.State is UpdateItemState.Pending or UpdateItemState.Downloaded)
                    .ToList();

                if (pending.Count == 0)
                {
                    // 검색 중 들어온 일시중지 요청이 완료/재부팅을 가로지르지 않도록 확인한다.
                    await WaitForResumeAsync(context, cancellationToken);

                    // 시뮬레이션은 실제 설치가 없으므로 실제 WU 재부팅 요구를 근거로
                    // shutdown.exe를 예약하지 않는다. 검색 결과의 상태도 같은 이유로 무시한다.
                    var rebootRequiredAfterScan = false;
                    if (!_options.DryRun)
                    {
                        var status = await _wua.GetSystemStatusAsync(cancellationToken);
                        rebootRequiredAfterScan = status.RebootRequired || scan.Status.RebootRequired;
                    }

                    if (rebootRequiredAfterScan &&
                        context.Policy.RebootPolicy == RebootPolicy.Auto &&
                        context.RebootCount < context.MaxRebootCount)
                    {
                        await RebootAndStopAsync(context, "업데이트 적용을 위해 재부팅합니다.", cancellationToken);
                        return;
                    }

                    // 완료 후 재확인: 남은 업데이트와 재부팅 요구가 모두 없을 때,
                    // 사용자가 설정한 횟수만큼 자동 재부팅한 뒤 다시 검색한다.
                    // 재확인 검색에서 새 업데이트가 없으면(isRecheckScan) 더 반복하지 않고 완료한다.
                    // 이번 작업에서 실제로 설치한 항목이 없으면(이미 최신) 쓸데없는 재부팅을 하지 않는다.
                    if (!_options.DryRun
                        && !isRecheckScan
                        && context.InstalledItems > 0
                        && context.Policy.RecheckAfterReboot
                        && context.Policy.MaxRecheckCount > 0
                        && context.RecheckCount < context.Policy.MaxRecheckCount
                        && context.Policy.RebootPolicy == RebootPolicy.Auto
                        && context.RebootCount < context.MaxRebootCount)
                    {
                        var rebootDelay = RebootDelay.Normalize(context.Policy.RebootDelaySeconds);
                        await RebootAndStopAsync(
                            context,
                            "UpdateAgent: 업데이트 완료 후 다시 확인을 위해 재부팅합니다.",
                            cancellationToken,
                            phase: "재확인 재부팅",
                            noticeMessage:
                                $"업데이트 완료 후 다시 확인하기 위해 {rebootDelay}초 후 자동 재부팅합니다. " +
                                $"({context.RecheckCount + 1}/{context.Policy.MaxRecheckCount})",
                            recheck: true);
                        return;
                    }

                    // 이번 실행에서 아무것도 설치하지 못했고 이미 제한을 넘겼으면 실패한다.
                    // 설치를 마친 뒤 제한을 넘긴 경우는 완료를 우선한다.
                    if (!installedThisRun) CheckRuntimeLimit(context);

                    await CompleteAsync(context, cancellationToken);
                    return;
                }

                // 남은 작업이 없을 때의 완료는 실행 시간 제한보다 우선한다. 제한은
                // 실제로 남은 업데이트가 있을 때만 실패로 적용한다.
                CheckRuntimeLimit(context);

                var nativeById = selected.ToDictionary(u => u.Info.UpdateId, u => u, StringComparer.OrdinalIgnoreCase);

                // 다운로드
                context.State = UpdateJobState.Downloading;
                foreach (var item in pending.ToList())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await WaitForResumeAsync(context, cancellationToken);

                    if (!nativeById.TryGetValue(item.UpdateId, out var native))
                    {
                        MarkFailure(context, item, "검색 결과에서 업데이트를 찾을 수 없습니다.");
                        await PersistAsync(context, cancellationToken);
                        continue;
                    }

                    context.CurrentKb = item.KbArticleIds;
                    context.Phase = _options.DryRun ? "업데이트 다운로드 시뮬레이션" : "업데이트 다운로드 중";
                    context.Message = _options.DryRun
                        ? $"{item.KbArticleIds} 다운로드 시뮬레이션(실제 다운로드 없음)"
                        : $"{item.KbArticleIds} 다운로드 중";
                    SetItemState(context, item.UpdateId, UpdateItemState.Downloading);
                    await PersistAsync(context, cancellationToken);

                    WuaOperationResult result;
                    if (_options.DryRun)
                    {
                        result = WuaOperationResult.Ok("DRY RUN");
                    }
                    else
                    {
                        result = await _wua.DownloadAsync(native, cancellationToken);
                    }

                    if (result.Success)
                    {
                        SetItemState(context, item.UpdateId, UpdateItemState.Downloaded);
                    }
                    else
                    {
                        MarkFailure(context, FindItem(context, item.UpdateId), result.Message);
                    }

                    await PersistAsync(context, cancellationToken);
                }

                // 설치
                context.State = UpdateJobState.Installing;
                var rebootRequired = false;
                var installedThisPass = 0;
                var itemsToInstall = context.Items
                    .Where(i => i.State == UpdateItemState.Downloaded)
                    .ToList();

                foreach (var item in itemsToInstall)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await WaitForResumeAsync(context, cancellationToken);

                    if (!nativeById.TryGetValue(item.UpdateId, out var native))
                    {
                        continue;
                    }

                    context.CurrentKb = item.KbArticleIds;
                    context.Phase = _options.DryRun ? "업데이트 설치 시뮬레이션" : "업데이트 설치 중";
                    context.Message = _options.DryRun
                        ? $"{item.KbArticleIds} 설치 시뮬레이션(실제 설치 없음)"
                        : $"{item.KbArticleIds} 설치 중";
                    SetItemState(context, item.UpdateId, UpdateItemState.Installing);
                    await PersistAsync(context, cancellationToken);

                    WuaInstallResult result;
                    if (_options.DryRun)
                    {
                        result = WuaInstallResult.Ok(false, "DRY RUN");
                    }
                    else
                    {
                        result = await InstallWithBusyRetryAsync(
                            context, native, context.Policy, cancellationToken);
                    }

                    if (result.Success)
                    {
                        installedThisPass++;
                        rebootRequired |= result.RebootRequired;
                        SetItemState(context, item.UpdateId, UpdateItemState.Installed);
                    }
                    else
                    {
                        MarkFailure(context, FindItem(context, item.UpdateId), result.Message);
                    }

                    context.CurrentKb = null;
                    await PersistAsync(context, cancellationToken);
                }

                // DRY RUN의 설치 결과는 시뮬레이션이므로 실제 시스템 상태로 재부팅을 결정하지 않는다.
                if (!_options.DryRun)
                {
                    var systemStatus = await _wua.GetSystemStatusAsync(cancellationToken);
                    rebootRequired |= systemStatus.RebootRequired;
                }

                // 설치 직후의 일시중지 요청도 재부팅 예약 전에 반영한다.
                await WaitForResumeAsync(context, cancellationToken);

                if (rebootRequired)
                {
                    if (context.Policy.RebootPolicy != RebootPolicy.Auto)
                    {
                        _pauseReason = PauseReason.Manual;
                        _manualPause = true;
                        _pausedSince ??= UtcClock.Now;
                        context.State = UpdateJobState.Paused;
                        context.Phase = "재부팅 필요";
                        context.PauseReason = PauseReason.Manual;
                        context.PauseUntil = PauseDeadline(context.Policy);
                        context.Message = "업데이트 적용을 위해 재부팅이 필요합니다. 교사가 재부팅한 뒤 재개하세요.";
                        await PersistAsync(context, cancellationToken);
                        return;
                    }

                    if (context.RebootCount >= context.MaxRebootCount)
                    {
                        throw new JobFailureException(
                            $"최대 재부팅 횟수({context.MaxRebootCount}회)에 도달했습니다. 일부 업데이트가 남아 있을 수 있습니다.",
                            retryable: false);
                    }

                    await RebootAndStopAsync(context, "Windows Update 적용을 위해 자동 재부팅합니다.", cancellationToken);
                    return;
                }

                if (installedThisPass == 0)
                {
                    context.PassesWithoutProgress++;
                    if (context.PassesWithoutProgress >= 2)
                    {
                        throw new JobFailureException(
                            "업데이트 설치가 진행되지 않았습니다. 실패한 업데이트 로그를 확인하세요.");
                    }
                }
                else
                {
                    installedThisRun = true;
                    context.PassesWithoutProgress = 0;
                }

                // 재부팅 없이 추가 업데이트가 있을 수 있으므로 다시 검색한다.
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || _forceCancelled || _cancelRequested)
        {
            if (_shutdownRequested && !_forceCancelled && !_cancelRequested)
            {
                LeaveResumableOnShutdown(context);
            }
            else
            {
                MarkCancelled(context);
            }

            await PersistSafeAsync(context);
        }
        catch (JobFailureException ex)
        {
            if (await TryAutoRetryAsync(context, ex, cancellationToken))
            {
                // 같은 컨텍스트와 활성 작업 표시를 유지한 채 한 번만 더 실행한다.
                // 재귀 실행의 finally가 활성 작업을 정리하고, 이 호출의 finally는
                // ReferenceEquals 검사로 아무것도 하지 않는다.
                await RunJobAsync(context, cancellationToken);
                return;
            }

            if (_cancelRequested || _forceCancelled || cancellationToken.IsCancellationRequested)
            {
                // 재시도 대기 중 취소/서비스 종료된 경우는 실패가 아니다.
                if (_shutdownRequested && !_forceCancelled && !_cancelRequested)
                {
                    LeaveResumableOnShutdown(context);
                }
                else
                {
                    MarkCancelled(context);
                }

                await PersistSafeAsync(context);
                return;
            }

            context.State = UpdateJobState.Failed;
            context.Phase = "실패";
            context.LastError = ex.Message;
            context.Message = ex.Message;
            context.CompletedAt = UtcClock.Now;
            context.RequiresMaestroAttention = context.RequiresMaestroAttention || context.RebootCount > 0;
            await PersistSafeAsync(context);
            _logger.LogError(ex, "작업 실패: {JobId}", context.JobId);
        }
        catch (Exception ex)
        {
            context.State = UpdateJobState.Failed;
            context.Phase = "실패";
            context.LastError = ex.Message;
            context.Message = $"예기치 않은 오류: {ex.Message}";
            context.CompletedAt = UtcClock.Now;
            await PersistSafeAsync(context);
            _logger.LogError(ex, "작업 중 예외: {JobId}", context.JobId);
        }
        finally
        {
            if (ReferenceEquals(_activeContext, context))
            {
                _isRunning = false;
                _activeContext = null;
            }
        }
    }

    /// <summary>자동 재시도 대기 중 일시중지/취소를 확인하는 주기.</summary>
    private static readonly TimeSpan AutoRetryTick = TimeSpan.FromSeconds(15);

    /// <summary>
    /// 일시 오류로 끝난 작업을 같은 실행에서 한 번 더 시도한다. 재시도 횟수는 요약에 저장해
    /// 서비스가 재시작돼도 반복되지 않게 한다. 대기 중 취소/종료되면 false를 돌려준다.
    /// </summary>
    private async Task<bool> TryAutoRetryAsync(
        JobContext context,
        JobFailureException failure,
        CancellationToken cancellationToken)
    {
        // 최대 재부팅에 도달한 실패는 재시도해도 같은 지점에서 다시 실패한다.
        if (!failure.Retryable ||
            _options.MaxAutoRetries <= 0 ||
            context.AutoRetryCount >= _options.MaxAutoRetries ||
            context.RebootCount >= context.MaxRebootCount ||
            _cancelRequested ||
            _forceCancelled ||
            _shutdownRequested ||
            cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        context.AutoRetryCount++;
        context.PassesWithoutProgress = 0;
        context.State = UpdateJobState.Pending;
        context.Phase = "자동 재시도 대기";
        context.Message = $"일시 오류로 판단해 한 번 더 시도합니다: {failure.Message}";
        await PersistSafeAsync(context);
        _logger.LogWarning(
            failure,
            "작업 자동 재시도 {Attempt}/{Max}: {JobId}",
            context.AutoRetryCount,
            _options.MaxAutoRetries,
            context.JobId);

        var deadline = UtcClock.Now + _options.AutoRetryDelay;
        try
        {
            while (UtcClock.Now < deadline)
            {
                // 일시중지 중이면 재개될 때까지 기다린다. 그 시간만큼 재시도도 늦어진다.
                await WaitForResumeAsync(context, cancellationToken);
                if (_cancelRequested || _forceCancelled || cancellationToken.IsCancellationRequested)
                {
                    return false;
                }

                var remaining = deadline - UtcClock.Now;
                if (remaining <= TimeSpan.Zero) break;
                var slice = remaining < AutoRetryTick ? remaining : AutoRetryTick;
                await Task.Delay(slice, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            return false;
        }

        return !_cancelRequested && !_forceCancelled && !cancellationToken.IsCancellationRequested;
    }

    private async Task<WuaInstallResult> InstallWithBusyRetryAsync(
        JobContext context,
        WuaUpdate update,
        UpdatePolicy policy,
        CancellationToken cancellationToken)
    {
        // 정책의 WuBusyWaitMinutes가 실제 대기 시간을 결정한다. 무한 대기하지 않도록
        // 0/음수는 1분으로 보정하고, 마지막 재시도는 남은 시간만 기다린다.
        var retryDelay = TimeSpan.FromSeconds(30);
        var maxWait = TimeSpan.FromMinutes(Math.Max(1, policy.WuBusyWaitMinutes));
        var deadline = UtcClock.Now + maxWait;
        var attempt = 0;

        while (true)
        {
            await WaitForResumeAsync(context, cancellationToken);
            var result = await _wua.InstallAsync(update, cancellationToken);
            if (result.Success) return result;

            // 설치기 자체가 바쁨을 알린 경우(-1 센티널/진행 중 메시지)만 재시도한다.
            // CBS 서비스가 켜져 있다는 이유로 실제 실패를 재시도하면 시간만 낭비한다.
            var busy = result.ResultCode == -1
                       || result.Message.Contains("진행 중", StringComparison.Ordinal);

            if (!busy) return result;

            var remaining = deadline - UtcClock.Now;
            if (remaining <= TimeSpan.Zero) break;

            var delay = remaining < retryDelay ? remaining : retryDelay;
            attempt++;
            _logger.LogWarning(
                "Windows Update가 사용 중입니다. {Delay}초 후 재시도 ({Attempt}): {Message}",
                (int)delay.TotalSeconds,
                attempt,
                result.Message);
            await Task.Delay(delay, cancellationToken);
        }

        return WuaInstallResult.Failed(
            -1,
            0,
            $"Windows Update가 {policy.WuBusyWaitMinutes}분 동안 사용 중입니다. " +
            "Maestro/Windows Update 작업이 끝난 뒤 재개하세요.");
    }

    private async Task WaitForResumeAsync(JobContext context, CancellationToken cancellationToken)
    {
        var policy = context.Policy;
        var maxPauseHours = EffectiveMaxPauseHours(policy);

        if (!_manualPause && _pauseReason == PauseReason.None && policy.PauseOnUserLogon)
        {
            var probe = _sessions.Probe();
            if (probe.ProbeFailed || probe.Sessions.Count > 0)
            {
                _pauseReason = PauseReason.UserLoggedOn;
                _pausedSince ??= UtcClock.Now;
                if (probe.ProbeFailed)
                {
                    _logger.LogWarning(
                        "사용자 세션을 확인할 수 없어 일시중지합니다: {Error}", probe.Error);
                }
            }
        }

        if (!_manualPause && _pauseReason == PauseReason.None)
        {
            if (context.State == UpdateJobState.Paused)
            {
                context.State = UpdateJobState.Pending;
                context.PauseReason = PauseReason.None;
                context.PauseUntil = null;
                await PersistAsync(context, cancellationToken);
            }

            return;
        }

        var pauseStartedAt = _pausedSince;
        context.State = UpdateJobState.Paused;
        context.Phase = PausePhase(_pauseReason);
        context.PauseReason = _pauseReason;
        // 유지보수 창 종료 일시정지는 자동 재개하지 않으므로 마감 시각을 표시하지 않는다.
        context.PauseUntil = _pauseReason == PauseReason.MaintenanceWindow
            ? null
            : maxPauseHours > 0 && _pausedSince.HasValue
                ? AddHoursSafely(_pausedSince.Value, maxPauseHours)
                : null;
        context.Message = _pauseReason switch
        {
            PauseReason.UserLoggedOn =>
                "사용자가 로그온하여 업데이트를 일시중지했습니다. 로그오프하면 자동 재개됩니다.",
            PauseReason.WuBusy =>
                "Windows Update가 사용 중이어서 일시중지했습니다. 교사가 재개할 때까지 대기합니다.",
            PauseReason.RestoreRisk =>
                "복원 위험이 감지되어 일시중지했습니다. 교사가 확인한 뒤 재개하세요.",
            PauseReason.PreflightBlocked =>
                "사전 점검에서 차단되어 일시중지했습니다. 교사가 확인한 뒤 재개하세요.",
            PauseReason.WaitingForNetwork =>
                "네트워크를 확인할 수 없어 일시중지했습니다. 교사가 확인한 뒤 재개하세요.",
            PauseReason.MaintenanceWindow =>
                "유지보수 시간이 종료되어 작업을 일시정지했습니다. 교사가 재개할 때까지 대기합니다.",
            _ => "교사가 작업을 일시중지했습니다.",
        };
        await PersistAsync(context, cancellationToken);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_cancelRequested) throw new OperationCanceledException(cancellationToken);

            // 수동/로그온 일시중지 모두 OS별 최대 기간이 지나면 자동 재개한다.
            // TimeSpan.FromHours(int.MaxValue)는 오버플로하므로 double 비교를 유지한다.
            if ((_manualPause || _pauseReason == PauseReason.UserLoggedOn) &&
                maxPauseHours > 0 &&
                _pausedSince.HasValue &&
                (UtcClock.Now - _pausedSince.Value).TotalHours > maxPauseHours)
            {
                _logger.LogWarning(
                    "{Reason} 일시중지가 최대 시간({Hours}시간)을 초과하여 작업을 재개합니다.",
                    _pauseReason,
                    maxPauseHours);
                break;
            }

            if (_manualPause)
            {
                await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
                continue;
            }

            // ResumeFromPauseAsync가 이유를 지울 때까지 여기서 대기한다.
            if (_pauseReason == PauseReason.None) break;

            if (_pauseReason == PauseReason.UserLoggedOn)
            {
                var probe = _sessions.Probe();
                // 조회 실패는 "사용자 없음"이 아니므로 계속 대기한다(fail closed).
                if (!probe.ProbeFailed && probe.Sessions.Count == 0) break;

                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
                continue;
            }

            // WuBusy/RestoreRisk/PreflightBlocked/WaitingForNetwork 등은 자동 재개하지 않는다.
            await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
        }

        _manualPause = false;
        _pauseReason = PauseReason.None;
        _pausedSince = null;
        if (pauseStartedAt.HasValue)
        {
            // 일시중지 구간은 전체 실행 시간 제한에서 제외한다.
            context.StartedAt = context.StartedAt.Add(UtcClock.Now - pauseStartedAt.Value);
        }

        context.State = UpdateJobState.Pending;
        context.Phase = "재개 준비";
        context.PauseReason = PauseReason.None;
        context.PauseUntil = null;
        context.Message = "업데이트 작업을 재개합니다.";
        await PersistAsync(context, cancellationToken);
    }

    /// <summary>
    /// 작업을 시작하면 재부팅 대기 여부와 무관하게 검색/설치 전에 항상 먼저 재부팅한다(교사 요청).
    /// 이미 받아 둔 업데이트가 있으면 이 재부팅으로 적용되고, 새로 부팅한 환경에서 검사를 이어간다.
    /// 사전 재부팅 처리로 런루프를 멈췄으면 true.
    /// </summary>
    private async Task<bool> RebootBeforeScanAsync(
        JobContext context,
        CancellationToken cancellationToken)
    {
        // 시뮬레이션은 실제 재부팅을 예약하지 않는다. 수동 재부팅 정책도 교사 의도를 존중한다.
        if (_options.SkipPreStartReboot ||
            _options.DryRun ||
            context.Policy.RebootPolicy != RebootPolicy.Auto)
        {
            return false;
        }

        if (context.MaxRebootCount <= 0 || context.RebootCount >= context.MaxRebootCount)
        {
            return false;
        }

        var noticeSeconds = PreStartRebootNotice.Normalize(context.Policy.PreStartRebootNoticeSeconds);
        var message =
            $"업데이트 검사를 시작하기 전에 PC를 재부팅합니다. " +
            $"{noticeSeconds}초 후 자동으로 재부팅됩니다. 저장하지 않은 작업을 정리하세요. " +
            $"({context.RebootCount + 1}/{context.MaxRebootCount})";
        _logger.LogInformation(
            "작업 시작 전 재부팅 예약(항상): job={JobId}, notice={Notice}s",
            context.JobId,
            noticeSeconds);

        await RebootAndStopAsync(
            context,
            "UpdateAgent: 업데이트 검사 전에 재부팅합니다.",
            cancellationToken,
            delaySeconds: noticeSeconds,
            phase: "재부팅 준비",
            noticeMessage: message);
        return true;
    }

    private async Task RebootAndStopAsync(
        JobContext context,
        string reason,
        CancellationToken cancellationToken,
        int? delaySeconds = null,
        string? phase = null,
        string? noticeMessage = null,
        bool recheck = false)
    {
        var effectiveDelaySeconds = RebootDelay.Normalize(
            delaySeconds ?? context.Policy.RebootDelaySeconds);
        var previousRebootCount = context.RebootCount;
        var previousRecheckCount = context.RecheckCount;
        var previousRecheckPending = context.RecheckPending;
        var previousRestoreVerified = context.RestoreVerified;
        var previousRollbackCheckPending = context.RollbackCheckPending;
        context.RebootCount++;
        if (recheck)
        {
            context.RecheckCount++;
            context.RecheckPending = true;
        }
        context.RestoreVerified = false;
        // 이번 재부팅으로 적용된 설치 항목이 WUA에서 다시 나타나는지(롤백) 확인한다.
        // 다음 검색에서 한 번만 소비한다.
        context.RollbackCheckPending = context.InstalledItems > 0;
        context.PowerActionScheduled = false;
        context.State = UpdateJobState.PendingReboot;
        context.Phase = phase ?? "재부팅 준비";
        context.Message = noticeMessage ??
            $"{effectiveDelaySeconds}초 후 자동으로 재부팅합니다. ({context.RebootCount}/{context.MaxRebootCount})";
        context.CurrentKb = null;

        await _maestro.WriteResumeMarkerAsync(
            context.JobId,
            context.AgentId,
            context.RebootCount,
            "before-reboot",
            cancellationToken);

        await PersistAsync(context, cancellationToken);

        context.State = UpdateJobState.Rebooting;
        context.Phase = "재부팅 중";
        await PersistAsync(context, cancellationToken);
        RebootScheduled?.Invoke(this, context.ToSummary());

        _logger.LogInformation(
            "재부팅 예약: job={JobId}, count={Count}, delay={Delay}s",
            context.JobId,
            context.RebootCount,
            effectiveDelaySeconds);

        // 스케줄 직전에 다시 확인한다. 그 사이 교사 취소/일시중지가 도착했으면 예약하지 않는다.
        if (_cancelRequested || _manualPause || IsRestartBlockingPause(_pauseReason))
        {
            context.RebootCount = previousRebootCount;
            context.RecheckCount = previousRecheckCount;
            context.RecheckPending = previousRecheckPending;
            context.RestoreVerified = previousRestoreVerified;
            context.RollbackCheckPending = previousRollbackCheckPending;
            if (_cancelRequested)
            {
                MarkCancelled(context);
            }
            else
            {
                var pauseReason = _pauseReason == PauseReason.MaintenanceWindow
                    ? PauseReason.MaintenanceWindow
                    : PauseReason.Manual;
                context.State = UpdateJobState.Paused;
                context.Phase = "일시중지";
                context.PauseReason = pauseReason;
                context.PauseUntil = pauseReason == PauseReason.MaintenanceWindow
                    ? null
                    : PauseDeadline(context.Policy);
                context.Message = pauseReason == PauseReason.MaintenanceWindow
                    ? "유지보수 시간 종료로 일시정지되어 재부팅을 예약하지 않았습니다."
                    : "재부팅 예약 전에 일시중지되어 예약하지 않았습니다.";
            }

            await PersistAsync(context, CancellationToken.None);
            return;
        }

        try
        {
            await _reboot.ScheduleRebootAsync(effectiveDelaySeconds, reason, cancellationToken);
            // shutdown.exe 예약에 성공했다. 이 작업이 소유한 예약만 나중에 취소할 수 있도록
            // 소유권을 저장한다. 서비스가 곧 종료될 수 있어 즉시 저장한다.
            context.PowerActionScheduled = true;
            await PersistSafeAsync(context);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex.Message.Contains("1190", StringComparison.Ordinal))
        {
            // 이미 다른 재부팅/종료가 예약돼 있다. 그 재부팅 뒤에 재개하면 되므로 실패로 끝내지 않는다.
            // 이 예약은 우리 소유가 아니므로 취소 대상으로 표시하지 않는다.
            _logger.LogWarning(ex, "재부팅이 이미 예약되어 있어 기존 예약을 사용합니다: {JobId}", context.JobId);
        }
        catch (Exception ex)
        {
            // 예약에 실패했으면 횟수를 소비하지 않는다. 재개 시 다시 시도할 수 있다.
            context.RebootCount = previousRebootCount;
            context.RecheckCount = previousRecheckCount;
            context.RecheckPending = previousRecheckPending;
            context.RestoreVerified = previousRestoreVerified;
            context.RollbackCheckPending = previousRollbackCheckPending;
            context.PowerActionScheduled = false;
            _logger.LogWarning(ex, "재부팅 예약 실패로 일시중지합니다: {JobId}", context.JobId);
            _pauseReason = PauseReason.Manual;
            _manualPause = true;
            _pausedSince ??= UtcClock.Now;
            context.State = UpdateJobState.Paused;
            context.Phase = "재부팅 예약 실패";
            context.PauseReason = PauseReason.Manual;
            context.PauseUntil = PauseDeadline(context.Policy);
            context.Message = "재부팅 예약에 실패해 일시중지했습니다. 교사가 재개하면 다시 시도합니다.";
            await PersistAsync(context, CancellationToken.None);
            return;
        }

        // 예약 직후에도 다시 확인한다. 그 사이 도착한 취소/일시중지가 있으면 예약을 취소한다.
        if (_cancelRequested || _manualPause || IsRestartBlockingPause(_pauseReason))
        {
            if (context.PowerActionScheduled)
            {
                await CancelScheduledRebootAsync();
            }
            context.RebootCount = previousRebootCount;
            context.RecheckCount = previousRecheckCount;
            context.RecheckPending = previousRecheckPending;
            context.RestoreVerified = previousRestoreVerified;
            context.RollbackCheckPending = previousRollbackCheckPending;
            context.PowerActionScheduled = false;
            if (_cancelRequested)
            {
                MarkCancelled(context);
            }
            else
            {
                var pauseReason = _pauseReason == PauseReason.MaintenanceWindow
                    ? PauseReason.MaintenanceWindow
                    : PauseReason.Manual;
                context.State = UpdateJobState.Paused;
                context.Phase = "일시중지";
                context.PauseReason = pauseReason;
                context.PauseUntil = pauseReason == PauseReason.MaintenanceWindow
                    ? null
                    : PauseDeadline(context.Policy);
                context.Message = pauseReason == PauseReason.MaintenanceWindow
                    ? "유지보수 시간 종료로 일시정지되어 재부팅 예약을 취소했습니다."
                    : "재부팅 예약 후 일시중지되어 예약을 취소했습니다.";
            }

            await PersistAsync(context, CancellationToken.None);
            return;
        }

        // shutdown.exe가 예약되면 서비스는 곧 종료된다. 상태는 이미 저장되어 있다.
    }

    private async Task CompleteAsync(JobContext context, CancellationToken cancellationToken)
    {
        context.State = UpdateJobState.Completed;
        context.Phase = "완료";
        context.Message = BuildCompletionMessage(context);
        context.CompletedAt = UtcClock.Now;
        context.CurrentKb = null;
        context.PauseReason = PauseReason.None;
        context.RequiresMaestroAttention =
            context.RequiresMaestroAttention && context.Policy.RequireMaestroManualConfirmation;
        await PersistAsync(context, cancellationToken);

        _logger.LogInformation(
            "작업 완료: {JobId}, installed={Installed}, failed={Failed}, reboots={Reboots}",
            context.JobId,
            context.InstalledItems,
            context.FailedItems,
            context.RebootCount);

        if (!context.IsDryRun && context.Policy.ShutdownAfterComplete && !context.RequiresMaestroAttention)
        {
            try
            {
                await _reboot.ScheduleShutdownAsync(120, "UpdateAgent: 업데이트 완료 후 자동 종료", cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "자동 종료 예약에 실패했습니다.");
            }
        }
    }

    /// <summary>WUA 검색 오류 중 재시도해도 회복될 수 있는 일시 오류만 골라낸다.</summary>
    internal static bool IsRetryableScanError(WuaException ex) =>
        WuaClient.IsTransientScanHResult(ex.WuaHResult);

    private static string BuildCompletionMessage(JobContext context)
    {
        var baseMessage = context.IsDryRun
            ? $"DRY RUN 시뮬레이션 완료(실제 설치 없음): 설치 예정 {context.InstalledItems}건, 실패/제외 {context.FailedItems}건, 재부팅 {context.RebootCount}회."
            : $"업데이트 완료: 설치 {context.InstalledItems}건, 실패/제외 {context.FailedItems}건, 재부팅 {context.RebootCount}회.";

        if (context.RecheckCount > 0)
        {
            baseMessage += $" 완료 후 재확인 {context.RecheckCount}회.";
        }

        if (context.RolledBackItems > 0)
        {
            baseMessage += $" 재부팅 후 롤백 감지 {context.RolledBackItems}건.";
        }

        if (context.RequiresMaestroAttention)
        {
            baseMessage += " Maestro에서 '현재 상태 저장' 후 '자동 복구'를 다시 활성화하세요.";
        }

        return baseMessage;
    }

    private void MergeItems(JobContext context, IReadOnlyList<UpdateItemInfo> selected)
    {
        var now = UtcClock.Now;
        var selectedIds = selected.Select(u => u.UpdateId).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var update in selected)
        {
            var existing = FindItem(context, update.UpdateId);
            if (existing is null)
            {
                context.Items.Add(new JobItem
                {
                    UpdateId = update.UpdateId,
                    KbArticleIds = update.KbLabel,
                    Title = update.Title,
                    Category = update.Category,
                    State = UpdateItemState.Pending,
                });
                continue;
            }

            var index = context.Items.FindIndex(i =>
                string.Equals(i.UpdateId, existing.UpdateId, StringComparison.OrdinalIgnoreCase));

            // 재부팅 직후 첫 검색에서 "설치됨"으로 기록한 항목이 다시 나타나면
            // 실제로는 롤백된 것이므로 재설치 큐로 되돌린다. 실패 횟수 상한을 적용해
            // 같은 항목이 무한히 재부팅/재설치를 반복하지 않게 한다.
            if (existing.State == UpdateItemState.Installed && context.RollbackCheckPending)
            {
                var failureCount = existing.FailureCount + 1;
                var retry = failureCount < Math.Max(1, context.Policy.MaxItemFailureCount);
                if (index >= 0)
                {
                    context.Items[index] = existing with
                    {
                        FailureCount = failureCount,
                        State = retry ? UpdateItemState.Pending : UpdateItemState.Skipped,
                        CompletedAt = retry ? null : now,
                        Error = retry
                            ? "재부팅 후 WUA에서 다시 검색되었습니다(롤백). 재설치합니다."
                            : "재부팅 후 WUA에서 다시 검색되었습니다(롤백). 반복 실패로 제외했습니다.",
                    };
                }

                context.RolledBackItems++;
                context.Message = retry
                    ? $"{existing.KbArticleIds}이(가) 재부팅 후 롤백되어 다시 설치합니다."
                    : $"{existing.KbArticleIds}이(가) 롤백 후 반복 실패하여 제외했습니다.";
                _logger.LogWarning(
                    "재부팅 후 업데이트 롤백 감지: job={JobId}, update={UpdateId}, attempt={Attempt}",
                    context.JobId,
                    existing.UpdateId,
                    failureCount);
                continue;
            }

            if (existing.State is UpdateItemState.Installed
                or UpdateItemState.Skipped
                or UpdateItemState.Cancelled)
            {
                continue;
            }

            if (index >= 0)
            {
                context.Items[index] = existing with
                {
                    KbArticleIds = string.IsNullOrWhiteSpace(existing.KbArticleIds) ? update.KbLabel : existing.KbArticleIds,
                    Title = string.IsNullOrWhiteSpace(existing.Title) ? update.Title : existing.Title,
                    Category = update.Category,
                };
            }
        }

        // WUA 검색 결과에서 사라진 항목을 설치 성공으로 기록하면 실제 실패가 은폐된다.
        for (var i = 0; i < context.Items.Count; i++)
        {
            var item = context.Items[i];
            if (selectedIds.Contains(item.UpdateId)) continue;

            if (item.State is UpdateItemState.Downloading or UpdateItemState.Installing)
            {
                // 진행 중이던 항목이 사라진 경우 성공으로 처리하지 않는다. 설치 여부를
                // 확인할 수 없으므로 재시도하고, 계속 사라지면 확인 불가로 격리한다.
                var failureCount = item.FailureCount + 1;
                var retry = failureCount < Math.Max(1, context.Policy.MaxItemFailureCount);
                context.Items[i] = item with
                {
                    FailureCount = failureCount,
                    State = retry ? UpdateItemState.Pending : UpdateItemState.Skipped,
                    CompletedAt = retry ? null : now,
                    Error = "WUA 검색 결과에서 항목이 사라져 설치 여부를 확인할 수 없습니다. " +
                            (retry ? "재시도합니다." : "확인할 수 없어 제외했습니다."),
                };
                continue;
            }

            // 숨김/거부/메타데이터 변경 등 원인을 알 수 없는 대기 항목은 건너뜀으로 표시한다.
            if (item.State is not (UpdateItemState.Pending or UpdateItemState.Downloaded)) continue;

            context.Items[i] = item with
            {
                State = UpdateItemState.Skipped,
                CompletedAt = now,
                Error = "WUA 검색 결과에서 항목이 사라져 설치 여부를 확인할 수 없습니다.",
            };
        }

        // 롤백 확인은 재부팅 직후 첫 검색에서 한 번만 수행한다. 이후 검색에서 같은 항목이
        // 다시 나타나도 무한 재설치를 막기 위해 일반 규칙(설치됨 유지)을 적용한다.
        if (context.RollbackCheckPending)
        {
            context.RollbackCheckPending = false;
            _logger.LogInformation(
                "재부팅 후 롤백 확인 완료: job={JobId}, rolledBack={Count}",
                context.JobId,
                context.RolledBackItems);
        }
    }

    private static JobItem? FindItem(JobContext context, string updateId) =>
        context.Items.FirstOrDefault(i =>
            string.Equals(i.UpdateId, updateId, StringComparison.OrdinalIgnoreCase));

    private static void SetItemState(JobContext context, string updateId, UpdateItemState state)
    {
        var index = context.Items.FindIndex(i =>
            string.Equals(i.UpdateId, updateId, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return;

        context.Items[index] = context.Items[index] with
        {
            State = state,
            CompletedAt = state is UpdateItemState.Installed or UpdateItemState.Failed or UpdateItemState.Skipped
                ? UtcClock.Now
                : context.Items[index].CompletedAt,
        };
    }

    private static void MarkFailure(JobContext context, JobItem? item, string error)
    {
        if (item is null) return;

        var index = context.Items.FindIndex(i =>
            string.Equals(i.UpdateId, item.UpdateId, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return;

        var failureCount = item.FailureCount + 1;
        var state = failureCount >= context.Policy.MaxItemFailureCount
            ? UpdateItemState.Skipped
            : UpdateItemState.Pending;

        context.Items[index] = item with
        {
            FailureCount = failureCount,
            State = state,
            Error = error,
            CompletedAt = state == UpdateItemState.Skipped ? UtcClock.Now : null,
        };

        if (state == UpdateItemState.Skipped)
        {
            context.Message = $"{item.KbArticleIds}은(는) {failureCount}회 실패하여 제외했습니다.";
        }
    }

    private static bool IsRestartBlockingPause(PauseReason reason) =>
        reason is PauseReason.Manual or PauseReason.MaintenanceWindow;

    private static string PauseMessage(PauseReason reason) => reason switch
    {
        PauseReason.MaintenanceWindow =>
            "유지보수 시간이 종료되어 작업을 일시정지했습니다. 교사가 재개할 때까지 대기합니다.",
        _ => "교사가 작업을 일시중지했습니다.",
    };

    private static string PausePhase(PauseReason reason) => reason switch
    {
        PauseReason.UserLoggedOn => "사용자 로그온으로 일시정지",
        PauseReason.MaintenanceWindow => "유지보수 시간 종료로 일시정지",
        _ => "교사 일시중지",
    };

    /// <summary>정책/OS를 합친 실제 최대 일시중지 시간(시간). OS를 모르면 정책값을 그대로 쓴다.</summary>
    private int EffectiveMaxPauseHours(UpdatePolicy policy) =>
        _os is not null ? policy.EffectiveMaxPauseHoursFor(_os) : policy.MaxPauseHours;

    /// <summary>현재 일시중지 시작 시각 기준 마감 시각. 시작 시각이 없으면 null이다.</summary>
    private DateTimeOffset? PauseDeadline(UpdatePolicy policy)
    {
        var maxPauseHours = EffectiveMaxPauseHours(policy);
        return maxPauseHours > 0 && _pausedSince.HasValue
            ? AddHoursSafely(_pausedSince.Value, maxPauseHours)
            : null;
    }

    /// <summary>
    /// DateTimeOffset.AddHours는 int 최댓값처럼 큰 시간에서 오버플로한다.
    /// 표현 가능한 범위까지만 더해 마감 시각을 안전하게 계산한다.
    /// </summary>
    private static DateTimeOffset AddHoursSafely(DateTimeOffset value, int hours)
    {
        if (hours <= 0) return value;
        // double 시간 계산의 반올림으로 경계를 넘지 않도록 1시간 여유를 두고 딱 잘라낸다.
        var availableHours = (DateTimeOffset.MaxValue - value).TotalHours;
        return hours >= availableHours - 1 ? DateTimeOffset.MaxValue : value.AddHours(hours);
    }

    private static DateTimeOffset SubtractHoursSafely(DateTimeOffset value, int hours)
    {
        if (hours <= 0) return value;
        var availableHours = (value - DateTimeOffset.MinValue).TotalHours;
        return hours >= availableHours - 1 ? DateTimeOffset.MinValue : value.AddHours(-hours);
    }

    private void CheckRuntimeLimit(JobContext context)
    {
        if (context.Policy.MaxRuntimeHours <= 0) return;
        // TimeSpan.FromHours(int.MaxValue)는 오버플로 예외를 던져 정상 작업을 실패시킨다.
        // 시간 제한이 없는 매우 큰 값은 double 비교로 안전하게 처리한다.
        var elapsedHours = (UtcClock.Now - context.StartedAt).TotalHours;
        if (elapsedHours > context.Policy.MaxRuntimeHours)
        {
            throw new JobFailureException(
                $"작업 제한 시간({context.Policy.MaxRuntimeHours}시간)을 초과했습니다.",
                retryable: false);
        }
    }

    private async Task PersistAsync(JobContext context, CancellationToken cancellationToken)
    {
        await _persistLock.WaitAsync(CancellationToken.None);
        JobDetail detail;
        try
        {
            // 스냅샷은 락 안에서 만든다. 락 밖에서 만든 오래된 스냅샷이 최신 상태를
            // 덮어쓰는 순서 역전을 막는다.
            context.UpdatedAt = UtcClock.Now;
            detail = context.ToDetail();
            await _store.SaveJobAsync(detail, cancellationToken);
            _current = detail;
        }
        catch (OperationCanceledException)
        {
            // 취소 중에도 최종 상태는 저장한다.
            context.UpdatedAt = UtcClock.Now;
            detail = context.ToDetail();
            await _store.SaveJobAsync(detail, CancellationToken.None);
            _current = detail;
        }
        finally
        {
            _persistLock.Release();
        }

        try
        {
            await _sink.OnProgressAsync(detail, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "진행 상황 전송 실패");
        }

        try
        {
            ProgressChanged?.Invoke(this, detail);
        }
        catch (Exception ex)
        {
            // UI 구독자의 예외가 이미 저장된 작업을 실패로 바꾸지 않게 한다.
            _logger.LogWarning(ex, "진행 상황 구독자 알림 실패");
        }
    }

    private async Task PersistSafeAsync(JobContext context)
    {
        try
        {
            await PersistAsync(context, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "최종 상태 저장 실패");
        }
    }

    private void EnsureInitialized()
    {
        if (_os is null)
        {
            throw new InvalidOperationException("UpdateJobRunner.InitializeAsync를 먼저 호출하세요.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        // 서비스 종료는 사용자 취소가 아니다. 플래그를 먼저 세팅해 런루프가
        // 재개 가능한 상태로 저장하도록 구분한다.
        _shutdownRequested = true;
        try
        {
            _runCts?.Cancel();
        }
        catch
        {
            // ignore
        }

        var runFinished = _runTask is null;
        if (_runTask is not null)
        {
            try
            {
                await Task.WhenAny(_runTask, Task.Delay(TimeSpan.FromSeconds(5)));
                runFinished = _runTask.IsCompleted;
            }
            catch
            {
                runFinished = _runTask.IsCompleted;
            }
        }

        // 아직 실행 중이면 잠금/CTS를 해제하지 않는다. 해제는 루프 종료를 더 기다리지 않으므로
        // 누수만 남기고 진행 중인 저장을 깨뜨리지 않는다.
        if (runFinished)
        {
            _runCts?.Dispose();
            _control.Dispose();
            _persistLock.Dispose();
        }
    }

    private sealed class JobFailureException : Exception
    {
        public JobFailureException(string message, bool retryable = true) : base(message)
        {
            Retryable = retryable;
        }

        /// <summary>
        /// 일시 오류라 자동 재시도로 회복될 수 있는지. 시간/횟수 제한 초과처럼
        /// 다시 시도해도 같은 결과인 실패는 false다.
        /// </summary>
        public bool Retryable { get; }
    }

    private sealed class JobContext
    {
        public required string JobId { get; init; }
        public required string AgentId { get; init; }
        public required string AgentName { get; init; }
        public required UpdatePolicy Policy { get; set; }

        /// <summary>시뮬레이션 작업은 실제 설치로 보고하지 않는다.</summary>
        public bool IsDryRun { get; init; }

        public List<PreflightCheck> PreflightChecks { get; init; } = [];
        public List<JobItem> Items { get; init; } = [];

        public UpdateJobState State { get; set; } = UpdateJobState.Pending;
        public string Phase { get; set; } = "대기";
        public string Message { get; set; } = "";
        public string? CurrentKb { get; set; }
        public PauseReason PauseReason { get; set; }
        public DateTimeOffset? PauseUntil { get; set; }
        public int RebootCount { get; set; }
        public int MaxRebootCount { get; set; } = 5;
        public int RecheckCount { get; set; }
        public bool RecheckPending { get; set; }
        public bool PowerActionScheduled { get; set; }
        public bool RollbackCheckPending { get; set; }
        public int RolledBackItems { get; set; }
        public int AutoRetryCount { get; set; }
        public DateTimeOffset StartedAt { get; set; } = UtcClock.Now;
        public DateTimeOffset UpdatedAt { get; set; } = UtcClock.Now;
        public DateTimeOffset? CompletedAt { get; set; }
        public string? LastError { get; set; }
        public bool RestoreVerified { get; set; }
        public bool RequiresMaestroAttention { get; set; }
        public int PassesWithoutProgress { get; set; }
        public MarkerVerificationResult? MarkerVerification { get; set; }

        public bool IsTerminal => JobStateRules.IsTerminal(State.ToString());

        public int TotalItems => Items.Count;
        public int InstalledItems => Items.Count(i => i.State == UpdateItemState.Installed);
        public int FailedItems => Items.Count(i =>
            i.State == UpdateItemState.Skipped || i.State == UpdateItemState.Failed);
        public int CompletedItems => Items.Count(i =>
            i.State is UpdateItemState.Installed or UpdateItemState.Skipped or UpdateItemState.Failed);

        public int ProgressPercent => ProgressGuard.Percent(
            State == UpdateJobState.Completed, CompletedItems, TotalItems);

        public JobSummary ToSummary() => new()
        {
            JobId = JobId,
            AgentId = AgentId,
            AgentName = AgentName,
            State = State,
            IsDryRun = IsDryRun,
            Phase = Phase,
            ProgressPercent = ProgressPercent,
            TotalItems = TotalItems,
            CompletedItems = CompletedItems,
            InstalledItems = InstalledItems,
            FailedItems = FailedItems,
            RolledBackItems = RolledBackItems,
            RebootCount = RebootCount,
            MaxRebootCount = MaxRebootCount,
            RecheckCount = RecheckCount,
            RecheckPending = RecheckPending,
            PowerActionScheduled = PowerActionScheduled,
            RollbackCheckPending = RollbackCheckPending,
            AutoRetryCount = AutoRetryCount,
            PassesWithoutProgress = PassesWithoutProgress,
            CurrentKb = CurrentKb,
            Message = Message,
            PauseReason = PauseReason,
            PauseUntil = PauseUntil,
            StartedAt = StartedAt,
            UpdatedAt = UpdatedAt,
            CompletedAt = CompletedAt,
            LastError = LastError,
            RestoreVerified = RestoreVerified,
            RequiresMaestroAttention = RequiresMaestroAttention,
        };

        public JobDetail ToDetail() => new()
        {
            Summary = ToSummary(),
            Items = Items.ToList(),
            Policy = Policy,
            PreflightChecks = PreflightChecks.ToList(),
            MarkerVerification = MarkerVerification,
        };

        public static JobContext FromDetail(JobDetail detail) => new()
        {
            JobId = detail.Summary.JobId,
            AgentId = detail.Summary.AgentId,
            AgentName = detail.Summary.AgentName,
            IsDryRun = detail.Summary.IsDryRun,
            Policy = detail.Policy,
            PreflightChecks = detail.PreflightChecks.ToList(),
            Items = detail.Items.ToList(),
            State = detail.Summary.State,
            Phase = detail.Summary.Phase,
            Message = detail.Summary.Message,
            CurrentKb = detail.Summary.CurrentKb,
            PauseReason = detail.Summary.PauseReason,
            PauseUntil = detail.Summary.PauseUntil,
            RebootCount = detail.Summary.RebootCount,
            MaxRebootCount = detail.Summary.MaxRebootCount,
            RecheckCount = detail.Summary.RecheckCount,
            RecheckPending = detail.Summary.RecheckPending,
            PowerActionScheduled = detail.Summary.PowerActionScheduled,
            RollbackCheckPending = detail.Summary.RollbackCheckPending,
            RolledBackItems = detail.Summary.RolledBackItems,
            AutoRetryCount = detail.Summary.AutoRetryCount,
            PassesWithoutProgress = detail.Summary.PassesWithoutProgress,
            StartedAt = detail.Summary.StartedAt,
            UpdatedAt = detail.Summary.UpdatedAt,
            CompletedAt = detail.Summary.CompletedAt,
            LastError = detail.Summary.LastError,
            RestoreVerified = detail.Summary.RestoreVerified,
            RequiresMaestroAttention = detail.Summary.RequiresMaestroAttention,
            MarkerVerification = detail.MarkerVerification,
        };
    }
}
