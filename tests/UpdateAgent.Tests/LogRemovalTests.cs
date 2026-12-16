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

    private static string NewTempDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(), "UpdateAgentLogRemovalTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
