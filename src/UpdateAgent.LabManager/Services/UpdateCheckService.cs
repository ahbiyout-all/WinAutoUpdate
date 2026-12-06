using System.Collections.Concurrent;
using UpdateAgent.Shared;
using UpdateAgent.Shared.Updates;

namespace UpdateAgent.LabManager.Services;

/// <summary>
/// GitHub Releases 최신 버전 확인 결과를 캐시한다.
/// 대시보드가 5초마다 폴링하므로 GitHub API 호출은 일정 시간만 허용한다.
/// 제품별로 진행 중인 확인을 공유(single-flight)하고, 공유 요청은
/// 먼저 연결한 호출자의 취소와 무관하게 자체 제한시간으로 끝낸다.
/// </summary>
public sealed class UpdateCheckService
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FailedCacheDuration = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(30);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<UpdateCheckService> _logger;
    private readonly ConcurrentDictionary<UpdateProduct, AppUpdateInfo> _cached = new();
    private readonly Dictionary<UpdateProduct, Task<AppUpdateInfo>> _inflight = [];
    private readonly object _inflightGate = new();

    public UpdateCheckService(
        IHttpClientFactory httpClientFactory,
        ILogger<UpdateCheckService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <summary>LabManager 자체 버전 확인(기존 호출부 호환).</summary>
    public Task<AppUpdateInfo> GetAsync(bool force, CancellationToken cancellationToken) =>
        GetAsync(UpdateProduct.LabManager, force, cancellationToken);

    public async Task<AppUpdateInfo> GetAsync(
        UpdateProduct product,
        bool force,
        CancellationToken cancellationToken)
    {
        if (!force && TryGetCached(product, out var cached))
        {
            return cached;
        }

        Task<AppUpdateInfo> fetch;
        lock (_inflightGate)
        {
            if (!_inflight.TryGetValue(product, out fetch!))
            {
                fetch = FetchAndCacheAsync(product);
                _inflight[product] = fetch;
                var captured = fetch;
                _ = captured.ContinueWith(
                    _ =>
                    {
                        lock (_inflightGate)
                        {
                            if (_inflight.TryGetValue(product, out var current) &&
                                ReferenceEquals(current, captured))
                            {
                                _inflight.Remove(product);
                            }
                        }
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }

        // 호출자 취소는 이 호출만 중단하고 공유 요청 자체는 계속 진행한다.
        return await fetch.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<AppUpdateInfo> FetchAndCacheAsync(UpdateProduct product)
    {
        AppUpdateInfo result;
        using var timeout = new CancellationTokenSource(FetchTimeout);
        try
        {
            // 대시보드가 링크를 열므로 GitHub 이외의 호스트/스킴은 저장소 상수로 되돌린다.
            var checker = new GitHubReleaseChecker(
                _httpClientFactory.CreateClient("github"), strictUrlValidation: true);
            result = await checker.CheckAsync(product, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            result = AppUpdateInfo.Failed(CurrentVersionOf(product), "업데이트 확인 시간이 초과되었습니다.");
        }
        catch (Exception ex)
        {
            result = AppUpdateInfo.Failed(CurrentVersionOf(product), ex.Message);
        }

        // 실패도 짧게(1분) 캐시한다. 캐시하지 않으면 대시보드 폴링(5초)마다 GitHub를
        // 호출해 속도 제한을 빠르게 소진한다. 강제 확인은 캐시를 건너뛰므로 복구는 즉시 가능하다.
        _cached[product] = result;

        if (result.CheckSucceeded)
        {
            _logger.LogInformation(
                "업데이트 확인({Product}): 현재 {CurrentVersion}, 최신 {LatestVersion}, 새 버전 {Available}",
                product,
                result.CurrentVersion,
                result.LatestVersion,
                result.UpdateAvailable);
        }
        else
        {
            _logger.LogWarning("업데이트 확인 실패({Product}): {Error}", product, result.Error);
        }

        return result;
    }

    private static string CurrentVersionOf(UpdateProduct product) =>
        product == UpdateProduct.LabManager
            ? UpdateAgentConstants.LabManagerVersion
            : UpdateAgentConstants.AgentVersion;

    private bool TryGetCached(UpdateProduct product, out AppUpdateInfo result)
    {
        if (_cached.TryGetValue(product, out var cached))
        {
            var duration = cached.CheckSucceeded ? CacheDuration : FailedCacheDuration;
            if (UtcTimestamps.Now - cached.CheckedAt < duration)
            {
                result = cached;
                return true;
            }
        }

        result = null!;
        return false;
    }
}
