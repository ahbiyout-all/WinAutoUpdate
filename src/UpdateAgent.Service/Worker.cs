using Microsoft.Extensions.Options;
using UpdateAgent.Core.Comms;
using UpdateAgent.Core.Maestro;
using UpdateAgent.Core.Orchestration;
using UpdateAgent.Core.Reboot;
using UpdateAgent.Core.Sessions;
using UpdateAgent.Core.Storage;
using UpdateAgent.Core.Windows;
using UpdateAgent.Core.Windows.AutoLogon;
using UpdateAgent.Core.Windows.Update;
using UpdateAgent.Service.Commands;
using UpdateAgent.Service.Comms;
using UpdateAgent.Service.Configuration;
using UpdateAgent.Service.Integrity;
using UpdateAgent.Service.Overlay;
using UpdateAgent.Service.Sessions;
using UpdateAgent.Shared;
using UpdateAgent.Shared.Comms;
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;

namespace UpdateAgent.Service;

/// <summary>
/// 에이전트 메인 루프.
/// 로컬 업데이트 작업을 복원하고, LabManager에 주기적으로 체크인하며 원격 명령을 실행한다.
/// </summary>
public sealed class Worker : BackgroundService
{
    private readonly UpdateJobRunner _runner;
    private readonly IWuaClient _wua;
    private readonly IJobStore _store;
    private readonly IRestorationProvider _maestro;
    private readonly IUserSessionProbe _sessions;
    private readonly IRebootManager _reboot;
    private readonly OverlayPipeServer _overlayPipe;
    private readonly LocalControlPipeServer _localControlPipe;
    private readonly OverlayJobProgressSink _overlaySink;
    private readonly SessionWatcherService _sessionWatcher;
    private readonly LabManagerClient _labManager;
    private readonly CommandExecutor _commands;
    private readonly LabManagerAutoDiscoveryService _autoDiscovery;
    private readonly AutoLogonService? _autoLogon;
    private readonly IOptionsMonitor<AgentOptions> _options;
    private readonly ILogger<Worker> _logger;

    // 같은 작업 상세를 매 체크인마다 다시 보내지 않는다. 서버가 응답한 내용만 확인된 것으로 본다.
    private readonly CheckInDetailThrottle _detailThrottle = new();

    private DateTimeOffset? _firstSeen;
    private string? _lastSnapshotRaw;
    private int _checkInRequested;
    private int _autoLogonClearGate;
    private volatile CancellationTokenSource? _pollDelayCts;

    public Worker(
        UpdateJobRunner runner,
        IWuaClient wua,
        IJobStore store,
        IRestorationProvider maestro,
        IUserSessionProbe sessions,
        IRebootManager reboot,
        OverlayPipeServer overlayPipe,
        LocalControlPipeServer localControlPipe,
        OverlayJobProgressSink overlaySink,
        SessionWatcherService sessionWatcher,
        LabManagerClient labManager,
        CommandExecutor commands,
        LabManagerAutoDiscoveryService autoDiscovery,
        IOptionsMonitor<AgentOptions> options,
        ILogger<Worker> logger,
        AutoLogonService? autoLogon = null)
    {
        _runner = runner;
        _wua = wua;
        _store = store;
        _maestro = maestro;
        _sessions = sessions;
        _reboot = reboot;
        _overlayPipe = overlayPipe;
        _localControlPipe = localControlPipe;
        _overlaySink = overlaySink;
        _sessionWatcher = sessionWatcher;
        _labManager = labManager;
        _commands = commands;
        _autoDiscovery = autoDiscovery;
        _autoLogon = autoLogon;
        _options = options;
        _logger = logger;
    }
    /// <summary>
    /// 체크인 루프가 사용하는 지연. 실패 횟수에 따라 백오프를 적용하고 상한을 지킨다.
    /// </summary>
    public static int ResolveCheckInDelaySeconds(int consecutiveFailures, int effectivePollSeconds)
    {
        // 기본 지연이 상한보다 크면 NextDelaySeconds의 max>=base 보정 때문에 상한이 무력화된다.
        var baseSeconds = Math.Min(effectivePollSeconds, CheckInRetryPolicy.DefaultMaxDelaySeconds);
        return CheckInRetryPolicy.NextDelaySeconds(
            consecutiveFailures,
            baseSeconds,
            CheckInRetryPolicy.DefaultMaxDelaySeconds);
    }

    /// <summary>
    /// 오프라인 복구 메시드는 이전 작업의 오류에 가려지지 않도록 우선 표시한다.
    /// </summary>
    public static string? ResolveTelemetryLastError(string? jobError, string? recoveryError) =>
        !string.IsNullOrWhiteSpace(recoveryError)
            ? recoveryError
            : !string.IsNullOrWhiteSpace(jobError)
                ? jobError
                : null;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "UpdateAgent Service 시작: agent={AgentId}, machine={Machine}",
            AgentIdentity.GetAgentId(),
            Environment.MachineName);

        await _runner.InitializeAsync(stoppingToken);
        await _commands.InitializeAsync(stoppingToken);
        await LoadFirstSeenAsync(stoppingToken);

        // 서버 주소가 구성되어 있지 않으면 같은 교실 네트워크에서 LabManager를 자동 탐색한다.
        // 발견되면 agent.json에 저장하고, 이후 체크인 루프가 새 주소로 동작한다.
        try
        {
            var discovered = await _autoDiscovery.TryAutoDiscoverAsync(stoppingToken).ConfigureAwait(false);
            if (discovered)
            {
                _logger.LogInformation("자동 탐색으로 LabManager 서버 주소를 설정했습니다. 체크인을 시작합니다.");
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "서버 시작 시 자동 서버 탐색에 실패했습니다.");
        }

        void OnOverlayClientConnected()
        {
            // 헬퍼는 재연결 후 오버레이를 숨긴 상태이므로 현재 작업 상태로 다시 그린다.
            _ = Task.Run(async () =>
            {
                try
                {
                    await _overlaySink.ResyncAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "오버레이 재연결 동기화 실패");
                }
            }, CancellationToken.None);
        }

        void OnLocalControlRequestSucceeded()
        {
            // 학생용 앱의 로컬 제어가 성공하면 대시보드 반영을 위해 체크인을 앞당긴다.
            Interlocked.Exchange(ref _checkInRequested, 1);
            _pollDelayCts?.Cancel();
        }

        void OnCommandResultsReady()
        {
            // 백그라운드 명령 결과가 쌓이면 다음 폴링을 기다리지 않고 바로 체크인한다.
            Interlocked.Exchange(ref _checkInRequested, 1);
            _pollDelayCts?.Cancel();
        }

        _overlayPipe.ClientConnected += OnOverlayClientConnected;
        _overlayPipe.Start();
        _localControlPipe.RequestSucceeded += OnLocalControlRequestSucceeded;
        _localControlPipe.Start();
        _commands.ResultsReady += OnCommandResultsReady;
        _runner.ProgressChanged += OnJobProgressChanged;

        try
        {
            await _overlaySink.ResyncAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "오버레이 초기 동기화 실패");
        }

        _ = _sessionWatcher.StartAsync(stoppingToken);

        if (_options.CurrentValue.ResumeOnStartup)
        {
            try
            {
                var resumed = await _runner.ResumeIfNeededAsync(stoppingToken);
                if (resumed is not null)
                {
                    _logger.LogInformation("남아 있는 작업을 재개했습니다: {JobId} ({State})", resumed.JobId, resumed.State);
                    // 이전 실행에서 작업이 끝난 뒤 서비스가 정지해 자동 로그온이 남아 있을 수 있다.
                    if (resumed.IsTerminal) await ClearAutoLogonAfterJobAsync(resumed);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "작업 재개 실패");
            }
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                Interlocked.Exchange(ref _checkInRequested, 0);
                try
                {
                    await CheckInAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // 옵션 다시 읽기 실패처럼 체크인 앞부분에서 던지는 예외가 루프를 죽이지 않게 한다.
                    _logger.LogError(ex, "체크인 처리 중 오류가 발생했습니다.");
                }

                if (Volatile.Read(ref _checkInRequested) == 1) continue;

                var options = _options.CurrentValue;
                var delaySeconds = ResolveCheckInDelaySeconds(
                    _labManager.ConsecutiveFailures,
                    options.EffectivePollSeconds);

                using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                _pollDelayCts = delayCts;
                if (Volatile.Read(ref _checkInRequested) == 1) delayCts.Cancel();

                try
                {
                    await Task.Delay(
                        TimeSpan.FromSeconds(delaySeconds),
                        delayCts.Token);
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                    // 학생용 앱의 로컬 작업 시작 → 즉시 체크인
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                finally
                {
                    if (ReferenceEquals(_pollDelayCts, delayCts)) _pollDelayCts = null;
                }
            }
        }
        finally
        {
            _overlayPipe.ClientConnected -= OnOverlayClientConnected;
            _localControlPipe.RequestSucceeded -= OnLocalControlRequestSucceeded;
            _commands.ResultsReady -= OnCommandResultsReady;
            _runner.ProgressChanged -= OnJobProgressChanged;

            try
            {
                await _sessionWatcher.StopAsync(CancellationToken.None);
            }
            catch
            {
                // ignore
            }
        }
    }

    /// <summary>
    /// 작업이 종료(완료/실패/취소) 상태가 되면 자동 로그온을 해제한다.
    /// 재부팅 전(PendingReboot/Rebooting)에는 해제하지 않아 무인 재개가 유지된다.
    /// </summary>
    private void OnJobProgressChanged(object? sender, JobDetail detail)
    {
        if (!detail.Summary.IsTerminal) return;
        _ = ClearAutoLogonAfterJobAsync(detail.Summary);
    }

    private Task ClearAutoLogonAfterJobAsync(JobSummary summary)
    {
        // 이벤트가 여러 번 와도 한 번만 시도한다.
        if (Interlocked.CompareExchange(ref _autoLogonClearGate, 1, 0) != 0) return Task.CompletedTask;
        try
        {
            if (_autoLogon is null) return Task.CompletedTask;
            var status = _autoLogon.GetStatus();
            // 완전히 구성된 경우뿐 아니라 일부만 남은 경우/평문 값이 남은 경우도 정리한다.
            if (!status.Enabled && !status.HasStoredCredential && !status.PlaintextPasswordPresent)
            {
                return Task.CompletedTask;
            }

            var result = _autoLogon.Clear();
            if (result.Success)
            {
                _logger.LogInformation(
                    "작업 종료({State}) 후 Windows 자동 로그온을 해제했습니다: {JobId}",
                    summary.State, summary.JobId);
            }
            else
            {
                _logger.LogWarning(
                    "작업 종료 후 Windows 자동 로그온을 해제하지 못했습니다: {JobId}", summary.JobId);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "작업 종료 후 Windows 자동 로그온 해제 실패");
        }
        finally
        {
            Interlocked.Exchange(ref _autoLogonClearGate, 0);
        }

        return Task.CompletedTask;
    }

    private async Task CheckInAsync(CancellationToken cancellationToken)
    {
        var options = _options.CurrentValue;
        if (!options.RemoteEnabled) return;

        try
        {
            var request = await BuildCheckInAsync(cancellationToken);
            var response = await _labManager.CheckInAsync(request, cancellationToken);
            if (response is null) return;
            // 이번 요청에 상세를 실제로 보냈을 때만 확인한다. 생략한 요청의 응답으로
            // 이전 요청까지 확인된 것으로 처리하면 서버가 받지 못한 내용을 건너뛴다.
            if (request.Telemetry.CurrentJobDetail is { } sentDetail)
            {
                _detailThrottle.MarkAcknowledgedIfSent(UpdateAgentJson.Serialize(sentDetail));
            }

            // 명령 만료는 로컬 시계가 아니라 서버 응답 시각 기준으로 판정한다.
            _commands.UpdateServerTime(response.ServerTime);

            // 교사가 저장한 정책을 로컬 캐시에 반영한다. 그렇지 않으면 학생용 앱과
            // ScanNow가 서버 제한을 모른 채 기본 정책을 사용하게 된다.
            if (response.Policy is { } serverPolicy)
            {
                try
                {
                    var os = _runner.Os ?? WindowsOsInfoProvider.GetCurrent();
                    var effective = serverPolicy.SanitizeFor(os);
                    await _store.SetSettingAsync(
                        ServerPolicyProvider.SettingKey,
                        UpdateAgentJson.Serialize(effective),
                        cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "서버 정책 캐시 저장 실패");
                }
            }

            // 서버가 받은 결과는 큐에서 제거한다. 거부/중복/만료 결과도 서버가 이미
            // 처리했으므로 함께 제거해야 이후 명령과 정책이 영구히 막히지 않는다.
            var acknowledgedIds = ResolveAcknowledgedCommandIds(request.CommandResults, response);
            if (acknowledgedIds.Count > 0)
            {
                await _commands.AcknowledgeResultsAsync(acknowledgedIds, cancellationToken);
            }

            if (response.CommandResultOutcomes.Count > 0)
            {
                foreach (var rejected in response.CommandResultOutcomes.Where(o => !o.Accepted))
                {
                    // 결과 본문은 남기지 않고 ID만 기록한다.
                    _logger.LogDebug("서버가 명령 결과를 거부했습니다: {CommandId}", rejected.CommandId);
                }
            }

            if (!string.IsNullOrWhiteSpace(response.Notice))
            {
                var notice = response.Notice;
                if (notice.Length > 200) notice = notice[..200];
                _logger.LogWarning("서버 알림: {Notice}", notice);
            }

            // 서버가 설치 업데이트 스냅샷 수령을 확정하면 대기 중인 사본을 지운다.
            // 확정 전에는 다음 체크인에 다시 실려 보내므로 응답이 끊겨도 목록이 유실되지 않는다.
            // 체크인 중 새로 저장된 스냅샷을 지우지 않도록 보낸 원본 값과 같을 때만 지운다.
            var pendingSnapshotAt = request.Telemetry.InstalledUpdates?.ScannedAt;
            if (pendingSnapshotAt is { } pendingAt &&
                response.InstalledUpdatesSnapshotScannedAt is { } acknowledgedAt &&
                acknowledgedAt >= pendingAt)
            {
                try
                {
                    if (_store is SqliteJobStore sqlite && _lastSnapshotRaw is not null)
                    {
                        await sqlite.ClearSettingIfUnchangedAsync(
                            CommandExecutor.InstalledUpdatesSettingKey, _lastSnapshotRaw, cancellationToken);
                    }
                    else
                    {
                        var currentJson = await _store.GetSettingAsync(
                            CommandExecutor.InstalledUpdatesSettingKey, cancellationToken);
                        InstalledUpdatesSnapshot? current = string.IsNullOrWhiteSpace(currentJson)
                            ? null
                            : UpdateAgentJson.Deserialize<InstalledUpdatesSnapshot>(currentJson);
                        if (current is not null && current.ScannedAt == pendingAt)
                        {
                            await _store.SetSettingAsync(
                                CommandExecutor.InstalledUpdatesSettingKey, "", cancellationToken);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "설치 업데이트 스냅샷 정리 실패");
                }
            }

            if (response.Commands.Count > 0)
            {
                // 긴 명령이 체크인 루프를 막지 않도록 백그라운드로 실행한다.
                // 이미 실행 중이면 서버가 다음 체크인에서 명령을 다시 전달한다.
                var commands = response.Commands.Take(options.MaxCommandsPerCheckIn).ToList();
                if (!_commands.TryQueueExecution(commands, cancellationToken))
                {
                    _logger.LogDebug("이전 명령이 아직 실행 중이어서 {Count}건을 다음 체크인으로 미룹니다.", commands.Count);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "체크인 처리 중 오류");
        }
    }

    /// <summary>
    /// 체크인 응답에서 큐에서 제거할 결과 ID를 고른다.
    /// 서버가 결과별 판정을 보내면 수락/거부 여부와 무관하게 그 ID들을 모두 제거한다.
    /// 이전 서버는 해당 필드가 없으므로 제출한 전체 ID를 제거한다(하위 호환).
    /// </summary>
    public static IReadOnlyList<string> ResolveAcknowledgedCommandIds(
        IReadOnlyList<CommandResult> submittedResults,
        AgentCheckInResponse response)
    {
        var source = response.CommandResultOutcomes.Count > 0
            ? response.CommandResultOutcomes.Select(o => o.CommandId)
            : submittedResults.Select(r => r.CommandId);

        return source
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private async Task<AgentCheckInRequest> BuildCheckInAsync(CancellationToken cancellationToken)
    {
        var options = _options.CurrentValue;
        var os = _runner.Os ?? WindowsOsInfoProvider.GetCurrent();
        var hardware = HardwareInfo.GetSnapshot();
        var agentId = AgentIdentity.GetAgentId();
        var fingerprint = ConfigFingerprint.Compute(UpdateAgentConstants.ConfigFilePath, agentId, options);
        var sessionProbe = _sessions.Probe();
        var rebootProbe = _reboot.ProbeRebootPending();

        MaestroDetectionResult maestro;
        try
        {
            maestro = await _maestro.DetectAsync(cancellationToken);
        }
        catch
        {
            // 감지 자체가 실패하면 "미설치"가 아니라 "확인 불가"로 보고한다.
            maestro = MaestroDetectionResult.Failed;
        }

        var wuBusy = false;
        var wuBusyProbeFailed = false;
        try
        {
            // STA 스레드가 긴 WUA 호출 중이면 체크인 전체가 막히지 않도록 짧게만 기다린다.
            using var busyTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            busyTimeout.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                wuBusy = await _wua.IsBusyAsync(busyTimeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                wuBusy = _runner.IsRunning;
            }
        }
        catch
        {
            // 확인에 실패했으므로 false를 "WU 유휴"로 해석하지 않는다.
            wuBusyProbeFailed = true;
        }

        var current = _runner.Current;
        // 작업 상세(항목 전체·정책·사전 점검)는 요약이 바뀔 때만 달라진다.
        // 마지막으로 서버가 확인한 내용과 같으면 보내지 않아 체크인 본문을 줄인다.
        JobDetail? detailToSend = current;
        if (current is not null)
        {
            var detailJson = UpdateAgentJson.Serialize(current);
            var now = DateTimeOffset.UtcNow;
            if (_detailThrottle.ShouldSend(detailJson, now))
            {
                _detailThrottle.MarkSent(detailJson, now);
            }
            else
            {
                detailToSend = null;
            }
        }
        var state = DetermineState(current);

        InstalledUpdatesSnapshot? installedSnapshot = null;
        try
        {
            var snapshotJson = await _store.GetSettingAsync(
                CommandExecutor.InstalledUpdatesSettingKey, cancellationToken);
            _lastSnapshotRaw = snapshotJson;
            if (!string.IsNullOrWhiteSpace(snapshotJson))
            {
                installedSnapshot = UpdateAgentJson.Deserialize<InstalledUpdatesSnapshot>(snapshotJson);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "대기 중인 설치 업데이트 스냅샷을 읽지 못했습니다.");
        }

        var agent = new AgentInfo
        {
            AgentId = agentId,
            MachineName = AgentIdentity.GetMachineName(),
            AgentVersion = UpdateAgentConstants.AgentVersion,
            // 서버가 새 명령 타입을 구버전 에이전트에 보내지 않도록 현재 지원 목록을 함께 보고한다.
            SupportedCommandTypes = UpdateAgent.Shared.Compatibility.CommandCapabilities.All,
            IpAddress = AgentIdentity.GetIpAddress(),
            MacAddresses = AgentIdentity.GetMacAddresses(),
            Os = os,
            FirstSeen = _firstSeen ?? DateTimeOffset.Now,
            LastSeen = DateTimeOffset.Now,
            State = state,
            MaestroInstalled = maestro.Installed,
            MaestroDetectionFailed = maestro.DetectionFailed,
            IsLaptop = hardware.IsLaptop,
            LaptopDetectionFailed = hardware.LaptopDetectionFailed,
            HasBattery = hardware.HasBattery,
            FreeDiskMb = hardware.FreeDiskMb,
            ConfigFingerprint = fingerprint.Fingerprint,
            ConfigFingerprintUnavailable = fingerprint.Unavailable,
            // 이 값은 체크인을 실제로 보내는 실행 중 서비스의 관점이다.
            // 서비스가 멈추면 체크인 자체가 없으므로 서버가 오래됨으로 판단한다.
            ServiceAlive = true,
        };

        var osForPause = WindowsOsInfoProvider.GetCurrent();
        var telemetry = new AgentTelemetry
        {
            AgentId = agent.AgentId,
            Timestamp = DateTimeOffset.Now,
            State = state,
            CurrentJob = current?.Summary,
            CurrentJobDetail = detailToSend,
            CurrentPhase = current?.Summary.Phase,
            UserLoggedOn = sessionProbe.Sessions.Count > 0,
            UserSessionProbeFailed = sessionProbe.ProbeFailed,
            WuBusy = wuBusy,
            WuBusyProbeFailed = wuBusyProbeFailed,
            RebootPending = rebootProbe.Pending ?? false,
            RebootPendingProbeFailed = rebootProbe.ProbeFailed,
            WindowsUpdatePausedUntil = WindowsUpdatePause.GetPausedUntil(),
            WindowsUpdateMaxPauseDays = WindowsUpdatePause.GetMaxPauseDays(osForPause),
            AutoLogon = _autoLogon?.GetStatus(),
            Maestro = maestro,
            InstalledUpdates = installedSnapshot is null
                ? null
                : installedSnapshot with { AgentId = agentId },
            FreeDiskMb = hardware.FreeDiskMb,
            OnAcPower = hardware.OnAcPower,
            LastError = ResolveTelemetryLastError(current?.Summary.LastError, _labManager.LastError),
        };

        return new AgentCheckInRequest
        {
            Agent = agent,
            Telemetry = telemetry,
            CommandResults = _commands.SnapshotResults(),
            SentAt = DateTimeOffset.Now,
        };

        AgentState DetermineState(JobDetail? job)
        {
            if (job is null) return AgentState.Idle;
            return job.Summary.State switch
            {
                UpdateJobState.Paused => AgentState.Paused,
                UpdateJobState.Rebooting => AgentState.Rebooting,
                UpdateJobState.Failed => AgentState.NeedsAttention,
                UpdateJobState.Pending or UpdateJobState.Preflight or UpdateJobState.Scanning
                    or UpdateJobState.Downloading or UpdateJobState.Installing
                    or UpdateJobState.PendingReboot => AgentState.Busy,
                _ => AgentState.Idle,
            };
        }
    }

    private async Task LoadFirstSeenAsync(CancellationToken cancellationToken)
    {
        try
        {
            var text = await _store.GetSettingAsync("first-seen", cancellationToken);
            if (DateTimeOffset.TryParse(text, out var parsed))
            {
                _firstSeen = parsed;
                return;
            }

            _firstSeen = DateTimeOffset.Now;
            await _store.SetSettingAsync("first-seen", _firstSeen.Value.ToString("O"), cancellationToken);
        }
        catch
        {
            _firstSeen = DateTimeOffset.Now;
        }
    }
}
