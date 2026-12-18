using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using UpdateAgent.Core.Storage;
using UpdateAgent.Guards;
using UpdateAgent.Service.Commands;
using UpdateAgent.Service.Comms;
using UpdateAgent.Service.Configuration;
using UpdateAgent.Shared;
using UpdateAgent.Shared.Models;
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
    public void Resolve_VersionMatchWinsOverInstallerRunning()
    {
        // 설치 프로그램이 아직 실행 중이어도 버전이 대상과 같으면 성공으로 확정한다.
        var pending = Pending("0.1.100", attempts: 1);

        var outcome = SelfUpdateResolver.Resolve(
            "0.1.100", pending, installerRunning: true, UtcClock.Now, out _);

        Assert.Equal(SelfUpdateOutcome.Succeeded, outcome);
    }

    [Fact]
    public void PruneInstallers_RemovesStalePartFiles()
    {
        var directory = NewTempDirectory();
        try
        {
            var baseTime = new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);
            var newest = Path.Combine(directory, "UpdateAgent.Agent-Setup-0.1.2-x64.exe");
            var second = Path.Combine(directory, "UpdateAgent.Agent-Setup-0.1.1-x64.exe");
            var stalePart = Path.Combine(directory, "UpdateAgent.Agent-Setup-0.1.0-x64.exe.part");
            foreach (var (path, minutes) in new[] { (newest, 3), (second, 2), (stalePart, 1) })
            {
                File.WriteAllText(path, "x");
                File.SetLastWriteTimeUtc(path, baseTime.AddMinutes(minutes));
            }

            var deleted = AgentUpdateInstaller.PruneInstallers(directory, keepPath: null, keepNewest: 2);

            Assert.Equal(1, deleted);
            Assert.False(File.Exists(stalePart));
            Assert.True(File.Exists(newest));
            Assert.True(File.Exists(second));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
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
    public void Resolve_StartupGraceBoundary()
    {
        var pending = Pending("0.2.0", attempts: 1);

        // 유예 시간 직전은 아직 대기
        var justInside = SelfUpdateResolver.Resolve(
            "0.1.99", pending, installerRunning: false,
            pending.StartedAt + SelfUpdateResolver.StartupGrace - TimeSpan.FromMilliseconds(1),
            out _);
        Assert.Equal(SelfUpdateOutcome.Pending, justInside);

        // 정확히 유예 시간이 되면(설치 프로그램 종료·버전 미변경) 실패로 확정
        var atBoundary = SelfUpdateResolver.Resolve(
            "0.1.99", pending, installerRunning: false,
            pending.StartedAt + SelfUpdateResolver.StartupGrace,
            out _);
        Assert.Equal(SelfUpdateOutcome.Failed, atBoundary);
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
    public async Task CheckPendingSelfUpdateOnce_NoPending_ReturnsFalse()
    {
        var directory = NewTempDirectory();
        try
        {
            var store = new SqliteJobStore(Path.Combine(directory, "agent.db"));
            await store.InitializeAsync();
            var executor = NewExecutor(store);

            Assert.False(await executor.CheckPendingSelfUpdateOnceAsync(CancellationToken.None));
            Assert.Empty(executor.SnapshotResults());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task CheckPendingSelfUpdateOnce_WithinGrace_ReturnsTrueWithoutResult()
    {
        var directory = NewTempDirectory();
        try
        {
            var store = new SqliteJobStore(Path.Combine(directory, "agent.db"));
            await store.InitializeAsync();
            // 방금 시작한 설치: 유예 시간 안이라 실패로 단정하면 안 된다.
            await SavePendingAsync(store, Pending("9.9.9", attempts: 1));
            var executor = NewExecutor(store);

            Assert.True(await executor.CheckPendingSelfUpdateOnceAsync(CancellationToken.None));
            Assert.Empty(executor.SnapshotResults());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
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

    [Fact]
    public async Task Watch_RetriesAfterTransientPendingReadFailure()
    {
        var directory = NewTempDirectory();
        CommandExecutor? executor = null;
        try
        {
            var store = new SqliteJobStore(Path.Combine(directory, "agent.db"));
            await store.InitializeAsync();
            var flaky = new FlakyPendingReadStore(
                store,
                firstRead: UpdateAgentJson.Serialize(Pending("9.9.9", attempts: 1)),
                laterRead: UpdateAgentJson.Serialize(
                    Pending(UpdateAgentConstants.AgentVersion, attempts: 1)));

            executor = NewExecutor(flaky);
            executor.SelfUpdateWatchPollInterval = TimeSpan.FromMilliseconds(10);
            await executor.InitializeAsync();

            var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
            while (DateTimeOffset.UtcNow < deadline && executor.SnapshotResults().Count == 0)
            {
                await Task.Delay(20);
            }

            // 저장소 읽기가 한 번 실패해도 루프가 죽지 않고 다음 주기에 결과를 확정해야 한다.
            var result = Assert.Single(executor.SnapshotResults());
            Assert.True(result.Success);
            Assert.Equal("cmd-self-update", result.CommandId);
            Assert.Contains("완료", result.Message);
            Assert.True(flaky.PendingReads >= 3, $"읽기 횟수: {flaky.PendingReads}");
            Assert.True(string.IsNullOrWhiteSpace(
                await store.GetSettingAsync(CommandExecutor.PendingSelfUpdateSettingKey)));
        }
        finally
        {
            // 루프가 아직 DB를 쓰는 중이면 임시 폴더 삭제가 실패할 수 있다(CI에서 간헐 발생).
            // 루프 종료를 먼저 기다린 뒤 정리한다.
            if (executor?.SelfUpdateWatchTask is { } watch)
            {
                try
                {
                    await watch.WaitAsync(TimeSpan.FromSeconds(10));
                }
                catch
                {
                    // 루프 내부 오류는 테스트 본문의 검증 결과로 판단한다.
                }
            }
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            await DeleteDirectoryWithRetryAsync(directory);
        }
    }

    private static async Task DeleteDirectoryWithRetryAsync(string directory)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            try
            {
                if (!Directory.Exists(directory)) return;
                Directory.Delete(directory, recursive: true);
                return;
            }
            catch (IOException)
            {
                // SQLite 연결이 풀에서 정리될 때까지 잠시 기다린다.
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                await Task.Delay(100);
            }
        }
    }

    [Fact]
    public async Task Executor_UpdateAgent_FailsWhenPendingReadFails()
    {
        var directory = NewTempDirectory();
        try
        {
            var store = new SqliteJobStore(Path.Combine(directory, "agent.db"));
            await store.InitializeAsync();
            // PendingSelfUpdateSettingKey 읽기만 항상 실패하게 한다.
            var failing = new AlwaysFailingReadStore(store, CommandExecutor.PendingSelfUpdateSettingKey);

            var executor = NewExecutor(failing);
            var payload = new AgentUpdateCommandPayload
            {
                Version = "999.0.0",
                DownloadUrl =
                    "https://github.com/ahbiyout-all/WinAutoUpdate/releases/download/v999.0.0/" +
                    "UpdateAgent.Agent-Setup-999.0.0-x64.exe",
                Sha256 = new string('a', 64),
            };
            var command = new AgentCommand
            {
                CommandId = "cmd-update",
                AgentId = "pc-1",
                Type = CommandType.UpdateAgent,
                ExpiresAt = DateTimeOffset.Now.AddHours(1),
                PayloadJson = UpdateAgentJson.Serialize(payload),
            };

            await executor.ExecuteAsync([command]);

            var result = Assert.Single(executor.SnapshotResults());
            Assert.False(result.Success);
            Assert.Contains("읽지 못해", result.Message);
            // 기존 pending 상태가 없어도 읽기 실패 자체로 설치를 시작하지 않는다.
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
    public async Task InitializeAsync_DoesNotCrashWhenPendingReadFails()
    {
        var directory = NewTempDirectory();
        try
        {
            var store = new SqliteJobStore(Path.Combine(directory, "agent.db"));
            await store.InitializeAsync();
            var failing = new AlwaysFailingReadStore(store, CommandExecutor.PendingSelfUpdateSettingKey);

            var executor = NewExecutor(failing);
            // 저장소 읽기 오류가 InitializeAsync를 실패시키지 않는다.
            await executor.InitializeAsync();

            // 결과는 추가되지 않아야 한다 (pending을 읽지 못했으므로).
            Assert.Empty(executor.SnapshotResults());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class AlwaysFailingReadStore(
        IJobStore inner,
        string failingKey) : IJobStore
    {
        public Task InitializeAsync(CancellationToken cancellationToken = default) =>
            inner.InitializeAsync(cancellationToken);

        public Task SaveJobAsync(JobDetail detail, CancellationToken cancellationToken = default) =>
            inner.SaveJobAsync(detail, cancellationToken);

        public Task<JobDetail?> GetJobAsync(string jobId, CancellationToken cancellationToken = default) =>
            inner.GetJobAsync(jobId, cancellationToken);

        public Task<JobDetail?> GetActiveJobAsync(string agentId, CancellationToken cancellationToken = default) =>
            inner.GetActiveJobAsync(agentId, cancellationToken);

        public Task<IReadOnlyList<JobSummary>> GetRecentJobsAsync(
            string agentId, int limit = 20, CancellationToken cancellationToken = default) =>
            inner.GetRecentJobsAsync(agentId, limit, cancellationToken);

        public Task<string?> GetSettingAsync(string key, CancellationToken cancellationToken = default)
        {
            if (string.Equals(key, failingKey, StringComparison.Ordinal))
                throw new IOException("테스트 저장소 읽기 실패");
            return inner.GetSettingAsync(key, cancellationToken);
        }

        public Task SetSettingAsync(string key, string value, CancellationToken cancellationToken = default) =>
            inner.SetSettingAsync(key, value, cancellationToken);
    }

    private sealed class FlakyPendingReadStore(
        IJobStore inner,
        string firstRead,
        string laterRead) : IJobStore
    {
        private int _pendingReads;

        public int PendingReads => Volatile.Read(ref _pendingReads);

        public Task InitializeAsync(CancellationToken cancellationToken = default) =>
            inner.InitializeAsync(cancellationToken);

        public Task SaveJobAsync(JobDetail detail, CancellationToken cancellationToken = default) =>
            inner.SaveJobAsync(detail, cancellationToken);

        public Task<JobDetail?> GetJobAsync(string jobId, CancellationToken cancellationToken = default) =>
            inner.GetJobAsync(jobId, cancellationToken);

        public Task<JobDetail?> GetActiveJobAsync(string agentId, CancellationToken cancellationToken = default) =>
            inner.GetActiveJobAsync(agentId, cancellationToken);

        public Task<IReadOnlyList<JobSummary>> GetRecentJobsAsync(
            string agentId, int limit = 20, CancellationToken cancellationToken = default) =>
            inner.GetRecentJobsAsync(agentId, limit, cancellationToken);

        public Task<string?> GetSettingAsync(string key, CancellationToken cancellationToken = default)
        {
            if (!string.Equals(key, CommandExecutor.PendingSelfUpdateSettingKey, StringComparison.Ordinal))
                return inner.GetSettingAsync(key, cancellationToken);

            var read = Interlocked.Increment(ref _pendingReads);
            if (read == 1) return Task.FromResult<string?>(firstRead);
            if (read == 2) throw new IOException("테스트 저장소 일시 읽기 실패");
            return Task.FromResult<string?>(laterRead);
        }

        public Task SetSettingAsync(string key, string value, CancellationToken cancellationToken = default) =>
            inner.SetSettingAsync(key, value, cancellationToken);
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
