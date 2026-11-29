using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;
using WinAutoUpdate.PowerController.Core;
using WinAutoUpdate.PowerController.Core.Models;
using WinAutoUpdate.PowerController.Core.Networking;

namespace WinAutoUpdate.PowerController.Agent.Network;

/// <summary>UDP 9986 허브: 비콘을 수집하고 에이전트 회신을 대기 슬롯에 연결합니다.</summary>
public sealed class BeaconHubListener : IDisposable
{
    private readonly ReplyHub _hub;
    private readonly ILogger<BeaconHubListener> _logger;
    private readonly UdpClient _socket;
    private CancellationTokenSource? _cts;
    private Task? _worker;

    public BeaconHubListener(ReplyHub hub, ILogger<BeaconHubListener> logger)
    {
        _hub = hub;
        _logger = logger;
        _socket = new UdpClient(new IPEndPoint(IPAddress.Any, PowerControllerConstants.BeaconHubPort)) { EnableBroadcast = true };
    }

    public void Start()
    {
        _cts = new CancellationTokenSource();
        _worker = Loop(_cts.Token);
    }

    private async Task Loop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var received = await _socket.ReceiveAsync(ct);
                var packet = PowerJson.Deserialize<CommandEnvelope>(Encoding.UTF8.GetString(received.Buffer));
                if (packet is null) continue;

                if (packet.Extra.ContainsKey("client_ip"))
                {
                    var ip = packet.GetString("client_ip") ?? received.RemoteEndPoint.Address.ToString();
                    _hub.RegisterBeacon(ip, received.RemoteEndPoint);
                    continue;
                }
                if (!string.IsNullOrWhiteSpace(packet.ReplyTo) || packet.Extra.ContainsKey("success"))
                    _hub.Complete(packet);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { _logger.LogWarning(ex, "Beacon hub receive failed"); await Task.Delay(200, ct); }
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _socket.Close();
        try { _worker?.GetAwaiter().GetResult(); } catch { /* cancelled */ }
        _cts?.Dispose();
    }
}
