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
                var packet = PowerJson.Deserialize<CommandEnvelope>(Encoding.UTF8.GetString(received.Buffer));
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
                if (!SignatureValid(packet, sourceIp)) continue;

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

    private static bool SignatureValid(CommandEnvelope packet, string sourceIp)
    {
        if (string.IsNullOrWhiteSpace(packet.Signature)) return true;
        try
        {
            var payload = JsonSerializer.Deserialize<Dictionary<string, object?>>(
                PowerJson.Serialize(packet), PowerJson.Options);
            if (payload is null) return false;
            payload.Remove("signature");
            payload["client_ip"] = sourceIp; // 신원 스푸핑 방지
            return ProtocolSigner.Verify(ProtocolSigner.CanonicalJson(payload), packet.Signature);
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
