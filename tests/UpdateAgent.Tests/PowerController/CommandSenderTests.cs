using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using WinAutoUpdate.PowerController.Core;
using WinAutoUpdate.PowerController.Core.Models;
using WinAutoUpdate.PowerController.Core.Networking;

namespace UpdateAgent.Tests.PowerController;

public class CommandSenderTests
{
    [Fact]
    public async Task ConfirmedTcpAck_IsReportedAsAckConfirmed()
    {
        using var listener = StartListener(out var port);
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            var request = await ReadRequest(stream);
            var response = new CommandEnvelope
            {
                Success = true,
                Message = "Status ok",
                RequestId = request.RequestId,
                TargetIp = "127.0.0.1",
                ReplyTo = request.Action
            };
            await Write(stream, response);
        });

        var sender = new CommandSender(new ReplyHub());
        var result = await sender.SendAsync(
            "127.0.0.1",
            new Dictionary<string, object?> { ["action"] = "query_status" },
            port: port);
        await server;

        Assert.True(result.Success);
        Assert.True(result.AckConfirmed);
        Assert.Equal("Status ok", result.Message);
        Assert.Equal("query_status", result.Response?.ReplyTo);
    }

    [Fact]
    public async Task EmptyTcpAck_IsUnconfirmedAndIsNotResent()
    {
        using var listener = StartListener(out var port);
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            _ = await ReadRequest(stream);
            // ACK 없이 연결 종료: 전송됐을 수 있으므로 UDP 재전송을 하면 안 됩니다.
        });

        var sender = new CommandSender(new ReplyHub());
        var result = await sender.SendAsync(
            "127.0.0.1",
            new Dictionary<string, object?> { ["action"] = "immediate_power" },
            port: port);
        await server;

        Assert.True(result.Success);
        Assert.False(result.AckConfirmed);
        Assert.Contains("not resent", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExplicitRequestId_EmptyAckIsCachedOnRepeatedSend()
    {
        using var listener = StartListener(out var port);
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            _ = await ReadRequest(stream);
            // ACK 없이 닫는다.
        });

        var sender = new CommandSender(new ReplyHub());
        var payload = new Dictionary<string, object?>
        {
            ["action"] = "immediate_power",
            ["request_id"] = "req-empty-ack-cached"
        };
        var first = await sender.SendAsync("127.0.0.1", payload, port: port, allowBypass: false);
        await server;
        Assert.True(first.Success);
        Assert.False(first.AckConfirmed);

        // 리스너를 닫아 두 번째 호출이 캐시를 안 쓰면 TCP 실패가 된다.
        listener.Stop();
        var second = await sender.SendAsync("127.0.0.1", payload, port: port, allowBypass: false);
        Assert.True(second.Cached);
        Assert.False(second.AckConfirmed);
        Assert.Contains("(cached)", second.Message, StringComparison.Ordinal);
    }

    private static TcpListener StartListener(out int port)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        port = ((IPEndPoint)listener.LocalEndpoint).Port;
        return listener;
    }

    private static async Task<CommandEnvelope> ReadRequest(NetworkStream stream)
    {
        var buffer = new byte[PowerControllerConstants.MaxAckBytes];
        var read = await stream.ReadAsync(buffer);
        var json = Encoding.UTF8.GetString(buffer, 0, read);
        return JsonSerializer.Deserialize<CommandEnvelope>(json, PowerJson.Options)
               ?? throw new InvalidOperationException("Unparsable request");
    }

    private static async Task Write(NetworkStream stream, CommandEnvelope response)
        => await stream.WriteAsync(Encoding.UTF8.GetBytes(PowerJson.Serialize(response)));
}
