using System.Net;
using System.Net.Sockets;
using System.Text;
using UpdateAgent.Core.Comms;

namespace UpdateAgent.Tests;

/// <summary>같은 교실 LabManager 자동 검색의 주소 계산·헬스 검증 회귀 테스트.</summary>
public sealed class LabManagerDiscoveryTests
{
    [Fact]
    public void DefaultPorts_CoverAllClassroomPresets()
    {
        Assert.Equal(new[] { 5080, 5081, 5082, 5083, 5084 }, LabManagerDiscovery.DefaultPorts);
    }

    [Fact]
    public void BuildPorts_PutsConfiguredPortFirstAndDeduplicates()
    {
        Assert.Equal(
            new[] { 5090, 5080, 5081, 5082, 5083, 5084 },
            LabManagerDiscovery.BuildPorts(5090));
        Assert.Equal(
            new[] { 5080, 5081, 5082, 5083, 5084 },
            LabManagerDiscovery.BuildPorts(5080));
        Assert.Equal(
            new[] { 5080, 5081, 5082, 5083, 5084 },
            LabManagerDiscovery.BuildPorts(null));
    }

    [Theory]
    [InlineData("10.0.0.1", true)]
    [InlineData("172.16.5.4", true)]
    [InlineData("172.31.255.254", true)]
    [InlineData("192.168.0.10", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("169.254.10.20", false)]
    public void IsPrivateIPv4_OnlyAllowsPrivateRanges(string text, bool expected)
    {
        Assert.Equal(expected, LabManagerDiscovery.IsPrivateIPv4(IPAddress.Parse(text)));
    }

    [Fact]
    public void BuildScanAddresses_ExcludesNetworkBroadcastAndOwnAddress()
    {
        var own = IPAddress.Parse("192.168.10.1");
        var addresses = LabManagerDiscovery.BuildScanAddresses(
            [new LabManagerDiscovery.DiscoverySubnet(own, 30)],
            maxHostsPerSubnet: 4094,
            maxTotalHosts: 4094,
            out var skipped);

        Assert.Empty(skipped);
        Assert.Equal(new[] { IPAddress.Parse("192.168.10.2") }, addresses);
    }

    [Fact]
    public void BuildScanAddresses_LimitsHugeSubnetsAndTotal()
    {
        var addresses = LabManagerDiscovery.BuildScanAddresses(
            [
                new LabManagerDiscovery.DiscoverySubnet(IPAddress.Parse("10.0.0.1"), 16),
                new LabManagerDiscovery.DiscoverySubnet(IPAddress.Parse("192.168.1.10"), 24),
                new LabManagerDiscovery.DiscoverySubnet(IPAddress.Parse("192.168.2.10"), 24),
            ],
            maxHostsPerSubnet: 300,
            maxTotalHosts: 300,
            out var skipped);

        Assert.Contains("10.0.0.1/16", skipped);
        Assert.Equal(300, addresses.Count);
        Assert.Contains(IPAddress.Parse("192.168.1.1"), addresses);
        Assert.Contains(IPAddress.Parse("192.168.1.254"), addresses);
        Assert.DoesNotContain(IPAddress.Parse("192.168.1.10"), addresses);
        Assert.DoesNotContain(IPAddress.Parse("192.168.1.0"), addresses);
        Assert.DoesNotContain(IPAddress.Parse("192.168.1.255"), addresses);
    }

    [Theory]
    [InlineData(
        """{"status":"ok","product":"UpdateAgent","version":"0.1.97","port":5080,"portPreset":"교실 A · 5080"}""",
        true)]
    [InlineData(
        """{"status":"ok","product":"UpdateAgent","version":"0.1.97"}""",
        true)]
    [InlineData(
        """{"status":"error","product":"UpdateAgent","version":"0.1.97"}""",
        false)]
    [InlineData(
        """{"status":"ok","product":"Other","version":"0.1.97"}""",
        false)]
    [InlineData(
        """{"status":"ok","product":"UpdateAgent","version":""}""",
        false)]
    [InlineData(
        """{"status":"ok","product":"UpdateAgent","version":"0.1.97","port":5081}""",
        false)]
    [InlineData("""not-json""", false)]
    public void IsHealthyPayload_RequiresProductStatusVersionAndPort(string json, bool expected)
    {
        Assert.Equal(
            expected,
            LabManagerDiscovery.IsHealthyPayload(json, 5080, out var version, out var portLabel));

        if (expected)
        {
            Assert.False(string.IsNullOrWhiteSpace(version));
            Assert.False(string.IsNullOrWhiteSpace(portLabel));
        }
    }

    [Fact]
    public async Task ProbeAsync_ReturnsOnlyEndpointsWithMatchingHealth()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var good = StartHttpServer(
            port => $$"""{"status":"ok","product":"UpdateAgent","version":"0.1.97","port":{{port}},"portPreset":"테스트 서버"}""",
            cts.Token);
        var wrongProduct = StartHttpServer(
            port => $$"""{"status":"ok","product":"Other","version":"0.1.97","port":{{port}}}""",
            cts.Token);
        try
        {
            var candidates = await LabManagerDiscovery.ProbeAsync(
                [IPAddress.Loopback],
                [good.Port, wrongProduct.Port],
                cts.Token);

            var candidate = Assert.Single(candidates);
            Assert.Equal($"http://127.0.0.1:{good.Port}", candidate.BaseUrl);
            Assert.Equal(good.Port, candidate.Port);
            Assert.Equal("0.1.97", candidate.Version);
            Assert.Equal("테스트 서버", candidate.PortLabel);
        }
        finally
        {
            cts.Cancel();
            good.Listener.Stop();
            wrongProduct.Listener.Stop();
        }
    }

    [Fact]
    public async Task ProbeAsync_ReturnsEmptyWhenNoListenerIsOpen()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var candidates = await LabManagerDiscovery.ProbeAsync(
            [IPAddress.Loopback],
            [port],
            CancellationToken.None);

        Assert.Empty(candidates);
    }

    private static TestServer StartHttpServer(
        Func<int, string> payloadFactory,
        CancellationToken cancellationToken)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Task.Run(async () =>
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(cancellationToken);
                }
                catch
                {
                    return;
                }

                _ = Task.Run(async () =>
                {
                    using (client)
                    {
                        try
                        {
                            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
                                cancellationToken);
                            timeout.CancelAfter(TimeSpan.FromSeconds(2));
                            var request = new byte[1024];
                            var read = await client.GetStream().ReadAsync(request, timeout.Token);
                            // TCP 포트 확인은 요청 없이 연결을 닫는다.
                            if (read <= 0) return;

                            var json = Encoding.UTF8.GetBytes(payloadFactory(port));
                            var header = Encoding.ASCII.GetBytes(
                                "HTTP/1.1 200 OK\r\n" +
                                "Content-Type: application/json; charset=utf-8\r\n" +
                                $"Content-Length: {json.Length}\r\n" +
                                "Connection: close\r\n\r\n");
                            var stream = client.GetStream();
                            await stream.WriteAsync(header, timeout.Token);
                            await stream.WriteAsync(json, timeout.Token);
                        }
                        catch
                        {
                            // 테스트 서버 종료/포트 확인 연결은 무시한다.
                        }
                    }
                }, CancellationToken.None);
            }
        }, CancellationToken.None);

        return new TestServer(listener, port);
    }

    private sealed record TestServer(TcpListener Listener, int Port);
}
