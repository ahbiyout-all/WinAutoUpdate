using Microsoft.Extensions.Hosting;
using UpdateAgent.Core.Orchestration;
using UpdateAgent.Core.Reboot;
using UpdateAgent.Core.Sessions;
using UpdateAgent.Shared.Models;
using WinAutoUpdate.PowerController.Core.Models;
using WinAutoUpdate.PowerController.Core.Scheduling;

namespace UpdateAgent.Service.Scheduling;

/// <summary>
/// 예약 시각에 전원 동작을 실행한다. 기존 IRebootManager를 사용하므로
/// 지연 최소값·취소·사유 기록 규칙이 업데이트 재부팅과 동일하다.
/// 업데이트 진행 중이거나 재부팅 대기 중이면 실행하지 않는다.
/// </summary>
public sealed class PowerScheduleWorker : BackgroundService
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MinimumDelay = TimeSpan.FromSeconds(10);

    private readonly PowerScheduleStore _store;
    private readonly UpdateJobRunner _runner;
    private readonly IRebootManager _reboot;
    private readonly IUserSessionProbe _sessions;
    private readonly ILogger<PowerScheduleWorker> _logger;
    private readonly Dictionary<string, string> _fired = new(StringComparer.OrdinalIgnoreCase);

    public PowerScheduleWorker(
        PowerScheduleStore store,
        UpdateJobRunner runner,
        IRebootManager reboot,
        IUserSessionProbe sessions,
        ILogger<PowerScheduleWorker> logger)
    {
        _store = store;
        _runner = runner;
        _reboot = reboot;
        _sessions = sessions;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TickInterval);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await EvaluateAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "예약 전원 평가 중 오류가 발생했습니다.");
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

    private async Task EvaluateAsync(CancellationToken cancellationToken)
    {
        var rules = _store.Rules;
        if (rules.Count == 0) return;

        var now = DateTime.Now; // 교실 예약은 로컬 벽시계 기준이다. 저장 시각은 UtcClock을 사용한다.
        var stamp = now.ToString("yyyy-MM-dd HH:mm");

        // 확인할 수 없으면 실행하지 않는다(fail-closed).
        var rebootPending = _reboot.ProbeRebootPending().Pending ?? true;
        bool userLoggedOn;
        try { userLoggedOn = _sessions.HasInteractiveUser(); }
        catch { userLoggedOn = true; }
        var updateRunning = _runner.IsRunning;

        foreach (var rule in rules)
        {
            if (!ShouldExecute(rule, now, updateRunning, rebootPending, userLoggedOn)) continue;
            if (_fired.TryGetValue(rule.Id, out var previous) && previous == stamp) continue;
            _fired[rule.Id] = stamp;

            var delay = Math.Max((int)MinimumDelay.TotalSeconds, rule.GracePeriodSec);
            var reason = $"WinAutoUpdate 예약 전원: {rule.Label}";
            try
            {
                if (rule.Mode.Equals("reboot", StringComparison.OrdinalIgnoreCase))
                    await _reboot.ScheduleRebootAsync(delay, reason, cancellationToken);
                else
                    await _reboot.ScheduleShutdownAsync(delay, reason, cancellationToken);

                _store.MarkExecuted(rule.Id, rule.Type.Equals("once", StringComparison.OrdinalIgnoreCase));
                _logger.LogInformation(
                    "예약 전원 실행: {Label} ({Mode}, {Delay}초 후)", rule.Label, rule.Mode, delay);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "예약 전원 실행 실패: {Label}", rule.Label);
            }
        }
    }

    /// <summary>테스트 가능한 실행 게이트. 세션 0에서 유휴 시간을 신뢰할 수 없으므로
    /// idle_only는 "대화형 사용자가 로그온하지 않음"으로 해석한다.</summary>
    internal static bool ShouldExecute(
        PowerScheduleRule rule,
        DateTime now,
        bool updateRunning,
        bool rebootPending,
        bool userLoggedOn)
    {
        if (!rule.IsActive) return false;
        if (updateRunning || rebootPending) return false;
        if (rule.IdleOnly && userLoggedOn) return false;
        if (!PowerScheduleRules.IsAllowedMode(rule.Mode)) return false;

        var core = ToCore(rule);
        return ScheduleEngine.Matches(core, now, TimeSpan.Zero);
    }

    internal static ScheduleRule ToCore(PowerScheduleRule rule) => new()
    {
        Id = rule.Id,
        Label = rule.Label,
        Type = rule.Type,
        Mode = rule.Mode,
        Time = rule.Time,
        Days = [.. rule.Days],
        IntervalMin = rule.IntervalMin,
        IntervalMinutes = rule.IntervalMinutes,
        ForceClose = rule.ForceClose,
        WarningBeep = rule.WarningBeep,
        GracePeriodSec = rule.GracePeriodSec,
        WarningMessage = rule.WarningMessage,
        AllowDelay = rule.AllowDelay,
        IdleOnly = rule.IdleOnly,
        IdleMinutes = rule.IdleMinutes,
        CleanTemp = rule.CleanTemp,
        PreCommand = "",
        IsActive = rule.IsActive,
        CreatedAt = rule.CreatedAt,
        LastExecuted = rule.LastExecuted,
    };
}
