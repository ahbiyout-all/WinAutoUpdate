using UpdateAgent.Shared.Updates;

namespace UpdateAgent.LabManager.Services;

/// <summary>
/// GitHub Releases 최신 버전 확인 결과를 캐시한다.
/// 대시보드가 5초마다 폴링하므로 GitHub API 호출은 일정 시간만 허용한다.
/// </summary>
public sealed class UpdateCheckService
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(10);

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
            // 실패 결과를 10분간 캐시하면 네트워크 복구 후에도 계속 실패가 표시된다.
            if (result.CheckSucceeded)
            {
                _cached[product] = result;
            }
            else
            {
                _cached.Remove(product);
            }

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
        if (_cached.TryGetValue(product, out var cached) &&
            cached.CheckSucceeded &&
            UtcTimestamps.Now - cached.CheckedAt < CacheDuration)
        {
            result = cached;
            return true;
        }

        result = null!;
        return false;
    }
}
