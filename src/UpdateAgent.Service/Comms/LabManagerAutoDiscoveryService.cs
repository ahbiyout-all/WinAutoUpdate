using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UpdateAgent.Core.Comms;
using UpdateAgent.Service.Configuration;

namespace UpdateAgent.Service.Comms;

/// <summary>
/// 에이전트 서비스 시작 시 LabManager 서버 주소가 구성되어 있지 않으면
/// 같은 교실 네트워크에서 자동으로 탐색해 agent.json에 저장한다.
/// 트레이의 "서버 주소 설정..." 창 없이도 학생 PC가 서버를 찾을 수 있다.
/// </summary>
public sealed class LabManagerAutoDiscoveryService
{
    private readonly AgentServerConfigStore _serverConfig;
    private readonly IOptionsMonitor<AgentOptions> _optionsMonitor;
    private readonly ILogger<LabManagerAutoDiscoveryService> _logger;
    private readonly Func<int?, CancellationToken, Task<LabManagerDiscoveryResult>> _discover;

    public LabManagerAutoDiscoveryService(
        AgentServerConfigStore serverConfig,
        IOptionsMonitor<AgentOptions> optionsMonitor,
        ILogger<LabManagerAutoDiscoveryService> logger,
        Func<int?, CancellationToken, Task<LabManagerDiscoveryResult>>? discover = null)
    {
        _serverConfig = serverConfig;
        _optionsMonitor = optionsMonitor;
        _logger = logger;
        // 테스트에서는 실제 네트워크 스캔 대신 고정 결과를 주입한다.
        _discover = discover ?? ((port, ct) => LabManagerDiscovery.DiscoverAsync(port, ct));
    }

    /// <summary>
    /// 서버 주소가 구성되어 있지 않으면 자동 탐색을 수행한다.
    /// 발견된 첫 번째 서버를 agent.json에 저장하고 true를 반환한다.
    /// 이미 주소가 구성되어 있거나 서버를 찾지 못하면 false를 반환한다.
    /// </summary>
    public async Task<bool> TryAutoDiscoverAsync(CancellationToken cancellationToken = default)
    {
        var current = _optionsMonitor.CurrentValue;
        if (!string.IsNullOrWhiteSpace(current.LabManagerUrl))
        {
            _logger.LogDebug("LabManager 서버 주소가 이미 구성되어 있어 자동 탐색을 건너뜀: {Url}", current.LabManagerUrl);
            return false;
        }

        if (!current.CheckInEnabled)
        {
            _logger.LogDebug("원격 체크인이 비활성화되어 자동 탐색을 건너뜀.");
            return false;
        }

        _logger.LogInformation("LabManager 서버 주소가 없어 같은 교실 네트워크에서 자동 탐색을 시작합니다.");

        try
        {
            var result = await _discover(null, cancellationToken).ConfigureAwait(false);

            if (result.Candidates.Count == 0)
            {
                _logger.LogInformation(
                    "자동 탐색 완료: 서버를 찾지 못함 (스캔 {Count}개 주소, 건너뜀 {SkipCount}개 네트워크)",
                    result.ScannedAddressCount, result.SkippedNetworks.Count);
                return false;
            }

            var candidate = result.Candidates[0];
            var error = "";
            var appliedUrl = "";
            if (!_serverConfig.TrySetLabManagerUrl(candidate.BaseUrl, out error, out appliedUrl))
            {
                _logger.LogWarning(error, "자동 탐색으로 찾은 서버 주소 저장에 실패함: {Url}", candidate.BaseUrl);
                return false;
            }

            _logger.LogInformation(
                "자동 탐색 완료: LabManager 서버를 찾음 → {Url} (버전 {Version}, 스캔 {Count}개 주소)",
                appliedUrl, candidate.Version, result.ScannedAddressCount);

            // 옵션 모니터가 반영될 때까지 짧게 기다려, 뒤이은 체크인이 새 주소로 동작하게 한다.
            var appliedLive = await WaitForServerConfigReloadAsync(appliedUrl, cancellationToken).ConfigureAwait(false);
            if (!appliedLive)
            {
                _logger.LogWarning(
                    "자동 탐색으로 서버 주소를 파일에 저장했지만 실시간 설정에 적용되지 않았습니다. 서비스를 다시 시작하세요.");
            }

            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "LabManager 자동 탐색 중 오류가 발생했습니다.");
            return false;
        }
    }

    private async Task<bool> WaitForServerConfigReloadAsync(string appliedUrl, CancellationToken cancellationToken)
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

            if (!string.IsNullOrWhiteSpace(current.LabManagerUrl) &&
                current.CheckInEnabled &&
                string.Equals(current.LabManagerUrl?.TrimEnd('/'), appliedUrl, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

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
}
