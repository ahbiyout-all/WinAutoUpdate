using UpdateAgent.LabManager.Live;
using UpdateAgent.LabManager.Storage;

namespace UpdateAgent.LabManager.Services;

/// <summary>
/// 유지보수 창이 설정된 작업이 창 밖에서 계속 진행되지 않도록 주기적으로 확인해
/// PauseJob 명령을 발급한다. 중복 발급 방지는 저장소가 트랜잭션으로 보장한다.
/// </summary>
public sealed class MaintenanceWindowPauseService : BackgroundService
{
    private readonly LabStore _store;
    private readonly LiveEventBus _liveEvents;
    private readonly ILogger<MaintenanceWindowPauseService> _logger;

    public MaintenanceWindowPauseService(
        LabStore store,
        LiveEventBus liveEvents,
        ILogger<MaintenanceWindowPauseService> logger)
    {
        _store = store;
        _liveEvents = liveEvents;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var now = DateTimeOffset.Now;
                var paused = await RunOnceAsync(now, now.ToUniversalTime(), stoppingToken);
                if (paused.Count > 0)
                {
                    _liveEvents.Signal();
                    _logger.LogInformation(
                        "유지보수 시간 종료로 {Count}건 작업에 자동 일시정지 명령을 발급했습니다.",
                        paused.Count);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // 한 번의 DB 오류로 서비스가 죽지 않게 하고, 다음 틱에서 다시 시도한다.
                _logger.LogWarning(ex, "유지보수 창 자동 일시정지 확인 실패");
            }

            try
            {
                await timer.WaitForNextTickAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>테스트에서 시각을 고정해 한 번 실행할 수 있는 진입점.</summary>
    public Task<IReadOnlyList<string>> RunOnceAsync(
        DateTimeOffset localNow,
        DateTimeOffset utcNow,
        CancellationToken cancellationToken = default) =>
        _store.AutoPauseJobsOutsideMaintenanceWindowAsync(
            localNow, utcNow, cancellationToken: cancellationToken);
}
