using System.IO;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using UpdateAgent.Core.Storage;
using UpdateAgent.LabManager.Storage;
using UpdateAgent.Service.Comms;
using UpdateAgent.Service.Configuration;
using UpdateAgent.Shared;
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;

namespace UpdateAgent.Tests;

/// <summary>
/// 로그 기록/작업 내역 제거 기능을 검증한다.
/// 에이전트 설치 로그·서비스 로그 제거와 LabManager 감사 로그 수동 정리를 포함한다.
/// </summary>
public sealed class LogRemovalTests
{
    [Fact]
    public async Task PruneUpdateLogs_KeepNewestZero_RemovesAllAgentUpdateLogs()
    {
        var directory = NewTempDirectory();
        try
        {
            // 3개의 설치 로그 생성
            for (var i = 1; i <= 3; i++)
            {
                await File.WriteAllTextAsync(
                    Path.Combine(directory, $"agent-update-0.1.10{i}.log"),
                    $"log {i}");
            }

            var removed = AgentUpdateInstaller.PruneUpdateLogs(directory, keepNewest: 0);

            Assert.Equal(3, removed);
            Assert.Empty(Directory.GetFiles(directory, "agent-update-*.log"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task PruneUpdateLogs_KeepNewestTwo_KeepsLatestTwo()
    {
        var directory = NewTempDirectory();
        try
        {
            for (var i = 1; i <= 5; i++)
            {
                await File.WriteAllTextAsync(
                    Path.Combine(directory, $"agent-update-0.1.10{i}.log"),
                    $"log {i}");
                // 파일 시스템 타임스탬프 분리를 위해 약간 대기
                await Task.Delay(10);
            }

            var removed = AgentUpdateInstaller.PruneUpdateLogs(directory, keepNewest: 2);

            Assert.Equal(3, removed);
            var remaining = Directory.GetFiles(directory, "agent-update-*.log")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .Take(2)
                .OrderBy(f => f)
                .ToList();
            Assert.Equal(2, remaining.Count);
            Assert.EndsWith("agent-update-0.1.104.log", remaining[0]);
            Assert.EndsWith("agent-update-0.1.105.log", remaining[1]);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task CleanupRetentionAsync_ManualCall_RunsWithoutError()
    {
        var directory = NewTempDirectory();
        var dbPath = Path.Combine(directory, "labmanager.db");
        try
        {
            var store = new LabStore(dbPath, onlineThresholdSeconds: 300);
            await store.InitializeAsync();

            // 수동 정리 호출 - 예외가 없어야 함
            var removed = await store.CleanupRetentionAsync(cancellationToken: CancellationToken.None);

            // 제거된 행 수는 0 이상이어야 함
            Assert.True(removed >= 0);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void LocalControlActions_ClearLogs_IsDefined()
    {
        Assert.Equal("clear-logs", LocalControlActions.ClearLogs);
    }

    [Theory]
    [InlineData("installer", true, false)]
    [InlineData("service", false, true)]
    [InlineData("agent", true, true)]
    [InlineData("all", true, true)]
    [InlineData(null, true, true)]
    public async Task ClearLogs_RemovesRequestedTargets(
        string? target, bool installerRemoved, bool serviceRemoved)
    {
        var directory = NewTempDirectory();
        var logDirectory = Path.Combine(directory, "logs");
        Directory.CreateDirectory(logDirectory);
        var installerLog = Path.Combine(logDirectory, "agent-update-0.1.112.log");
        var serviceLog = Path.Combine(logDirectory, "service-20261217.log");
        await File.WriteAllTextAsync(installerLog, "installer");
        await File.WriteAllTextAsync(serviceLog, "service");

        var store = new SqliteJobStore(Path.Combine(directory, "agent.db"));
        await store.InitializeAsync();
        try
        {
            var trigger = NewTrigger(store, logDirectory);
            var response = await trigger.HandleAsync(new LocalControlRequest
            {
                Action = LocalControlActions.ClearLogs,
                LogTarget = target,
            });

            Assert.True(response.Success);
            Assert.Equal(!installerRemoved, File.Exists(installerLog));
            Assert.Equal(!serviceRemoved, File.Exists(serviceLog));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ClearLogs_KeepsLockedServiceLogAndStillSucceeds()
    {
        var directory = NewTempDirectory();
        var logDirectory = Path.Combine(directory, "logs");
        Directory.CreateDirectory(logDirectory);
        var locked = Path.Combine(logDirectory, "service-20261217.log");
        var free = Path.Combine(logDirectory, "service-20261216.log");
        await File.WriteAllTextAsync(locked, "locked");
        await File.WriteAllTextAsync(free, "free");
        var store = new SqliteJobStore(Path.Combine(directory, "agent.db"));
        await store.InitializeAsync();
        try
        {
            // 서비스가 쓰는 중인 로그는 삭제되지 않아도 요청은 성공해야 한다.
            using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var trigger = NewTrigger(store, logDirectory);
                var response = await trigger.HandleAsync(new LocalControlRequest
                {
                    Action = LocalControlActions.ClearLogs,
                    LogTarget = "service",
                });

                Assert.True(response.Success);
                Assert.True(File.Exists(locked));
                Assert.False(File.Exists(free));
                Assert.Contains("서비스 로그 1건", response.Message);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ClearLogs_UnknownTarget_FailsInsteadOfPretendingSuccess()
    {
        var directory = NewTempDirectory();
        var logDirectory = Path.Combine(directory, "logs");
        Directory.CreateDirectory(logDirectory);
        var serviceLog = Path.Combine(logDirectory, "service-20261217.log");
        await File.WriteAllTextAsync(serviceLog, "service");
        var store = new SqliteJobStore(Path.Combine(directory, "agent.db"));
        await store.InitializeAsync();
        try
        {
            var trigger = NewTrigger(store, logDirectory);
            var response = await trigger.HandleAsync(new LocalControlRequest
            {
                Action = LocalControlActions.ClearLogs,
                LogTarget = "bogus",
            });

            Assert.False(response.Success);
            Assert.Contains("지원하지 않는 로그 대상", response.Message);
            // 잘못된 대상으로는 아무 로그도 지우지 않는다.
            Assert.True(File.Exists(serviceLog));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ClearLogs_NoLogs_ReportsNothingToRemove()
    {
        var directory = NewTempDirectory();
        var logDirectory = Path.Combine(directory, "logs");
        Directory.CreateDirectory(logDirectory);
        var store = new SqliteJobStore(Path.Combine(directory, "agent.db"));
        await store.InitializeAsync();
        try
        {
            var trigger = NewTrigger(store, logDirectory);
            var response = await trigger.HandleAsync(new LocalControlRequest
            {
                Action = LocalControlActions.ClearLogs,
                LogTarget = "all",
            });

            Assert.True(response.Success);
            Assert.Contains("제거할 로그가 없습니다", response.Message);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    private static LocalUpdateTrigger NewTrigger(IJobStore store, string logDirectory) =>
        new(
            (policy, confirmed, by, cancellationToken) =>
                throw new InvalidOperationException("로그 제거 테스트에서는 작업을 시작하지 않는다."),
            new ServerPolicyProvider(store),
            NullLogger<LocalUpdateTrigger>.Instance)
        {
            LogDirectory = logDirectory,
        };

    [Fact]
    public void Dashboard_ExposesSeparateLogAndJobClearButtons()
    {
        var index = ReadRepoFile("src/UpdateAgent.LabManager/wwwroot/index.html");
        var app = ReadRepoFile("src/UpdateAgent.LabManager/wwwroot/app.js");
        var program = ReadRepoFile("src/UpdateAgent.LabManager/Program.cs");

        // 로그 정리와 작업 정리가 별도 버튼·API·호출 코드로 연결되어 있어야 한다.
        Assert.Contains("/api/admin/logs/clear", program);
        Assert.Contains("/api/admin/jobs/clear", program);
        Assert.Contains("id=\"audit-clear-button\"", index);
        Assert.Contains("id=\"jobs-clear-button\"", index);
        Assert.Contains("api('/api/admin/logs/clear', { method: 'POST' })", app);
        Assert.Contains("api('/api/admin/jobs/clear', { method: 'POST' })", app);
        Assert.Contains("$('#audit-clear-button').addEventListener('click', clearLogs)", app);
        Assert.Contains("$('#jobs-clear-button').addEventListener('click', clearJobHistory)", app);
    }

    [Fact]
    public async Task ClearLogsAsync_RemovesAuditAndKeepsClearRecord()
    {
        var directory = NewTempDirectory();
        try
        {
            var store = new LabStore(Path.Combine(directory, "logs.db"), onlineThresholdSeconds: 300);
            await store.InitializeAsync();
            await store.AddAuditAsync("system", "test", "pc-1", "이전 감사 로그");
            await store.AddAuditAsync("system", "test", "pc-1", "이전 감사 로그 2");

            var removed = await store.ClearLogsAsync();

            Assert.True(removed >= 2, $"삭제 행 수: {removed}");
            // 정리 후에는 정리 사실을 남기는 1건만 남는다.
            var rows = await store.GetAuditAsync(10);
            var entry = Assert.Single(rows);
            Assert.Equal("logs-cleared", entry.Action);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ClearTerminalJobsAsync_RemovesTerminalJobsAndKeepsActive()
    {
        var directory = NewTempDirectory();
        try
        {
            var store = new LabStore(Path.Combine(directory, "jobs.db"), onlineThresholdSeconds: 300);
            await store.InitializeAsync();
            await store.SaveJobSummaryAsync(Job("job-done", UpdateJobState.Completed), "PC-1");
            await store.SaveJobSummaryAsync(Job("job-failed", UpdateJobState.Failed), "PC-1");
            await store.SaveJobSummaryAsync(Job("job-active", UpdateJobState.Installing), "PC-1");

            // 종료 작업의 전환 이력도 함께 지워져야 한다.
            await store.AddJobTransitionAsync(new JobTransition
            {
                JobId = "job-done",
                Timestamp = DateTimeOffset.UtcNow,
                Event = "job-completed",
                Phase = "완료",
                Message = "완료",
                Actor = "system",
                DedupeKey = "done:completed",
            });

            var removed = await store.ClearTerminalJobsAsync();

            Assert.True(removed >= 3, $"삭제 행 수: {removed}");
            Assert.Null(await store.GetJobAsync("job-done"));
            Assert.Null(await store.GetJobAsync("job-failed"));
            // 진행 중 작업은 유지된다.
            Assert.NotNull(await store.GetJobAsync("job-active"));
            Assert.Empty(await store.GetTransitionsAsync("job-done"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    private static JobSummary Job(string jobId, UpdateJobState state) => new()
    {
        JobId = jobId,
        AgentId = "pc-1",
        AgentName = "PC-1",
        State = state,
        Phase = state.ToString(),
        StartedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
        UpdatedAt = DateTimeOffset.UtcNow,
    };

    [Fact]
    public void Monitor_ShowsAutoRetryAndRollback()
    {
        var monitor = ReadRepoFile("src/UpdateAgent.LabManager/wwwroot/monitor.js");

        Assert.Contains("job.autoRetryCount", monitor);
        Assert.Contains("job.rolledBackItems", monitor);
    }

    private static string ReadRepoFile(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Directory.Build.props")))
            {
                return File.ReadAllText(Path.Combine(
                    dir.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repository root not found.");
    }

    private static string NewTempDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(), "UpdateAgentLogRemovalTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
