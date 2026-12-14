using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using UpdateAgent.Core.Storage;
using UpdateAgent.Guards;
using UpdateAgent.Service.Commands;
using UpdateAgent.Service.Comms;
using UpdateAgent.Service.Configuration;
using UpdateAgent.Shared;
using UpdateAgent.Shared.Serialization;

namespace UpdateAgent.Tests;

/// <summary>
/// 셀프 업데이트를 "설치 시작"이 아니라 "재시작 후 버전 확인"으로 확정하는 규칙을 고정한다.
/// 설치가 실패했는데 서버에 성공으로 남는 문제를 막는다.
/// </summary>
public sealed class SelfUpdateResultConfirmationTests
{
    [Fact]
    public void Resolve_SucceedsWhenVersionMatchesTarget()
    {
        var pending = Pending("0.1.100", attempts: 1);

        var outcome = SelfUpdateResolver.Resolve(
            "0.1.100", pending, installerRunning: false, UtcClock.Now, out var message);

        Assert.Equal(SelfUpdateOutcome.Succeeded, outcome);
        Assert.Contains("완료", message);
    }

    [Fact]
    public void Resolve_VersionComparisonIgnoresPrefixAndMetadata()
    {
        Assert.True(SelfUpdateResolver.VersionsEqual("v0.1.100", "0.1.100"));
        Assert.True(SelfUpdateResolver.VersionsEqual("0.1.100+abc123", "0.1.100"));
        Assert.False(SelfUpdateResolver.VersionsEqual("0.1.100", "0.1.101"));
        Assert.False(SelfUpdateResolver.VersionsEqual(null, "0.1.100"));
    }

    [Fact]
    public void Resolve_WaitsWhileInstallerIsRunning()
    {
        var pending = Pending("0.2.0", attempts: 1);

        var outcome = SelfUpdateResolver.Resolve(
            "0.1.99", pending, installerRunning: true, pending.StartedAt.AddMinutes(5), out _);

        Assert.Equal(SelfUpdateOutcome.Pending, outcome);
    }

    [Fact]
    public void Resolve_WaitsDuringStartupGrace()
    {
        var pending = Pending("0.2.0", attempts: 1);

        var outcome = SelfUpdateResolver.Resolve(
            "0.1.99", pending, installerRunning: false,
            pending.StartedAt + TimeSpan.FromSeconds(10), out _);

        Assert.Equal(SelfUpdateOutcome.Pending, outcome);
    }

    [Fact]
    public void Resolve_FailsWhenInstallerEndedAndVersionUnchanged()
    {
        var pending = Pending("0.2.0", attempts: 1);

        var outcome = SelfUpdateResolver.Resolve(
            "0.1.99", pending, installerRunning: false,
            pending.StartedAt.AddMinutes(5), out var message);

        Assert.Equal(SelfUpdateOutcome.Failed, outcome);
        Assert.Contains("0.1.99", message);
        Assert.Contains("0.2.0", message);
    }

    [Fact]
    public void Resolve_FailsAfterTimeoutEvenIfInstallerStillRuns()
    {
        var pending = Pending("0.2.0", attempts: 1);

        var outcome = SelfUpdateResolver.Resolve(
            "0.1.99", pending, installerRunning: true,
            pending.StartedAt + SelfUpdateResolver.Timeout + TimeSpan.FromSeconds(1),
            out var message);

        Assert.Equal(SelfUpdateOutcome.Failed, outcome);
        Assert.Contains("30분", message);
    }

    [Fact]
    public void PendingState_RoundTripsThroughJson()
    {
        var pending = Pending("0.2.0", attempts: 2);
        var parsed = UpdateAgentJson.Deserialize<PendingSelfUpdate>(
            UpdateAgentJson.Serialize(pending));

        Assert.NotNull(parsed);
        Assert.Equal(pending.CommandId, parsed!.CommandId);
        Assert.Equal(pending.AgentId, parsed.AgentId);
        Assert.Equal(pending.TargetVersion, parsed.TargetVersion);
        Assert.Equal(pending.InstallerPath, parsed.InstallerPath);
        Assert.Equal(2, parsed.Attempts);
    }

    [Fact]
    public void VerifyFileHash_RejectsFileChangedAfterDownload()
    {
        var directory = NewTempDirectory();
        var path = Path.Combine(directory, "setup.exe");
        try
        {
            var original = Encoding.UTF8.GetBytes("verified-installer");
            File.WriteAllBytes(path, original);
            var hash = Convert.ToHexString(SHA256.HashData(original)).ToLowerInvariant();

            AgentUpdateInstaller.VerifyFileHash(path, hash);

            File.WriteAllBytes(path, Encoding.UTF8.GetBytes("tampered-installer"));
            Assert.Throws<InvalidOperationException>(
                () => AgentUpdateInstaller.VerifyFileHash(path, hash));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void PruneUpdateLogs_KeepsNewestAndIgnoresServiceLogs()
    {
        var directory = NewTempDirectory();
        try
        {
            var baseTime = new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);
            for (var i = 0; i < 15; i++)
            {
                var path = Path.Combine(directory, $"agent-update-0.1.{i}.log");
                File.WriteAllText(path, "log");
                File.SetLastWriteTimeUtc(path, baseTime.AddMinutes(i));
            }
            // Serilog 서비스 로그는 대상이 아니다.
            var serviceLog = Path.Combine(directory, "service-20261214.log");
            File.WriteAllText(serviceLog, "log");

            var deleted = AgentUpdateInstaller.PruneUpdateLogs(directory, keepNewest: 10);

            Assert.Equal(5, deleted);
            Assert.Equal(11, Directory.GetFiles(directory).Length);
            Assert.True(File.Exists(Path.Combine(directory, "agent-update-0.1.14.log")));
            Assert.False(File.Exists(Path.Combine(directory, "agent-update-0.1.4.log")));
            Assert.True(File.Exists(serviceLog));
            Assert.Equal(0, AgentUpdateInstaller.PruneUpdateLogs(
                Path.Combine(directory, "missing")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void PruneInstallers_KeepsPendingAndNewestFiles()
    {
        var directory = NewTempDirectory();
        try
        {
            var baseTime = new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);
            var paths = Enumerable.Range(0, 5)
                .Select(i => Path.Combine(directory, $"UpdateAgent.Agent-Setup-0.1.{i}-x64.exe"))
                .ToList();
            for (var i = 0; i < paths.Count; i++)
            {
                File.WriteAllText(paths[i], "installer");
                File.SetLastWriteTimeUtc(paths[i], baseTime.AddMinutes(i));
            }
            // 진행 중인 설치 파일은 가장 오래됐어도 남긴다.
            var keep = paths[0];

            var deleted = AgentUpdateInstaller.PruneInstallers(directory, keep, keepNewest: 2);

            Assert.Equal(2, deleted);
            Assert.True(File.Exists(keep));
            Assert.True(File.Exists(paths[4]));
            Assert.True(File.Exists(paths[3]));
            Assert.False(File.Exists(paths[1]));
            Assert.False(File.Exists(paths[2]));
            // 없는 폴더는 조용히 0을 돌려준다.
            Assert.Equal(0, AgentUpdateInstaller.PruneInstallers(
                Path.Combine(directory, "missing"), null));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Initialize_ConfirmsSuccessfulSelfUpdate()
    {
        var directory = NewTempDirectory();
        try
        {
            var store = new SqliteJobStore(Path.Combine(directory, "agent.db"));
            await store.InitializeAsync();
            await SavePendingAsync(
                store,
                Pending(UpdateAgentConstants.AgentVersion, attempts: 1));

            var executor = NewExecutor(store);
            await executor.InitializeAsync();

            var result = Assert.Single(executor.SnapshotResults());
            Assert.True(result.Success);
            Assert.Equal("cmd-self-update", result.CommandId);
            Assert.Contains("완료", result.Message);
            Assert.True(string.IsNullOrWhiteSpace(
                await store.GetSettingAsync(CommandExecutor.PendingSelfUpdateSettingKey)));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Initialize_ReportsFailedSelfUpdateWhenVersionUnchanged()
    {
        var directory = NewTempDirectory();
        try
        {
            var store = new SqliteJobStore(Path.Combine(directory, "agent.db"));
            await store.InitializeAsync();
            await SavePendingAsync(
                store,
                Pending("999.0.0", attempts: 1, startedAt: UtcClock.Now.AddMinutes(-10)));

            var executor = NewExecutor(store);
            await executor.InitializeAsync();

            var result = Assert.Single(executor.SnapshotResults());
            Assert.False(result.Success);
            Assert.Contains("버전이 바뀌지 않았습니다", result.Message);
            Assert.True(string.IsNullOrWhiteSpace(
                await store.GetSettingAsync(CommandExecutor.PendingSelfUpdateSettingKey)));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    private static PendingSelfUpdate Pending(
        string targetVersion,
        int attempts,
        DateTimeOffset? startedAt = null) => new()
    {
        CommandId = "cmd-self-update",
        AgentId = "pc-1",
        TargetVersion = targetVersion,
        StartedAt = startedAt ?? UtcClock.Now,
        Attempts = attempts,
        InstallerPath = Path.Combine(
            Path.GetTempPath(), $"UpdateAgent.Agent-Setup-{targetVersion}-x64.exe"),
    };

    private static CommandExecutor NewExecutor(IJobStore store) => new(
        null!,
        null!,
        null!,
        store,
        new ServerPolicyProvider(store),
        NullLogger<CommandExecutor>.Instance);

    private static Task SavePendingAsync(IJobStore store, PendingSelfUpdate pending) =>
        store.SetSettingAsync(
            CommandExecutor.PendingSelfUpdateSettingKey,
            UpdateAgentJson.Serialize(pending));

    private static string NewTempDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(), "UpdateAgentSelfUpdateTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
