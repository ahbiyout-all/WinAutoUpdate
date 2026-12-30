using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using UpdateAgent.Core.Orchestration;
using UpdateAgent.Core.Reboot;
using UpdateAgent.Core.Storage;
using UpdateAgent.Core.Windows;
using UpdateAgent.Core.Windows.AutoLogon;
using UpdateAgent.Core.Windows.Security;
using UpdateAgent.Core.Windows.Update;
using UpdateAgent.Guards;
using UpdateAgent.Service.Comms;
using UpdateAgent.Service.Configuration;
using UpdateAgent.Service.Overlay;
using UpdateAgent.Service.Scheduling;
using UpdateAgent.Shared;
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;

namespace UpdateAgent.Service.Commands;

/// <summary>LabManager 원격 명령을 실행하고 결과를 모아 둔다.</summary>
public sealed class CommandExecutor
{
    private const string ProcessedSettingKey = "processed-command-ids";
    private const string PendingResultsSettingKey = "pending-command-results";

    /// <summary>설치 프로그램이 서비스를 재시작할 때까지 남겨 두는 셀프 업데이트 진행 표시.</summary>
    public const string PendingSelfUpdateSettingKey = "pending-self-update";

    /// <summary>확인한 설치 업데이트 스냅샷을 체크인에 실어 보내는 동안 보관하는 설정 키.</summary>
    public const string InstalledUpdatesSettingKey = "installed-updates-snapshot";
    private const int MaxRememberedCommands = 200;
    private const int MaxPendingResults = 100;

    private readonly UpdateJobRunner _runner;
    private readonly IRebootManager _reboot;
    private readonly OverlayJobProgressSink _overlay;
    private readonly IJobStore _store;
    private readonly ServerPolicyProvider _policies;
    private readonly PowerScheduleStore? _schedules;
    private readonly IOptionsMonitor<AgentOptions>? _options;
    private readonly ILogger<CommandExecutor> _logger;
    private readonly IInstalledUpdateManager? _installedUpdates;
    private readonly SelfUpdateConfirmationService? _selfUpdateConfirmation;
    private readonly AutoLogonService? _autoLogon;
    private readonly List<CommandResult> _pendingResults = new();
    private readonly LinkedList<string> _processed = new();
    private readonly HashSet<string> _processedSet = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _priorityGate = new(1, 1);
    private readonly object _processedGate = new();

    /// <summary>
    /// 명령 하나의 실행 상태. 결과 전송을 명령이 직접 처리했는지(셀프 업데이트 설치 시작 등)를
    /// 호출자에게 돌려준다. AsyncLocal은 호출자로 값이 돌아오지 않아 배치가 즉시 성공 결과를
    /// 보내 버리므로(v0.1.100 설계 무효), 명시적인 객체로 전달한다.
    /// </summary>
    private sealed class CommandExecutionContext
    {
        public bool ResultHandled { get; set; }
    }

    /// <summary>셀프 업데이트 워치 루프 중복 시작을 막는 잠금.</summary>
    private readonly object _selfUpdateWatchLock = new();
    private Task? _selfUpdateWatch;

    /// <summary>결과 확인 루프 주기. 테스트에서 짧게 바꿔 재시도 동작을 검증한다.</summary>
    internal TimeSpan SelfUpdateWatchPollInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>실행 중인 결과 확인 루프(테스트에서 종료를 기다릴 때 사용한다).</summary>
    internal Task? SelfUpdateWatchTask
    {
        get { lock (_selfUpdateWatchLock) return _selfUpdateWatch; }
    }

    private long _serverOffsetTicks;
    private int _executionRunning;

    /// <summary>새 명령 결과가 큐에 저장됐을 때 발생한다. Worker는 이를 받아 체크인을 앞당긴다.</summary>
    public event Action? ResultsReady;

    /// <summary>백그라운드 명령 실행이 진행 중인지 여부.</summary>
    public bool IsExecuting => Volatile.Read(ref _executionRunning) == 1;

    public CommandExecutor(
        UpdateJobRunner runner,
        IRebootManager reboot,
        OverlayJobProgressSink overlay,
        IJobStore store,
        ServerPolicyProvider policies,
        ILogger<CommandExecutor> logger,
        PowerScheduleStore? schedules = null,
        IOptionsMonitor<AgentOptions>? options = null,
        IInstalledUpdateManager? installedUpdates = null,
        SelfUpdateConfirmationService? selfUpdateConfirmation = null,
        AutoLogonService? autoLogon = null)
    {
        _runner = runner;
        _reboot = reboot;
        _overlay = overlay;
        _store = store;
        _policies = policies;
        _logger = logger;
        _schedules = schedules;
        _options = options;
        _installedUpdates = installedUpdates;
        _selfUpdateConfirmation = selfUpdateConfirmation;
        _autoLogon = autoLogon;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await RestoreProcessedAsync(cancellationToken);
        await RestorePendingResultsAsync(cancellationToken);
        // 이전 실행에서 시작한 셀프 업데이트가 서비스를 재시작시켰다면 여기서 성공/실패를 확정한다.
        await ResolvePendingSelfUpdateAsync(cancellationToken);
    }

    private async Task RestoreProcessedAsync(CancellationToken cancellationToken)
    {
        try
        {
            var json = await _store.GetSettingAsync(ProcessedSettingKey, cancellationToken);
            if (string.IsNullOrWhiteSpace(json)) return;

            var ids = UpdateAgentJson.Deserialize<List<string>>(json) ?? [];
            foreach (var id in ids.Where(i => !string.IsNullOrWhiteSpace(i)))
            {
                if (_processedSet.Add(id)) _processed.AddLast(id);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "처리된 명령 목록을 읽지 못했습니다.");
        }
    }

    /// <summary>재부팅/서비스 재시작 전에 보내지 못한 결과를 복원한다.</summary>
    private async Task RestorePendingResultsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var json = await _store.GetSettingAsync(PendingResultsSettingKey, cancellationToken);
            if (string.IsNullOrWhiteSpace(json)) return;

            var results = UpdateAgentJson.Deserialize<List<CommandResult>>(json) ?? [];
            foreach (var result in results.Where(r => !string.IsNullOrWhiteSpace(r.CommandId)))
            {
                if (_pendingResults.Count >= MaxPendingResults) break;
                _pendingResults.Add(result);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "대기 중인 명령 결과를 읽지 못했습니다.");
        }
    }

    public IReadOnlyList<CommandResult> SnapshotResults()
    {
        lock (_pendingResults)
        {
            return _pendingResults.ToList();
        }
    }

    /// <summary>
    /// 체크인 응답의 서버 시각으로 만료 판정 기준을 보정한다. PC 시계가 앞서거나
    /// 뒤처져도 서버가 발급한 명령의 유효 시간이 왜곡되지 않는다.
    /// </summary>
    public void UpdateServerTime(DateTimeOffset serverTime)
    {
        var offset = serverTime - DateTimeOffset.Now;
        var maxOffset = TimeSpan.FromHours(48);
        if (offset > maxOffset || offset < -maxOffset)
        {
            _logger.LogWarning("서버 시각 오프셋이 비정상적이어서 무시합니다: {Offset}", offset);
            return;
        }

        Interlocked.Exchange(ref _serverOffsetTicks, offset.Ticks);
    }

    /// <summary>서버 오프셋을 적용한 현재 시각.</summary>
    private DateTimeOffset ServerNow =>
        DateTimeOffset.Now.AddTicks(Interlocked.Read(ref _serverOffsetTicks));

    /// <summary>만료 판정의 순수 규칙. 테스트에서 시계를 고정할 수 있다.</summary>
    public static bool IsExpired(
        DateTimeOffset expiresAt,
        DateTimeOffset localNow,
        TimeSpan serverOffset) =>
        expiresAt < localNow + serverOffset;

    /// <summary>서버가 처리한 결과를 큐에서 제거하고 변경 사항을 즉시 저장한다.</summary>
    public async Task AcknowledgeResultsAsync(
        IEnumerable<string> commandIds,
        CancellationToken cancellationToken = default)
    {
        var set = commandIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            lock (_pendingResults)
            {
                _pendingResults.RemoveAll(r => set.Contains(r.CommandId));
            }
            await PersistPendingResultsAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void RememberCommand(string commandId)
    {
        lock (_processedGate)
        {
            if (!_processedSet.Add(commandId)) return;
            _processed.AddLast(commandId);
            while (_processed.Count > MaxRememberedCommands)
            {
                var oldest = _processed.First!.Value;
                _processed.RemoveFirst();
                _processedSet.Remove(oldest);
            }
        }
    }

    private bool IsAlreadyProcessed(string commandId)
    {
        lock (_processedGate) return _processedSet.Contains(commandId);
    }

    /// <summary>
    /// 긴 명령(스캔/업데이트 설치 등)을 체크인 루프와 분리해 백그라운드로 실행한다.
    /// 이미 실행 중이면 false를 돌려주며, 명령은 서버가 다음 체크인에서 다시 전달한다.
    /// 이렇게 하지 않으면 실행 중 체크인이 멈춰 서버가 에이전트를 오프라인으로 본다.
    /// </summary>
    public bool TryQueueExecution(IReadOnlyList<AgentCommand> commands, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(commands);
        if (commands.Count == 0) return false;

        if (Interlocked.Exchange(ref _executionRunning, 1) == 1)
        {
            // 일반 명령은 실행 중 배치가 끝나면 서버가 다시 전달한다.
            // 긴급 제어 명령만 별도 레인으로 먼저 실행한다.
            var urgent = commands.Where(IsUrgentCommand).ToList();
            if (urgent.Count == 0) return false;

            _ = Task.Run(async () =>
            {
                await _priorityGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    await ExecuteAsync(urgent, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    // 서비스 종료 중단은 정상 흐름이다.
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "우선순위 명령 실행 실패");
                }
                finally
                {
                    _priorityGate.Release();
                }
            });
            return true;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await ExecuteAsync(commands, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // 서비스 종료 중단은 정상 흐름이다.
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "백그라운드 명령 실행 실패");
            }
            finally
            {
                Interlocked.Exchange(ref _executionRunning, 0);
            }
        });
        return true;
    }

    private static bool IsUrgentCommand(AgentCommand command) =>
        command.Type is CommandType.PauseJob or CommandType.ResumeJob or CommandType.CancelJob
            or CommandType.UnlockInput;

    public async Task ExecuteAsync(
        IEnumerable<AgentCommand> commands,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await ExecuteBatchAsync(commands, cancellationToken);
        }
        finally
        {
            // 체크인이 취소되거나 중간 명령이 예외를 내도 이미 실행한 ID는 확정한다.
            await PersistProcessedAsync(CancellationToken.None);
        }
    }

    private async Task ExecuteBatchAsync(
        IEnumerable<AgentCommand> commands,
        CancellationToken cancellationToken)
    {
        foreach (var command in commands)
        {
            // 만료 여부보다 중복 여부를 먼저 확인한다. 만료 분기를 먼저 타면 서버가
            // 같은 명령을 다시 보낼 때마다 "유효 시간 만료" 결과를 중복 제출한다.
            if (IsAlreadyProcessed(command.CommandId))
            {
                continue;
            }

            if (IsExpired(command.ExpiresAt, DateTimeOffset.Now,
                    TimeSpan.FromTicks(Interlocked.Read(ref _serverOffsetTicks))))
            {
                await AddResultAsync(new CommandResult
                {
                    CommandId = command.CommandId,
                    AgentId = command.AgentId,
                    Success = false,
                    Message = "명령 유효 시간이 지났습니다.",
                }, cancellationToken);
                RememberCommand(command.CommandId);
                await PersistProcessedAsync(cancellationToken);
                continue;
            }

            CommandResult result;
            var context = new CommandExecutionContext();
            using var commandTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            commandTimeout.CancelAfter(CommandTimeout(command.Type));
            try
            {
                result = await ExecuteOneAsync(command, commandTimeout.Token, context);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning("명령 실행 시간 초과: {Type} {CommandId}", command.Type, command.CommandId);
                result = Fail(command, "명령 실행 시간이 초과되었습니다.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "명령 실행 실패: {Type} {CommandId}", command.Type, command.CommandId);
                result = Fail(command, $"명령 실행 중 오류: {ex.Message}");
            }

            // 셀프 업데이트 설치를 시작한 명령은 결과(성공/실패)를 서비스 재시작 후 버전 확인으로
            // 확정한다. 지금 성공을 보내면 서버가 첫 결과만 받아들이므로 실패가 성공으로 남는다.
            if (!context.ResultHandled)
            {
                await AddResultAsync(result, cancellationToken);
            }

            RememberCommand(command.CommandId);
            await PersistProcessedAsync(cancellationToken);
        }
    }

    /// <summary>
    /// 앱 업데이트 전에 사용자 확인을 물어야 하는지. 서버가 확인을 요구해도
    /// 학생 PC의 자동 승인 옵션(기본 승인)이 켜져 있으면 묻지 않는다.
    /// </summary>
    internal static bool ShouldAskUserForAppUpdate(bool requireUserConfirmation, bool autoApprove) =>
        requireUserConfirmation && !autoApprove;

    /// <summary>명령 타입별 협력적 실행 제한시간. 토큰을 존중하는 호출은 이 시간에 중단된다.</summary>
    internal static TimeSpan CommandTimeout(CommandType type) => type switch
    {
        CommandType.Ping => TimeSpan.FromSeconds(30),
        CommandType.StartJob => TimeSpan.FromMinutes(5),
        CommandType.ScanNow => TimeSpan.FromMinutes(10),
        CommandType.UpdateAgent => TimeSpan.FromMinutes(30),
        CommandType.ListInstalledUpdates => TimeSpan.FromMinutes(5),
        CommandType.RemoveInstalledUpdates => TimeSpan.FromMinutes(30),
        CommandType.PauseWindowsUpdate or CommandType.ResumeWindowsUpdate => TimeSpan.FromMinutes(2),
        CommandType.ConfigureAutoLogon or CommandType.ClearAutoLogon => TimeSpan.FromMinutes(2),
        CommandType.PauseJob or CommandType.ResumeJob or CommandType.CancelJob or CommandType.UnlockInput
            => TimeSpan.FromMinutes(2),
        _ => TimeSpan.FromMinutes(5),
    };

    private async Task<CommandResult> ExecuteOneAsync(
        AgentCommand command,
        CancellationToken cancellationToken,
        CommandExecutionContext context)
    {
        _logger.LogInformation("원격 명령 수신: {Type} ({CommandId})", command.Type, command.CommandId);

        switch (command.Type)
        {
            case CommandType.Ping:
                return Ok(command, "pong");

            case CommandType.StartJob:
            {
                if (!TryDeserialize(command.PayloadJson, out StartJobCommandPayload? payload, out var payloadError))
                    return Fail(command, payloadError);
                payload ??= new StartJobCommandPayload();
                // 원격 페이로드는 신뢰할 수 없다. ApplyPolicy 경로와 같은 실행 규칙으로
                // 정규화하고 Maestro 수동 확인 게이트를 반드시 다시 켠다.
                // 확인 여부는 페이로드의 확인 플래그에서만 가져온다(정책 플래그로 우회 불가).
                var policy = payload.Policy.ForExecution(WindowsOsInfoProvider.GetCurrent())
                    with { RequireMaestroManualConfirmation = true };
                var result = await _runner.StartAsync(
                    policy,
                    payload.MaestroConfirmed,
                    payload.ConfirmedBy,
                    payload.JobId,
                    cancellationToken);

                return new CommandResult
                {
                    CommandId = command.CommandId,
                    AgentId = command.AgentId,
                    Success = result.Started,
                    Message = result.Started
                        ? $"작업을 시작했습니다: {result.Job?.JobId}"
                        : result.Message,
                };
            }

            case CommandType.PauseJob:
            {
                if (!TryDeserialize(command.PayloadJson, out PauseJobCommandPayload? payload, out var payloadError))
                    return Fail(command, payloadError);
                payload ??= new PauseJobCommandPayload();
                // 예전 서버의 빈 본문({})은 Manual로 해석한다. 유지보수 창 자동 일시정지만
                // MaintenanceWindow 사유를 전달하며, 그 외의 값은 수동 일시정지로 취급한다.
                var reason = payload.Reason == PauseReason.MaintenanceWindow
                    ? PauseReason.MaintenanceWindow
                    : PauseReason.Manual;
                var summary = await _runner.PauseAsync(reason, cancellationToken);
                if (summary is null) return Ok(command, reason == PauseReason.MaintenanceWindow
                    ? "유지보수 창 밖이므로 다음 시작 작업을 일시정지 상태로 유지합니다."
                    : "일시중지할 작업이 없습니다.");
                return Ok(command, reason == PauseReason.MaintenanceWindow
                    ? "유지보수 시간이 종료되어 작업을 일시정지했습니다."
                    : "작업을 일시중지했습니다.");
            }

            case CommandType.ResumeJob:
            {
                var summary = await _runner.ResumeFromPauseAsync(cancellationToken);
                return Ok(command, summary is null ? "재개할 작업이 없습니다." : "작업을 재개했습니다.");
            }

            case CommandType.CancelJob:
            {
                if (!TryDeserialize(command.PayloadJson, out CancelJobCommandPayload? payload, out var payloadError))
                    return Fail(command, payloadError);
                payload ??= new CancelJobCommandPayload();
                var summary = await _runner.CancelAsync(payload.Force, cancellationToken);
                var notice = payload.Force
                    ? "긴급 중단으로 업데이트가 중지되었습니다."
                    : "작업이 취소되었습니다.";
                await _overlay.HideAsync(notice, summary?.JobId, cancellationToken);
                return Ok(command,
                    summary is null
                        ? "중단할 작업이 없습니다."
                        : payload.Force ? "작업을 강제 중단했습니다." : "작업을 취소했습니다.");
            }

            case CommandType.ScanNow:
            {
                var policy = await _policies.GetAsync(cancellationToken);
                var report = await _runner.ScanAsync(policy, cancellationToken);
                return Ok(command,
                    $"검색 완료: 대상 {report.Selected.Count}건, 제외 {report.Excluded.Count}건");
            }

            case CommandType.Reboot:
            {
                if (!TryDeserialize(command.PayloadJson, out RebootCommandPayload? payload, out var payloadError))
                    return Fail(command, payloadError);
                payload ??= new RebootCommandPayload();
                var rebootDelay = RebootDelay.Normalize(payload.DelaySeconds);
                // 되돌릴 수 없는 전원 동작은 실행 의도를 먼저 저장한다. 저장 후 충돌하면
                // 재전달돼도 다시 예약하지 않는다(at-most-once).
                RememberCommand(command.CommandId);
                if (!await PersistProcessedAsync(cancellationToken))
                    return Fail(command, "실행 의도를 저장하지 못해 재부팅을 예약하지 않았습니다.");
                await _reboot.ScheduleRebootAsync(rebootDelay, payload.Reason, cancellationToken);
                return Ok(command, $"{rebootDelay}초 후 재부팅합니다.");
            }

            case CommandType.Shutdown:
            {
                if (!TryDeserialize(command.PayloadJson, out ShutdownCommandPayload? payload, out var payloadError))
                    return Fail(command, payloadError);
                payload ??= new ShutdownCommandPayload();
                var shutdownDelay = RebootDelay.Normalize(payload.DelaySeconds);
                RememberCommand(command.CommandId);
                if (!await PersistProcessedAsync(cancellationToken))
                    return Fail(command, "실행 의도를 저장하지 못해 종료를 예약하지 않았습니다.");
                await _reboot.ScheduleShutdownAsync(shutdownDelay, payload.Reason, cancellationToken);
                return Ok(command, $"{shutdownDelay}초 후 종료합니다.");
            }

            case CommandType.UnlockInput:
            {
                await _overlay.HideAsync("교사가 입력 잠금을 해제했습니다.", null, cancellationToken);
                return Ok(command, "오버레이를 숨겼습니다.");
            }

            case CommandType.ApplyPolicy:
            {
                if (!TryDeserialize(command.PayloadJson, out UpdatePolicy? policy, out var payloadError))
                    return Fail(command, payloadError);
                policy ??= UpdatePolicy.Default;
                // 서버의 정책 저장 규칙과 동일하게 Maestro 수동 확인을 다시 켠다.
                var sanitized = policy.ForExecution(WindowsOsInfoProvider.GetCurrent())
                    with { RequireMaestroManualConfirmation = true };
                await _store.SetSettingAsync(
                    ServerPolicyProvider.SettingKey, UpdateAgentJson.Serialize(sanitized), cancellationToken);
                return Ok(command, "정책을 적용했습니다.");
            }

            case CommandType.RefreshInventory:
                return Ok(command, "다음 체크인에서 최신 정보를 보고합니다.");

            case CommandType.Wake:
                return new CommandResult
                {
                    CommandId = command.CommandId,
                    AgentId = command.AgentId,
                    Success = false,
                    Message = "Wake 명령은 LabManager에서 직접 전송합니다.",
                };

            case CommandType.ApplyPowerSchedule:
            {
                if (_schedules is null)
                    return Fail(command, "예약 전원 저장소를 사용할 수 없습니다.");
                if (!TryDeserialize(command.PayloadJson, out PowerSchedulePayload? payload, out var payloadError))
                    return Fail(command, payloadError);
                payload ??= new PowerSchedulePayload();
                var rules = PowerScheduleRules.Validate(payload.Rules, out var error);
                if (rules.Count == 0)
                    return Fail(command, string.IsNullOrWhiteSpace(error) ? "유효한 예약 규칙이 없습니다." : error);
                if (!_schedules.TryApply(rules, payload.Overwrite, out var applied))
                    return Fail(command, "예약 규칙 디스크 저장에 실패했습니다.");
                return Ok(command, applied == 0
                    ? "예약 규칙에 변경 사항이 없습니다(이전 상태 유지)."
                    : $"예약 규칙 {applied}건을 반영했습니다.");
            }

            case CommandType.ClearPowerSchedule:
            {
                if (_schedules is null)
                    return Fail(command, "예약 전원 저장소를 사용할 수 없습니다.");
                if (!_schedules.Clear())
                    return Fail(command, "예약 규칙 디스크 저장에 실패했습니다.");
                return Ok(command, "예약 규칙을 모두 삭제했습니다.");
            }

            case CommandType.UpdateAgent:
            {
                if (!TryDeserialize(command.PayloadJson, out AgentUpdateCommandPayload? payload, out var payloadError))
                    return Fail(command, payloadError);
                payload ??= new AgentUpdateCommandPayload { Version = "", DownloadUrl = "" };

                if (_runner?.Current is { Summary.IsTerminal: false })
                {
                    return Fail(command, "업데이트 작업 중에는 에이전트 업데이트를 할 수 없습니다.");
                }

                if (!AgentUpdateInstaller.TryValidate(payload, UpdateAgentConstants.AgentVersion, out var validationError))
                {
                    return Fail(command, validationError);
                }

                // 이전 설치 시도가 아직 진행 중이면 새 설치를 겹쳐 시작하지 않는다.
                // 저장소 읽기 오류는 덮어쓰기로 이어질 수 있으므로 묵묵히 무시하지 않는다.
                PendingSelfUpdate? existingPending;
                try
                {
                    existingPending = await LoadPendingSelfUpdateAsync(cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "보류 중인 셀프 업데이트 상태를 읽지 못해 설치를 시작하지 않았습니다.");
                    return Fail(command, "에이전트 업데이트 진행 상태를 읽지 못해 설치를 시작하지 않았습니다.");
                }

                if (existingPending is not null)
                {
                    await ResolvePendingSelfUpdateAsync(cancellationToken);
                    try
                    {
                        existingPending = await LoadPendingSelfUpdateAsync(cancellationToken);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "보류 중인 셀프 업데이트 상태를 다시 읽지 못했습니다.");
                        return Fail(command, "에이전트 업데이트 진행 상태를 다시 읽지 못했습니다.");
                    }
                    if (existingPending is not null)
                    {
                        return Fail(command,
                            $"이전 에이전트 업데이트({existingPending.TargetVersion}) 설치가 아직 진행 중입니다.");
                    }
                }

                var options = _options?.CurrentValue;
                if (options?.DryRun == true)
                {
                    return Ok(command, $"DRY RUN: 에이전트 업데이트를 시뮬레이션했습니다 ({payload.Version}).");
                }

                // 로그온한 사용자가 있으면 설치 전에 확인을 받는다. 없으면 교사 지시대로 바로 진행한다.
                // 학생 PC의 "앱 자동 업데이트 승인" 옵션(기본 승인)이 켜져 있으면 확인을 생략한다.
                if (ShouldAskUserForAppUpdate(
                        payload.RequireUserConfirmation, options?.AutoApproveAppUpdate ?? true))
                {
                    if (_selfUpdateConfirmation is null)
                    {
                        return Fail(command,
                            "사용자 확인을 지원하지 않는 에이전트입니다. 에이전트 업데이트가 필요합니다.");
                    }

                    var confirmation = await _selfUpdateConfirmation.RequestAsync(
                        payload.Version, cancellationToken);
                    if (confirmation == SelfUpdateConfirmationOutcome.Declined)
                    {
                        // 서버 DB에만 결과가 남으면 현장에서 원인을 찾기 어렵다. 에이전트 로그에도 남긴다.
                        _logger.LogInformation("셀프 업데이트를 사용자가 연기했습니다: {Version}", payload.Version);
                        return Fail(command,
                            $"사용자가 에이전트 업데이트를 연기했습니다 ({payload.Version}).");
                    }
                    if (confirmation == SelfUpdateConfirmationOutcome.TimedOut)
                    {
                        _logger.LogWarning(
                            "셀프 업데이트 사용자 확인 응답이 없어 보류합니다: {Version}", payload.Version);
                        return Fail(command,
                            $"사용자 확인 응답이 없어 에이전트 업데이트를 보류했습니다 ({payload.Version}).");
                    }
                    _logger.LogInformation(
                        "셀프 업데이트 사용자 확인 완료: {Version} ({Outcome})",
                        payload.Version, confirmation);
                }
                else if (payload.RequireUserConfirmation)
                {
                    _logger.LogInformation(
                        "앱 자동 업데이트 승인이 켜져 있어 사용자 확인을 생략합니다: {Version}",
                        payload.Version);
                }

                var started = false;
                try
                {
                    var directory = Path.Combine(UpdateAgentConstants.DataDirectory, "updates");
                    Directory.CreateDirectory(directory);
                    // 설치 파일은 서비스(SYSTEM)가 실행하므로 표준 사용자가 미리 만들거나
                    // 바꿔치기하지 못하도록 폴더 ACL을 제한한다. 실패하면 해시 검증만으로는
                    // 실행 직전 교체(TOCTOU)를 막을 수 없으므로 설치를 시작하지 않는다.
                    if (!ProtectedDirectory.TryProtect(directory))
                    {
                        return Fail(command,
                            "에이전트 업데이트 폴더를 보호하지 못해 설치를 시작하지 않았습니다.");
                    }
                    using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true })
                    {
                        Timeout = Timeout.InfiniteTimeSpan,
                    };
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeout.CancelAfter(TimeSpan.FromMinutes(15));
                    var installerPath = await AgentUpdateInstaller.DownloadAndVerifyAsync(
                        http, payload, directory, timeout.Token);
                    // 다운로드 중 로컬 시작 등으로 작업이 생겼으면 설치를 시작하지 않는다.
                    if (_runner?.Current is { Summary.IsTerminal: false })
                    {
                        return Fail(command, "업데이트 작업 중에는 에이전트 업데이트를 할 수 없습니다.");
                    }

                    // 실행 직전에 해시를 다시 확인해 다운로드 후 변경된 파일로 설치하지 않는다.
                    AgentUpdateInstaller.VerifyFileHash(installerPath, payload.Sha256);

                    var pending = new PendingSelfUpdate
                    {
                        CommandId = command.CommandId,
                        AgentId = command.AgentId,
                        TargetVersion = VersionGuard.Normalize(payload.Version),
                        StartedAt = UtcClock.Now,
                        Attempts = 1,
                        InstallerPath = installerPath,
                    };
                    if (!await TrySavePendingSelfUpdateAsync(pending, cancellationToken))
                    {
                        return Fail(command,
                            "에이전트 업데이트 진행 상태를 저장하지 못해 설치를 시작하지 않았습니다.");
                    }

                    // 설치 프로그램이 서비스를 멈추기 전에 명령 처리 상태를 확정한다.
                    // 결과(성공/실패)는 서비스 재시작 후 버전을 확인해 보낸다.
                    RememberCommand(command.CommandId);
                    if (!await PersistProcessedAsync(cancellationToken))
                    {
                        await ClearPendingSelfUpdateAsync();
                        return Fail(command,
                            "명령 처리 상태를 저장하지 못해 에이전트 업데이트를 시작하지 않았습니다.");
                    }

                    Directory.CreateDirectory(UpdateAgentConstants.LogDirectory);
                    var logPath = Path.Combine(
                        UpdateAgentConstants.LogDirectory,
                        $"agent-update-{pending.TargetVersion}.log");
                    using var installer = AgentUpdateInstaller.StartInstaller(
                        installerPath, options?.LabManagerUrl, logPath);
                    started = true;
                    // 설치 프로그램이 서비스를 멈추지 않고 끝나는 경우에도 결과를 확정한다.
                    StartSelfUpdateWatch();
                    _logger.LogInformation(
                        "에이전트 업데이트 설치 시작: {Version} ({Path}), log={Log}",
                        payload.Version, installerPath, logPath);
                    // ExecuteBatch가 지금 성공 결과를 보내지 않도록 표시한다. 설치가 실패해도
                    // 서버에 성공으로 남지 않게 서비스 재시작 후 결과를 확정한다.
                    context.ResultHandled = true;
                    return Ok(command, $"에이전트 업데이트 설치를 시작했습니다 ({payload.Version}).");
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    if (!started) await ClearPendingSelfUpdateAsync();
                    throw;
                }
                catch (Exception ex)
                {
                    if (!started) await ClearPendingSelfUpdateAsync();
                    _logger.LogWarning(ex, "에이전트 업데이트 실패: {Version}", payload.Version);
                    return Fail(command, $"에이전트 업데이트 실패: {ex.Message}");
                }
            }

            case CommandType.ListInstalledUpdates:
            {
                if (_installedUpdates is null)
                    return Fail(command, "설치 업데이트 목록 기능을 사용할 수 없습니다. 에이전트 업데이트가 필요합니다.");
                if (_runner?.Current is { Summary.IsTerminal: false })
                    return Fail(command, "업데이트 작업 중에는 설치 내역을 확인할 수 없습니다.");

                try
                {
                    var snapshot = await _installedUpdates.GetSnapshotAsync(cancellationToken);
                    if (!await PersistInstalledUpdatesSnapshotAsync(snapshot, cancellationToken))
                    {
                        return Fail(command,
                            "설치 내역 확인은 완료했지만 스냅샷 저장에 실패했습니다. 잠시 후 다시 시도하세요.");
                    }
                    return Ok(command,
                        $"설치된 업데이트 확인 완료: 전체 {snapshot.TotalCount}건 · " +
                        $"제거 가능 {snapshot.RemovableCount}건 · 제거 불가 {snapshot.NonRemovableCount}건");
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "설치된 업데이트 목록 확인 실패");
                    return Fail(command, $"설치 내역 확인 실패: {ex.Message}");
                }
            }

            case CommandType.RemoveInstalledUpdates:
            {
                if (_installedUpdates is null)
                    return Fail(command, "설치 업데이트 제거 기능을 사용할 수 없습니다. 에이전트 업데이트가 필요합니다.");
                if (!TryDeserialize(command.PayloadJson, out RemoveInstalledUpdatesCommandPayload? payload, out var payloadError))
                    return Fail(command, payloadError);
                var items = payload?.Items ?? [];
                if (items.Count == 0)
                    return Fail(command, "제거할 업데이트를 지정하세요.");
                if (items.Count > InstalledUpdateManager.MaxRemovalItems)
                    return Fail(command, $"한 번에 제거할 수 있는 업데이트가 {InstalledUpdateManager.MaxRemovalItems}건을 초과합니다.");
                if (items.Select(i => i.UpdateId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != items.Count)
                    return Fail(command, "제거 대상에 중복된 업데이트가 있습니다.");
                if (_runner?.Current is { Summary.IsTerminal: false })
                    return Fail(command, "업데이트 작업 중에는 설치 업데이트를 제거할 수 없습니다.");
                if (_options?.CurrentValue.DryRun == true)
                {
                    return Ok(command, $"DRY RUN: 설치 업데이트 {items.Count}건 제거를 시뮬레이션했습니다.");
                }

                try
                {
                    var report = await _installedUpdates.RemoveAsync(items, cancellationToken);

                    // 제거 결과에 맞춰 다음 체크인의 목록도 최신 상태로 맞춘다. 실패해도 제거 결과는 유효하다.
                    try
                    {
                        var snapshot = await _installedUpdates.GetSnapshotAsync(cancellationToken);
                        await PersistInstalledUpdatesSnapshotAsync(snapshot, cancellationToken);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "제거 후 설치 내역 재확인이 실패했습니다.");
                    }

                    return new CommandResult
                    {
                        CommandId = command.CommandId,
                        AgentId = command.AgentId,
                        Success = report.FailedCount == 0,
                        Message = FormatRemovalMessage(report),
                    };
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "설치 업데이트 제거 실패");
                    return Fail(command, $"설치 업데이트 제거 실패: {ex.Message}");
                }
            }

            case CommandType.PauseWindowsUpdate:
            {
                if (!TryDeserialize(command.PayloadJson, out PauseWindowsUpdateCommandPayload? payload, out var payloadError))
                    return Fail(command, payloadError);
                var os = WindowsOsInfoProvider.GetCurrent();
                if (_options?.CurrentValue.DryRun == true)
                {
                    var planned = payload is { Days: > 0 } ? payload.Days : WindowsUpdatePause.GetMaxPauseDays(os);
                    return Ok(command, $"DRY RUN: Windows 업데이트를 최대 {planned}일 일시중지하도록 설정하지 않았습니다.");
                }

                if (!WindowsUpdatePause.TryPause(
                        os, payload?.Days ?? 0, out var appliedDays, out var pausedUntil, out var pauseError))
                {
                    return Fail(command, $"Windows 업데이트 일시중지 실패: {pauseError}");
                }

                return Ok(command,
                    $"Windows 업데이트를 {appliedDays}일 일시중지했습니다. " +
                    $"재개 예정: {pausedUntil?.ToLocalTime():yyyy-MM-dd HH:mm}");
            }

            case CommandType.ResumeWindowsUpdate:
            {
                if (_options?.CurrentValue.DryRun == true)
                    return Ok(command, "DRY RUN: Windows 업데이트 일시중지를 해제하지 않았습니다.");

                if (!WindowsUpdatePause.TryResume(out var resumeError))
                    return Fail(command, $"Windows 업데이트 일시중지 해제 실패: {resumeError}");

                return Ok(command, "Windows 업데이트 일시중지를 해제했습니다.");
            }

            case CommandType.ConfigureAutoLogon:
            {
                if (_autoLogon is null)
                    return Fail(command, "자동 로그온 기능을 사용할 수 없습니다. 에이전트 업데이트가 필요합니다.");
                if (!TryDeserialize(command.PayloadJson, out AutoLogonCommandPayload? payload, out var payloadError))
                    return Fail(command, payloadError);
                if (payload is null)
                    return Fail(command, "자동 로그온에 사용할 계정 정보가 없습니다.");
                if (_options?.CurrentValue.DryRun == true)
                    return Ok(command, "DRY RUN: Windows 자동 로그온을 설정하지 않았습니다.");

                var configured = _autoLogon.Configure(payload.UserName, payload.Domain, payload.Password);
                return new CommandResult
                {
                    CommandId = command.CommandId,
                    AgentId = command.AgentId,
                    Success = configured.Success,
                    Message = configured.Message,
                };
            }

            case CommandType.ClearAutoLogon:
            {
                if (_autoLogon is null)
                    return Fail(command, "자동 로그온 기능을 사용할 수 없습니다. 에이전트 업데이트가 필요합니다.");
                if (_options?.CurrentValue.DryRun == true)
                    return Ok(command, "DRY RUN: Windows 자동 로그온을 해제하지 않았습니다.");

                var cleared = _autoLogon.Clear();
                return new CommandResult
                {
                    CommandId = command.CommandId,
                    AgentId = command.AgentId,
                    Success = cleared.Success,
                    Message = cleared.Message,
                };
            }

            case CommandType.RestartAgentService:
            {
                if (_options?.CurrentValue.DryRun == true)
                    return Ok(command, "DRY RUN: 에이전트 서비스를 재시작하지 않았습니다.");

                // 결과를 보낼 시간을 확보하기 위해 처리 상태를 먼저 저장하고 지연 후 재시작한다.
                RememberCommand(command.CommandId);
                if (!await PersistProcessedAsync(cancellationToken))
                    return Fail(command, "실행 의도를 저장하지 못해 서비스 재시작을 예약하지 않았습니다.");

                try
                {
                    using var restart = AgentServiceRestart.Start(UpdateAgentConstants.ServiceName);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "에이전트 서비스 재시작 예약 실패");
                    return Fail(command, $"서비스 재시작을 예약하지 못했습니다: {ex.Message}");
                }

                return Ok(command,
                    $"{AgentServiceRestart.DefaultDelaySeconds}초 후 에이전트 서비스를 재시작합니다. " +
                    "잠시 후 체크인이 자동으로 다시 시작됩니다.");
            }

            case CommandType.CollectDiagnostics:
            {
                if (_options?.CurrentValue.DryRun == true)
                    return Ok(command, "DRY RUN: 진단 자료를 수집·전송하지 않았습니다.");

                try
                {
                    var summary = await BuildDiagnosticsSummaryAsync(cancellationToken);
                    var zip = DiagnosticsBundle.Create(summary, UpdateAgentConstants.LogDirectory);
                    var uploaded = await UploadDiagnosticsAsync(zip, cancellationToken);
                    return uploaded.Success
                        ? Ok(command, uploaded.Message)
                        : Fail(command, uploaded.Message);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "진단 자료 수집·전송 실패");
                    return Fail(command, $"진단 자료 수집·전송 실패: {ex.Message}");
                }
            }

            default:
                return Fail(command, $"지원하지 않는 명령입니다: {command.Type}");
        }
    }

    /// <summary>진단 ZIP의 summary.txt: 버전·서비스·설정 요약. 비밀값(암호)은 넣지 않는다.</summary>
    private async Task<string> BuildDiagnosticsSummaryAsync(CancellationToken cancellationToken)
    {
        var options = _options?.CurrentValue;
        var os = WindowsOsInfoProvider.GetCurrent();
        var lines = new List<string>
        {
            $"생성 시각(UTC): {UtcClock.Now:O}",
            $"에이전트 버전: {UpdateAgentConstants.AgentVersion}",
            $"에이전트 ID: {AgentIdentity.GetAgentId()}",
            $"PC 이름: {Environment.MachineName}",
            $"OS: {os.ProductName} ({os.Build})",
            $"서비스: {UpdateAgentConstants.ServiceName} / LabManager: {UpdateAgentConstants.LabManagerServiceName}",
            $"서비스 실행 중: {ServiceProbe.IsRunning(UpdateAgentConstants.ServiceName)}",
            $"LabManager 주소: {SqlOrNone(options?.LabManagerUrl)}",
            $"체크인 사용: {options?.CheckInEnabled} / DRY RUN: {options?.DryRun}",
            $"앱 자동 업데이트 승인: {options?.AutoApproveAppUpdate}",
            $"Windows Update 일시중지 만료: {WindowsUpdatePause.GetPausedUntil()?.ToString("O") ?? "없음"}",
            $"Windows 자동 로그온(구성됨): {_autoLogon?.GetStatus().Enabled}",
        };

        if (_runner?.Current?.Summary is { } job)
        {
            lines.Add($"현재 작업: {job.JobId} {job.State} ({job.Phase}) 재부팅 {job.RebootCount}/{job.MaxRebootCount}");
        }

        try
        {
            var pending = await LoadPendingSelfUpdateAsync(cancellationToken);
            lines.Add(pending is null
                ? "대기 중 셀프 업데이트: 없음"
                : $"대기 중 셀프 업데이트: {pending.TargetVersion} (시작 {pending.StartedAt:O}, 시도 {pending.Attempts})");
        }
        catch (Exception ex)
        {
            lines.Add($"대기 중 셀프 업데이트: 확인 실패({ex.GetType().Name})");
        }

        lines.Add($"대기 중 명령 결과: {SnapshotResults().Count}건");
        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    private async Task<(bool Success, string Message)> UploadDiagnosticsAsync(
        byte[] zip, CancellationToken cancellationToken)
    {
        var url = _options?.CurrentValue.LabManagerUrl;
        if (!UrlGuard.IsHttpUrl(url, out var baseAddress) ||
            baseAddress is null ||
            !string.IsNullOrEmpty(baseAddress.UserInfo))
        {
            return (false, "LabManager 주소가 없거나 올바르지 않아 진단 자료를 보내지 못했습니다.");
        }

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        using var request = new HttpRequestMessage(
            HttpMethod.Post, new Uri(baseAddress, "api/agents/diagnostics"));
        request.Headers.Add("X-Agent-Id", AgentIdentity.GetAgentId());
        request.Content = new ByteArrayContent(zip);
        request.Content.Headers.ContentType =
            new System.Net.Http.Headers.MediaTypeHeaderValue("application/zip");

        using var response = await http.SendAsync(request, cancellationToken);
        return response.IsSuccessStatusCode
            ? (true, $"진단 자료를 서버로 보냈습니다 ({zip.Length / 1024}KB).")
            : (false, $"진단 자료 전송 실패: LabManager 응답 {(int)response.StatusCode}");
    }

    private static string SqlOrNone(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "없음" : value;

    /// <summary>
    /// 빈 payload는 기본값 사용을 허용하지만, 파싱 실패는 기본값으로 대체하지 않는다.
    /// 잘못된 JSON을 받고 기본 정책/전원 동작을 실행하는 fail-open을 막는다.
    /// </summary>
    private static bool TryDeserialize<T>(string json, out T? value, out string error) where T : class
    {
        value = null;
        error = "";
        if (string.IsNullOrWhiteSpace(json)) return true;

        try
        {
            value = UpdateAgentJson.Deserialize<T>(json);
            if (value is not null) return true;
            error = "명령 payload가 null입니다.";
            return false;
        }
        catch (Exception)
        {
            error = "명령 payload JSON이 올바르지 않습니다.";
            return false;
        }
    }

    /// <summary>제거 보고를 한 줄 메시지로 만든다. 실패 항목은 처음 세 건까지만 넣는다.</summary>
    private static string FormatRemovalMessage(InstalledUpdateRemovalReport report)
    {
        var message = $"제거 완료 {report.RemovedCount}건, 실패 {report.FailedCount}건";
        var failures = report.Outcomes
            .Where(o => o.Status != InstalledUpdateRemovalStatus.Removed)
            .Take(3)
            .Select(o => $"{o.Label}({o.StatusLabel}): {o.Message}");
        var detail = string.Join("; ", failures);
        if (!string.IsNullOrWhiteSpace(detail))
            message += $": {detail}";
        if (report.FailedCount > 3)
            message += $"; 외 {report.FailedCount - 3}건 실패";
        if (report.RebootRequired)
            message += " · 재부팅 필요";
        return message.Length > 450 ? message[..450] : message;
    }

    /// <summary>확인한 설치 목록을 다음 체크인까지 보관한다. 저장 성공 여부를 돌려준다.</summary>
    private async Task<bool> PersistInstalledUpdatesSnapshotAsync(
        InstalledUpdatesSnapshot snapshot, CancellationToken cancellationToken)
    {
        try
        {
            await _store.SetSettingAsync(
                InstalledUpdatesSettingKey,
                UpdateAgentJson.Serialize(snapshot),
                cancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "설치 업데이트 스냅샷 저장 실패");
            return false;
        }
    }

    private static CommandResult Ok(AgentCommand command, string message) => new()
    {
        CommandId = command.CommandId,
        AgentId = command.AgentId,
        Success = true,
        Message = message,
    };

    private static CommandResult Fail(AgentCommand command, string message) => new()
    {
        CommandId = command.CommandId,
        AgentId = command.AgentId,
        Success = false,
        Message = message,
    };

    private async Task AddResultAsync(CommandResult result, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            lock (_pendingResults)
            {
                _pendingResults.Add(result);
                if (_pendingResults.Count > MaxPendingResults)
                {
                    _pendingResults.RemoveAt(0);
                }
            }
            await PersistPendingResultsAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }

        try { ResultsReady?.Invoke(); }
        catch { /* 구독자 오류는 결과 저장에 영향을 주지 않는다. */ }
    }

    /// <summary>
    /// 저장 실패가 결과 자체를 잃게 하지 않는다. 메모리 큐는 그대로 두고 다음 변경 때 다시 저장한다.
    /// </summary>
    private async Task PersistPendingResultsAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<CommandResult> snapshot;
        lock (_pendingResults)
        {
            snapshot = _pendingResults.ToList();
        }

        try
        {
            await _store.SetSettingAsync(
                PendingResultsSettingKey,
                UpdateAgentJson.Serialize(snapshot),
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 결과 메시지/토큰은 남기지 않는다.
            _logger.LogDebug(ex, "대기 중인 명령 결과 저장 실패");
        }
    }

    /// <summary>
    /// 진행 표시를 읽는다. 오류를 삼키지 않는다. 결과 확인 루프가 재시도할 수 있도록
    /// 일시적 저장소 오류를 호출자에게 전달해야 하기 때문이다.
    /// </summary>
    private async Task<PendingSelfUpdate?> LoadPendingSelfUpdateAsync(CancellationToken cancellationToken)
    {
        var json = await _store.GetSettingAsync(PendingSelfUpdateSettingKey, cancellationToken);
        if (string.IsNullOrWhiteSpace(json)) return null;

        var pending = UpdateAgentJson.Deserialize<PendingSelfUpdate>(json);
        return string.IsNullOrWhiteSpace(pending?.CommandId) ? null : pending;
    }

    private async Task<bool> TrySavePendingSelfUpdateAsync(
        PendingSelfUpdate pending, CancellationToken cancellationToken)
    {
        try
        {
            await _store.SetSettingAsync(
                PendingSelfUpdateSettingKey,
                UpdateAgentJson.Serialize(pending),
                cancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "에이전트 업데이트 진행 상태 저장 실패");
            return false;
        }
    }

    private async Task ClearPendingSelfUpdateAsync()
    {
        try
        {
            await _store.SetSettingAsync(PendingSelfUpdateSettingKey, "", CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "에이전트 업데이트 진행 상태를 지우지 못했습니다.");
        }
    }

    /// <summary>
    /// 남아 있는 셀프 업데이트 표시를 확인해 성공/실패 결과를 확정한다.
    /// 설치가 아직 진행 중이면 백그라운드 확인을 시작하고 반환한다.
    /// </summary>
    private async Task ResolvePendingSelfUpdateAsync(CancellationToken cancellationToken)
    {
        PendingSelfUpdate? pending;
        try
        {
            pending = await LoadPendingSelfUpdateAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 저장소 일시 오류로 상태를 읽지 못해도 pending은 그대로 남는다.
            // 다음 서비스 시작 시 InitializeAsync가 다시 시도한다.
            _logger.LogWarning(ex, "보류 중인 셀프 업데이트 상태를 읽지 못해 확인을 건너뜁니다.");
            return;
        }

        if (pending is null) return;

        var running = AgentUpdateInstaller.IsInstallerRunning(pending.InstallerPath);
        var outcome = SelfUpdateResolver.Resolve(
            UpdateAgentConstants.AgentVersion, pending, running, UtcClock.Now, out var message);

        if (outcome == SelfUpdateOutcome.Pending)
        {
            _logger.LogInformation(
                "셀프 업데이트 결과 확인 대기: {Version} (installerRunning={Running})",
                pending.TargetVersion,
                running);
            StartSelfUpdateWatch();
            return;
        }

        await CompletePendingSelfUpdateAsync(pending, outcome == SelfUpdateOutcome.Succeeded, message);
    }

    private async Task CompletePendingSelfUpdateAsync(
        PendingSelfUpdate pending, bool success, string message)
    {
        // 결과를 먼저 큐에 넣고 표시를 지운다. 표시를 먼저 지우면 결과 저장 실패 시
        // 성공/실패가 서버에 영원히 전달되지 않는다.
        await AddResultAsync(new CommandResult
        {
            CommandId = pending.CommandId,
            AgentId = pending.AgentId,
            Success = success,
            Message = message,
        }, CancellationToken.None);
        await ClearPendingSelfUpdateAsync();
        // 설치가 끝난 파일이 실제로 남아 있을 때만 정리한다(테스트·재설치 환경 보호).
        // 최신 2개는 다음 시도를 위해 남긴다.
        if (File.Exists(pending.InstallerPath))
        {
            var pruned = AgentUpdateInstaller.PruneInstallers(
                Path.GetDirectoryName(pending.InstallerPath) ?? UpdateAgentConstants.DataDirectory,
                keepPath: null);
            // 설치 로그도 버전마다 쌓이므로 함께 정리한다.
            AgentUpdateInstaller.PruneUpdateLogs(UpdateAgentConstants.LogDirectory);
            if (pruned > 0)
            {
                _logger.LogInformation("이전 에이전트 설치 파일 {Count}개를 정리했습니다.", pruned);
            }
        }
        _logger.LogInformation(
            "셀프 업데이트 결과 확정: {Version}, success={Success}, {Message}",
            pending.TargetVersion,
            success,
            message);
    }

    /// <summary>
    /// 설치 프로그램이 서비스를 멈추지 않고 끝난 경우를 대비해 결과를 주기적으로 다시 확인한다.
    /// 서비스가 재시작되면 InitializeAsync가 먼저 확정하므로 이 루프는 보조 수단이다.
    /// </summary>
    private void StartSelfUpdateWatch()
    {
        lock (_selfUpdateWatchLock)
        {
            if (_selfUpdateWatch is { IsCompleted: false }) return;
            _selfUpdateWatch = Task.Run(async () =>
            {
                while (true)
                {
                    try
                    {
                        await Task.Delay(SelfUpdateWatchPollInterval, CancellationToken.None);
                        if (!await CheckPendingSelfUpdateOnceAsync(CancellationToken.None)) return;
                    }
                    catch (Exception ex)
                    {
                        // 일시적 저장/파일 오류로 루프가 죽으면 서비스 재시작 전까지 결과가
                        // 확정되지 않는다. 다음 주기에 다시 시도한다.
                        _logger.LogWarning(ex, "셀프 업데이트 결과 확인 루프 오류, 다시 시도합니다.");
                    }
                }
            });
        }
    }

    /// <summary>
    /// 보류 중인 셀프 업데이트를 한 번 확인한다. true면 아직 확정할 수 없어 계속 기다린다.
    /// 저장소 오류는 삼키지 않고 호출자로 전달해 루프가 다음 주기에 다시 시도하게 한다.
    /// </summary>
    internal async Task<bool> CheckPendingSelfUpdateOnceAsync(CancellationToken cancellationToken)
    {
        var pending = await LoadPendingSelfUpdateAsync(cancellationToken);
        if (pending is null) return false;

        var running = AgentUpdateInstaller.IsInstallerRunning(pending.InstallerPath);
        var outcome = SelfUpdateResolver.Resolve(
            UpdateAgentConstants.AgentVersion, pending, running, UtcClock.Now, out var message);
        if (outcome == SelfUpdateOutcome.Pending) return true;

        await CompletePendingSelfUpdateAsync(
            pending, outcome == SelfUpdateOutcome.Succeeded, message);
        return false;
    }

    private async Task<bool> PersistProcessedAsync(CancellationToken cancellationToken)
    {
        List<string> snapshot;
        lock (_processedGate) snapshot = _processed.ToList();
        try
        {
            await _store.SetSettingAsync(
                ProcessedSettingKey,
                UpdateAgentJson.Serialize(snapshot),
                cancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 저장 실패는 재시작 후 같은 명령이 다시 실행될 수 있으므로 경고로 남긴다.
            _logger.LogWarning(ex, "처리된 명령 목록 저장 실패");
            return false;
        }
    }
}
