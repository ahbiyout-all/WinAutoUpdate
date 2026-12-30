using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using UpdateAgent.LabManager.Live;
using UpdateAgent.LabManager.Models;
using UpdateAgent.LabManager.Services;
using UpdateAgent.LabManager.Storage;
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;

namespace UpdateAgent.Tests;

/// <summary>
/// v0.1.138 야간 예약 시작 회귀 테스트.
/// 미래 시각 등록·유지보수 창 검증·예약 시각 발급·중복 방지와 문서/UI 연결을 확인한다.
/// </summary>
public sealed class Improvement06ScheduledStartTests
{
    private static readonly DateTimeOffset UtcNoon =
        new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ScheduledStart_OutsideWindow_AcceptsFutureTimeInsideWindowAndWaitsForDispatcher()
    {
        await WithStoreAsync(async (store, _) =>
        {
            var starts = CreateStartService(store);
            await AddAgentAsync(store, "pc-night");

            // 서버 로컬 시각과 디스패처의 로컬 변환이 같은 오프셋을 쓰도록 실제 로컬 시각을 기준으로 창을 만든다.
            var localNoon = UtcNoon.ToLocalTime();
            var scheduledLocal = localNoon.AddHours(2);
            var scheduledUtc = scheduledLocal.ToUniversalTime();
            var windowStart = scheduledLocal.AddHours(-1).ToString("HH:mm");
            var windowEnd = scheduledLocal.AddHours(1).ToString("HH:mm");
            var policy = new UpdatePolicy
            {
                MaintenanceWindowStart = windowStart,
                MaintenanceWindowEnd = windowEnd,
            };

            var result = await starts.StartAsync(
                Request(["pc-night"], policy, scheduledStartAt: scheduledUtc),
                localNoon,
                UtcNoon,
                default);

            Assert.Equal(StatusCodes.Status200OK, result.StatusCode);
            var jobId = Assert.Single(result.Response!.JobIds);
            Assert.Equal(scheduledUtc, result.Response.ScheduledStartAt);
            Assert.Equal(0, result.Response.DispatchedBatches);
            Assert.Equal(1, result.Response.PendingBatches);
            Assert.Equal(1, result.Response.TotalBatches);
            Assert.Contains(result.Response.Warnings, warning => warning.Contains("예약 시작"));

            // 예약 시각 전에는 StartJob 명령을 만들지 않는다.
            Assert.Empty(await store.GetCommandsAsync());

            var job = await store.GetJobAsync(jobId);
            Assert.NotNull(job);
            Assert.Equal(UpdateJobState.Pending, job!.Summary.State);
            Assert.Equal("예약 시작 대기", job.Summary.Phase);
            Assert.Contains("예약 시작 대기", job.Summary.Message);

            var schedule = await store.GetRolloutScheduleAsync(jobId);
            Assert.NotNull(schedule);
            Assert.Equal(scheduledUtc, schedule!.DueAt);
            Assert.Null(schedule.DispatchedAt);
            Assert.Null(schedule.CancelledAt);
            Assert.Equal(1, schedule.BatchIndex);
            Assert.Equal(1, schedule.BatchCount);

            var transitions = await store.GetTransitionsAsync(jobId);
            Assert.Contains(transitions, item => item.Event == "created");
            var scheduledTransition = Assert.Single(
                transitions, item => item.Event == "start-scheduled");
            Assert.Contains(scheduledLocal.ToString("HH:mm"), scheduledTransition.Message);
            Assert.Equal("teacher", scheduledTransition.Actor);

            var audit = Assert.Single(
                await store.GetAuditAsync(), entry => entry.Action == "job-start");
            Assert.Contains("예약 시작", audit.Detail);

            // 예약 시각 직전에는 발급하지 않고, 도래하면 한 번만 발급한다.
            Assert.Empty(await store.DispatchDueRolloutJobsAsync(
                scheduledUtc.AddSeconds(-1), cancellationToken: default));
            Assert.Empty(await store.GetCommandsAsync());

            var dispatched = await store.DispatchDueRolloutJobsAsync(
                scheduledUtc, cancellationToken: default);
            Assert.Equal([jobId], dispatched);
            Assert.Empty(await store.DispatchDueRolloutJobsAsync(
                scheduledUtc, cancellationToken: default));

            var command = Assert.Single(await store.GetCommandsAsync());
            Assert.Equal(CommandType.StartJob, command.Type);
            Assert.Equal("pc-night", command.AgentId);
            Assert.Equal("system", command.IssuedBy);
            Assert.Equal(scheduledUtc, command.CreatedAt);
            Assert.Equal(12, (command.ExpiresAt - command.CreatedAt).TotalHours);
            var payload = UpdateAgentJson.Deserialize<StartJobCommandPayload>(command.PayloadJson);
            Assert.Equal(jobId, payload!.JobId);
            Assert.Equal(windowStart, payload.Policy.MaintenanceWindowStart);
            Assert.Equal(windowEnd, payload.Policy.MaintenanceWindowEnd);

            var dispatchAudit = Assert.Single(
                await store.GetAuditAsync(), entry => entry.Action == "rollout-dispatch");
            Assert.Equal("system", dispatchAudit.Actor);
            Assert.Contains(
                "배치 1/1",
                Assert.Single(
                    await store.GetTransitionsAsync(jobId),
                    item => item.Event == "rollout-dispatch").Message);
        });
    }

    [Fact]
    public async Task ScheduledStart_RejectsPastAndWindowMismatch_AndAllowsNoWindowFutureTime()
    {
        await WithStoreAsync(async (store, _) =>
        {
            var starts = CreateStartService(store);
            await AddAgentAsync(store, "pc-1");
            var localNoon = UtcNoon;
            var windowPolicy = new UpdatePolicy
            {
                MaintenanceWindowStart = "22:00",
                MaintenanceWindowEnd = "06:00",
            };

            // 현재 시각과 같으면 거부한다.
            var past = await starts.StartAsync(
                Request(["pc-1"], windowPolicy, scheduledStartAt: UtcNoon),
                localNoon,
                UtcNoon,
                default);
            Assert.Equal(StatusCodes.Status400BadRequest, past.StatusCode);
            Assert.Contains("미래", Assert.Single(past.Errors));

            // 미래여도 유지보수 창 밖 시각이면 거부한다(local 13:00).
            var outside = await starts.StartAsync(
                Request(["pc-1"], windowPolicy, scheduledStartAt: UtcNoon.AddHours(1)),
                localNoon,
                UtcNoon,
                default);
            Assert.Equal(StatusCodes.Status400BadRequest, outside.StatusCode);
            Assert.Contains("예약 시작 시각", Assert.Single(outside.Errors));
            Assert.Contains("22:00~06:00", Assert.Single(outside.Errors));

            // 예약 없이 현재 시각이 창 밖인 기존 동작도 그대로 거부한다(local 12:00).
            var immediate = await starts.StartAsync(
                Request(["pc-1"], windowPolicy), localNoon, UtcNoon, default);
            Assert.Equal(StatusCodes.Status400BadRequest, immediate.StatusCode);
            Assert.Contains("현재 시간", Assert.Single(immediate.Errors));

            Assert.Empty(await store.GetJobsAsync());
            Assert.Empty(await store.GetCommandsAsync());
            Assert.Empty(await store.GetAuditAsync());

            // 유지보수 창이 없으면 어떤 미래 시각이든 예약할 수 있다(local 23:00).
            var scheduledUtc = UtcNoon.AddHours(11);
            var noWindow = await starts.StartAsync(
                Request(["pc-1"], scheduledStartAt: scheduledUtc),
                localNoon,
                UtcNoon,
                default);
            Assert.Equal(StatusCodes.Status200OK, noWindow.StatusCode);
            Assert.Equal(scheduledUtc, noWindow.Response!.ScheduledStartAt);
            Assert.Single(noWindow.Response.JobIds);
        });
    }

    [Fact]
    public async Task ScheduledStart_WithBatches_SchedulesAllBatchesFromScheduledTime()
    {
        await WithStoreAsync(async (store, _) =>
        {
            var starts = CreateStartService(store);
            var ids = new[] { "pc-1", "pc-2", "pc-3" };
            foreach (var id in ids) await AddAgentAsync(store, id);

            var localNoon = UtcNoon.ToLocalTime();
            var scheduledLocal = localNoon.AddHours(2);
            var scheduledUtc = scheduledLocal.ToUniversalTime();
            var policy = new UpdatePolicy
            {
                RolloutBatchSize = 1,
                RolloutIntervalSeconds = 30,
                MaintenanceWindowStart = scheduledLocal.AddHours(-1).ToString("HH:mm"),
                MaintenanceWindowEnd = scheduledLocal.AddHours(1).ToString("HH:mm"),
            };

            var result = await starts.StartAsync(
                Request(ids, policy, scheduledStartAt: scheduledUtc),
                localNoon,
                UtcNoon,
                default);

            Assert.Equal(StatusCodes.Status200OK, result.StatusCode);
            Assert.Equal(3, result.Response!.JobIds.Count);
            Assert.Equal(0, result.Response.DispatchedBatches);
            Assert.Equal(3, result.Response.PendingBatches);
            Assert.Equal(3, result.Response.TotalBatches);
            Assert.Contains(result.Response.Warnings, warning => warning.Contains("3개 배치"));
            Assert.Empty(await store.GetCommandsAsync());

            for (var i = 0; i < ids.Length; i++)
            {
                var schedule = await store.GetRolloutScheduleAsync(result.Response.JobIds[i]);
                Assert.NotNull(schedule);
                Assert.Equal(scheduledUtc.AddSeconds(i * 30), schedule!.DueAt);
                Assert.Null(schedule.DispatchedAt);
                Assert.Equal(i + 1, schedule.BatchIndex);
                Assert.Equal(3, schedule.BatchCount);
                Assert.Equal(30, schedule.IntervalSeconds);
            }

            // 배치 시각이 되면 한 배치씩만 발급한다.
            Assert.Equal(
                [result.Response.JobIds[0]],
                await store.DispatchDueRolloutJobsAsync(scheduledUtc, cancellationToken: default));
            Assert.Equal(
                [result.Response.JobIds[1]],
                await store.DispatchDueRolloutJobsAsync(scheduledUtc.AddSeconds(30), cancellationToken: default));
            Assert.Equal(
                [result.Response.JobIds[2]],
                await store.DispatchDueRolloutJobsAsync(scheduledUtc.AddSeconds(60), cancellationToken: default));
            Assert.Equal(3, (await store.GetCommandsAsync()).Count);
        });
    }

    [Fact]
    public async Task ScheduledStart_DispatchWaitsOutsideWindowAndSurvivesRestart()
    {
        await WithStoreAsync(async (store, root) =>
        {
            var starts = CreateStartService(store);
            await AddAgentAsync(store, "pc-1");

            var localNoon = UtcNoon.ToLocalTime();
            var scheduledLocal = localNoon.AddHours(2);
            var scheduledUtc = scheduledLocal.ToUniversalTime();
            var policy = new UpdatePolicy
            {
                MaintenanceWindowStart = scheduledLocal.AddHours(-1).ToString("HH:mm"),
                MaintenanceWindowEnd = scheduledLocal.AddHours(1).ToString("HH:mm"),
            };

            var result = await starts.StartAsync(
                Request(["pc-1"], policy, scheduledStartAt: scheduledUtc),
                localNoon,
                UtcNoon,
                default);
            Assert.Equal(StatusCodes.Status200OK, result.StatusCode);
            var jobId = Assert.Single(result.Response!.JobIds);

            // 서버가 예약 시각을 놓치고 8시간 뒤(창 밖)에 깨어나도 발급하지 않는다.
            var outsideWake = scheduledUtc.AddHours(8);
            Assert.Empty(await store.DispatchDueRolloutJobsAsync(
                outsideWake, cancellationToken: default));
            Assert.Empty(await store.GetCommandsAsync());

            // 서버를 재시작해도 미발급 예약은 유지되고, 다음 날 같은 창이 열릴 때 발급된다.
            var reopened = new LabStore(Path.Combine(root, "lab.db"));
            await reopened.InitializeAsync();
            var nextWindowLocal = new DateTimeOffset(
                scheduledLocal.Year,
                scheduledLocal.Month,
                scheduledLocal.Day,
                scheduledLocal.Hour,
                scheduledLocal.Minute,
                0,
                scheduledLocal.Offset).AddDays(1).AddHours(-1);
            var nextWindowOpen = nextWindowLocal.ToUniversalTime();
            Assert.Equal(
                [jobId],
                await reopened.DispatchDueRolloutJobsAsync(
                    nextWindowOpen, cancellationToken: default));
            var command = Assert.Single(await reopened.GetCommandsAsync());
            Assert.Equal(nextWindowOpen, command.CreatedAt);
            Assert.Equal("system", command.IssuedBy);
        });
    }

    [Fact]
    public async Task ScheduledStart_CompensationAfterAuditFailure_KeepsBatchCounts()
    {
        await WithStoreAsync(async (store, root) =>
        {
            await AddAgentAsync(store, "pc-audit-fail");
            // 예약 배치 저장 직후(감사 기록) 실패를 주입해 보상 경로의 배치 수를 검증한다.
            await using (var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(root, "lab.db"),
                    Mode = SqliteOpenMode.ReadWriteCreate,
                    Cache = SqliteCacheMode.Shared,
                    Pooling = true,
                }.ToString()))
            {
                await connection.OpenAsync();
                await using var trigger = connection.CreateCommand();
                trigger.CommandText = """
                    CREATE TRIGGER fail_job_start_audit BEFORE INSERT ON audit
                    WHEN NEW.action = 'job-start'
                    BEGIN
                        SELECT RAISE(ABORT, 'injected audit failure');
                    END;
                    """;
                await trigger.ExecuteNonQueryAsync();
            }

            var localNoon = UtcNoon.ToLocalTime();
            var scheduledUtc = localNoon.AddHours(2).ToUniversalTime();
            var result = await CreateStartService(store).StartAsync(
                Request(["pc-audit-fail"], new UpdatePolicy(), scheduledStartAt: scheduledUtc),
                localNoon, UtcNoon, default);

            Assert.Equal(StatusCodes.Status200OK, result.StatusCode);
            var response = result.Response!;
            Assert.Single(response.JobIds);
            Assert.Equal(1, response.TotalBatches);
            Assert.Equal(1, response.PendingBatches);
            Assert.Equal(0, response.DispatchedBatches);
            Assert.NotNull(await store.GetRolloutScheduleAsync(Assert.Single(response.JobIds)));
        });
    }

    [Fact]
    public async Task ScheduledStart_ServerLocalZone_UsesScheduledUtcOffset()
    {
        await WithStoreAsync(async (store, _) =>
        {
            var starts = CreateStartService(store);
            await AddAgentAsync(store, "pc-local-zone");
            var localZone = TimeZoneInfo.Local;
            var localNow = TimeZoneInfo.ConvertTime(UtcNoon, localZone);
            var scheduledUtc = UtcNoon.AddHours(2);
            var scheduledLocal = TimeZoneInfo.ConvertTime(scheduledUtc, localZone);
            var policy = new UpdatePolicy
            {
                MaintenanceWindowStart = scheduledLocal.AddMinutes(-30).ToString("HH:mm"),
                MaintenanceWindowEnd = scheduledLocal.AddMinutes(30).ToString("HH:mm"),
            };

            var result = await starts.StartAsync(
                Request(["pc-local-zone"], policy, scheduledStartAt: scheduledUtc),
                localNow, UtcNoon, default);

            Assert.Equal(StatusCodes.Status200OK, result.StatusCode);
            var jobId = Assert.Single(result.Response!.JobIds);
            var transition = Assert.Single(
                await store.GetTransitionsAsync(jobId), item => item.Event == "start-scheduled");
            Assert.Contains(scheduledLocal.ToString("HH:mm"), transition.Message);
        });
    }

    [Fact]
    public void DashboardAndDocs_DescribeScheduledNightStart()
    {
        var contracts = Read("src/UpdateAgent.LabManager/Models/ApiContracts.cs");
        Assert.Contains("ScheduledStartAt", contracts);

        var index = Read("src/UpdateAgent.LabManager/wwwroot/index.html");
        Assert.Contains("id=\"p-scheduled-start\"", index);
        Assert.Contains("예약 시작 시각", index);

        var appJs = Read("src/UpdateAgent.LabManager/wwwroot/app.js");
        Assert.Contains("scheduledStartAt", appJs);
        Assert.Contains("예약 시작으로 등록했습니다", appJs);
        // 시작 모달이 요청 정책을 보낼 때 서버 기본 정책의 롤아웃/유지보수 창을 병합해야 한다.
        Assert.Contains("effective?.policy", appJs);
        Assert.Contains("rolloutBatchSize: defaults.rolloutBatchSize", appJs);
        Assert.Contains("maintenanceWindowStart: defaults.maintenanceWindowStart", appJs);

        var deployment = Read("docs/DEPLOYMENT.md");
        foreach (var keyword in new[]
        {
            "야간 예약 시작", "scheduledStartAt", "예약 시작 시각", "예약 시작 대기", "start-scheduled",
        })
        {
            Assert.Contains(keyword, deployment);
        }

        var worklog = Read("docs/WORKLOG.md");
        var heading = "## 2026-12-29 v0.1.138 — 야간 예약 시작";
        Assert.Contains(heading, worklog);
        var section = worklog[worklog.IndexOf(heading, StringComparison.Ordinal)..];
        Assert.Contains("ScheduledStartAt", section);
        Assert.Contains("start-scheduled", section);
    }

    private static JobStartService CreateStartService(LabStore store) =>
        new(store, new AgentPolicyService(store), new LiveEventBus());

    private static StartJobsRequest Request(
        IEnumerable<string> agentIds,
        UpdatePolicy? policy = null,
        string? correlationId = null,
        DateTimeOffset? scheduledStartAt = null) =>
        new()
        {
            AgentIds = agentIds.ToList(),
            Policy = policy,
            CorrelationId = correlationId,
            ScheduledStartAt = scheduledStartAt,
        };

    private static async Task AddAgentAsync(LabStore store, string id)
    {
        await store.UpsertAgentAsync(
            new AgentInfo
            {
                AgentId = id,
                MachineName = id.ToUpperInvariant(),
            },
            new AgentTelemetry { AgentId = id });
    }

    private static async Task WithStoreAsync(Func<LabStore, string, Task> action)
    {
        var root = Path.Combine(
            Path.GetTempPath(), "UpdateAgentImprovement06", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new LabStore(Path.Combine(root, "lab.db"));
            await store.InitializeAsync();
            await action(store, root);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static string Read(string relativePath)
    {
        var path = Path.Combine(FindRepoRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(path), $"Missing repository file: {relativePath}");
        return File.ReadAllText(path, System.Text.Encoding.UTF8).Replace("\r\n", "\n");
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Directory.Build.props")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repository root not found.");
    }
}
