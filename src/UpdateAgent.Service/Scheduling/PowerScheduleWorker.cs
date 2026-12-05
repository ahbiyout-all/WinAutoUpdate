using System.Globalization;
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
    private readonly HashSet<string> _fired = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PendingPowerAction> _pending = [];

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

    private sealed record PendingPowerAction(string RuleId, string Slot, string Fingerprint, DateTime DueAt);
    private sealed record GateState(bool UpdateRunning, bool RebootPending, bool UserLoggedOn);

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
        var now = DateTime.Now; // 교실 예약은 로컬 벽시계 기준이다. 저장 시각은 UtcClock을 사용한다.
        var gates = ReadGates();
        var rules = _store.Rules;
        PruneFiredSlots(rules, now);

        // 유예 시간 동안에도 안전 게이트를 다시 확인한다. 예약 직후 업데이트가 시작되면 실행하지 않는다.
        var due = _pending.Where(action => action.DueAt <= now).ToList();
        foreach (var action in due)
        {
            _pending.Remove(action);
            // 틱 시작 시점 스냅샷 대신 만료 시점 상태를 다시 읽는다.
            // grace 중 Clear/교체가 들어와도 삭제된 규칙으로 종료하지 않는다.
            var currentRules = _store.Rules;
            var rule = currentRules.FirstOrDefault(item =>
                item.Id.Equals(action.RuleId, StringComparison.OrdinalIgnoreCase));
            if (rule is null || !rule.IsActive)
            {
                _fired.Remove(FireKey(action.RuleId, action.Slot));
                continue;
            }
            // 유예 중 규칙이 바뀌면 예약 시점의 조건으로 실행하지 않는다.
            if (!PowerScheduleRules.Fingerprint(rule).Equals(action.Fingerprint, StringComparison.Ordinal))
            {
                _fired.Remove(FireKey(action.RuleId, action.Slot));
                _logger.LogInformation("예약 전원 건너뜀(규칙 변경): {Label}", rule.Label);
                continue;
            }
            if (!GatesOpen(ReadGates(), rule.IdleOnly))
            {
                _fired.Remove(FireKey(action.RuleId, action.Slot));
                _logger.LogInformation(
                    "예약 전원 건너뜀(안전 게이트): {Label}", rule.Label);
                continue;
            }
            await ExecuteAsync(rule, action.Slot, cancellationToken);
        }

        foreach (var rule in rules)
        {
            if (!ShouldExecute(rule, now, gates.UpdateRunning, gates.RebootPending,
                    gates.UserLoggedOn, out var slot)) continue;

            var key = FireKey(rule.Id, slot);
            if (slot.Equals(rule.FiredSlot, StringComparison.OrdinalIgnoreCase) || _fired.Contains(key))
                continue;

            // 슬롯을 예약해 같은 분/구간의 중복 대기열 등록을 막는다.
            _fired.Add(key);
            // shutdown.exe는 최소 10초 지연을 강제한다. 그 이상의 grace만 대기열에서 기다려
            // 총 사전 경고 시간이 grace_period_sec이 되도록 한다(이전 구현은 grace+10초였다).
            var waitSeconds = GraceWaitSeconds(rule.GracePeriodSec);
            _pending.Add(new PendingPowerAction(
                rule.Id, slot, PowerScheduleRules.Fingerprint(rule), now.AddSeconds(waitSeconds)));
            _logger.LogInformation(
                "예약 전원 대기: {Label} ({Mode}, {Delay}초 후)", rule.Label, rule.Mode, waitSeconds);
        }
    }

    private GateState ReadGates()
    {
        // 확인할 수 없으면 실행하지 않는다(fail-closed).
        var rebootPending = _reboot.ProbeRebootPending().Pending ?? true;
        bool userLoggedOn;
        try { userLoggedOn = _sessions.HasInteractiveUser(); }
        catch { userLoggedOn = true; }
        return new GateState(_runner.IsRunning, rebootPending, userLoggedOn);
    }

    private static bool GatesOpen(GateState gates, bool idleOnly) =>
        !gates.UpdateRunning && !gates.RebootPending && !(idleOnly && gates.UserLoggedOn);

    private async Task ExecuteAsync(PowerScheduleRule rule, string slot, CancellationToken cancellationToken)
    {
        var key = FireKey(rule.Id, slot);
        var deactivate = rule.Type.Equals("once", StringComparison.OrdinalIgnoreCase);
        var reason = $"UpdateAgent 예약 전원: {rule.Label}";
        var delay = (int)MinimumDelay.TotalSeconds;
        var scheduled = false;
        try
        {
            // 실행 의도를 디스크에 먼저 확정한다. 저장이 실패하면 전원 동작을 예약하지 않는다.
            // 이 순서여야 재시작 후 같은 슬롯이 다시 발화하지 않는다.
            if (!_store.MarkExecuted(rule.Id, deactivate, slot))
            {
                _fired.Remove(key); // 저장 실패 시에만 재시도를 허용한다.
                _logger.LogWarning("예약 전원 실행 상태 저장 실패: {Label}", rule.Label);
                return;
            }

            if (rule.Mode.Equals("reboot", StringComparison.OrdinalIgnoreCase))
                await _reboot.ScheduleRebootAsync(delay, reason, cancellationToken);
            else
                await _reboot.ScheduleShutdownAsync(delay, reason, cancellationToken);
            scheduled = true;

            _logger.LogInformation(
                "예약 전원 실행: {Label} ({Mode}, {Delay}초 후)", rule.Label, rule.Mode, delay);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // shutdown.exe가 시작도 못 했거나 실패했다면 예약된 종료가 없다. 슬롯을 되돌려
            // 다음 틱에 재시도한다. 이미 예약에 성공한 경우와 구분하기 위해 슬롯 일치를 확인한다.
            if (_store.ReleaseSlot(rule.Id, slot, deactivate))
            {
                _fired.Remove(key);
                _logger.LogWarning(ex, "예약 전원 실행 실패(슬롯 해제): {Label}", rule.Label);
            }
            else
            {
                _logger.LogWarning(ex, "예약 전원 실행 실패(슬롯 유지): {Label}", rule.Label);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 예약 콜백이 끝나기 전에 취소되면 shutdown.exe가 실제로 예약됐는지 알 수 없다.
            // 아직 확정되지 않았으면 슬롯을 되돌려 재시작 후 재시도하게 하고, 이미 예약됐으면 유지한다.
            if (!scheduled && _store.ReleaseSlot(rule.Id, slot, deactivate))
            {
                _fired.Remove(key);
                _logger.LogWarning("예약 전원 실행 취소(슬롯 해제): {Label}", rule.Label);
            }
            else
            {
                _logger.LogWarning("예약 전원 실행 취소(슬롯 유지): {Label}", rule.Label);
            }
        }
    }

    private static string FireKey(string id, string slot) => id + "|" + slot;

    /// <summary>
    /// 삭제된 규칙의 발화 기록과 어제 이전의 날짜 슬롯을 정리한다. 규칙이 남아 있는
    /// interval 숫자 슬롯은 슬롯 번호가 단조 증가해 다시 맞지 않으므로 그대로 둔다.
    /// </summary>
    private void PruneFiredSlots(IReadOnlyList<PowerScheduleRule> rules, DateTime now)
    {
        var activeIds = rules.Select(rule => rule.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _fired.RemoveWhere(key =>
        {
            var separator = key.IndexOf('|');
            if (separator <= 0) return true;
            if (!activeIds.Contains(key[..separator])) return true;
            var slot = key[(separator + 1)..];
            return DateTime.TryParseExact(
                    slot, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var slotAt)
                && slotAt.Date < now.Date;
        });
    }

    /// <summary>shutdown.exe 최소 지연 10초를 제외한 대기 시간. 총 경고 시간은 grace_period_sec이다.</summary>
    internal static int GraceWaitSeconds(int gracePeriodSec) =>
        Math.Max(0, gracePeriodSec - (int)MinimumDelay.TotalSeconds);

    /// <summary>테스트 가능한 실행 게이트. 세션 0에서 유휴 시간을 신뢰할 수 없으므로
    /// idle_only는 "대화형 사용자가 로그온하지 않음"으로 해석한다.</summary>
    internal static bool ShouldExecute(
        PowerScheduleRule rule,
        DateTime now,
        bool updateRunning,
        bool rebootPending,
        bool userLoggedOn) => ShouldExecute(rule, now, updateRunning, rebootPending, userLoggedOn, out _);

    internal static bool ShouldExecute(
        PowerScheduleRule rule,
        DateTime now,
        bool updateRunning,
        bool rebootPending,
        bool userLoggedOn,
        out string slot)
    {
        slot = "";
        if (!rule.IsActive) return false;
        if (updateRunning || rebootPending) return false;
        if (rule.IdleOnly && userLoggedOn) return false;
        if (!PowerScheduleRules.IsAllowedMode(rule.Mode)) return false;

        if (rule.Type.Equals("interval", StringComparison.OrdinalIgnoreCase))
        {
            // interval은 Time 필드를 쓰지 않는다(PowerController 원본과 동일).
            // 15초 틱에서도 발화할 수 있도록 분 단위 슬롯으로 판정한다.
            return TryIntervalSlot(rule, now, out slot);
        }

        var core = ToCore(rule);
        if (!ScheduleEngine.Matches(core, now, TimeSpan.Zero)) return false;
        slot = now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        return true;
    }

    /// <summary>생성 시각 기준 경과 분이 interval의 배수인지 판정하고 안정적인 슬롯 번호를 만든다.</summary>
    internal static bool TryIntervalSlot(PowerScheduleRule rule, DateTime now, out string slot)
    {
        slot = "";
        // 오프셋 없는 원본 문자열은 로컬로 해석하고, Z 붙은 값은 UTC로 해석해 절대 경과 시간을 계산한다.
        // 벽시계 DateTime끼리 빼면 DST 전환에서 슬롯이 중복되거나 건너뛴다.
        if (!DateTimeOffset.TryParse(rule.CreatedAt, out var created)) return false;
        var nowOffset = new DateTimeOffset(now);
        var interval = rule.IntervalMinutes > 0
            ? rule.IntervalMinutes
            : (rule.IntervalMin > 0 ? rule.IntervalMin : PowerScheduleRules.DefaultIntervalMinutes);
        var wholeMinutes = (int)Math.Floor((nowOffset - created).TotalMinutes);
        if (wholeMinutes <= 0 || wholeMinutes % interval != 0) return false;
        slot = wholeMinutes.ToString(CultureInfo.InvariantCulture);
        return true;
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
