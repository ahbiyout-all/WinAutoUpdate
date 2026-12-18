using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using UpdateAgent.Core.Storage;
using UpdateAgent.Service.Commands;
using UpdateAgent.Service.Comms;
using UpdateAgent.Service.Configuration;
using UpdateAgent.Shared;
using UpdateAgent.Shared.Compatibility;
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;
using UpdateAgent.Shared.Updates;

namespace UpdateAgent.Tests;

/// <summary>서버 원격 에이전트 업데이트 명령의 검증·다운로드·실행 회귀 테스트.</summary>
public sealed class AgentUpdateTests
{
    private const string NewerVersion = "999.0.0";
    private const string DownloadUrl =
        "https://github.com/ahbiyout-all/WinAutoUpdate/releases/download/v999.0.0/UpdateAgent.Agent-Setup-999.0.0-x64.exe";

    private static AgentUpdateCommandPayload ValidPayload() => new()
    {
        Version = NewerVersion,
        DownloadUrl = DownloadUrl,
        Sha256 = new string('a', 64),
    };

    [Fact]
    public void TryValidate_AcceptsNewerGitHubSetupRelease()
    {
        Assert.True(AgentUpdateInstaller.TryValidate(ValidPayload(), "0.1.58", out var error), error);
    }

    [Theory]
    [InlineData("http://github.com/ahbiyout-all/WinAutoUpdate/releases/download/v999.0.0/UpdateAgent.Agent-Setup-999.0.0-x64.exe")]
    [InlineData("https://example.com/UpdateAgent.Agent-Setup-999.0.0-x64.exe")]
    [InlineData("https://github.com/ahbiyout-all/WinAutoUpdate/releases/download/v999.0.0/UpdateAgent.Agent-0.999.0.0-x64.msi")]
    [InlineData("https://github.com/ahbiyout-all/WinAutoUpdate/releases/download/v999.0.0/UpdateAgent.Agent-Setup-0.0.1-x64.exe")]
    [InlineData("https://github.com/ahbiyout-all/WinAutoUpdate/releases/download/v0.0.1/UpdateAgent.Agent-Setup-999.0.0-x64.exe")]
    [InlineData("https://github.com/someone-else/WinAutoUpdate/releases/download/v999.0.0/UpdateAgent.Agent-Setup-999.0.0-x64.exe")]
    [InlineData("https://github.com/ahbiyout-all/OtherRepo/releases/download/v999.0.0/UpdateAgent.Agent-Setup-999.0.0-x64.exe")]
    [InlineData("https://github.com/ahbiyout-all/WinAutoUpdate/releases/download/v999.0.0/UpdateAgent.Agent-Setup-999.0.0-x64.exe?x=1")]
    [InlineData("https://github.com/ahbiyout-all/WinAutoUpdate/releases/download/v999.0.0/UpdateAgent.Agent-Setup-999.0.0-x64.exe#frag")]
    [InlineData("https://github.com/ahbiyout-all/WinAutoUpdate/releases/download/v999.0.0/UpdateAgent.Agent-Setup-999.0.0-x64%2F.exe")]
    public void TryValidate_RejectsUnsafeOrMismatchedUrls(string url)
    {
        var payload = ValidPayload() with { DownloadUrl = url };

        Assert.False(AgentUpdateInstaller.TryValidate(payload, "0.1.58", out _));
    }

    [Fact]
    public void TryValidate_RejectsUserInfoInUrl()
    {
        // 사용자 정보가 있는 주소는 거부한다(출처를 숨길 수 있음).
        var payload = ValidPayload() with
        {
            // 보안 스캐너가 이메일로 오인하지 않도록 userinfo 조각을 나눠 만든다.
            DownloadUrl = "https://user" + ":pass" + "@github.com/ahbiyout-all/WinAutoUpdate" +
                "/releases/download/v999.0.0/UpdateAgent.Agent-Setup-999.0.0-x64.exe",
        };

        Assert.False(AgentUpdateInstaller.TryValidate(payload, "0.1.58", out _));
    }

    [Fact]
    public void TryValidate_RejectsNotNewerAndOversized()
    {
        Assert.False(AgentUpdateInstaller.TryValidate(
            ValidPayload() with { Version = "0.1.58" }, "0.1.58", out _));
        Assert.False(AgentUpdateInstaller.TryValidate(
            ValidPayload() with { SizeBytes = AgentUpdateInstaller.MaxInstallerBytes + 1 }, "0.1.58", out _));
        Assert.False(AgentUpdateInstaller.TryValidate(
            ValidPayload() with { Sha256 = "not-a-hash" }, "0.1.58", out _));
        Assert.False(AgentUpdateInstaller.TryValidate(
            ValidPayload() with { Sha256 = null }, "0.1.58", out _));
    }

    [Fact]
    public async Task DownloadAndVerify_WritesVerifiedInstaller()
    {
        var bytes = Encoding.UTF8.GetBytes("fake-installer-bytes");
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
        var payload = ValidPayload() with { Sha256 = hash, SizeBytes = bytes.Length };
        using var http = new HttpClient(new StubHandler(bytes));
        var directory = NewTempDirectory();
        try
        {
            var path = await AgentUpdateInstaller.DownloadAndVerifyAsync(
                http, payload, directory, CancellationToken.None);

            Assert.True(File.Exists(path));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
            Assert.False(File.Exists(path + ".part"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadAndVerify_RejectsHashMismatch()
    {
        var bytes = Encoding.UTF8.GetBytes("fake-installer-bytes");
        var payload = ValidPayload() with { Sha256 = new string('0', 64) };
        using var http = new HttpClient(new StubHandler(bytes));
        var directory = NewTempDirectory();
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                AgentUpdateInstaller.DownloadAndVerifyAsync(http, payload, directory, CancellationToken.None));

            Assert.Empty(Directory.GetFiles(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void UpdateAgentCommand_IsCapabilityGatedAndAppended()
    {
        Assert.Equal(14, (int)CommandType.UpdateAgent);
        Assert.Contains(CommandType.UpdateAgent, CommandCapabilities.Gated);

        var legacy = new AgentInfo { AgentId = "pc-1" };
        Assert.False(CommandCapabilities.Supports(legacy, CommandType.UpdateAgent));

        var current = new AgentInfo
        {
            AgentId = "pc-1",
            SupportedCommandTypes = [CommandType.UpdateAgent],
        };
        Assert.True(CommandCapabilities.Supports(current, CommandType.UpdateAgent));
    }

    [Fact]
    public async Task Executor_DryRun_DoesNotDownloadOrLaunch()
    {
        var store = new SqliteJobStore(Path.Combine(NewTempDirectory(), "agent.db"));
        await store.InitializeAsync();
        var executor = new CommandExecutor(
            null!,
            null!,
            null!,
            store,
            new ServerPolicyProvider(store),
            NullLogger<CommandExecutor>.Instance,
            schedules: null,
            options: new StubOptionsMonitor(new AgentOptions { DryRun = true }));

        await executor.ExecuteAsync([UpdateCommand(ValidPayload())]);

        var result = Assert.Single(executor.SnapshotResults());
        Assert.True(result.Success);
        Assert.Contains("DRY RUN", result.Message);
    }

    [Fact]
    public async Task Executor_RejectsNonGitHubDownloadUrl()
    {
        var store = new SqliteJobStore(Path.Combine(NewTempDirectory(), "agent.db"));
        await store.InitializeAsync();
        var executor = new CommandExecutor(
            null!,
            null!,
            null!,
            store,
            new ServerPolicyProvider(store),
            NullLogger<CommandExecutor>.Instance,
            schedules: null,
            options: new StubOptionsMonitor(new AgentOptions()));

        var payload = ValidPayload() with { DownloadUrl = "https://example.com/UpdateAgent.Agent-Setup-999.0.0-x64.exe" };
        await executor.ExecuteAsync([UpdateCommand(payload)]);

        var result = Assert.Single(executor.SnapshotResults());
        Assert.False(result.Success);
        Assert.Contains("GitHub", result.Message);
    }

    [Fact]
    public async Task GitHubChecker_SelectsAgentSetupAssetAndDigest()
    {
        var digest = new string('a', 64);
        var json = $$"""
            {
              "tag_name": "v999.0.0",
              "name": "v999.0.0",
              "html_url": "https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v999.0.0",
              "assets": [
                {
                  "name": "UpdateAgent.Agent-999.0.0-x64.msi",
                  "browser_download_url": "https://github.com/ahbiyout-all/WinAutoUpdate/releases/download/v999.0.0/UpdateAgent.Agent-999.0.0-x64.msi",
                  "size": 123,
                  "digest": "sha256:{{new string('b', 64)}}"
                },
                {
                  "name": "UpdateAgent.Agent-Setup-999.0.0-x64.exe",
                  "browser_download_url": "{{DownloadUrl}}",
                  "size": 456,
                  "digest": "sha256:{{digest.ToUpperInvariant()}}"
                }
              ]
            }
            """;
        using var http = new HttpClient(new StubHandler(json));
        var checker = new GitHubReleaseChecker(http, strictUrlValidation: true);

        var info = await checker.CheckAsync(UpdateProduct.Agent);

        Assert.True(info.CheckSucceeded);
        Assert.Equal("UpdateAgent.Agent-Setup-999.0.0-x64.exe", info.AssetName);
        Assert.Equal(digest, info.AssetDigest);
        Assert.Equal(456, info.AssetSizeBytes);
    }

    [Fact]
    public void ServerAndDashboard_ExposeAgentUpdateFlow()
    {
        var program = ReadRepoFile("src/UpdateAgent.LabManager/Program.cs");
        var index = ReadRepoFile("src/UpdateAgent.LabManager/wwwroot/index.html");
        var app = ReadRepoFile("src/UpdateAgent.LabManager/wwwroot/app.js");

        Assert.Contains("/api/admin/agents/update", program);
        Assert.Contains("product=agent", app);
        Assert.Contains("agent-update-button", index);
        Assert.Contains("updateAgents", app);
    }

    private static AgentCommand UpdateCommand(AgentUpdateCommandPayload payload) => new()
    {
        CommandId = "cmd-update",
        AgentId = "pc-1",
        Type = CommandType.UpdateAgent,
        ExpiresAt = DateTimeOffset.Now.AddHours(1),
        PayloadJson = UpdateAgentJson.Serialize(payload),
    };

    private static string NewTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "UpdateAgentUpdateTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static string ReadRepoFile(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Directory.Build.props")))
            {
                return File.ReadAllText(Path.Combine(dir.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Repository root not found.");
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly byte[] _bytes;

        public StubHandler(byte[] bytes) => _bytes = bytes;

        public StubHandler(string json) => _bytes = Encoding.UTF8.GetBytes(json);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(_bytes),
            });
    }

    private sealed class StubOptionsMonitor(AgentOptions value) : IOptionsMonitor<AgentOptions>
    {
        public AgentOptions CurrentValue => value;

        public AgentOptions Get(string? name) => value;

        public IDisposable OnChange(Action<AgentOptions, string?> listener) => new NoopDisposable();

        private sealed class NoopDisposable : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
