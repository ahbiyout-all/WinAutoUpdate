using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using WinAutoUpdate.PowerController.Agent.Commands;
using WinAutoUpdate.PowerController.Core;
using WinAutoUpdate.PowerController.Core.Models;

namespace WinAutoUpdate.PowerController.Agent.Network;

/// <summary>TCP 9988 수신기. 연결당 태스크, 64KiB 상한, 청크별 증분 JSON 파싱, 처리 후 ACK.</summary>
public sealed class TcpCommandServer : IDisposable
{
    private readonly CommandProcessor _processor;
    private readonly ILogger<TcpCommandServer> _logger;
    private readonly TcpListener _listener;
    private readonly SemaphoreSlim _concurrency = new(128);
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;

    public TcpCommandServer(CommandProcessor processor, ILogger<TcpCommandServer> logger)
    {
        _processor = processor;
        _logger = logger;
        _listener = new TcpListener(IPAddress.Any, PowerControllerConstants.CommandPort);
        _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
    }

    public int BoundPort => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public void Start()
    {
        _listener.Start(128);
        _cts = new CancellationTokenSource();
        _acceptTask = AcceptLoop(_cts.Token);
    }

    private async Task AcceptLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (SocketException ex) { _logger.LogWarning(ex, "TCP accept failed"); await Task.Delay(500, ct); continue; }

            await _concurrency.WaitAsync(ct);
            _ = Task.Run(() => HandleAsync(client, ct)).ContinueWith(_ => _concurrency.Release(), ct);
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken ct)
    {
        var remote = client.Client.RemoteEndPoint as IPEndPoint;
        var clientIp = remote?.Address.ToString() ?? "127.0.0.1";
        try
        {
            using (client)
            {
                using var stream = client.GetStream();
                var chunks = new List<byte[]>();
                var buffer = new byte[4096];
                CommandEnvelope? request = null;
                var oversized = false;

                while (chunks.Sum(c => c.Length) < PowerControllerConstants.MaxAckBytes)
                {
                    var read = await stream.ReadAsync(buffer, ct);
                    if (read == 0) break;
                    chunks.Add(buffer.AsSpan(0, read).ToArray());
                    var text = Encoding.UTF8.GetString(chunks.SelectMany(c => c).ToArray());
                    if (PowerJson.TryParseComplete(text, out var document))
                    {
                        request = PowerJson.Deserialize<CommandEnvelope>(text);
                        document?.Dispose();
                        break;
                    }
                }
                if (chunks.Sum(c => c.Length) >= PowerControllerConstants.MaxAckBytes) oversized = true;
                if (request is null && !oversized && chunks.Count == 0) return; // 연결만 하고 보낸 바이트 없음

                CommandEnvelope response;
                if (oversized)
                    response = new CommandEnvelope { Success = false, Message = "Incomplete or oversized JSON payload" };
                else
                    response = _processor.Process(request!, clientIp);

                var ack = Encoding.UTF8.GetBytes(PowerJson.Serialize(response));
                await stream.WriteAsync(ack, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "TCP client {Ip} failed", clientIp);
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        try { _listener.Stop(); } catch { /* already stopped */ }
        try { _acceptTask?.GetAwaiter().GetResult(); } catch { /* cancelled */ }
        _cts?.Dispose();
        _concurrency.Dispose();
    }
}
