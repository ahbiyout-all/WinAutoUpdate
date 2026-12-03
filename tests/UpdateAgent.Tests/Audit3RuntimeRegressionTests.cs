using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using UpdateAgent.Core.Reboot;
using UpdateAgent.Core.Storage;
using UpdateAgent.Service;
using UpdateAgent.Service.Commands;
using UpdateAgent.Service.Configuration;
using UpdateAgent.Service.Overlay;
using UpdateAgent.Service.Scheduling;
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;

namespace UpdateAgent.Tests;

/// <summary>
/// 3차 심층 감사에서 확인한 명령 실행·예약 저장 경로의 회귀 테스트.
/// </summary>
public sealed class Audit3RuntimeRegressionTests
{
    private const string AgentId = "pc-audit3";

    [Fact]
    public async Task InvalidPayload_DoesNotFallBackToDefaultPolicy()
    {
        await WithStoreAsync(async store =>
        {
            var executor = CreateExecutor(store);
            await executor.InitializeAsync();

            await executor.ExecuteAsync([Command(CommandType.ApplyPolicy, "cmd-bad-policy", "{bad json")]);

            var result = Assert.Single(executor.SnapshotResults());
            Assert.False(result.Success);
            Assert.Contains("payload JSON", result.Message, StringComparison.Ordinal);
            Assert.Null(await store.GetSettingAsync(ServerPolicyProvider.SettingKey));
        });
    }

    [Fact]
    public async Task ProcessedCommandId_IsPersistedBeforeBatchEnds()
    {
        await WithStoreAsync(async store =>
        {
            var executor = CreateExecutor(store);
            await executor.InitializeAsync();
            await executor.ExecuteAsync([Command(CommandType.Ping, "cmd-once")]);
            Assert.Single(executor.SnapshotResults());

            var restarted = CreateExecutor(store);
            await restarted.InitializeAsync();
            await restarted.ExecuteAsync([Command(CommandType.Ping, "cmd-once")]);

            // 대기 결과는 재시작 후에도 복원되므로 새 결과가 추가되지 않았는지만 확인한다.
            Assert.Single(restarted.SnapshotResults());
        });
    }

    [Fact]
    public void ReApplyingSameRule_RepairsMissingDiskFile()
    {
        WithScheduleStore((store, path) =>
        {
            var rule = Rule("shutdown", "18:30");
            Assert.True(store.TryApply([rule], true, out var firstChanged));
            Assert.Equal(1, firstChanged);

            Assert.True(File.Exists(path));
            File.Delete(path);

            Assert.True(store.TryApply([rule], true, out var secondChanged));
            Assert.Equal(0, secondChanged);
            Assert.True(File.Exists(path), "변경 0건이어도 디스크 상태를 복구해야 합니다.");
        });
    }

    [Fact]
    public void ReleaseSlot_OnlyClearsMatchingSlot()
    {
        WithScheduleStore((store, _path) =>
        {
            Assert.True(store.TryApply([Rule("once", "18:30")], true, out _));
            Assert.True(store.MarkExecuted("once-rule", true, "42"));

            Assert.False(store.ReleaseSlot("once-rule", "99", true));
            Assert.Equal("42", Assert.Single(store.Rules).FiredSlot);

            Assert.True(store.ReleaseSlot("once-rule", "42", true));
            var restored = Assert.Single(store.Rules);
            Assert.Equal("", restored.FiredSlot);
            Assert.True(restored.IsActive);
        });
    }

    [Fact]
    public void IntervalRetransmit_KeepsGeneratedCreatedAtAndFiredSlot()
    {
        WithScheduleStore((store, _path) =>
        {
            var incoming = Rule("reboot", "");
            incoming.Id = "interval-rule";
            incoming.Type = "interval";
            incoming.IntervalMin = 60;
            incoming.IntervalMinutes = 60;
            incoming.CreatedAt = ""; // 와이어에는 created_at이 없다.

            Assert.True(store.TryApply([incoming], true, out _));
            var createdAt = Assert.Single(store.Rules).CreatedAt;
            Assert.False(string.IsNullOrWhiteSpace(createdAt));
            Assert.True(store.MarkExecuted("interval-rule", false, "30"));

            Assert.True(store.TryApply([incoming], true, out var changed));
            var retransmitted = Assert.Single(store.Rules);
            Assert.Equal(0, changed);
            Assert.Equal(createdAt, retransmitted.CreatedAt);
            Assert.Equal("30", retransmitted.FiredSlot);
        });
    }

    [Fact]
    public void RebootDelay_NormalizesToShutdownExeBounds()
    {
        Assert.Equal(RebootDelay.MinimumSeconds, RebootDelay.Normalize(-5));
        Assert.Equal(RebootDelay.MinimumSeconds, RebootDelay.Normalize(0));
        Assert.Equal(60, RebootDelay.Normalize(60));
        Assert.Equal(RebootDelay.MaximumSeconds, RebootDelay.Normalize(int.MaxValue));
    }

    private static AgentCommand Command(CommandType type, string id, string payload = "") => new()
    {
        CommandId = id,
        AgentId = AgentId,
        Type = type,
        PayloadJson = payload,
        ExpiresAt = DateTimeOffset.Now.AddHours(1),
    };

    private static PowerScheduleRule Rule(string mode, string time) => new()
    {
        Id = mode == "once" ? "once-rule" : $"{mode}-rule",
        Label = mode,
        Type = mode == "once" ? "once" : "daily",
        Mode = mode is "once" or "interval" ? "shutdown" : mode,
        Time = time,
        IsActive = true,
    };

    private static CommandExecutor CreateExecutor(IJobStore store) => new(
        null!,
        new FakeReboot(),
        null!,
        store,
        new ServerPolicyProvider(store),
        NullLogger<CommandExecutor>.Instance);

    private static async Task WithStoreAsync(Func<SqliteJobStore, Task> action)
    {
        var root = Path.Combine(Path.GetTempPath(), "UpdateAgentAudit3", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SqliteJobStore(Path.Combine(root, "agent.db"));
            await store.InitializeAsync();
            await action(store);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static void WithScheduleStore(Action<PowerScheduleStore, string> action)
    {
        var path = Path.Combine(Path.GetTempPath(), "UpdateAgentAudit3Schedule", Guid.NewGuid().ToString("N"), "power-schedule.json");
        try
        {
            action(new PowerScheduleStore(path), path);
        }
        finally
        {
            if (Directory.Exists(Path.GetDirectoryName(path))) Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    private sealed class FakeReboot : IRebootManager
    {
        public Task ScheduleRebootAsync(int delaySeconds, string reason, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task CancelRebootAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task ScheduleShutdownAsync(int delaySeconds, string reason, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public bool IsRebootPending() => false;

        public RebootPendingProbeResult ProbeRebootPending() => RebootPendingProbeResult.Ok(false);
    }
}
