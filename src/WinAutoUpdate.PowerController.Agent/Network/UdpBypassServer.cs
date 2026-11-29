using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;
using WinAutoUpdate.PowerController.Agent.Commands;
using WinAutoUpdate.PowerController.Core;
using WinAutoUpdate.PowerController.Core.Models;

namespace WinAutoUpdate.PowerController.Agent.Network;

/// <summary>UDP 9985 우회 채널. 요청을 받은 같은 소켓으로 회신하고 9986 허브 사본도 브로드캐스트합니다.</summary>
public sealed class UdpBypassServer : IDisposable
{
    private readonly CommandProcessor _processor;
    private readonly ILogger<UdpBypassServer> _logger;
    private readonly UdpClient _socket;
    private CancellationTokenSource? _cts;
    private Task? _worker;

    public UdpBypassServer(CommandProcessor processor, ILogger<UdpBypassServer> logger, int port = PowerControllerConstants.BypassReceivePort)
    {
        _processor = processor;
        _logger = logger;
        _socket = new UdpClient(new IPEndPoint(IPAddress.Any, port)) { EnableBroadcast = true };
    }

    public int BoundPort => ((IPEndPoint)_socket.Client.LocalEndPoint!).Port;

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
                var text = Encoding.UTF8.GetString(received.Buffer);
                var request = PowerJson.Deserialize<CommandEnvelope>(text);
                if (request is null) continue;

                var targetIp = (request.TargetIp ?? "").Trim();
                if (targetIp.Length > 0 && !Core.Networking.HostTargeting.IsForThisHost(targetIp)) continue;

                var response = _processor.Process(request, received.RemoteEndPoint.Address.ToString());
                if (response.Ignored == true) continue;

                // 캐시/중복 응답은 원래 문맥을 유지해야 상관관계가 깨지지 않습니다.
                response.ReplyTo ??= request.Action;
                response.TargetIp ??= targetIp.Length > 0 ? targetIp : received.RemoteEndPoint.Address.ToString();
                response.RequestId ??= request.RequestId;

                var ack = Encoding.UTF8.GetBytes(PowerJson.Serialize(response));
                await _socket.SendAsync(ack, received.RemoteEndPoint, ct);
                await BroadcastCopy(ack, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { _logger.LogWarning(ex, "UDP bypass receive failed"); await Task.Delay(200, ct); }
        }
    }

    private async Task BroadcastCopy(byte[] ack, CancellationToken ct)
    {
        try
        {
            await _socket.SendAsync(ack, new IPEndPoint(IPAddress.Loopback, PowerControllerConstants.BeaconHubPort), ct);
            await _socket.SendAsync(ack, new IPEndPoint(IPAddress.Broadcast, PowerControllerConstants.BeaconHubPort), ct);
        }
        catch (SocketException) { /* 일부 NIC는 브로드캐스트 차단 */ }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _socket.Close();
        try { _worker?.GetAwaiter().GetResult(); } catch { /* cancelled */ }
        _cts?.Dispose();
    }
}
