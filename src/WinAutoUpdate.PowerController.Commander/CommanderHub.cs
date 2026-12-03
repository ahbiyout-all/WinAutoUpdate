using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using WinAutoUpdate.PowerController.Core;
using WinAutoUpdate.PowerController.Core.Models;
using WinAutoUpdate.PowerController.Core.Networking;
using WinAutoUpdate.PowerController.Core.Security;

namespace WinAutoUpdate.PowerController.Commander;

/// <summary>
/// UDP 9986 허브. 비콘의 신원은 페이로드가 아니라 실제 송신지 IP로 판정하고,
/// 서명이 붙은 비콘은 canonical JSON HMAC으로 검증한 뒤에만 등록합니다.
/// </summary>
public sealed class CommanderHub : IDisposable
{
    private readonly ReplyHub _hub;
    private readonly UdpClient _socket;
    private CancellationTokenSource? _cts;
    private Task? _worker;

    public CommanderHub(ReplyHub hub)
    {
        _hub = hub;
        _socket = new UdpClient(new IPEndPoint(IPAddress.Any, PowerControllerConstants.BeaconHubPort))
        {
            EnableBroadcast = true,
            Client = { ReceiveBufferSize = PowerControllerConstants.MaxAckBytes }
        };
        _socket.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
    }

    public void Start()
    {
        _cts = new CancellationTokenSource();
        _worker = Loop(_cts.Token);
    }

    private async Task Loop(CancellationToken ct)
    {
        using var pruneTimer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        var pruneTask = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try { await pruneTimer.WaitForNextTickAsync(ct); _hub.PruneBeacons(); _hub.PrunePending(); }
                catch (OperationCanceledException) { break; }
            }
        }, ct);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var received = await _socket.ReceiveAsync(ct);
                var rawText = Encoding.UTF8.GetString(received.Buffer);
                var packet = PowerJson.Deserialize<CommandEnvelope>(rawText);
                if (packet is null) continue;

                var replyLike = !string.IsNullOrWhiteSpace(packet.ReplyTo)
                             || packet.Extra.ContainsKey("success");
                if (replyLike)
                {
                    _hub.Complete(packet);
                    continue;
                }

                if (!packet.Extra.ContainsKey("client_ip")) continue;
                var sourceIp = received.RemoteEndPoint.Address.ToString();
                if (!SignatureValid(rawText, packet.Signature)) continue;

                var advertisedPort = packet.Get<int>("bypass_port");
                if (advertisedPort <= 0 || advertisedPort > 65535)
                    advertisedPort = PowerControllerConstants.BypassReceivePort;
                _hub.RegisterBeacon(sourceIp, new IPEndPoint(IPAddress.Parse(sourceIp), advertisedPort));
            }
            catch (OperationCanceledException) { break; }
            catch (Exception)
            {
                // 허브는 Best-effort입니다. 잘못된 패킷 하나로 명령 경로가 죽지 않도록 합니다.
                await Task.Delay(100, ct);
            }
        }

        try { await pruneTask; } catch { /* cancelled */ }
    }

    /// <summary>
    /// 비콘 신원은 실제 송신지 IP로 판정하지만, 서명 검증에는 수신한 원문을 그대로 사용한다.
    /// 모델 재직렬화는 null·미지 필드를 잃고 client_ip를 덮어써 파이썬 허브와 결과가 달라진다.
    /// </summary>
    private static bool SignatureValid(string rawText, string? signature)
    {
        if (string.IsNullOrWhiteSpace(signature)) return true;
        try
        {
            using var document = JsonDocument.Parse(rawText);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return false;
            var payload = new Dictionary<string, object?>();
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Name == "signature") continue;
                payload[property.Name] = property.Value.Clone();
            }
            return ProtocolSigner.Verify(ProtocolSigner.CanonicalJson(payload), signature);
        }
        catch (JsonException) { return false; }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _socket.Close();
        try { _worker?.GetAwaiter().GetResult(); } catch { /* cancelled */ }
        _cts?.Dispose();
    }
}
