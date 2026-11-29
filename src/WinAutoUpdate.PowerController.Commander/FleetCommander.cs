using System.Text.Json;
using WinAutoUpdate.PowerController.Core;
using WinAutoUpdate.PowerController.Core.Data;
using WinAutoUpdate.PowerController.Core.Models;
using WinAutoUpdate.PowerController.Core.Networking;

namespace WinAutoUpdate.PowerController.Commander;

/// <summary>원격 명령을 대상 목록에 병렬 전송하고 실패 원장을 갱신하는 지휘 계층.</summary>
public sealed class FleetCommander
{
    private readonly CommandSender _sender;
    private readonly FailureJournal _journal;

    public FleetCommander(CommandSender sender, FailureJournal journal)
    {
        _sender = sender;
        _journal = journal;
    }

    public async Task<int> RunAsync(CommandLine command, CancellationToken ct = default)
    {
        switch (command.Command.ToLowerInvariant())
        {
            case "help":
            case "-h":
            case "--help":
                PrintHelp();
                return 0;

            case "status":
                return await StatusAsync(command, "query_status", ct);

            case "verify":
                return await StatusAsync(command, "verify_token", ct);

            case "poll":
                return await StatusAsync(command, "query_status", ct);

            case "power":
                return await PowerAsync(command, ct);

            case "schedule":
                return await ScheduleAsync(command, ct);

            case "profile":
                return await ProfileAsync(command, ct);

            case "clear":
                return await SimpleAsync(command, "clear_schedules", ct);

            case "token":
            case "set-token":
                return await TokenAsync(command, ct);

            case "reset-token":
                return await SimpleAsync(command, "emergency_reset_token", ct, extra: BuildNewToken(command));

            case "query-token":
                return await SimpleAsync(command, "query_token", ct);

            case "wol":
                return await WolAsync(command, ct);

            case "failures":
                return PrintFailures();

            case "retry":
                return await RetryAsync(command, ct);

            case "clear-failures":
                _journal.ClearAll();
                Console.WriteLine("Failure journal cleared");
                return 0;

            default:
                Console.Error.WriteLine($"Unknown command: {command.Command}. Run with --help.");
                return 2;
        }
    }

    private async Task<int> StatusAsync(CommandLine command, string action, CancellationToken ct)
    {
        var targets = ResolveTargets(command);
        if (targets.Count == 0) return MissingTarget();

        await SendManyAsync(targets, action, command, ct, _ => BasePayload(command, action));
        return 0;
    }

    private async Task<int> SimpleAsync(
        CommandLine command, string action, CancellationToken ct, Dictionary<string, object?>? extra = null)
    {
        var targets = ResolveTargets(command);
        if (targets.Count == 0) return MissingTarget();

        await SendManyAsync(targets, action, command, ct, _ =>
        {
            var payload = BasePayload(command, action);
            if (extra is not null)
                foreach (var pair in extra) payload[pair.Key] = pair.Value;
            return payload;
        });
        return 0;
    }

    private async Task<int> PowerAsync(CommandLine command, CancellationToken ct)
    {
        var targets = ResolveTargets(command);
        if (targets.Count == 0) return MissingTarget();
        var mode = command.Get("mode") ?? command.GetAll("args").FirstOrDefault() ?? "shutdown";

        await SendManyAsync(targets, "immediate_power", command, ct, _ =>
        {
            var payload = BasePayload(command, "immediate_power");
            payload["power_cmd"] = mode;
            payload["force"] = command.GetBool("force", true);
            payload["grace_period_sec"] = command.GetInt("grace", 3);
            return payload;
        });
        return 0;
    }

    private async Task<int> ScheduleAsync(CommandLine command, CancellationToken ct)
    {
        var targets = ResolveTargets(command);
        if (targets.Count == 0) return MissingTarget();
        if (!TryLoadRules(command, out var rules, out var error))
        {
            Console.Error.WriteLine(error);
            return 2;
        }

        await SendManyAsync(targets, "register_schedule", command, ct, _ =>
        {
            var payload = BasePayload(command, "register_schedule");
            payload["rules"] = rules;
            payload["overwrite"] = command.IsFlag("overwrite");
            return payload;
        });
        return 0;
    }

    private async Task<int> ProfileAsync(CommandLine command, CancellationToken ct)
    {
        var targets = ResolveTargets(command);
        if (targets.Count == 0) return MissingTarget();
        var name = command.Get("profile") ?? command.GetAll("args").FirstOrDefault() ?? "";
        var profile = LabProfiles.Get(name);
        if (profile is null)
        {
            Console.Error.WriteLine($"Unknown profile: {name}. Available: {string.Join(", ", LabProfiles.Profiles.Keys)}");
            return 2;
        }

        await SendManyAsync(targets, "register_schedule", command, ct, _ =>
        {
            var payload = BasePayload(command, "register_schedule");
            payload["rules"] = profile;
            payload["overwrite"] = command.IsFlag("overwrite", true);
            return payload;
        });
        return 0;
    }

    private async Task<int> TokenAsync(CommandLine command, CancellationToken ct)
    {
        var targets = ResolveTargets(command);
        if (targets.Count == 0) return MissingTarget();
        var newToken = command.Get("new-token") ?? command.GetAll("args").FirstOrDefault();
        if (string.IsNullOrWhiteSpace(newToken))
        {
            Console.Error.WriteLine("--new-token is required");
            return 2;
        }

        var extra = BuildNewToken(command, newToken);
        await SendManyAsync(targets, "set_token", command, ct, _ =>
        {
            var payload = BasePayload(command, "set_token");
            foreach (var pair in extra) payload[pair.Key] = pair.Value;
            return payload;
        });
        return 0;
    }

    private async Task<int> WolAsync(CommandLine command, CancellationToken ct)
    {
        var targets = ResolveTargets(command);
        if (targets.Count == 0) return MissingTarget();
        var mac = command.Get("mac") ?? command.GetAll("args").FirstOrDefault() ?? "";
        var stagger = command.GetInt("stagger", 250);

        for (var i = 0; i < targets.Count; i++)
        {
            try
            {
                var sent = await WolPacket.SendAsync(mac, targets[i], stagger, ct);
                Console.WriteLine(PowerJson.Serialize(new { ip = targets[i], packets_sent = sent, mac }));
            }
            catch (ArgumentException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 2;
            }
        }
        return 0;
    }

    private int PrintFailures()
    {
        foreach (var entry in _journal.Entries.OrderBy(e => e.WorkerKey).ThenBy(e => e.Label))
            Console.WriteLine(PowerJson.Serialize(entry));
        return 0;
    }

    private async Task<int> RetryAsync(CommandLine command, CancellationToken ct)
    {
        var entries = _journal.Entries
            .Where(e => !string.IsNullOrWhiteSpace(e.Desc) && !string.IsNullOrWhiteSpace(e.WorkerKey))
            .ToList();
        if (entries.Count == 0)
        {
            Console.WriteLine("No failed operations to retry");
            return 0;
        }

        var parallel = Math.Max(1, command.GetInt("parallel", 8));
        using var gate = new SemaphoreSlim(parallel);
        var tasks = entries.Select(async entry =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var payload = PowerJson.Deserialize<Dictionary<string, object?>>(entry.Desc);
                if (payload is null) return;
                var requestId = Convert.ToString(payload.GetValueOrDefault("request_id")) ?? "";
                var action = Convert.ToString(payload.GetValueOrDefault("action")) ?? entry.Label;
                var result = await _sender.SendAsync(
                    entry.WorkerKey, payload,
                    tcpTimeoutSeconds: command.GetInt("timeout-ms", 1100) / 1000.0,
                    allowBypass: !command.IsFlag("no-bypass"), ct: ct);
                Report(entry.WorkerKey, action, result);
                if (result.Success) _journal.Clear(entry.WorkerKey, entry.Label);
                else _journal.Record(entry.WorkerKey, entry.Label, result.Message, payload);
            }
            finally { gate.Release(); }
        });
        await Task.WhenAll(tasks);
        return 0;
    }

    private async Task SendManyAsync(
        IReadOnlyList<string> targets,
        string action,
        CommandLine command,
        CancellationToken ct,
        Func<string, Dictionary<string, object?>> payloadFactory)
    {
        var parallel = Math.Max(1, command.GetInt("parallel", 8));
        var timeoutMs = command.GetInt("timeout-ms", 1100);
        using var gate = new SemaphoreSlim(parallel);

        var tasks = targets.Select(async ip =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var payload = payloadFactory(ip);
                payload["request_id"] = "req-" + Guid.NewGuid().ToString("N");
                var result = await _sender.SendAsync(
                    ip, payload,
                    tcpTimeoutSeconds: timeoutMs / 1000.0,
                    allowBypass: !command.IsFlag("no-bypass"),
                    ct: ct);
                Report(ip, action, result);
                if (result.Success) _journal.Clear(ip, action);
                else _journal.Record(ip, action, result.Message, payload);
            }
            catch (Exception ex)
            {
                Console.WriteLine(PowerJson.Serialize(new { ip, action, success = false, message = ex.Message }));
                _journal.Record(ip, action, ex.Message);
            }
            finally { gate.Release(); }
        });

        await Task.WhenAll(tasks);
    }

    private static void Report(string ip, string action, SendResult result)
        => Console.WriteLine(PowerJson.Serialize(new
        {
            ip,
            action,
            success = result.Success,
            ack_confirmed = result.AckConfirmed,
            cached = result.Cached,
            latency_ms = result.LatencyMs,
            message = result.Message,
            response = result.Response
        }));

    private static Dictionary<string, object?> BasePayload(CommandLine command, string action)
    {
        var payload = new Dictionary<string, object?>
        {
            ["action"] = action,
            ["auth_token"] = command.Get("token", ""),
            ["master_key"] = command.Get("master-key", "")
        };
        return payload;
    }

    private static Dictionary<string, object?> BuildNewToken(CommandLine command, string? token = null)
    {
        var value = token ?? command.Get("new-token") ?? command.GetAll("args").FirstOrDefault() ?? "";
        return new Dictionary<string, object?> { ["new_token"] = value };
    }

    private static IReadOnlyList<string> ResolveTargets(CommandLine command)
    {
        var targets = command.GetAll("ip").Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
        foreach (var file in command.GetAll("file"))
        {
            try
            {
                var devices = LabRosterParser.Parse(File.ReadAllText(file));
                targets.AddRange(devices.Select(d => d.Ip).Where(ip => ip.Length > 0));
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Cannot read roster {file}: {ex.Message}");
            }
        }
        return targets.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool TryLoadRules(CommandLine command, out List<ScheduleRule> rules, out string error)
    {
        rules = [];
        var file = command.Get("rules");
        if (string.IsNullOrWhiteSpace(file))
        {
            error = "--rules <json> is required (or use the profile command)";
            return false;
        }
        try
        {
            var json = File.ReadAllText(file);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var text = root.ValueKind == JsonValueKind.Array
                ? root.GetRawText()
                : root.TryGetProperty("rules", out var array) && array.ValueKind == JsonValueKind.Array
                    ? array.GetRawText()
                    : throw new JsonException("Expected an array or an object with a 'rules' array");
            rules = PowerJson.Deserialize<List<ScheduleRule>>(text) ?? [];
            if (rules.Count == 0) throw new JsonException("No rules found");
            error = "";
            return true;
        }
        catch (Exception ex)
        {
            error = $"Cannot read rules {file}: {ex.Message}";
            return false;
        }
    }

    private static int MissingTarget()
    {
        Console.Error.WriteLine("Specify at least one target with --ip <address> (repeatable) or --file <roster.csv>");
        return 2;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            WinAutoUpdate PowerController Commander

            Usage:
              PowerController.Commander <command> [options]

            Commands:
              status       원격 상태 조회 (query_status)
              verify       토큰 유효성 검증
              poll         status와 동일하며 실패 원장을 갱신
              power        즉시 전원 동작 (--mode shutdown|reboot|sleep|... --force --grace 3)
              schedule     --rules <rules.json> 규칙 배포 (--overwrite)
              profile      --profile <name> 프리셋 배포
              clear        등록된 예약 전체 삭제
              token        --new-token <token> 원격 토큰 설정 (별칭: set-token)
              reset-token  --new-token <token> --master-key <key> 비상 토큰 초기화
              query-token  --master-key <key> 현재 토큰 조회
              wol          --mac <mac> --stagger 250 매직 패킷 전송
              failures     실패 원장 출력
              retry        실패 원장의 명령을 동일 request_id로 재전송
              clear-failures

            Common options:
              --ip <address>       대상 IP (반복 가능)
              --file <roster.csv>  교실 명단 CSV
              --token <token>      원격 인증 토큰
              --master-key <key>   마스터 복구 키
              --parallel <n>       병렬 전송 수 (기본 8)
              --timeout-ms <n>     TCP 타임아웃 (기본 1100)
              --no-bypass          TCP 실패 시 UDP 9985 폴백 비활성화

            Examples:
              PowerController.Commander status --ip 192.168.0.10 --token lab-token
              PowerController.Commander power --mode reboot --file lab.csv --force
              PowerController.Commander profile --profile profile_standard_day --ip 192.168.0.10 --overwrite
              PowerController.Commander retry --parallel 8
            """);
    }
}
