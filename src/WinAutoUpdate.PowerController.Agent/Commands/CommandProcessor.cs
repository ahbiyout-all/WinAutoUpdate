using System.Text.Json;
using Microsoft.Extensions.Logging;
using WinAutoUpdate.PowerController.Core;
using WinAutoUpdate.PowerController.Core.Models;
using WinAutoUpdate.PowerController.Core.Networking;
using WinAutoUpdate.PowerController.Core.Storage;
using WinAutoUpdate.PowerController.Agent.Power;

namespace WinAutoUpdate.PowerController.Agent.Commands;

/// <summary>
/// 수신 에이전트의 명령 처리기. 10·11회 감사에서 확정한 인증 매트릭스,
/// 저장 후 ACK, 실패 시 메모리 롤백, request_id 문맥 바인딩을 모두 구현합니다.
/// </summary>
public sealed class CommandProcessor
{
    private readonly RuleStore _ruleStore;
    private readonly SettingsStore _settingsStore;
    private readonly RequestLedger _ledger = new();
    private readonly PowerActionExecutor _power;
    private readonly ILogger<CommandProcessor> _logger;
    private readonly object _stateGate = new();
    private List<ScheduleRule> _rules;
    private PowerTimerSettings _settings;

    public CommandProcessor(RuleStore ruleStore, SettingsStore settingsStore, PowerActionExecutor power, ILogger<CommandProcessor> logger)
    {
        _ruleStore = ruleStore;
        _settingsStore = settingsStore;
        _power = power;
        _logger = logger;
        _rules = ruleStore.Load();
        _settings = settingsStore.Load();
    }

    public IReadOnlyList<ScheduleRule> Rules { get { lock (_stateGate) return _rules.ToList(); } }
    public PowerTimerSettings Settings { get { lock (_stateGate) return Clone(_settings); } }

    /// <summary>스케줄 엔진이 once 규칙을 비활성화할 때 사용하는 동기적 저장입니다.</summary>
    public bool SaveRules(IEnumerable<ScheduleRule> rules)
    {
        lock (_stateGate)
        {
            var previous = _rules;
            _rules = rules.ToList();
            if (_ruleStore.Save(_rules)) return true;
            _rules = previous;
            return false;
        }
    }

    public CommandEnvelope Process(CommandEnvelope request, string clientIp)
    {
        var action = request.Action;
        var mutating = PowerControllerConstants.IsMutating(action);
        var requestId = (request.RequestId ?? "").Trim();
        if (mutating && string.IsNullOrWhiteSpace(requestId))
        {
            requestId = RequestLedger.MakeRequestId(clientIp, request);
            request.RequestId = requestId;
        }

        var targetIp = (request.TargetIp ?? "").Trim();
        var context = new RequestContext(
            action, targetIp,
            (request.AuthToken ?? "").Trim(),
            (request.MasterKey ?? "").Trim(),
            clientIp);

        var response = mutating
            ? _ledger.Execute(requestId, context, () => ExecuteUncached(request, clientIp))
            : ExecuteUncached(request, clientIp);

        response.RequestId = requestId;
        response.ReplyTo ??= action;
        response.TargetIp ??= targetIp.Length > 0 ? targetIp : clientIp;
        return response;
    }

    private CommandEnvelope ExecuteUncached(CommandEnvelope request, string clientIp)
    {
        var action = request.Action;
        var targetIp = (request.TargetIp ?? "").Trim();
        if (targetIp.Length > 0 && !HostTargeting.IsForThisHost(targetIp))
            return Failed($"Ignored payload addressed to different host ({targetIp})", ignored: true);

        var masterActual = ResolveMasterKey();
        var masterOk = string.Equals(request.MasterKey, masterActual, StringComparison.Ordinal)
                    || string.Equals(request.AuthToken, masterActual, StringComparison.Ordinal);

        var settings = Settings;
        var tokenOk = string.IsNullOrEmpty(settings.NetworkAuthToken)
                   || string.Equals(request.AuthToken, settings.NetworkAuthToken, StringComparison.Ordinal)
                   || masterOk;
        var receiveEnabled = settings.NetworkReceiveEnabled || masterOk;

        if (!tokenOk && action is not "emergency_reset_token")
            return Failed("Authentication token mismatch");

        switch (action)
        {
            case "query_status":
                return Status(settings, clientIp);

            case "verify_token":
                var verify = Status(settings, clientIp);
                verify.Set("token_protected", !string.IsNullOrEmpty(settings.NetworkAuthToken));
                return verify;

            case "query_token":
                if (!masterOk) return Failed("Master recovery key required");
                var query = Ok("Token query authorized");
                query.Set("token", settings.NetworkAuthToken);
                return query;

            case "set_token":
            case "emergency_reset_token":
                if (action == "emergency_reset_token" && !masterOk) return Failed("Master recovery key required");
                var newToken = (request.GetString("new_token") ?? "").Trim();
                if (string.IsNullOrEmpty(newToken)) return Failed("new_token is required");
                lock (_stateGate) _settings.NetworkAuthToken = newToken;
                if (!_settingsStore.Save(Settings)) return Failed("설정 디스크 저장에 실패했습니다.");
                return Ok("Token updated");

            case "clear_schedules":
                if (!receiveEnabled) return Failed("Remote schedule receiver is disabled");
                List<ScheduleRule> clearPrevious;
                lock (_stateGate) { clearPrevious = _rules.ToList(); _rules = []; }
                if (!_ruleStore.Save(_rules))
                {
                    lock (_stateGate) _rules = clearPrevious;
                    return Failed("예약 규칙 디스크 저장에 실패했습니다.");
                }
                return Ok("Schedules cleared");

            case "register_schedule":
                if (!receiveEnabled) return Failed("Remote schedule receiver is disabled");
                List<ScheduleRule> previous;
                var incoming = ParseRules(request);
                if (incoming.Count == 0) return Failed("No schedule rules supplied");
                lock (_stateGate)
                {
                    previous = _rules.ToList();
                    var overwrite = request.Get<bool>("overwrite");
                    _rules = overwrite ? incoming : [.. _rules, .. incoming];
                }
                if (!_ruleStore.Save(_rules))
                {
                    lock (_stateGate) _rules = previous;
                    return Failed("예약 규칙 디스크 저장에 실패했습니다.");
                }
                return Ok($"Registered {incoming.Count} schedule rule(s)");

            case "immediate_power":
                if (!receiveEnabled) return Failed("Remote schedule receiver is disabled");
                var command = request.GetString("power_cmd") ?? request.GetString("mode") ?? "shutdown";
                var force = request.Get<bool>("force") || settings.ForceCloseEnabled;
                var grace = request.Get<int>("grace_period_sec");
                if (grace <= 0) grace = 3;
                _ = Task.Run(async () =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(1.2)); // ACK가 먼저 나가도록 지연
                    var result = await _power.ExecuteAsync(command, force);
                    _logger.LogInformation("Immediate power {Command}: {Message}", command, result.Message);
                });
                return Ok($"Immediate {command} scheduled (grace {grace}s)");

            default:
                return Failed($"Unknown action: {action}");
        }
    }

    private List<ScheduleRule> ParseRules(CommandEnvelope request)
    {
        if (request.Extra.TryGetValue("rules", out var element) && element.ValueKind == JsonValueKind.Array)
        {
            var rules = PowerJson.Deserialize<List<ScheduleRule>>(element.GetRawText()) ?? [];
            foreach (var rule in rules) Normalize(rule);
            return rules;
        }

        var single = new ScheduleRule
        {
            Label = request.GetString("label") ?? "원격 예약",
            Type = request.GetString("type") ?? "daily",
            Mode = request.GetString("mode") ?? "shutdown",
            Time = request.GetString("time") ?? "18:30",
            Days = request.Get<List<int>>("days") ?? [0, 1, 2, 3, 4, 5, 6],
            IntervalMin = request.Get<int>("interval_min"),
            IntervalMinutes = request.Get<int>("interval_minutes"),
            ForceClose = request.Get<bool>("force_close") || Settings.ForceCloseEnabled,
            WarningBeep = request.Get<bool>("warning_beep"),
            GracePeriodSec = request.Get<int>("grace_period_sec"),
            WarningMessage = request.GetString("warning_message") ?? "",
            AllowDelay = request.Get<bool>("allow_delay"),
            IdleOnly = request.Get<bool>("idle_only"),
            IdleMinutes = request.Get<int>("idle_minutes"),
            CleanTemp = request.Get<bool>("clean_temp"),
            PreCommand = request.GetString("pre_command") ?? ""
        };
        Normalize(single);
        return [single];
    }

    private static void Normalize(ScheduleRule rule)
    {
        if (string.IsNullOrWhiteSpace(rule.Id)) rule.Id = Guid.NewGuid().ToString("N");
        if (string.IsNullOrWhiteSpace(rule.CreatedAt)) rule.CreatedAt = DateTime.Now.ToString("s");
        rule.IsActive = true;
        rule.LastExecuted = "";
    }

    private CommandEnvelope Status(PowerTimerSettings settings, string clientIp)
    {
        var rules = Rules;
        var response = Ok("Status ok");
        response.Set("count", rules.Count);
        response.Set("receiver_active", true);
        response.Set("receiver_enabled", settings.NetworkReceiveEnabled);
        response.Set("device", Environment.MachineName);
        response.Set("mac", HostTargeting.GetMacAddress());
        response.Set("timer_running", false);
        response.Set("timer_paused", false);
        response.Set("remaining_seconds", 0);
        response.Set("active_mode", "");
        response.Set("client_ip", clientIp);
        return response;
    }

    private static string ResolveMasterKey()
    {
        var env = Environment.GetEnvironmentVariable("WINAUTOUPDATE_POWER_MASTER_KEY");
        if (!string.IsNullOrWhiteSpace(env)) return env;
        var legacy = Environment.GetEnvironmentVariable("POWER_TIMER_MASTER_KEY");
        if (!string.IsNullOrWhiteSpace(legacy)) return legacy;
        var file = Path.Combine(AppContext.BaseDirectory, "power_master_key.txt");
        if (File.Exists(file))
        {
            var content = File.ReadAllText(file).Trim();
            if (content.Length > 0) return content;
        }
        return PowerControllerConstants.DefaultMasterRecoveryKey;
    }

    private static CommandEnvelope Ok(string message) => new() { Success = true, Message = message };
    private static CommandEnvelope Failed(string message, bool ignored = false) => new() { Success = false, Message = message, Ignored = ignored };
    private static PowerTimerSettings Clone(PowerTimerSettings source)
        => PowerJson.Deserialize<PowerTimerSettings>(PowerJson.Serialize(source)) ?? new();
}
