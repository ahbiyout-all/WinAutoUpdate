using UpdateAgent.Shared.Updates;

namespace UpdateAgent.LabManager.Services;

/// <summary>
/// GitHub Releases 최신 버전 확인 결과를 캐시한다.
/// 대시보드가 5초마다 폴링하므로 GitHub API 호출은 일정 시간만 허용한다.
/// </summary>
public sealed class UpdateCheckService
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FailedCacheDuration = TimeSpan.FromMinutes(1);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<UpdateCheckService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<UpdateProduct, AppUpdateInfo> _cached = [];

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
        // force 요청도 게이트를 통과해야 동시에 여러 번 GitHub를 호출하지 않는다.
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!force && TryGetCached(product, out var cached))
            {
                return cached;
            }

            // 대시보드가 링크를 열므로 GitHub 이외의 호스트/스킴은 저장소 상수로 되돌린다.
            var checker = new GitHubReleaseChecker(
                _httpClientFactory.CreateClient("github"), strictUrlValidation: true);
            var result = await checker.CheckAsync(product, cancellationToken).ConfigureAwait(false);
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
        finally
        {
            _gate.Release();
        }
    }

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
