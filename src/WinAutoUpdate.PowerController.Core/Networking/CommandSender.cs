using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using WinAutoUpdate.PowerController.Core.Models;
using WinAutoUpdate.PowerController.Core.Security;

namespace WinAutoUpdate.PowerController.Core.Networking;

/// <summary>
/// 파이썬 send_payload_over_network / send_via_bypass_channel의 C# 이식입니다.
/// TCP 전송 후 ACK가 비었거나 파싱 실패면 UDP 재전송을 하지 않고 "전달됨·미확인"으로 반환합니다(중복 실행 방지).
/// </summary>
public sealed class CommandSender
{
    private readonly ReplyHub _hub;
    private readonly RequestLedger _ledger = new();

    public CommandSender(ReplyHub hub) => _hub = hub;

    public async Task<SendResult> SendAsync(
        string ip,
        IDictionary<string, object?> payload,
        int port = PowerControllerConstants.CommandPort,
        double? tcpTimeoutSeconds = null,
        bool allowBypass = true,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var env = new Dictionary<string, object?>(payload);
        env["target_ip"] = ip;
        var suppliedRequestId = Convert.ToString(env.GetValueOrDefault("request_id")) ?? "";
        var hasSuppliedRequestId = !string.IsNullOrWhiteSpace(suppliedRequestId);
        var requestId = hasSuppliedRequestId ? suppliedRequestId : "req-" + Guid.NewGuid().ToString("N");
        env["request_id"] = requestId;
        env.Remove("signature");
        env["signature"] = ProtocolSigner.SignEnvelope(env);

        var action = Convert.ToString(env.GetValueOrDefault("action")) ?? "";
        var context = new RequestContext(
            action,
            ip,
            Convert.ToString(env.GetValueOrDefault("auth_token")) ?? "",
            Convert.ToString(env.GetValueOrDefault("master_key")) ?? "",
            "commander");

        var cached = _ledger.GetCached(requestId, context);
        if (cached is not null)
        {
            return new SendResult
            {
                Success = cached.Success,
                AckConfirmed = cached.AckConfirmed ?? true,
                Message = CachedMessage(cached.Message),
                LatencyMs = cached.LatencyMs ?? (int)sw.ElapsedMilliseconds,
                Response = cached,
                Cached = true,
                Duplicate = cached.Duplicate == true
            };
        }

        var timeout = tcpTimeoutSeconds ?? (action == "query_status"
            ? PowerControllerConstants.StatusTcpTimeoutSeconds
            : PowerControllerConstants.DefaultTcpTimeoutSeconds);
        var data = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(env, PowerJson.Options));

        byte[]? ack;
        try
        {
            ack = await SendTcpAsync(ip, port, data, TimeSpan.FromSeconds(timeout + AdaptiveBonus(ip)), ct);
        }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException or TimeoutException)
        {
            ack = null;
        }

        if (ack is null)
        {
            if (!allowBypass)
                return SendResult.Failed($"TCP connect to {ip}:{port} failed", (int)sw.ElapsedMilliseconds);
            return await SendViaBypassAsync(ip, env, requestId, action, context, ct);
        }

        if (ack.Length == 0)
            return RememberUnconfirmed(requestId, context, hasSuppliedRequestId, sw, "empty ACK");

        CommandEnvelope? response;
        try
        {
            response = JsonSerializer.Deserialize<CommandEnvelope>(ack, PowerJson.Options);
        }
        catch (JsonException)
        {
            return RememberUnconfirmed(requestId, context, hasSuppliedRequestId, sw, "unparsable ACK");
        }

        if (response is null)
            return RememberUnconfirmed(requestId, context, hasSuppliedRequestId, sw, "unparsable ACK");

        return Remember(requestId, context, response, sw, "(TCP 9988)");
    }

    public async Task<SendResult> SendViaBypassAsync(
        string ip,
        IDictionary<string, object?> payload,
        string requestId,
        string action,
        RequestContext? context = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var env = new Dictionary<string, object?>(payload);
        env["target_ip"] = ip;
        env["request_id"] = requestId;
        env.Remove("signature");
        env["signature"] = ProtocolSigner.SignEnvelope(env);

        context ??= new RequestContext(
            action, ip,
            Convert.ToString(env.GetValueOrDefault("auth_token")) ?? "",
            Convert.ToString(env.GetValueOrDefault("master_key")) ?? "",
            "commander");

        var completion = _hub.Register(ip, requestId, action);
        var udpTimeout = PowerControllerConstants.DefaultUdpTimeoutSeconds;
        using var sock = new UdpClient
        {
            EnableBroadcast = true,
            Client = { ReceiveTimeout = (int)Math.Max(50, (udpTimeout - PowerControllerConstants.HubFallbackWaitSeconds) * 1000) }
        };

        try
        {
            var data = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(env, PowerJson.Options));
            var targets = new List<IPEndPoint>();
            var discovered = _hub.GetFreshBeacon(ip);
            if (discovered is not null) targets.Add(discovered);
            targets.Add(new IPEndPoint(IPAddress.Parse(ip), PowerControllerConstants.BypassReceivePort));
            if (discovered is null && ip is not ("127.0.0.1" or "localhost"))
                targets.Add(new IPEndPoint(IPAddress.Broadcast, PowerControllerConstants.BypassReceivePort));

            foreach (var target in targets.DistinctBy(t => t.ToString()))
            {
                try { await sock.SendAsync(data, target, ct); }
                catch (SocketException) { /* 다음 후보 계속 */ }
            }

            var deadline = DateTime.UtcNow.AddSeconds(udpTimeout);
            var socketDeadline = DateTime.UtcNow.AddSeconds(
                Math.Max(0.05, udpTimeout - PowerControllerConstants.HubFallbackWaitSeconds));
            CommandEnvelope? response = null;
            while (response is null && DateTime.UtcNow < socketDeadline && !ct.IsCancellationRequested)
            {
                var socketWait = socketDeadline - DateTime.UtcNow;
                var receive = sock.ReceiveAsync(ct).AsTask();
                var expired = Task.Delay(socketWait, ct);
                if (await Task.WhenAny(receive, expired) == expired) break;

                try
                {
                    var received = await receive;
                    var candidate = JsonSerializer.Deserialize<CommandEnvelope>(received.Buffer, PowerJson.Options);
                    if (ReplyCorrelation.Matches(candidate, ip, requestId, action)) response = candidate;
                }
                catch (SocketException) { break; }
                catch (JsonException) { continue; }
            }

            if (response is null)
            {
                var remaining = deadline - DateTime.UtcNow;
                if (remaining > TimeSpan.Zero)
                {
                    var delay = Task.Delay((int)Math.Min(PowerControllerConstants.HubFallbackWaitSeconds * 1000, remaining.TotalMilliseconds), ct);
                    if (await Task.WhenAny(completion.Task, delay) == completion.Task)
                        response = await completion.Task;
                }
            }

            if (response is null)
                return SendResult.Failed($"No response from {ip} (timeout / offline)", (int)sw.ElapsedMilliseconds);

            response.AckConfirmed = true;
            response.Message = $"{response.Message} (UDP Bypass)";
            return Remember(requestId, context, response, sw, "(UDP Bypass)");
        }
        finally
        {
            _hub.Remove(ip, requestId);
        }
    }

    /// <summary>
    /// 명시적 request_id가 있으면 미확인 결과도 원장에 남겨 같은 ID 재호출이 중복 전송되지 않게 한다.
    /// 자동 생성 ID는 재사용되지 않으므로 원장에 넣지 않는다.
    /// </summary>
    private SendResult RememberUnconfirmed(
        string requestId,
        RequestContext context,
        bool hasSuppliedRequestId,
        Stopwatch sw,
        string reason)
    {
        var result = SendResult.Unconfirmed(reason, (int)sw.ElapsedMilliseconds);
        if (hasSuppliedRequestId)
            _ledger.RememberUnconfirmed(requestId, context, result.Message, result.LatencyMs);
        return result;
    }

    private static string CachedMessage(string? message)
    {
        var text = message ?? "";
        return text.EndsWith(" (cached)", StringComparison.Ordinal) ? text : text + " (cached)";
    }

    private SendResult Remember(string requestId, RequestContext context, CommandEnvelope response, Stopwatch sw, string suffix)
    {
        response.RequestId = requestId;
        response.LatencyMs = (int)sw.ElapsedMilliseconds;
        response.AckConfirmed = true;
        _ledger.Execute(requestId, context, () => response.Clone());
        return new SendResult
        {
            Success = response.Success,
            AckConfirmed = true,
            Message = response.Message ?? suffix,
            LatencyMs = response.LatencyMs.Value,
            Response = response
        };
    }

    private static async Task<byte[]?> SendTcpAsync(string ip, int port, byte[] data, TimeSpan timeout, CancellationToken ct)
    {
        using var client = new TcpClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        await client.ConnectAsync(ip, port, cts.Token);
        using var stream = client.GetStream();
        await stream.WriteAsync(data, cts.Token);

        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        while (buffer.Length < PowerControllerConstants.MaxAckBytes)
        {
            var read = await stream.ReadAsync(chunk, cts.Token);
            if (read == 0) break;
            buffer.Write(chunk, 0, read);
            if (PowerJson.TryParseComplete(Encoding.UTF8.GetString(buffer.ToArray()), out var document))
            {
                document?.Dispose();
                return buffer.ToArray(); // 완전한 JSON이면 연결 종료를 기다리지 않고 즉시 반환
            }
        }
        return buffer.ToArray(); // 빈 ACK 또는 절단된 ACK
    }

    private double AdaptiveBonus(string ip)
    {
        // 링크 통계가 없으면 0. 실패가 누적되면 타임아웃을 0.6초까지 늘립니다.
        return _linkPenalty.TryGetValue(ip, out var penalty) ? Math.Min(0.6, penalty) : 0;
    }

    private readonly ConcurrentDictionary<string, double> _linkPenalty = new();
}
