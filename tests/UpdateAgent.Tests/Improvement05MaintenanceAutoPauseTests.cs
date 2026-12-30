using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using UpdateAgent.Core.Maestro;
using UpdateAgent.Core.Orchestration;
using UpdateAgent.Core.Preflight;
using UpdateAgent.Core.Reboot;
using UpdateAgent.Core.Sessions;
using UpdateAgent.Core.Storage;
using UpdateAgent.Core.Windows;
using UpdateAgent.Core.Windows.Update;
using UpdateAgent.Guards;
using UpdateAgent.LabManager.Live;
using UpdateAgent.LabManager.Models;
using UpdateAgent.LabManager.Services;
using UpdateAgent.LabManager.Storage;
using UpdateAgent.Service.Commands;
using UpdateAgent.Service.Comms;
using UpdateAgent.Service.Configuration;
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;

namespace UpdateAgent.Tests;

/// <summary>
/// v0.1.137 유지보수 창 종료 시 자동 일시정지 회귀 테스트.
/// 서버 발급·중복 방지·에이전트 명령 해석·재개/종료 동작을 함께 확인한다.
/// </summary>
public sealed class Improvement05MaintenanceAutoPauseTests
{
    private static readonly OsInfo Windows11 =
        WindowsOsInfoProvider.Create("Windows 11 Pro", "Professional", "25H2", 26200);

    private static readonly DateTimeOffset LocalNoon =
        new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset UtcNoon =
        new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task WindowEnd_NormalAndMidnightCrossing_AutoPauseOnceWithPayloadAuditAndTransition()
    {
        await WithStoreAsync(async (store, root) =>
        {
            var starts = CreateStartService(store);
            await AddAgentAsync(store, "pc-normal");
            await AddAgentAsync(store, "pc-midnight");

            var normalPolicy = new UpdatePolicy
            {
                MaintenanceWindowStart = "09:00",
                MaintenanceWindowEnd = "17:00",
            };
            var normalStart = await starts.StartAsync(
                Request(["pc-normal"], normalPolicy, "corr-normal-1"), At(10, 0), At(10, 0), default);
            Assert.Equal(200, normalStart.StatusCode);
            var normalJobId = Assert.Single(normalStart.Response!.JobIds);

            // 창 안에서는 아무것도 하지 않는다.
            var service = CreatePauseService(store);
            Assert.Empty(await service.RunOnceAsync(At(16, 59), At(16, 59)));
            Assert.DoesNotContain(
                await store.GetCommandsAsync(),
                command => command.Type == CommandType.PauseJob);

            // 종료 시각은 포함하지 않는다(17:00은 창 밖).
            var paused = await service.RunOnceAsync(At(17, 0), At(17, 0));
            Assert.Equal([normalJobId], paused);
            Assert.Empty(await service.RunOnceAsync(At(18, 0), At(18, 0)));

            // 같은 DB를 새로 열어도 중복 발급하지 않는다.
            var reopened = new LabStore(Path.Combine(root, "lab.db"));
            await reopened.InitializeAsync();
            var reopenedService = CreatePauseService(reopened);
            Assert.Empty(await reopenedService.RunOnceAsync(At(18, 0), At(18, 0)));

            var pauseCommands = (await reopened.GetCommandsAsync())
                .Where(command => command.Type == CommandType.PauseJob)
                .ToList();
            var pause = Assert.Single(pauseCommands);
            Assert.Equal(CommandStatus.Pending, pause.Status);
            Assert.Equal("system", pause.IssuedBy);
            Assert.Equal(12, (pause.ExpiresAt - pause.CreatedAt).TotalHours);
            Assert.Equal(At(17, 0), pause.CreatedAt);
            var payload = UpdateAgentJson.Deserialize<PauseJobCommandPayload>(pause.PayloadJson);
            Assert.NotNull(payload);
            Assert.Equal(PauseReason.MaintenanceWindow, payload!.Reason);
            Assert.Equal("corr-normal-1", payload.CorrelationId);

            var audit = Assert.Single(
                await reopened.GetAuditAsync(),
                entry => entry.Action == "job-maintenance-pause");
            Assert.Equal("system", audit.Actor);
            Assert.Equal($"PC-NORMAL/{normalJobId}", audit.Target);
            Assert.Equal("corr-normal-1", audit.CorrelationId);
            Assert.Contains("유지보수 시간", audit.Detail);

            var transition = Assert.Single(
                await reopened.GetTransitionsAsync(normalJobId),
                item => item.Event == "maintenance-window-pause");
            Assert.Equal("system", transition.Actor);
            Assert.Equal("Pending", transition.FromState);
            Assert.Equal("corr-normal-1", transition.CorrelationId);
            Assert.Contains("09:00~17:00", transition.Message);

            // 자정을 넘기는 창: 23:00 시작, 다음 날 00:30은 창 안, 06:00은 창 밖.
            var midnightPolicy = new UpdatePolicy
            {
                MaintenanceWindowStart = "22:00",
                MaintenanceWindowEnd = "06:00",
            };
            var midnightStart = await starts.StartAsync(
                Request(["pc-midnight"], midnightPolicy), At(23, 0), At(23, 0), default);
            Assert.Equal(200, midnightStart.StatusCode);
            var midnightJobId = Assert.Single(midnightStart.Response!.JobIds);

            Assert.Empty(await service.RunOnceAsync(
                new DateTimeOffset(2026, 11, 28, 0, 30, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 11, 28, 0, 30, 0, TimeSpan.Zero)));
            Assert.Equal([midnightJobId], await service.RunOnceAsync(
                new DateTimeOffset(2026, 11, 28, 6, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 11, 28, 6, 0, 0, TimeSpan.Zero)));

            var midnightPause = Assert.Single(
                await store.GetCommandsAsync(),
                command => command.Type == CommandType.PauseJob && command.AgentId == "pc-midnight");
            var midnightPayload = UpdateAgentJson.Deserialize<PauseJobCommandPayload>(midnightPause.PayloadJson);
            Assert.Equal(PauseReason.MaintenanceWindow, midnightPayload!.Reason);
            Assert.Contains("22:00~06:00", Assert.Single(
                await store.GetTransitionsAsync(midnightJobId),
                item => item.Event == "maintenance-window-pause").Message);
        });
    }

    [Fact]
    public async Task AutoPause_SkipsInsideWindowNoWindowTerminalPausedAndUndispatchedRollout()
    {
        await WithStoreAsync(async (store, _) =>
        {
            var windowPolicy = new UpdatePolicy
            {
                MaintenanceWindowStart = "09:00",
                MaintenanceWindowEnd = "17:00",
            };

            async Task AddJobAsync(string id, UpdateJobState state, UpdatePolicy? policy, bool pendingRollout)
            {
                await store.SaveJobSummaryAsync(
                    new JobSummary
                    {
                        JobId = id,
                        AgentId = "agent-" + id,
                        AgentName = "PC-" + id.ToUpperInvariant(),
                        State = state,
                    },
                    "PC-" + id.ToUpperInvariant(),
                    policy: policy,
                    correlationId: "corr-" + id);
                if (pendingRollout)
                {
                    await store.SaveRolloutScheduleAsync(new JobRolloutSchedule
                    {
                        JobId = id,
                        AgentId = "agent-" + id,
                        MachineName = "PC-" + id.ToUpperInvariant(),
                        BatchIndex = 2,
                        BatchCount = 2,
                        IntervalSeconds = 10,
                        DueAt = UtcNoon.AddSeconds(10),
                        PayloadJson = "{}",
                    }, null);
                }
            }

            await AddJobAsync("job-inside", UpdateJobState.Installing, windowPolicy, false);
            await AddJobAsync("job-nowindow", UpdateJobState.Installing, null, false);
            await AddJobAsync("job-completed", UpdateJobState.Completed, windowPolicy, false);
            await AddJobAsync("job-failed", UpdateJobState.Failed, windowPolicy, false);
            await AddJobAsync("job-cancelled", UpdateJobState.Cancelled, windowPolicy, false);
            await AddJobAsync("job-paused", UpdateJobState.Paused, windowPolicy, false);
            await AddJobAsync("job-rollout-pending", UpdateJobState.Pending, windowPolicy, true);
            await AddJobAsync("job-candidate", UpdateJobState.Installing, windowPolicy, false);

            var paused = await store.AutoPauseJobsOutsideMaintenanceWindowAsync(
                At(12, 0), At(12, 0));
            Assert.Empty(paused);
            Assert.Empty(await store.GetCommandsAsync());

            paused = await store.AutoPauseJobsOutsideMaintenanceWindowAsync(
                At(18, 0), At(18, 0));
            Assert.Equal(
                ["job-candidate", "job-inside"],
                paused.OrderBy(id => id, StringComparer.Ordinal).ToArray());

            var commands = await store.GetCommandsAsync();
            Assert.Equal(2, commands.Count);
            Assert.All(commands, command => Assert.Equal(CommandType.PauseJob, command.Type));
            Assert.Equal(
                ["agent-job-candidate", "agent-job-inside"],
                commands.Select(command => command.AgentId)
                    .OrderBy(id => id, StringComparer.Ordinal)
                    .ToArray());
        });
    }

    [Fact]
    public async Task PolicyFallback_UsesDetailAndRolloutPayloadEvenWhenPolicyJsonCorrupt()
    {
        await WithStoreAsync(async (store, root) =>
        {
            var dbPath = Path.Combine(root, "lab.db");
            var windowPolicy = new UpdatePolicy
            {
                MaintenanceWindowStart = "09:00",
                MaintenanceWindowEnd = "17:00",
            };

            // 1) policy_json이 손상돼도 detail_json의 정책으로 판정한다.
            await store.SaveJobAsync(new JobDetail
            {
                Summary = new JobSummary
                {
                    JobId = "job-detail-fallback",
                    AgentId = "agent-detail",
                    State = UpdateJobState.Installing,
                },
                Policy = windowPolicy,
            }, "PC-DETAIL");
            await ExecuteSqlAsync(
                dbPath,
                "UPDATE jobs SET policy_json = '{broken' WHERE job_id = 'job-detail-fallback';");

            // 2) policy_json/detail_json이 모두 없으면 배치 payload의 StartJob 정책을 쓴다.
            //    이미 발급된 배치(dispatched_at 기록)만 자동 일시정지 대상이다.
            await store.SaveJobSummaryAsync(new JobSummary
            {
                JobId = "job-rollout-fallback",
                AgentId = "agent-rollout",
                State = UpdateJobState.Pending,
            }, "PC-ROLLOUT", correlationId: "corr-rollout");
            await store.SaveRolloutScheduleAsync(new JobRolloutSchedule
            {
                JobId = "job-rollout-fallback",
                AgentId = "agent-rollout",
                MachineName = "PC-ROLLOUT",
                BatchIndex = 1,
                BatchCount = 1,
                IntervalSeconds = 0,
                DueAt = UtcNoon,
                PayloadJson = UpdateAgentJson.Serialize(new StartJobCommandPayload
                {
                    JobId = "job-rollout-fallback",
                    Policy = windowPolicy,
                    CorrelationId = "corr-rollout",
                }),
            }, new AgentCommand
            {
                CommandId = "cmd-rollout-first",
                AgentId = "agent-rollout",
                Type = CommandType.StartJob,
                PayloadJson = "{}",
                CreatedAt = UtcNoon,
                ExpiresAt = UtcNoon.AddHours(12),
            });

            // 3) 어느 출처에도 정책이 없으면 일시정지하지 않는다.
            await store.SaveJobSummaryAsync(new JobSummary
            {
                JobId = "job-no-policy",
                AgentId = "agent-none",
                State = UpdateJobState.Installing,
            }, "PC-NONE");

            var paused = await store.AutoPauseJobsOutsideMaintenanceWindowAsync(
                At(18, 0), At(18, 0));

            Assert.Equal(["job-detail-fallback", "job-rollout-fallback"], paused.OrderBy(x => x).ToArray());
            var commands = await store.GetCommandsAsync();
            Assert.Equal(2, commands.Count(command => command.Type == CommandType.PauseJob));
            Assert.Contains(commands, command =>
                command.AgentId == "agent-rollout"
                && UpdateAgentJson.Deserialize<PauseJobCommandPayload>(command.PayloadJson)!.CorrelationId
                    == "corr-rollout");
            Assert.DoesNotContain(commands, command => command.AgentId == "agent-none");
        });
    }

    [Fact]
    public async Task JobStartService_PersistsEffectivePolicyOnJobRowAndLaterReportsDoNotOverwrite()
    {
        await WithStoreAsync(async (store, root) =>
        {
            var starts = CreateStartService(store);
            await AddAgentAsync(store, "pc-policy");
            var policy = new UpdatePolicy
            {
                MaintenanceWindowStart = "22:00",
                MaintenanceWindowEnd = "06:00",
            };

            var start = await starts.StartAsync(
                Request(["pc-policy"], policy), At(23, 0), At(23, 0), default);
            Assert.Equal(200, start.StatusCode);
            var jobId = Assert.Single(start.Response!.JobIds);

            var storedJson = await ScalarAsync(
                Path.Combine(root, "lab.db"),
                "SELECT policy_json FROM jobs WHERE job_id = $id;",
                ("$id", jobId));
            var stored = UpdateAgentJson.Deserialize<UpdatePolicy>(storedJson!);
            Assert.NotNull(stored);
            Assert.Equal("22:00", stored!.MaintenanceWindowStart);
            Assert.Equal("06:00", stored.MaintenanceWindowEnd);

            // 에이전트 보고처럼 다른 정책으로 상세를 덮어써도 시작 시 정책을 유지한다.
            var job = await store.GetJobAsync(jobId);
            Assert.NotNull(job);
            await store.SaveJobAsync(new JobDetail
            {
                Summary = job!.Summary with { State = UpdateJobState.Installing },
                Policy = UpdatePolicy.Default,
            }, job.MachineName);

            storedJson = await ScalarAsync(
                Path.Combine(root, "lab.db"),
                "SELECT policy_json FROM jobs WHERE job_id = $id;",
                ("$id", jobId));
            stored = UpdateAgentJson.Deserialize<UpdatePolicy>(storedJson!);
            Assert.Equal("22:00", stored!.MaintenanceWindowStart);
            Assert.Equal("06:00", stored.MaintenanceWindowEnd);
        });
    }

    [Fact]
    public async Task MaintenanceWindowPauseService_RunOnceUsesStoreAndSignalsWhenPaused()
    {
        await WithStoreAsync(async (store, _) =>
        {
            var starts = CreateStartService(store);
            await AddAgentAsync(store, "pc-hosted");
            var policy = new UpdatePolicy
            {
                MaintenanceWindowStart = "09:00",
                MaintenanceWindowEnd = "17:00",
            };
            var start = await starts.StartAsync(
                Request(["pc-hosted"], policy), At(10, 0), At(10, 0), default);
            Assert.Equal(200, start.StatusCode);

            var service = CreatePauseService(store);
            Assert.Single(await service.RunOnceAsync(At(18, 0), At(18, 0)));

            // 호스티드 루프가 5초 주기로 확인하고, 일시정지가 있을 때만 모니터에 신호한다.
            var source = Read("src/UpdateAgent.LabManager/Services/MaintenanceWindowPauseService.cs");
            Assert.Contains("PeriodicTimer(TimeSpan.FromSeconds(5))", source);
            Assert.Contains("_liveEvents.Signal()", source);
        });
    }

    [Fact]
    public async Task CommandExecutor_PauseJob_ParsesMaintenanceWindowLegacyManualAndRejectsMalformed()
    {
        var maintenancePayload = UpdateAgentJson.Serialize(new PauseJobCommandPayload
        {
            Reason = PauseReason.MaintenanceWindow,
            CorrelationId = "corr-pause",
        });
        var maintenance = await ExecutePauseAsync(maintenancePayload);
        Assert.True(maintenance.Result.Success, maintenance.Result.Message);
        Assert.Contains("유지보수 시간이 종료되어", maintenance.Result.Message);
        Assert.Equal(PauseReason.MaintenanceWindow, maintenance.Summary!.PauseReason);
        Assert.Null(maintenance.Summary.PauseUntil);
        Assert.Contains("교사가 재개할 때까지 대기", maintenance.Summary.Message);
        Assert.Equal(PauseReason.MaintenanceWindow, maintenance.Store.Detail!.Summary.PauseReason);
        Assert.Null(maintenance.Store.Detail.Summary.PauseUntil);

        var legacy = await ExecutePauseAsync("{}");
        Assert.True(legacy.Result.Success, legacy.Result.Message);
        Assert.Equal("작업을 일시중지했습니다.", legacy.Result.Message);
        Assert.Equal(PauseReason.Manual, legacy.Summary!.PauseReason);
        Assert.NotNull(legacy.Summary.PauseUntil);

        var manual = await ExecutePauseAsync(UpdateAgentJson.Serialize(
            new PauseJobCommandPayload { Reason = PauseReason.Manual }));
        Assert.True(manual.Result.Success, manual.Result.Message);
        Assert.Equal(PauseReason.Manual, manual.Summary!.PauseReason);

        var unknownReason = await ExecutePauseAsync("""{"reason":"wuBusy"}""");
        Assert.True(unknownReason.Result.Success, unknownReason.Result.Message);
        Assert.Equal(PauseReason.Manual, unknownReason.Summary!.PauseReason);
        Assert.Equal("작업을 일시중지했습니다.", unknownReason.Result.Message);

        var malformed = await ExecutePauseAsync("{not-json");
        Assert.False(malformed.Result.Success);
        Assert.Contains("payload", malformed.Result.Message);
        Assert.Equal(UpdateJobState.Installing, malformed.Store.Detail!.Summary.State);
        Assert.Equal(PauseReason.None, malformed.Store.Detail.Summary.PauseReason);
    }

    [Fact]
    public async Task Runner_MaintenanceWindowPauseHasNoDeadlineAndDoesNotAutoResume()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scanCount = 0;
        var wua = new FakeWua
        {
            ScanHandler = async (_, token) =>
            {
                if (Interlocked.Increment(ref scanCount) == 1)
                {
                    entered.TrySetResult();
                    await release.Task.WaitAsync(token);
                }

                return new WuaScanResult();
            },
        };
        var store = new FakeAgentStore();
        await using var runner = CreateRunner(store, wua);
        await runner.InitializeAsync();
        var policy = UpdatePolicy.Default with
        {
            RequireMaestroManualConfirmation = false,
            MaxPauseHours = 1,
            PauseOnUserLogon = false,
        };
        await runner.StartAsync(policy, maestroConfirmed: false);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var pausedSummary = await runner.PauseAsync(PauseReason.MaintenanceWindow);
        Assert.NotNull(pausedSummary);

        // 최대 일시정지 시간(1시간)을 한참 넘긴 시각으로 바꿔 두어도 자동 재개되지 않아야 한다.
        typeof(UpdateJobRunner)
            .GetField("_pausedSince", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(runner, UtcClock.Now.AddHours(-2));
        release.TrySetResult();

        try
        {
            await WaitUntilAsync(() => runner.Current?.Summary.State == UpdateJobState.Paused
                && runner.Current.Summary.PauseReason == PauseReason.MaintenanceWindow);
            await Task.Delay(400);

            Assert.Equal(UpdateJobState.Paused, runner.Current!.Summary.State);
            Assert.Equal(PauseReason.MaintenanceWindow, runner.Current.Summary.PauseReason);
            Assert.Null(runner.Current.Summary.PauseUntil);
            Assert.Contains("유지보수 시간이 종료되어", runner.Current.Summary.Message);

            await runner.ResumeFromPauseAsync();
            await WaitUntilAsync(
                () => runner.Current?.Summary.IsTerminal == true, TimeSpan.FromSeconds(15));
            Assert.Equal(UpdateJobState.Completed, runner.Current!.Summary.State);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task Runner_DisposeDuringMaintenanceWindowPausePreservesReasonAndNoDeadline()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new FakeAgentStore();
        var wua = new FakeWua
        {
            ScanHandler = async (_, token) =>
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(token);
                return new WuaScanResult();
            },
        };
        var runner = CreateRunner(store, wua);
        await runner.InitializeAsync();
        await runner.StartAsync(
            UpdatePolicy.Default with { RequireMaestroManualConfirmation = false },
            maestroConfirmed: false);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await runner.PauseAsync(PauseReason.MaintenanceWindow);
        await runner.DisposeAsync();
        release.TrySetResult();

        var last = store.Saved[^1].Summary;
        Assert.Equal(UpdateJobState.Paused, last.State);
        Assert.Equal(PauseReason.MaintenanceWindow, last.PauseReason);
        Assert.Null(last.PauseUntil);
        Assert.Contains("서비스 종료로", last.Message);
    }

    [Fact]
    public async Task UrgentMaintenancePauseBeforeStartJob_KeepsNextJobPausedWithoutScanning()
    {
        var scanCount = 0;
        var wua = new FakeWua
        {
            ScanHandler = (_, _) =>
            {
                Interlocked.Increment(ref scanCount);
                return Task.FromResult(new WuaScanResult());
            },
        };
        var store = new FakeAgentStore();
        await using var runner = CreateRunner(store, wua);
        await runner.InitializeAsync();
        var executor = new CommandExecutor(
            runner, null!, null!, store, new ServerPolicyProvider(store),
            NullLogger<CommandExecutor>.Instance);

        // 바쁜 에이전트의 긴급 레인에서 유지보수 자동 일시정지가 StartJob보다 먼저 도착할 수 있다.
        // 활성 작업이 없으므로 PauseJob은 no-op 성공을 돌려주지만, 다음 시작에 의도가 이어져야 한다.
        await executor.ExecuteAsync(
        [
            new AgentCommand
            {
                CommandId = "cmd-pause-early",
                AgentId = "agent-test",
                Type = CommandType.PauseJob,
                PayloadJson = UpdateAgentJson.Serialize(new PauseJobCommandPayload
                {
                    Reason = PauseReason.MaintenanceWindow,
                    CorrelationId = "corr-maint-early",
                }),
            },
        ]);
        var pauseResult = Assert.Single(executor.SnapshotResults());
        Assert.True(pauseResult.Success);
        Assert.Contains("유지보수 창 밖", pauseResult.Message);

        await executor.ExecuteAsync(
        [
            new AgentCommand
            {
                CommandId = "cmd-start-after-pause",
                AgentId = "agent-test",
                Type = CommandType.StartJob,
                PayloadJson = UpdateAgentJson.Serialize(new StartJobCommandPayload
                {
                    JobId = "job-after-maint-pause",
                    MaestroConfirmed = true,
                    Policy = UpdatePolicy.Default with
                    {
                        RequireMaestroManualConfirmation = false,
                        PauseOnUserLogon = false,
                    },
                }),
            },
        ]);

        await WaitUntilAsync(() => store.Saved.Any(item =>
            item.Summary.State == UpdateJobState.Paused &&
            item.Summary.PauseReason == PauseReason.MaintenanceWindow));
        var paused = store.Saved[^1].Summary;
        Assert.Equal("job-after-maint-pause", paused.JobId);
        Assert.Equal(PauseReason.MaintenanceWindow, paused.PauseReason);
        Assert.Null(paused.PauseUntil);
        Assert.Equal(0, scanCount);
    }

    [Fact]
    public async Task AutoPause_AfterCancellingPendingRolloutRows_StillPausesActiveJob()
    {
        await WithStoreAsync(async (store, _) =>
        {
            var starts = CreateStartService(store);
            await AddAgentAsync(store, "pc-rollout-a");
            await AddAgentAsync(store, "pc-rollout-b");
            var policy = new UpdatePolicy
            {
                RolloutBatchSize = 1,
                RolloutIntervalSeconds = 600,
                MaintenanceWindowStart = "09:00",
                MaintenanceWindowEnd = "17:00",
            };
            var start = await starts.StartAsync(
                Request(["pc-rollout-a", "pc-rollout-b"], policy, "corr-cancel-pending"),
                At(10, 0), At(10, 0), default);
            Assert.Equal(200, start.StatusCode);
            var jobIds = start.Response!.JobIds;
            Assert.Equal(2, jobIds.Count);
            var pendingJobId = jobIds[1];
            var schedule = await store.GetRolloutScheduleAsync(pendingJobId);
            Assert.NotNull(schedule);
            Assert.Null(schedule!.DispatchedAt);
            Assert.True(await store.CancelRolloutAsync(pendingJobId, At(10, 1)));

            // 미발송 배치가 취소된 행만 남아 있으므로 이 작업도 창 밖 자동 일시정지 대상이다.
            var pauseService = CreatePauseService(store);
            Assert.Contains(pendingJobId, await pauseService.RunOnceAsync(At(17, 0), At(17, 0)));
            Assert.Empty(await pauseService.RunOnceAsync(At(18, 0), At(18, 0)));
        });
    }

    [Fact]
    public void DocsAndWiring_DescribeMaintenanceWindowAutoPause()
    {
        var program = Read("src/UpdateAgent.LabManager/Program.cs");
        Assert.Contains("AddHostedService<MaintenanceWindowPauseService>()", program);

        var deployment = Read("docs/DEPLOYMENT.md");
        foreach (var keyword in new[]
        {
            "자동 일시정지", "PauseJob", "교사가 재개", "maintenanceWindow", "5초",
        })
        {
            Assert.Contains(keyword, deployment);
        }

        var worklog = Read("docs/WORKLOG.md");
        var heading = "## 2026-12-28 v0.1.137 — 유지보수 창 종료 시 자동 일시정지";
        Assert.Contains(heading, worklog);
        var start = worklog.IndexOf(heading, StringComparison.Ordinal);
        var section = worklog[start..];
        Assert.Contains("PauseReason.MaintenanceWindow", section);
        Assert.Contains("maintenance_paused_at", section);
    }

    private static MaintenanceWindowPauseService CreatePauseService(LabStore store) =>
        new(store, new LiveEventBus(), NullLogger<MaintenanceWindowPauseService>.Instance);

    private static JobStartService CreateStartService(LabStore store) =>
        new(store, new AgentPolicyService(store), new LiveEventBus());

    private static StartJobsRequest Request(
        IEnumerable<string> agentIds,
        UpdatePolicy? policy = null,
        string? correlationId = null) =>
        new()
        {
            AgentIds = agentIds.ToList(),
            Policy = policy,
            CorrelationId = correlationId,
        };

    private static DateTimeOffset At(int hour, int minute) =>
        new(2026, 11, 27, hour, minute, 0, TimeSpan.Zero);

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
            Path.GetTempPath(), "UpdateAgentImprovement05", Guid.NewGuid().ToString("N"));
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
            TryDelete(root);
        }
    }

    private static async Task ExecuteSqlAsync(
        string dbPath,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqliteConnection($"Data Source={dbPath}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string?> ScalarAsync(
        string dbPath,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqliteConnection($"Data Source={dbPath}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return (await command.ExecuteScalarAsync())?.ToString();
    }

    private static void TryDelete(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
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

    private static async Task<(
        CommandResult Result,
        FakeAgentStore Store,
        JobSummary? Summary)> ExecutePauseAsync(string payloadJson)
    {
        var store = new FakeAgentStore
        {
            Detail = new JobDetail
            {
                Summary = new JobSummary
                {
                    JobId = "job-pause",
                    AgentId = "agent-test",
                    AgentName = "PC-TEST",
                    State = UpdateJobState.Installing,
                    Phase = "설치",
                },
                Policy = UpdatePolicy.Default with
                {
                    RequireMaestroManualConfirmation = false,
                    MaxPauseHours = 1,
                },
            },
        };
        var runner = CreateRunner(store);
        await runner.InitializeAsync();
        try
        {
            var executor = new CommandExecutor(
                runner,
                null!,
                null!,
                store,
                new ServerPolicyProvider(store),
                NullLogger<CommandExecutor>.Instance);
            await executor.ExecuteAsync(
            [
                new AgentCommand
                {
                    CommandId = "cmd-pause-" + Guid.NewGuid().ToString("N"),
                    AgentId = "agent-test",
                    Type = CommandType.PauseJob,
                    PayloadJson = payloadJson,
                },
            ]);
            var result = Assert.Single(executor.SnapshotResults());
            return (result, store, runner.Current?.Summary ?? store.Detail?.Summary);
        }
        finally
        {
            await runner.DisposeAsync();
        }
    }

    private static UpdateJobRunner CreateRunner(FakeAgentStore store, FakeWua? wua = null) =>
        new(
            wua ?? new FakeWua(),
            store,
            new FakePreflight(),
            new FakeMaestro(),
            new FakeReboot(),
            new FakeSessions(),
            NullJobProgressSink.Instance,
            NullLogger<UpdateJobRunner>.Instance,
            new UpdateJobRunnerOptions
            {
                AgentId = "agent-test",
                OsOverride = Windows11,
                DryRun = true,
            });

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(20);
        }

        throw new TimeoutException("작업이 제한 시간 내에 종료되지 않았습니다.");
    }

    private sealed class FakeAgentStore : IJobStore
    {
        private readonly object _gate = new();

        public JobDetail? Detail { get; set; }
        public List<JobDetail> Saved { get; } = [];

        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task SaveJobAsync(JobDetail detail, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                Detail = detail;
                Saved.Add(detail);
            }

            return Task.CompletedTask;
        }

        public Task<JobDetail?> GetJobAsync(string jobId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Detail);

        public Task<JobDetail?> GetActiveJobAsync(string agentId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Detail is { Summary.IsTerminal: false } ? Detail : null);

        public Task<IReadOnlyList<JobSummary>> GetRecentJobsAsync(
            string agentId, int limit = 20, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<JobSummary>>([]);

        public Task<string?> GetSettingAsync(string key, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task SetSettingAsync(
            string key, string value, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeWua : IWuaClient
    {
        public Func<bool, CancellationToken, Task<WuaScanResult>>? ScanHandler { get; init; }

        public Task<WuaScanResult> ScanAsync(bool includeDrivers, CancellationToken cancellationToken = default) =>
            ScanHandler?.Invoke(includeDrivers, cancellationToken) ?? Task.FromResult(new WuaScanResult());

        public Task<WuaOperationResult> DownloadAsync(
            WuaUpdate update, CancellationToken cancellationToken = default) =>
            Task.FromResult(WuaOperationResult.Ok());

        public Task<WuaInstallResult> InstallAsync(
            WuaUpdate update, CancellationToken cancellationToken = default) =>
            Task.FromResult(WuaInstallResult.Ok(false));

        public Task<WuaSystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new WuaSystemStatus());

        public Task<bool> IsBusyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }

    private sealed class FakePreflight : IPreflightChecker
    {
        public Task<PreflightResult> CheckAsync(
            UpdatePolicy policy,
            OsInfo os,
            MaestroDetectionResult maestro,
            bool maestroConfirmed,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new PreflightResult
            {
                Checks = [PreflightCheck.Pass("테스트", "통과")],
            });
    }

    private sealed class FakeMaestro : IRestorationProvider
    {
        public string Name => "Test";

        public Task<MaestroDetectionResult> DetectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(MaestroDetectionResult.NotInstalled);

        public Task<MaestroChecklist> GetChecklistAsync(
            string jobId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new MaestroChecklist { JobId = jobId });

        public Task<MaestroChecklist> ConfirmProtectionSuspendedAsync(
            string jobId, string confirmedBy, CancellationToken cancellationToken = default) =>
            Task.FromResult(new MaestroChecklist { JobId = jobId });

        public Task<RestoreMarker> WriteResumeMarkerAsync(
            string jobId,
            string agentId,
            int bootCount,
            string phase,
            CancellationToken cancellationToken = default) => Task.FromResult(new RestoreMarker
            {
                JobId = jobId,
                AgentId = agentId,
                BootCount = bootCount,
                Phase = phase,
                Nonce = Guid.NewGuid().ToString("N"),
            });

        public Task<MarkerVerificationResult> VerifyAfterRebootAsync(
            string jobId, CancellationToken cancellationToken = default) =>
            Task.FromResult(MarkerVerificationResult.Ok(new RestoreMarker
            {
                JobId = jobId,
                AgentId = "agent-test",
                Nonce = "test",
            }));
    }

    private sealed class FakeReboot : IRebootManager
    {
        public Task ScheduleRebootAsync(
            int delaySeconds, string reason, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task CancelRebootAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task ScheduleShutdownAsync(
            int delaySeconds, string reason, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public RebootPendingProbeResult ProbeRebootPending() => RebootPendingProbeResult.Ok(false);
    }

    private sealed class FakeSessions : IUserSessionProbe
    {
        public bool HasInteractiveUser() => false;

        public UserSessionProbeResult Probe() => UserSessionProbeResult.Success([]);
    }
}
