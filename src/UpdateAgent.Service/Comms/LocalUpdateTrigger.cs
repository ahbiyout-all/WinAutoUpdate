using System.Collections.Generic;
using System.IO;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UpdateAgent.Core.Maestro;
using UpdateAgent.Core.Orchestration;
using UpdateAgent.Core.Windows;
using UpdateAgent.Core.Windows.AutoLogon;
using UpdateAgent.Core.Windows.Update;
using UpdateAgent.Service.Configuration;
using UpdateAgent.Shared;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Service.Comms;

/// <summary>작업 러너를 시작하는 대리자. 로컬 트리거와 원격 명령이 같은 경로를 사용한다.</summary>
public delegate Task<StartJobResult> StartJobDelegate(
    UpdatePolicy policy,
    bool maestroConfirmed,
    string confirmedBy,
    CancellationToken cancellationToken);

/// <summary>작업 중단 대리자. force=true는 긴급 중단을 뜻한다.</summary>
public delegate Task<JobSummary?> CancelJobDelegate(
    bool force,
    CancellationToken cancellationToken);

/// <summary>작업 일시중지 대리자.</summary>
public delegate Task<JobSummary?> PauseJobDelegate(
    PauseReason reason,
    CancellationToken cancellationToken);

/// <summary>작업 재개 대리자.</summary>
public delegate Task<JobSummary?> ResumeJobDelegate(
    CancellationToken cancellationToken);

/// <summary>
/// 학생용 상태 앱/오버레이의 로컬 시작·중단 요청을 검증한 뒤 서비스의 작업 러너를 실행한다.
/// 확인 주체는 서버에서 "student"로 고정해 교사 확인으로 위조되지 않게 한다.
/// </summary>
public sealed class LocalUpdateTrigger
{
    public const string ConfirmedBy = "student";

    private readonly StartJobDelegate _startJob;
    private readonly CancelJobDelegate? _cancelJob;
    private readonly PauseJobDelegate? _pauseJob;
    private readonly ResumeJobDelegate? _resumeJob;
    private readonly Func<string, string, CancellationToken, Task>? _hideOverlay;
    private readonly ServerPolicyProvider _policies;
    private readonly Func<OsInfo> _getOs;
    private readonly SelfUpdateConfirmationService? _selfUpdateConfirmation;
    private readonly AutoLogonService? _autoLogon;
    private readonly AgentServerConfigStore? _serverConfig;
    private readonly IOptionsMonitor<AgentOptions>? _optionsMonitor;
    private readonly ILogger<LocalUpdateTrigger> _logger;

    /// <summary>로그 제거 대상 폴더. 테스트에서 임시 폴더로 바꾼다.</summary>
    internal string LogDirectory { get; set; } = UpdateAgentConstants.LogDirectory;

    public LocalUpdateTrigger(
        StartJobDelegate startJob,
        ServerPolicyProvider policies,
        ILogger<LocalUpdateTrigger> logger,
        CancelJobDelegate? cancelJob = null,
        Func<string, string, CancellationToken, Task>? hideOverlay = null,
        Func<OsInfo>? osProvider = null,
        PauseJobDelegate? pauseJob = null,
        SelfUpdateConfirmationService? selfUpdateConfirmation = null,
        ResumeJobDelegate? resumeJob = null,
        AutoLogonService? autoLogon = null,
        AgentServerConfigStore? serverConfig = null,
        IOptionsMonitor<AgentOptions>? optionsMonitor = null)
    {
        _startJob = startJob;
        _policies = policies;
        _logger = logger;
        _cancelJob = cancelJob;
        _pauseJob = pauseJob;
        _hideOverlay = hideOverlay;
        _getOs = osProvider ?? WindowsOsInfoProvider.GetCurrent;
        _selfUpdateConfirmation = selfUpdateConfirmation;
        _resumeJob = resumeJob;
        _autoLogon = autoLogon;
        _serverConfig = serverConfig;
        _optionsMonitor = optionsMonitor;
    }

    public async Task<LocalControlResponse> HandleAsync(
        LocalControlRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.Equals(request.Action, LocalControlActions.CancelUpdate, StringComparison.OrdinalIgnoreCase))
        {
            return await HandleCancelAsync(force: true, cancellationToken).ConfigureAwait(false);
        }

        if (string.Equals(request.Action, LocalControlActions.RequestCancel, StringComparison.OrdinalIgnoreCase))
        {
            return await HandleCancelAsync(force: false, cancellationToken).ConfigureAwait(false);
        }

        if (string.Equals(request.Action, LocalControlActions.PauseUpdate, StringComparison.OrdinalIgnoreCase))
        {
            return await HandlePauseAsync(cancellationToken).ConfigureAwait(false);
        }

        if (string.Equals(request.Action, LocalControlActions.AnswerSelfUpdate, StringComparison.OrdinalIgnoreCase))
        {
            return HandleSelfUpdateAnswer(request);
        }

        if (string.Equals(request.Action, LocalControlActions.ResumeUpdate, StringComparison.OrdinalIgnoreCase))
        {
            return await HandleResumeAsync(cancellationToken).ConfigureAwait(false);
        }

        if (string.Equals(request.Action, LocalControlActions.PauseWindowsUpdate, StringComparison.OrdinalIgnoreCase))
        {
            return HandlePauseWindowsUpdate();
        }

        if (string.Equals(request.Action, LocalControlActions.ResumeWindowsUpdate, StringComparison.OrdinalIgnoreCase))
        {
            return HandleResumeWindowsUpdate();
        }

        if (string.Equals(request.Action, LocalControlActions.ConfigureAutoLogon, StringComparison.OrdinalIgnoreCase))
        {
            return HandleConfigureAutoLogon(request);
        }

        if (string.Equals(request.Action, LocalControlActions.ClearAutoLogon, StringComparison.OrdinalIgnoreCase))
        {
            return HandleClearAutoLogon();
        }

        if (string.Equals(request.Action, LocalControlActions.SetLabManagerUrl, StringComparison.OrdinalIgnoreCase))
        {
            return await HandleSetLabManagerUrlAsync(request, cancellationToken).ConfigureAwait(false);
        }

        if (string.Equals(request.Action, LocalControlActions.ClearLogs, StringComparison.OrdinalIgnoreCase))
        {
            return HandleClearLogs(request);
        }

        if (string.Equals(request.Action, LocalControlActions.SetAutoApproveAppUpdate, StringComparison.OrdinalIgnoreCase))
        {
            return await HandleSetAutoApproveAppUpdateAsync(request, cancellationToken).ConfigureAwait(false);
        }

        if (!string.Equals(request.Action, LocalControlActions.StartUpdate, StringComparison.OrdinalIgnoreCase))
        {
            return Fail("지원하지 않는 로컬 제어 요청입니다.");
        }

        UpdatePolicy policy;
        try
        {
            var cachedPolicy = await _policies.GetAsync(cancellationToken).ConfigureAwait(false);
            var os = _getOs();
            policy = request.Options is null
                ? cachedPolicy.SanitizeFor(os)
                : request.Options.ApplyTo(cachedPolicy, os);
        }
        catch (Exception ex)
        {
            var errorId = Guid.NewGuid().ToString("N")[..8];
            _logger.LogError(ex, "학생 업데이트 설정 적용 실패: {ErrorId}", errorId);
            return Fail("업데이트 설정을 적용하지 못했습니다.");
        }

        // UI 검증은 우회될 수 있으므로 서비스에서도 최종 정책 기준으로 빈 범위 요청을 거부한다.
        // 학생이 고른 항목이 모두 제외된 경우와 옵션 없이 요청했지만 교사 정책에 범위가 없는 경우를 모두 막는다.
        if (!policy.HasAnyUpdateCategory)
        {
            return Fail("업데이트 범위를 하나 이상 선택해야 합니다.");
        }

        if (request.Options is not null)
        {
            _logger.LogInformation(
                "학생 수동 옵션 적용: preset={PresetId}, overlay={OverlayEnabled}, reboot={RebootPolicy}",
                request.Options.PresetId ?? UpdatePolicyPresets.Custom,
                policy.OverlayEnabled,
                policy.RebootPolicy);
        }

        // 업데이트 설정에서 컴퓨터 복구 프로그램 사용 확인을 껐다면 이 PC는 복구 프로그램을
        // 사용하지 않는 것으로 보고 시작 전 Maestro 확인을 생략한다. 단, 복구 프로그램이
        // 실제로 감지되면 설정만으로 확인을 위조하지 않고 확인을 요구한다(fail-closed).
        var recoverySettingOff = request.Options is { CheckRecoveryProgram: false };
        var skipRecoveryCheck = recoverySettingOff && CanSkipRecoveryCheck(DetectMaestroSafely());
        if (!skipRecoveryCheck && policy.RequireMaestroManualConfirmation && !request.MaestroConfirmed)
        {
            return Fail(recoverySettingOff
                ? "컴퓨터 복구 프로그램이 감지되어 사용 확인을 생략할 수 없습니다. Maestro 복원 보호 해제를 확인해야 합니다."
                : "Maestro를 수동 복구 모드로 전환하고 확인해야 작업을 시작할 수 있습니다.");
        }

        var confirmed = skipRecoveryCheck || request.MaestroConfirmed || !policy.RequireMaestroManualConfirmation;
        if (skipRecoveryCheck)
        {
            _logger.LogInformation("컴퓨터 복구 프로그램 사용 확인이 꺼져 있어 시작 전 복구 확인을 생략합니다.");
        }
        _logger.LogInformation(
            "학생 요청으로 업데이트 작업 시작: confirmed={Confirmed}, by={ConfirmedBy}",
            confirmed,
            ConfirmedBy);

        try
        {
            var result = await _startJob(policy, confirmed, ConfirmedBy, cancellationToken).ConfigureAwait(false);
            return new LocalControlResponse
            {
                Success = result.Started,
                Message = result.Started ? "업데이트 작업을 시작했습니다." : result.Message,
                JobId = result.Job?.JobId,
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 파이프 핸들러 시간 초과는 응답을 보내지 않고 상위에서 시간 초과 메시지를 전달한다.
            throw;
        }
        catch (Exception ex)
        {
            var errorId = Guid.NewGuid().ToString("N")[..8];
            _logger.LogError(ex, "학생 요청 작업 시작 실패: {ErrorId}", errorId);
            return Fail("작업을 시작하지 못했습니다.");
        }
    }

    /// <summary>
    /// 로컬 취소 요청을 처리한다. force=true는 오버레이 긴급 중단이며, false는 CLI의 협력적 취소다.
    /// 확인 주체는 student다. 긴급 중단만 예약 재부팅까지 지우고 오버레이를 즉시 숨긴다.
    /// </summary>
    private async Task<LocalControlResponse> HandleCancelAsync(bool force, CancellationToken cancellationToken)
    {
        if (_cancelJob is null)
        {
            return Fail("이 에이전트에서는 로컬 중단을 사용할 수 없습니다.");
        }

        _logger.LogInformation("로컬 중단 요청 수신(force={Force}): by={ConfirmedBy}", force, ConfirmedBy);
        try
        {
            var summary = await _cancelJob(force, cancellationToken).ConfigureAwait(false);

            if (force && summary is not null && _hideOverlay is not null)
            {
                try
                {
                    await _hideOverlay(
                        "긴급 중단 요청으로 업데이트를 중지했습니다.",
                        summary.JobId ?? string.Empty,
                        cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "긴급 중단 후 오버레이 숨김 전송 실패");
                }
            }

            return new LocalControlResponse
            {
                Success = summary is not null,
                Message = summary is null
                    ? "중단할 작업이 없습니다."
                    : force ? "업데이트를 긴급 중단했습니다." : "작업을 취소했습니다.",
                JobId = summary?.JobId,
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var errorId = Guid.NewGuid().ToString("N")[..8];
            _logger.LogError(ex, "로컬 중단 처리 실패(force={Force}): {ErrorId}", force, errorId);
            return Fail("작업을 중단하지 못했습니다.");
        }
    }

    /// <summary>CLI의 수동 일시중지 요청을 서비스 러너로 전달한다.</summary>
    private async Task<LocalControlResponse> HandlePauseAsync(CancellationToken cancellationToken)
    {
        if (_pauseJob is null)
        {
            return Fail("이 에이전트에서는 로컬 일시중지를 사용할 수 없습니다.");
        }

        try
        {
            var summary = await _pauseJob(PauseReason.Manual, cancellationToken).ConfigureAwait(false);
            return new LocalControlResponse
            {
                Success = summary is not null,
                Message = summary is null ? "일시중지할 작업이 없습니다." : "일시중지를 요청했습니다.",
                JobId = summary?.JobId,
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var errorId = Guid.NewGuid().ToString("N")[..8];
            _logger.LogError(ex, "로컬 일시중지 처리 실패: {ErrorId}", errorId);
            return Fail("작업을 일시중지하지 못했습니다.");
        }
    }

    /// <summary>로컬 재개 요청을 서비스 러너로 전달한다.</summary>
    private async Task<LocalControlResponse> HandleResumeAsync(CancellationToken cancellationToken)
    {
        if (_resumeJob is null)
        {
            return Fail("이 에이전트에서는 로컬 재개를 사용할 수 없습니다.");
        }

        try
        {
            var summary = await _resumeJob(cancellationToken).ConfigureAwait(false);
            return new LocalControlResponse
            {
                Success = summary is not null,
                Message = summary is null ? "재개할 작업이 없습니다." : "작업을 재개했습니다.",
                JobId = summary?.JobId,
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var errorId = Guid.NewGuid().ToString("N")[..8];
            _logger.LogError(ex, "학생 요청 작업 재개 실패: {ErrorId}", errorId);
            return Fail("작업을 재개하지 못했습니다.");
        }
    }

    /// <summary>Windows 자체 업데이트를 이 PC의 숨은 최대 일수까지 일시중지한다.</summary>
    private LocalControlResponse HandlePauseWindowsUpdate()
    {
        try
        {
            var os = _getOs();
            if (!WindowsUpdatePause.TryPause(
                    os, 0, out var appliedDays, out var pausedUntil, out var error))
            {
                _logger.LogWarning("Windows 업데이트 일시중지 실패: {Error}", error);
                return Fail($"Windows 업데이트를 일시중지하지 못했습니다: {error}");
            }

            return new LocalControlResponse
            {
                Success = true,
                Message =
                    $"Windows 업데이트를 {appliedDays}일 일시중지했습니다. " +
                    $"재개 예정: {pausedUntil?.ToLocalTime():yyyy-MM-dd HH:mm}",
                WindowsUpdatePausedUntil = pausedUntil,
                WindowsUpdateMaxPauseDays = appliedDays,
            };
        }
        catch (Exception ex)
        {
            var errorId = Guid.NewGuid().ToString("N")[..8];
            _logger.LogError(ex, "Windows 업데이트 일시중지 실패: {ErrorId}", errorId);
            return Fail("Windows 업데이트를 일시중지하지 못했습니다.");
        }
    }

    /// <summary>Windows 자체 업데이트 일시중지를 해제한다.</summary>
    private LocalControlResponse HandleResumeWindowsUpdate()
    {
        try
        {
            if (!WindowsUpdatePause.TryResume(out var error))
            {
                _logger.LogWarning("Windows 업데이트 일시중지 해제 실패: {Error}", error);
                return Fail($"Windows 업데이트 일시중지를 해제하지 못했습니다: {error}");
            }

            return new LocalControlResponse
            {
                Success = true,
                Message = "Windows 업데이트 일시중지를 해제했습니다.",
                WindowsUpdateMaxPauseDays = WindowsUpdatePause.GetMaxPauseDays(_getOs()),
            };
        }
        catch (Exception ex)
        {
            var errorId = Guid.NewGuid().ToString("N")[..8];
            _logger.LogError(ex, "Windows 업데이트 일시중지 해제 실패: {ErrorId}", errorId);
            return Fail("Windows 업데이트 일시중지를 해제하지 못했습니다.");
        }
    }

    /// <summary>상태 앱에서 입력한 Windows 계정/암호로 자동 로그온을 설정한다.</summary>
    private LocalControlResponse HandleConfigureAutoLogon(LocalControlRequest request)
    {
        if (_autoLogon is null)
            return Fail("이 에이전트에서는 자동 로그온 설정을 사용할 수 없습니다. 에이전트 업데이트가 필요합니다.");

        var credential = request.AutoLogon;
        if (credential is null)
            return Fail("자동 로그온에 사용할 계정 정보가 없습니다.");

        try
        {
            var result = _autoLogon.Configure(credential.UserName, credential.Domain, credential.Password);
            return new LocalControlResponse
            {
                Success = result.Success,
                Message = result.Message,
                AutoLogon = result.Status,
            };
        }
        catch (Exception ex)
        {
            // 암호가 예외 메시지/로그에 남지 않도록 상세 내용은 기록하지 않는다.
            var errorId = Guid.NewGuid().ToString("N")[..8];
            _logger.LogError(ex, "자동 로그온 설정 실패: {ErrorId}", errorId);
            return Fail("자동 로그온을 설정하지 못했습니다.");
        }
    }

    /// <summary>트레이 설정 창에서 입력한 LabManager 서버 주소를 agent.json에 저장한다.</summary>
    private async Task<LocalControlResponse> HandleSetLabManagerUrlAsync(
        LocalControlRequest request,
        CancellationToken cancellationToken)
    {
        if (_serverConfig is null)
        {
            return Fail("이 에이전트에서는 서버 주소 설정을 사용할 수 없습니다. 에이전트 업데이트가 필요합니다.");
        }

        if (!_serverConfig.TrySetLabManagerUrl(request.LabManagerUrl, out var error, out var appliedUrl))
        {
            return Fail(error);
        }

        _logger.LogInformation(
            "LabManager 서버 주소 설정 변경: {AppliedUrl}",
            appliedUrl.Length == 0 ? "(없음, 로컬 전용)" : appliedUrl);

        // agent.json은 reloadOnChange로 다시 읽히지만 파일 감지에는 잠시 걸릴 수 있다.
        // 응답을 돌려주기 전에 새 설정이 options에 반영될 때까지 짧게 기다려,
        // 뒤이은 즉시 체크인이 새 주소로 동작하게 한다. 반영되지 않으면 성공으로 속이지 않는다.
        var appliedLive = await WaitForServerConfigReloadAsync(appliedUrl, cancellationToken).ConfigureAwait(false);
        if (!appliedLive)
        {
            _logger.LogWarning("LabManager 서버 주소가 파일에는 저장됐지만 실시간 설정에 적용되지 않았습니다.");
            return Fail(
                "서버 주소는 파일에 저장했지만 즉시 적용되지 않았습니다. " +
                "환경 변수(Agent__LabManagerUrl 등)가 agent.json 설정을 덮고 있거나 새 설정이 유효하지 않을 수 있습니다. " +
                "서비스를 다시 시작하거나 환경 변수를 확인하세요.");
        }

        return new LocalControlResponse
        {
            Success = true,
            Message = appliedUrl.Length == 0
                ? "서버 연결을 해제했습니다. 에이전트는 로컬 전용 모드로 동작합니다."
                : $"LabManager 서버 주소를 저장했습니다 ({appliedUrl}).",
        };
    }

    /// <summary>트레이에서 앱 자동 업데이트 승인 옵션을 agent.json에 저장한다.</summary>
    private async Task<LocalControlResponse> HandleSetAutoApproveAppUpdateAsync(
        LocalControlRequest request,
        CancellationToken cancellationToken)
    {
        if (_serverConfig is null)
        {
            return Fail("이 에이전트에서는 앱 자동 업데이트 승인 설정을 사용할 수 없습니다. 에이전트 업데이트가 필요합니다.");
        }

        if (request.AutoApproveAppUpdate is not { } approved)
        {
            return Fail("앱 자동 업데이트 승인 값이 없습니다.");
        }

        if (!_serverConfig.TrySetAutoApproveAppUpdate(approved, out var error))
        {
            return Fail(error);
        }

        _logger.LogInformation("앱 자동 업데이트 승인 설정 변경: {Approved}", approved);

        // agent.json은 reloadOnChange로 다시 읽히지만 반영에 잠시 걸린다.
        // 응답 전에 실제 옵션 값이 바뀌었는지 확인해 성공을 속이지 않는다.
        var applied = await WaitForAutoApproveReloadAsync(approved, cancellationToken).ConfigureAwait(false);
        if (!applied)
        {
            _logger.LogWarning("앱 자동 업데이트 승인이 파일에는 저장됐지만 실시간 설정에 적용되지 않았습니다.");
            return Fail(
                "설정은 파일에 저장했지만 즉시 적용되지 않았습니다. " +
                "환경 변수(Agent__AutoApproveAppUpdate 등)를 확인하거나 서비스를 다시 시작하세요.");
        }

        return new LocalControlResponse
        {
            Success = true,
            Message = approved
                ? "앱 자동 업데이트를 승인으로 설정했습니다."
                : "앱 자동 업데이트 승인을 해제했습니다. 업데이트 전에 확인합니다.",
            AutoApproveAppUpdate = approved,
        };
    }

    private async Task<bool> WaitForAutoApproveReloadAsync(bool expected, CancellationToken cancellationToken)
    {
        if (_optionsMonitor is null) return true;
        for (var i = 0; i < 30; i++)
        {
            AgentOptions current;
            try
            {
                current = _optionsMonitor.CurrentValue;
            }
            catch (OptionsValidationException)
            {
                return false;
            }

            if (current.AutoApproveAppUpdate == expected) return true;

            try
            {
                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>에이전트 설치 로그와 서비스 로그를 제거한다.</summary>
    private LocalControlResponse HandleClearLogs(LocalControlRequest request)
    {
        var target = string.IsNullOrWhiteSpace(request.LogTarget)
            ? "all"
            : request.LogTarget.Trim().ToLowerInvariant();

        // 알 수 없는 대상을 "지울 것이 없음"으로 성공 처리하면 실제로 아무것도 지우지
        // 않았는데 사용자는 정리됐다고 오해한다.
        if (target is not ("all" or "agent" or "installer" or "service"))
        {
            return Fail($"지원하지 않는 로그 대상입니다: {target} (all, agent, installer, service)");
        }

        var removed = 0;
        var messages = new List<string>();

        // 에이전트 설치 로그 제거 (agent-update-*.log)
        if (target is "all" or "agent" or "installer")
        {
            try
            {
                var installerRemoved = AgentUpdateInstaller.PruneUpdateLogs(LogDirectory, keepNewest: 0);
                removed += installerRemoved;
                messages.Add($"설치 로그 {installerRemoved}건");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "에이전트 설치 로그 제거 실패");
                messages.Add("설치 로그 제거 실패");
            }
        }

        // 서비스 로그 제거 (service-*.log)
        if (target is "all" or "agent" or "service")
        {
            try
            {
                var serviceRemoved = PruneServiceLogs(LogDirectory);
                removed += serviceRemoved;
                messages.Add($"서비스 로그 {serviceRemoved}건");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "에이전트 서비스 로그 제거 실패");
                messages.Add("서비스 로그 제거 실패");
            }
        }

        return new LocalControlResponse
        {
            Success = true,
            Message = removed == 0
                ? "제거할 로그가 없습니다."
                : $"로그 제거 완료: {string.Join(", ", messages)}",
        };
    }

    /// <summary>service-*.log 파일을 모두 제거한다. 설치 로그(agent-update-*.log)는 건드리지 않는다.</summary>
    private static int PruneServiceLogs(string logDirectory)
    {
        if (!Directory.Exists(logDirectory)) return 0;
        var deleted = 0;
        foreach (var path in Directory.EnumerateFiles(logDirectory, "service-*.log"))
        {
            try
            {
                File.Delete(path);
                deleted++;
            }
            catch
            {
                // 사용 중인 로그는 다음에 제거한다.
            }
        }
        return deleted;
    }

    /// <summary>설정에서 복구 프로그램 확인을 껐고 실제 감지에서도 복구 프로그램이 없을 때만 생략할 수 있다.</summary>
    internal static bool CanSkipRecoveryCheck(MaestroDetectionResult maestro) =>
        !maestro.Installed && !maestro.DetectionFailed;

    private static MaestroDetectionResult DetectMaestroSafely()
    {
        try
        {
            return new MaestroDetector().Detect();
        }
        catch
        {
            // 감지 실패는 "없음"이 아니라 확인 불가로 취급한다(fail-closed).
            return MaestroDetectionResult.Failed;
        }
    }

    private async Task<bool> WaitForServerConfigReloadAsync(string appliedUrl, CancellationToken cancellationToken)
    {
        if (_optionsMonitor is null) return true;

        var clearing = appliedUrl.Length == 0;
        for (var i = 0; i < 30; i++)
        {
            AgentOptions current;
            try
            {
                current = _optionsMonitor.CurrentValue;
            }
            catch (OptionsValidationException)
            {
                // 새 설정이 유효성 검사를 통과하지 못해 모니터가 거부한 경우다.
                return false;
            }

            var matches = clearing
                ? string.IsNullOrWhiteSpace(current.LabManagerUrl) && !current.CheckInEnabled
                : !string.IsNullOrWhiteSpace(current.LabManagerUrl) &&
                  current.CheckInEnabled &&
                  string.Equals(current.LabManagerUrl?.TrimEnd('/'), appliedUrl, StringComparison.OrdinalIgnoreCase);
            if (matches) return true;

            try
            {
                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>상태 앱에서 Windows 자동 로그온을 해제한다.</summary>
    private LocalControlResponse HandleClearAutoLogon()
    {
        if (_autoLogon is null)
            return Fail("이 에이전트에서는 자동 로그온 해제를 사용할 수 없습니다. 에이전트 업데이트가 필요합니다.");

        try
        {
            var result = _autoLogon.Clear();
            return new LocalControlResponse
            {
                Success = result.Success,
                Message = result.Message,
                AutoLogon = result.Status,
            };
        }
        catch (Exception ex)
        {
            var errorId = Guid.NewGuid().ToString("N")[..8];
            _logger.LogError(ex, "자동 로그온 해제 실패: {ErrorId}", errorId);
            return Fail("자동 로그온을 해제하지 못했습니다.");
        }
    }

    /// <summary>트레이에서 전달한 셀프 업데이트 확인 답변을 대기 중인 요청에 반영한다.</summary>
    private LocalControlResponse HandleSelfUpdateAnswer(LocalControlRequest request)
    {
        if (_selfUpdateConfirmation is null)
            return Fail("셀프 업데이트 확인을 사용할 수 없습니다.");

        var accepted = _selfUpdateConfirmation.TryAnswer(
            request.SelfUpdateRequestId, request.SelfUpdateApproved);
        return accepted
            ? new LocalControlResponse
            {
                Success = true,
                Message = request.SelfUpdateApproved
                    ? "에이전트 업데이트를 승인했습니다."
                    : "에이전트 업데이트를 연기했습니다.",
            }
            : Fail("이미 만료되었거나 처리된 업데이트 확인 요청입니다.");
    }

    private static LocalControlResponse Fail(string message) =>
        new() { Success = false, Message = message };
}
