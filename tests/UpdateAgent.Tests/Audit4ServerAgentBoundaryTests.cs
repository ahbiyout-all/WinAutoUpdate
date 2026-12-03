using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using UpdateAgent.Core.Storage;
using UpdateAgent.LabManager.Live;
using UpdateAgent.LabManager.Services;
using UpdateAgent.LabManager.Storage;
using UpdateAgent.Service.Commands;
using UpdateAgent.Service.Configuration;
using UpdateAgent.Shared.Compatibility;
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;

namespace UpdateAgent.Tests;

/// <summary>4차 감사: LabManager(서버)와 에이전트 경계의 명령 수명·호환성·입력 검증 회귀 테스트.</summary>
public sealed class Audit4ServerAgentBoundaryTests
{
    private const string AgentId = "pc-1";

    [Fact]
    public void CommandPolicy_UsesShortTtlForImmediatePowerAndKeepsScheduleDurable()
    {
        var now = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);

        Assert.Equal(now.AddMinutes(10), CommandPolicy.ExpiresAt(CommandType.Reboot, now));
        Assert.Equal(now.AddMinutes(10), CommandPolicy.ExpiresAt(CommandType.Shutdown, now));
        Assert.Equal(now.AddMinutes(10), CommandPolicy.ExpiresAt(CommandType.UnlockInput, now));
        Assert.Equal(now.AddHours(12), CommandPolicy.ExpiresAt(CommandType.StartJob, now));
        Assert.Equal(DateTimeOffset.MaxValue, CommandPolicy.ExpiresAt(CommandType.ApplyPowerSchedule, now));
        Assert.True(CommandPolicy.IsDurable(CommandType.ApplyPowerSchedule));
        Assert.True(CommandPolicy.IsDurable(CommandType.ClearPowerSchedule));
        Assert.False(CommandPolicy.IsDurable(CommandType.Reboot));
    }

    [Fact]
    public void CommandCapabilities_NewCommandsRequireReportedCapability()
    {
        var legacy = new AgentInfo { AgentId = AgentId };
        Assert.True(CommandCapabilities.Supports(legacy, CommandType.Ping));
        Assert.False(CommandCapabilities.Supports(legacy, CommandType.ApplyPowerSchedule));
        Assert.False(CommandCapabilities.Supports(legacy, CommandType.ClearPowerSchedule));

        var current = legacy with { SupportedCommandTypes = CommandCapabilities.All };
        Assert.True(CommandCapabilities.Supports(current, CommandType.ApplyPowerSchedule));
        Assert.True(CommandCapabilities.Supports(current, CommandType.ClearPowerSchedule));
    }

    [Fact]
    public void CommandCapabilities_NullListIsTreatedAsLegacyInsteadOfThrowing()
    {
        var nullList = new AgentInfo { AgentId = AgentId, SupportedCommandTypes = null! };

        Assert.False(CommandCapabilities.Supports(nullList, CommandType.ApplyPowerSchedule));
        Assert.Equal(CommandCapabilities.Gated, CommandCapabilities.UnsupportedBy(nullList));
        Assert.Empty(CommandCapabilities.UnsupportedBy(
            nullList with { SupportedCommandTypes = CommandCapabilities.All }));
    }

    [Fact]
    public void JobStateGuard_DetailSummaryMatchesNullDetailIsRejected()
    {
        var summary = new JobSummary
        {
            JobId = "job-1",
            AgentId = AgentId,
            State = UpdateJobState.Scanning,
        };

        Assert.False(JobStateGuard.DetailSummaryMatches(summary, null));
    }

    [Fact]
    public async Task SupersedePendingCommands_RejectsOnlyPowerScheduleCommands()
    {
        await WithLabStoreAsync(async store =>
        {
            await store.AddCommandAsync(Command("apply", CommandType.ApplyPowerSchedule));
            await store.AddCommandAsync(Command("clear", CommandType.ClearPowerSchedule, CommandStatus.Delivered));
            await store.AddCommandAsync(Command("start", CommandType.StartJob));

            var changed = await store.SupersedePendingCommandsAsync(
                AgentId,
                [CommandType.ApplyPowerSchedule, CommandType.ClearPowerSchedule]);

            Assert.Equal(2, changed);
            Assert.Equal(CommandStatus.Rejected, (await store.GetCommandAsync("apply"))!.Status);
            Assert.Equal(CommandStatus.Rejected, (await store.GetCommandAsync("clear"))!.Status);
            Assert.Equal(CommandStatus.Pending, (await store.GetCommandAsync("start"))!.Status);
        });
    }

    [Fact]
    public async Task CleanupRetention_KeepsUndeliveredPowerScheduleCommands()
    {
        await WithLabStoreAsync(async store =>
        {
            var now = DateTimeOffset.UtcNow;
            await store.AddCommandAsync(Command(
                "pending-power", CommandType.ApplyPowerSchedule,
                createdAt: now.AddDays(-30), expiresAt: DateTimeOffset.MaxValue));
            await store.AddCommandAsync(Command(
                "completed-power", CommandType.ApplyPowerSchedule, CommandStatus.Succeeded,
                now.AddDays(-30), DateTimeOffset.MaxValue));
            await store.AddCommandAsync(Command(
                "old-ping", CommandType.Ping, CommandStatus.Succeeded,
                now.AddDays(-30), now.AddDays(-29)));
            await store.AddCommandAsync(Command(
                "expired-power", CommandType.ApplyPowerSchedule,
                createdAt: now.AddDays(-30), expiresAt: now.AddDays(-29)));

            await store.CleanupRetentionAsync(now);

            Assert.NotNull(await store.GetCommandAsync("pending-power"));
            Assert.Null(await store.GetCommandAsync("completed-power"));
            Assert.Null(await store.GetCommandAsync("old-ping"));
            Assert.Null(await store.GetCommandAsync("expired-power"));
        });
    }

    [Fact]
    public async Task SaveJob_FiltersNullDetailEntriesAndTruncatesDisplayText()
    {
        await WithLabStoreAsync(async store =>
        {
            var detail = new JobDetail
            {
                Summary = new JobSummary
                {
                    JobId = "job-detail",
                    AgentId = AgentId,
                    State = UpdateJobState.Scanning,
                },
                Items =
                [
                    null!,
                    new JobItem
                    {
                        UpdateId = new string('u', 500),
                        Title = new string('t', 5000),
                        Error = new string('e', 5000),
                    },
                ],
                PreflightChecks =
                [
                    null!,
                    new PreflightCheck
                    {
                        Name = new string('n', 500),
                        Message = new string('m', 5000),
                    },
                ],
            };

            await store.SaveJobAsync(detail, "PC-01");

            var saved = await store.GetJobAsync("job-detail");
            Assert.NotNull(saved?.Detail);
            var item = Assert.Single(saved!.Detail!.Items);
            Assert.Equal(128, item.UpdateId.Length);
            Assert.Equal(512, item.Title.Length);
            Assert.Equal(512, item.Error!.Length);
            var check = Assert.Single(saved.Detail.PreflightChecks);
            Assert.Equal(128, check.Name.Length);
            Assert.Equal(512, check.Message.Length);
        });
    }

    [Fact]
    public async Task DeleteAgent_RemovesPendingCommandsSoReusedIdCannotReceiveThem()
    {
        await WithLabStoreAsync(async store =>
        {
            await store.UpsertAgentAsync(
                new AgentInfo { AgentId = AgentId, MachineName = "PC-01" },
                new AgentTelemetry { AgentId = AgentId });
            await store.AddCommandAsync(Command("pending", CommandType.Reboot));
            await store.AddCommandAsync(Command("done", CommandType.Ping, CommandStatus.Succeeded));

            Assert.True(await store.DeleteAgentAsync(AgentId));

            Assert.Null(await store.GetCommandAsync("pending"));
            Assert.NotNull(await store.GetCommandAsync("done"));
        });
    }

    [Fact]
    public async Task DeleteAgent_CancelsUndispatchedRolloutsForReusedId()
    {
        await WithLabStoreAsync(async store =>
        {
            await store.UpsertAgentAsync(
                new AgentInfo { AgentId = AgentId, MachineName = "PC-01" },
                new AgentTelemetry { AgentId = AgentId });
            var schedule = new JobRolloutSchedule
            {
                JobId = "job-rollout",
                AgentId = AgentId,
                MachineName = "PC-01",
                BatchIndex = 1,
                BatchCount = 2,
                IntervalSeconds = 60,
                DueAt = DateTimeOffset.UtcNow.AddHours(1),
            };
            Assert.True(await store.SaveRolloutScheduleAsync(schedule, firstCommand: null));

            Assert.True(await store.DeleteAgentAsync(AgentId));

            var stored = await store.GetRolloutScheduleAsync("job-rollout");
            Assert.NotNull(stored);
            Assert.NotNull(stored!.CancelledAt);
        });
    }

    [Fact]
    public async Task GetAgentAsync_ReturnsOnlyRequestedAgentCaseInsensitively()
    {
        await WithLabStoreAsync(async store =>
        {
            await store.UpsertAgentAsync(
                new AgentInfo { AgentId = "pc-1", MachineName = "PC-01" },
                new AgentTelemetry { AgentId = "pc-1" });
            await store.UpsertAgentAsync(
                new AgentInfo { AgentId = "pc-2", MachineName = "PC-02" },
                new AgentTelemetry { AgentId = "pc-2" });

            var found = await store.GetAgentAsync("PC-1");
            Assert.NotNull(found);
            Assert.Equal("pc-1", found!.Agent.AgentId);
            Assert.Equal("PC-01", found.Agent.MachineName);
            Assert.True(found.Online);
            Assert.Null(await store.GetAgentAsync("pc-3"));
        });
    }

    [Fact]
    public async Task RejectPendingStartJobCommands_OnlyRejectsMatchingJob()
    {
        await WithLabStoreAsync(async store =>
        {
            await store.AddCommandAsync(Command(
                "start-1", CommandType.StartJob,
                payload: UpdateAgentJson.Serialize(new StartJobCommandPayload { JobId = "job-1" })));
            await store.AddCommandAsync(Command(
                "start-2", CommandType.StartJob,
                payload: UpdateAgentJson.Serialize(new StartJobCommandPayload { JobId = "job-2" })));
            await store.AddCommandAsync(Command("cancel", CommandType.CancelJob));

            var changed = await store.RejectPendingStartJobCommandsAsync("job-1", AgentId);

            Assert.Equal(1, changed);
            Assert.Equal(CommandStatus.Rejected, (await store.GetCommandAsync("start-1"))!.Status);
            Assert.Equal(CommandStatus.Pending, (await store.GetCommandAsync("start-2"))!.Status);
            Assert.Equal(CommandStatus.Pending, (await store.GetCommandAsync("cancel"))!.Status);
        });
    }

    [Fact]
    public async Task CheckIn_RejectsGatedCommandForLegacyAgentInsteadOfDeliveringIt()
    {
        await WithLabStoreAsync(async store =>
        {
            await store.UpsertAgentAsync(
                new AgentInfo
                {
                    AgentId = AgentId,
                    MachineName = "PC-01",
                    SupportedCommandTypes = CommandCapabilities.All,
                },
                new AgentTelemetry { AgentId = AgentId });
            // 예전에는 새 에이전트였지만 재이미징/다운그레이드로 지원 목록이 비어 보고되는 상황.
            await store.AddCommandAsync(Command(
                "power", CommandType.ApplyPowerSchedule,
                expiresAt: DateTimeOffset.MaxValue));

            var result = await AgentCheckInHandler.ProcessAsync(
                new AgentCheckInRequest
                {
                    Agent = new AgentInfo
                    {
                        AgentId = AgentId,
                        MachineName = "PC-01",
                        SupportedCommandTypes = [],
                    },
                    Telemetry = new AgentTelemetry { AgentId = AgentId },
                },
                store, new AgentPolicyService(store),
                new LiveEventBus(), new CheckinGateRegistry(), CancellationToken.None);

            Assert.Equal(200, result.StatusCode);
            Assert.Empty(result.Response!.Commands);
            var command = await store.GetCommandAsync("power");
            Assert.NotNull(command);
            Assert.Equal(CommandStatus.Rejected, command!.Status);
        });
    }

    [Fact]
    public async Task CheckIn_DeliversGatedCommandWhenAgentReportsSupport()
    {
        await WithLabStoreAsync(async store =>
        {
            await store.AddCommandAsync(Command(
                "power", CommandType.ApplyPowerSchedule,
                expiresAt: DateTimeOffset.MaxValue));

            var result = await AgentCheckInHandler.ProcessAsync(
                new AgentCheckInRequest
                {
                    Agent = new AgentInfo
                    {
                        AgentId = AgentId,
                        MachineName = "PC-01",
                        SupportedCommandTypes = CommandCapabilities.All,
                    },
                    Telemetry = new AgentTelemetry { AgentId = AgentId },
                },
                store, new AgentPolicyService(store),
                new LiveEventBus(), new CheckinGateRegistry(), CancellationToken.None);

            Assert.Equal(200, result.StatusCode);
            var command = Assert.Single(result.Response!.Commands);
            Assert.Equal(CommandType.ApplyPowerSchedule, command.Type);
            Assert.Equal(CommandStatus.Delivered, (await store.GetCommandAsync("power"))!.Status);
        });
    }

    [Fact]
    public async Task AgentCheckInHandler_RejectsNullBodyParts()
    {
        await WithLabStoreAsync(async store =>
        {
            var policies = new AgentPolicyService(store);
            var events = new LiveEventBus();
            var gates = new CheckinGateRegistry();

            var nullRequest = await AgentCheckInHandler.ProcessAsync(
                null!, store, policies, events, gates, CancellationToken.None);
            Assert.Equal(400, nullRequest.StatusCode);

            var nullAgent = await AgentCheckInHandler.ProcessAsync(
                new AgentCheckInRequest
                {
                    Agent = null!,
                    Telemetry = new AgentTelemetry { AgentId = AgentId },
                },
                store, policies, events, gates, CancellationToken.None);
            Assert.Equal(400, nullAgent.StatusCode);

            var nullTelemetry = await AgentCheckInHandler.ProcessAsync(
                new AgentCheckInRequest
                {
                    Agent = new AgentInfo { AgentId = AgentId },
                    Telemetry = null!,
                },
                store, policies, events, gates, CancellationToken.None);
            Assert.Equal(400, nullTelemetry.StatusCode);
        });
    }

    [Fact]
    public async Task AgentCheckInHandler_TruncatesOversizedFieldsBeforeStorage()
    {
        await WithLabStoreAsync(async store =>
        {
            await store.AddCommandAsync(Command("cmd-1", CommandType.Ping));
            var request = new AgentCheckInRequest
            {
                Agent = new AgentInfo
                {
                    AgentId = AgentId,
                    MachineName = new string('m', 5000),
                    AgentVersion = new string('v', 5000),
                    IpAddress = new string('i', 5000),
                    MacAddresses = Enumerable.Range(0, 100)
                        .Select(index => $"{index:D2}-" + new string('a', 5000))
                        .ToList(),
                    ConfigFingerprint = new string('f', 5000),
                },
                Telemetry = new AgentTelemetry { AgentId = AgentId },
                CommandResults =
                [
                    new CommandResult
                    {
                        CommandId = "cmd-1",
                        AgentId = AgentId,
                        Success = true,
                        Message = new string('x', 5000),
                    },
                ],
            };

            var result = await AgentCheckInHandler.ProcessAsync(
                request, store, new AgentPolicyService(store),
                new LiveEventBus(), new CheckinGateRegistry(), CancellationToken.None);

            Assert.Equal(200, result.StatusCode);
            var agent = await store.GetAgentAsync(AgentId);
            Assert.NotNull(agent);
            Assert.True(agent!.Agent.MachineName.Length <= 128);
            Assert.True(agent.Agent.AgentVersion.Length <= 32);
            Assert.True(agent.Agent.IpAddress!.Length <= 64);
            Assert.Equal(32, agent.Agent.MacAddresses.Count);
            Assert.True(agent.Agent.MacAddresses.All(mac => mac.Length <= 64));
            Assert.True(agent.Agent.ConfigFingerprint!.Length <= 128);

            var command = await store.GetCommandAsync("cmd-1");
            Assert.NotNull(command);
            Assert.Equal(512, command!.ResultMessage!.Length);
        });
    }

    [Fact]
    public async Task CommandExecutor_UsesServerOffsetForExpiry()
    {
        var localNow = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
        // 서버가 1시간 앞서면 2시간 뒤 만료 명령은 아직 유효하고,
        // 서버가 1시간 뒤처지면 2시간 전 만료 명령은 이미 만료된다.
        Assert.False(CommandExecutor.IsExpired(
            localNow.AddHours(2), localNow, TimeSpan.FromHours(1)));
        Assert.True(CommandExecutor.IsExpired(
            localNow.AddHours(-2), localNow, TimeSpan.FromHours(-1)));

        await WithAgentStoreAsync(async store =>
        {
            var executor = new CommandExecutor(
                null!, null!, null!, store,
                new ServerPolicyProvider(store),
                NullLogger<CommandExecutor>.Instance);
            // PC 시계가 1시간 앞서 있어 로컬로는 만료됐지만 서버 기준으로는 아직 유효하다.
            executor.UpdateServerTime(DateTimeOffset.Now.AddHours(-1));
            await executor.ExecuteAsync(
            [
                new AgentCommand
                {
                    CommandId = "expired-locally",
                    AgentId = AgentId,
                    Type = CommandType.Ping,
                    ExpiresAt = DateTimeOffset.Now.AddMinutes(-5),
                },
            ]);

            var result = Assert.Single(executor.SnapshotResults());
            Assert.True(result.Success);
            Assert.Equal("pong", result.Message);
        });
    }

    private static AgentCommand Command(
        string commandId,
        CommandType type,
        CommandStatus status = CommandStatus.Pending,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? expiresAt = null,
        string payload = "{}") => new()
        {
            CommandId = commandId,
            AgentId = AgentId,
            Type = type,
            Status = status,
            PayloadJson = payload,
            CreatedAt = createdAt ?? DateTimeOffset.UtcNow,
            ExpiresAt = expiresAt ?? DateTimeOffset.UtcNow.AddHours(12),
        };

    private static async Task WithLabStoreAsync(Func<LabStore, Task> action)
    {
        var root = Path.Combine(Path.GetTempPath(), "UpdateAgentAudit4Lab", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LabStore(Path.Combine(root, "lab.db"));
            await store.InitializeAsync();
            await action(store);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static async Task WithAgentStoreAsync(Func<SqliteJobStore, Task> action)
    {
        var root = Path.Combine(Path.GetTempPath(), "UpdateAgentAudit4Agent", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SqliteJobStore(Path.Combine(root, "agent.db"));
            await store.InitializeAsync();
            await action(store);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
