using System;
using System.IO;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using UpdateAgent.Core.Comms;
using UpdateAgent.Service.Comms;
using UpdateAgent.Service.Configuration;
using UpdateAgent.Shared;

namespace UpdateAgent.Tests;

/// <summary>
/// 에이전트 시작 시 서버 주소가 없으면 같은 교실 네트워크에서 LabManager를
/// 자동 탐색해 agent.json에 저장하는 기능을 검증한다.
/// </summary>
public sealed class LabManagerAutoDiscoveryTests
{
    [Fact]
    public async Task TryAutoDiscover_SkipsWhenUrlAlreadyConfigured()
    {
        var configPath = NewTempConfigPath();
        try
        {
            var store = new AgentServerConfigStore(configPath);
            var options = StubOptions(new AgentOptions
            {
                LabManagerUrl = "http://192.168.0.10:5080",
                CheckInEnabled = true,
            });
            var service = new LabManagerAutoDiscoveryService(store, options, NullLogger<LabManagerAutoDiscoveryService>.Instance);

            var result = await service.TryAutoDiscoverAsync();

            Assert.False(result);
        }
        finally
        {
            DeleteConfig(configPath);
        }
    }

    [Fact]
    public async Task TryAutoDiscover_SkipsWhenCheckInDisabled()
    {
        var configPath = NewTempConfigPath();
        try
        {
            var store = new AgentServerConfigStore(configPath);
            var options = StubOptions(new AgentOptions
            {
                LabManagerUrl = "",
                CheckInEnabled = false,
            });
            var service = new LabManagerAutoDiscoveryService(store, options, NullLogger<LabManagerAutoDiscoveryService>.Instance);

            var result = await service.TryAutoDiscoverAsync();

            Assert.False(result);
        }
        finally
        {
            DeleteConfig(configPath);
        }
    }

    [Fact]
    public async Task TryAutoDiscover_SavesDiscoveredServer()
    {
        var configPath = NewTempConfigPath();
        try
        {
            // 서버 URL이 없고 CheckInEnabled가 true인 상태
            var store = new AgentServerConfigStore(configPath);
            var options = StubOptions(new AgentOptions
            {
                LabManagerUrl = "",
                CheckInEnabled = true,
            });
            var service = new LabManagerAutoDiscoveryService(store, options, NullLogger<LabManagerAutoDiscoveryService>.Instance);

            // 테스트 환경에는 LabManager가 실행되지 않으므로 후보가 없어 false를 반환해야 한다.
            // (실제 배포 환경에서는 같은 서브넷의 LabManager를 찾는다.)
            var result = await service.TryAutoDiscoverAsync();

            Assert.False(result);
            // agent.json에는 아무것도 저장되지 않아야 한다.
            if (File.Exists(configPath))
            {
                var text = File.ReadAllText(configPath);
                var doc = JsonDocument.Parse(text);
                var agent = doc.RootElement.GetProperty("Agent");
                Assert.False(agent.TryGetProperty("LabManagerUrl", out var urlEl) &&
                    !string.IsNullOrWhiteSpace(urlEl.GetString()));
            }
        }
        finally
        {
            DeleteConfig(configPath);
        }
    }

    [Fact]
    public void DefaultPorts_Includes5080To5084()
    {
        var ports = LabManagerDiscovery.DefaultPorts;
        Assert.Contains(5080, ports);
        Assert.Contains(5081, ports);
        Assert.Contains(5082, ports);
        Assert.Contains(5083, ports);
        Assert.Contains(5084, ports);
    }

    [Fact]
    public async Task TryAutoDiscover_SavesDiscoveredCandidate()
    {
        var configPath = NewTempConfigPath();
        try
        {
            var store = new AgentServerConfigStore(configPath);
            var options = StubOptions(new AgentOptions
            {
                LabManagerUrl = "",
                CheckInEnabled = true,
            });
            var candidate = new LabManagerDiscoveryCandidate(
                "http://192.168.0.10:5080",
                IPAddress.Parse("192.168.0.10"),
                5080,
                "0.1.115",
                "기본");
            var service = new LabManagerAutoDiscoveryService(
                store,
                options,
                NullLogger<LabManagerAutoDiscoveryService>.Instance,
                (port, ct) => Task.FromResult(
                    new LabManagerDiscoveryResult([candidate], ScannedAddressCount: 253, [])));

            var result = await service.TryAutoDiscoverAsync();

            Assert.True(result);
            var text = File.ReadAllText(configPath);
            Assert.Contains("192.168.0.10:5080", text);
            Assert.Contains("\"CheckInEnabled\": true", text);
        }
        finally
        {
            DeleteConfig(configPath);
        }
    }

    [Fact]
    public async Task TryAutoDiscover_ReturnsFalseWhenDiscoveryFails()
    {
        var configPath = NewTempConfigPath();
        try
        {
            var store = new AgentServerConfigStore(configPath);
            var options = StubOptions(new AgentOptions
            {
                LabManagerUrl = "",
                CheckInEnabled = true,
            });
            var service = new LabManagerAutoDiscoveryService(
                store,
                options,
                NullLogger<LabManagerAutoDiscoveryService>.Instance,
                (port, ct) => throw new IOException("테스트 탐색 실패"));

            // 탐색 예외는 서비스 시작을 막지 않고 false로 흡수된다.
            Assert.False(await service.TryAutoDiscoverAsync());
            Assert.False(File.Exists(configPath));
        }
        finally
        {
            DeleteConfig(configPath);
        }
    }

    [Fact]
    public void ShouldIncludeSubnet_ExcludesVirtualAdaptersByDefault()
    {
        // 기본: 게이트웨이가 있는 실제 인터페이스만 포함.
        Assert.True(LabManagerDiscovery.ShouldIncludeSubnet(hasGateway: true, includeVirtualAdapters: false));
        Assert.False(LabManagerDiscovery.ShouldIncludeSubnet(hasGateway: false, includeVirtualAdapters: false));
        // 옵션 켜짐: 가상 어댑터(게이트웨이 없음)도 포함.
        Assert.True(LabManagerDiscovery.ShouldIncludeSubnet(hasGateway: false, includeVirtualAdapters: true));
        Assert.True(LabManagerDiscovery.ShouldIncludeSubnet(hasGateway: true, includeVirtualAdapters: true));
    }

    [Fact]
    public void IsPrivateIPv4_RecognizesPrivateRanges()
    {
        Assert.True(LabManagerDiscovery.IsPrivateIPv4(System.Net.IPAddress.Parse("10.0.0.1")));
        Assert.True(LabManagerDiscovery.IsPrivateIPv4(System.Net.IPAddress.Parse("172.16.0.1")));
        Assert.True(LabManagerDiscovery.IsPrivateIPv4(System.Net.IPAddress.Parse("172.31.255.254")));
        Assert.True(LabManagerDiscovery.IsPrivateIPv4(System.Net.IPAddress.Parse("192.168.0.1")));
        Assert.False(LabManagerDiscovery.IsPrivateIPv4(System.Net.IPAddress.Parse("8.8.8.8")));
        Assert.False(LabManagerDiscovery.IsPrivateIPv4(System.Net.IPAddress.Parse("127.0.0.1")));
    }

    private static IOptionsMonitor<AgentOptions> StubOptions(AgentOptions value) =>
        new StubOptionsMonitor(value);

    private static string NewTempConfigPath()
    {
        var dir = Path.Combine(Path.GetTempPath(), "UpdateAgentDiscoveryTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "agent.json");
    }

    private static void DeleteConfig(string path)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch { }
    }

    private sealed class StubOptionsMonitor(AgentOptions value) : IOptionsMonitor<AgentOptions>
    {
        public AgentOptions CurrentValue => value;
        public AgentOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<AgentOptions, string?> listener) => null;
    }
}
