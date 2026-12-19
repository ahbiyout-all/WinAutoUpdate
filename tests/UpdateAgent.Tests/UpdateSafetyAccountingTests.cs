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
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;

namespace UpdateAgent.Tests;

/// <summary>
/// 취소/일시중지가 예약 전원과 재부팅 횟수를 일관되게 다루는지,
/// 재부팅 후 롤백된 업데이트를 다시 설치하는지 고정한다.
/// </summary>
public sealed class UpdateSafetyAccountingTests
{
    private static readonly OsInfo Windows11 =
        WindowsOsInfoProvider.Create("Windows 11 Pro", "Professional", "25H2", 26200);

    [Fact]
    public void Summary_PowerAndRollbackFieldsRoundTripThroughJson()
    {
        var json = UpdateAgentJson.Serialize(new JobSummary
        {
            JobId = "job-1",
            PowerActionScheduled = true,
            RollbackCheckPending = true,
            RolledBackItems = 2,
        });

        var parsed = UpdateAgentJson.Deserialize<JobSummary>(json);

        Assert.NotNull(parsed);
        Assert.True(parsed!.PowerActionScheduled);
        Assert.True(parsed.RollbackCheckPending);
        Assert.Equal(2, parsed.RolledBackItems);
    }

    [Theory]
    [InlineData(UpdateJobState.Completed, 2, true)]
    [InlineData(UpdateJobState.Completed, 0, false)]
    [InlineData(UpdateJobState.Failed, 2, false)]
    [InlineData(UpdateJobState.Cancelled, 1, false)]
    public void HasWarnings_OnlyForCompletedJobsWithFailedItems(
        UpdateJobState state, int failedItems, bool expected)
    {
        var summary = new JobSummary
        {
            JobId = "job-warning",
            State = state,
            FailedItems = failedItems,
        };

        Assert.Equal(expected, summary.HasWarnings);
        var json = UpdateAgentJson.Serialize(summary);
        Assert.Contains($"\"hasWarnings\":{(expected ? "true" : "false")}", json);
        Assert.Equal(
            expected,
            UpdateAgentJson.Deserialize<JobSummary>(json)!.HasWarnings);
    }

    [Fact]
    public async Task Cancel_NonForce_CancelsOwnedScheduledRebootAndRollsBackCount()
    {
        var reboot = new FakeReboot();
        var store = new FakeStore
        {
            Detail = Detail(
                UpdateJobState.Rebooting,
                powerScheduled: true,
                rebootCount: 1),
        };
        await using var runner = CreateRunner(store, reboot: reboot);
        await runner.InitializeAsync();

        var summary = await runner.CancelAsync();

        Assert.Equal(1, reboot.CancelCount);
        Assert.Equal(UpdateJobState.Cancelled, summary!.State);
        Assert.False(summary.PowerActionScheduled);
        Assert.Equal(0, summary.RebootCount);
    }

    [Fact]
    public async Task Cancel_NonForce_LeavesExternalScheduledRebootAlone()
    {
        var reboot = new FakeReboot();
        var store = new FakeStore
        {
            Detail = Detail(
                UpdateJobState.Rebooting,
                powerScheduled: false,
                rebootCount: 1),
        };
        await using var runner = CreateRunner(store, reboot: reboot);
        await runner.InitializeAsync();

        var summary = await runner.CancelAsync();

        Assert.Equal(0, reboot.CancelCount);
        Assert.Equal(UpdateJobState.Cancelled, summary!.State);
        Assert.Equal(1, summary.RebootCount);
    }

    [Fact]
    public async Task Pause_CancelsOwnedRecheckRebootAndRollsBackCounts()
    {
        var reboot = new FakeReboot();
        var store = new FakeStore
        {
            Detail = Detail(
                UpdateJobState.Rebooting,
                powerScheduled: true,
                rebootCount: 1,
                recheckCount: 1,
                recheckPending: true),
        };
        await using var runner = CreateRunner(store, reboot: reboot);
        await runner.InitializeAsync();

        var summary = await runner.PauseAsync(PauseReason.Manual);

        Assert.Equal(1, reboot.CancelCount);
        Assert.Equal(UpdateJobState.Paused, summary!.State);
        Assert.False(summary.PowerActionScheduled);
        Assert.Equal(0, summary.RebootCount);
        Assert.Equal(0, summary.RecheckCount);
        Assert.False(summary.RecheckPending);
    }

    [Fact]
    public async Task Pause_KeepsExternalRebootAndCount()
    {
        var reboot = new FakeReboot();
        var store = new FakeStore
        {
            Detail = Detail(
                UpdateJobState.Rebooting,
                powerScheduled: false,
                rebootCount: 1),
        };
        await using var runner = CreateRunner(store, reboot: reboot);
        await runner.InitializeAsync();

        var summary = await runner.PauseAsync(PauseReason.Manual);

        Assert.Equal(0, reboot.CancelCount);
        Assert.Equal(UpdateJobState.Paused, summary!.State);
        Assert.Equal(1, summary.RebootCount);
    }

    [Fact]
    public async Task Reboot_MarksOwnershipAndRollbackCheckThenPauseCancels()
    {
        var wua = new InstallThenRebootWua();
        var reboot = new FakeReboot();
        var store = new FakeStore();
        await using var runner = CreateRunner(store, wua: wua, reboot: reboot);
        await runner.InitializeAsync();

        await runner.StartAsync(
            NonManualPolicy() with { RebootPolicy = RebootPolicy.Auto, MaxRebootCount = 5 },
            maestroConfirmed: false);
        await WaitUntilAsync(() =>
            !runner.IsRunning &&
            runner.Current?.Summary.State is (UpdateJobState.PendingReboot or UpdateJobState.Rebooting));

        Assert.Equal(1, reboot.ScheduleCount);
        Assert.True(runner.Current!.Summary.PowerActionScheduled);
        Assert.True(runner.Current.Summary.RollbackCheckPending);
        Assert.Equal(1, runner.Current.Summary.RebootCount);

        var paused = await runner.PauseAsync(PauseReason.Manual);

        Assert.Equal(1, reboot.CancelCount);
        Assert.Equal(UpdateJobState.Paused, paused!.State);
        Assert.False(paused.PowerActionScheduled);
        Assert.Equal(0, paused.RebootCount);
    }

    [Fact]
    public async Task Resume_ClearsPersistedPowerOwnershipBeforeAnyControlCommand()
    {
        var wua = new InstallThenRebootWua();
        var reboot = new FakeReboot();
        var store = new FakeStore();
        await using (var first = CreateRunner(store, wua: wua, reboot: reboot))
        {
            await first.InitializeAsync();
            await first.StartAsync(
                NonManualPolicy() with { RebootPolicy = RebootPolicy.Auto, MaxRebootCount = 5 },
                maestroConfirmed: false);
            await WaitUntilAsync(() =>
                !first.IsRunning && first.Current?.Summary.PowerActionScheduled == true);
        }

        Assert.True(store.Detail!.Summary.PowerActionScheduled);

        await using var resumed = CreateRunner(store, wua: wua, reboot: reboot);
        await resumed.InitializeAsync();
        await resumed.ResumeIfNeededAsync();

        // 재개 시점에 소유권을 저장소에서도 지워야 재개 전에 도착한 취소가
        // shutdown.exe /a로 다른 도구의 예약을 지우지 않는다.
        Assert.False(store.Detail!.Summary.PowerActionScheduled);
    }

    [Fact]
    public async Task Reboot_ExistingExternalScheduleIsNotOwned()
    {
        var wua = new InstallThenRebootWua();
        var reboot = new FakeReboot { RejectWith1190 = true };
        var store = new FakeStore();
        await using var runner = CreateRunner(store, wua: wua, reboot: reboot);
        await runner.InitializeAsync();

        await runner.StartAsync(
            NonManualPolicy() with { RebootPolicy = RebootPolicy.Auto, MaxRebootCount = 5 },
            maestroConfirmed: false);
        await WaitUntilAsync(() =>
            !runner.IsRunning &&
            runner.Current?.Summary.State is (UpdateJobState.PendingReboot or UpdateJobState.Rebooting));

        Assert.Equal(1, reboot.AttemptCount);
        Assert.Equal(0, reboot.ScheduleCount);
        Assert.False(runner.Current!.Summary.PowerActionScheduled);

        var paused = await runner.PauseAsync(PauseReason.Manual);

        Assert.Equal(0, reboot.CancelCount);
        Assert.Equal(UpdateJobState.Paused, paused!.State);
        // 다른 도구가 예약한 재부팅을 사용했으므로 이 작업의 횟수는 소모된 채로 둔다.
        Assert.Equal(1, paused.RebootCount);
    }

    [Fact]
    public async Task Resume_RequeuesRolledBackUpdateAndReinstalls()
    {
        var update = NewUpdate();
        var wua = new ScriptedWua([update], [], [update], []);
        var reboot = new FakeReboot();
        await using var runner = CreateRunner(new FakeStore(), wua: wua, reboot: reboot);
        await runner.InitializeAsync();

        var policy = NonManualPolicy() with
        {
            RecheckAfterReboot = true,
            MaxRecheckCount = 1,
            MaxRebootCount = 5,
            MaxItemFailureCount = 2,
        };

        await runner.StartAsync(policy, maestroConfirmed: false);
        await WaitUntilAsync(() =>
            !runner.IsRunning && runner.Current?.Summary.RecheckPending == true);
        Assert.Equal(1, wua.InstallCount);
        Assert.True(runner.Current!.Summary.RollbackCheckPending);

        await runner.ResumeIfNeededAsync();
        await WaitUntilAsync(() => runner.Current?.Summary.IsTerminal == true);

        var summary = runner.Current!.Summary;
        Assert.Equal(UpdateJobState.Completed, summary.State);
        Assert.Equal(1, summary.RolledBackItems);
        Assert.False(summary.RollbackCheckPending);
        Assert.Equal(2, wua.InstallCount);
        Assert.Contains("롤백", summary.Message);
    }

    [Fact]
    public async Task Resume_RolledBackUpdatePastFailureLimitIsIsolated()
    {
        var update = NewUpdate();
        var wua = new ScriptedWua([update], [], [update], []);
        var reboot = new FakeReboot();
        await using var runner = CreateRunner(new FakeStore(), wua: wua, reboot: reboot);
        await runner.InitializeAsync();

        var policy = NonManualPolicy() with
        {
            RecheckAfterReboot = true,
            MaxRecheckCount = 1,
            MaxRebootCount = 5,
            MaxItemFailureCount = 1,
        };

        await runner.StartAsync(policy, maestroConfirmed: false);
        await WaitUntilAsync(() =>
            !runner.IsRunning && runner.Current?.Summary.RecheckPending == true);

        await runner.ResumeIfNeededAsync();
        await WaitUntilAsync(() => runner.Current?.Summary.IsTerminal == true);

        var summary = runner.Current!.Summary;
        Assert.Equal(UpdateJobState.Completed, summary.State);
        Assert.Equal(1, summary.RolledBackItems);
        Assert.Equal(1, summary.FailedItems);
        Assert.Equal(1, wua.InstallCount);
    }

    [Fact]
    public async Task Failure_AutoRetriesOnceAndSucceeds()
    {
        var wua = new FailingScanWua(failures: 1);
        await using var runner = CreateRunner(new FakeStore(), wua: wua);
        await runner.InitializeAsync();

        await runner.StartAsync(NonManualPolicy(), maestroConfirmed: false);
        await WaitUntilAsync(() => runner.Current?.Summary.IsTerminal == true);

        var summary = runner.Current!.Summary;
        Assert.Equal(UpdateJobState.Completed, summary.State);
        Assert.Equal(1, summary.AutoRetryCount);
        Assert.Equal(2, wua.ScanCount);
    }

    [Fact]
    public async Task Failure_AutoRetryIsLimitedToOne()
    {
        var wua = new FailingScanWua(failures: int.MaxValue);
        await using var runner = CreateRunner(new FakeStore(), wua: wua);
        await runner.InitializeAsync();

        await runner.StartAsync(NonManualPolicy(), maestroConfirmed: false);
        await WaitUntilAsync(() => runner.Current?.Summary.IsTerminal == true);

        var summary = runner.Current!.Summary;
        Assert.Equal(UpdateJobState.Failed, summary.State);
        Assert.Equal(1, summary.AutoRetryCount);
        Assert.Equal(2, wua.ScanCount);
    }

    private static UpdatePolicy NonManualPolicy() => UpdatePolicy.Default with
    {
        RequireMaestroManualConfirmation = false,
    };

    private static UpdateJobRunner CreateRunner(
        FakeStore store,
        IWuaClient? wua = null,
        FakeReboot? reboot = null) => new(
            wua ?? new InstallThenRebootWua(),
            store,
            new FakePreflight(),
            new FakeMaestro(),
            reboot ?? new FakeReboot(),
            new FakeSessions(),
            NullJobProgressSink.Instance,
            NullLogger<UpdateJobRunner>.Instance,
            new UpdateJobRunnerOptions
            {
                AgentId = "agent-1",
                AgentName = "PC-TEST",
                OsOverride = Windows11,
                // 재시도 대기는 테스트에서 기다리지 않는다.
                AutoRetryDelay = TimeSpan.Zero,
                // 시작 전 재부팅은 PreStartRebootTests가 검증한다. 이 파일은 이후 단계의 회계를 본다.
                SkipPreStartReboot = true,
            });

    private static JobDetail Detail(
        UpdateJobState state,
        bool powerScheduled,
        int rebootCount,
        int recheckCount = 0,
        bool recheckPending = false) => new()
    {
        Summary = new JobSummary
        {
            JobId = "job-safety",
            AgentId = "agent-1",
            State = state,
            PowerActionScheduled = powerScheduled,
            RebootCount = rebootCount,
            RecheckCount = recheckCount,
            RecheckPending = recheckPending,
            StartedAt = UtcClock.Now.AddMinutes(-5),
            UpdatedAt = UtcClock.Now,
        },
        Policy = NonManualPolicy(),
        Items = [new JobItem { UpdateId = "wu-1", State = UpdateItemState.Pending }],
    };

    private static WuaUpdate NewUpdate() => new()
    {
        Info = new UpdateItemInfo
        {
            UpdateId = "11111111-1111-1111-1111-111111111111",
            Title = "테스트 보안 업데이트",
            Category = UpdateCategory.Security,
            KbArticleIds = ["5000001"],
        },
    };

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(20);
        }

        throw new TimeoutException("작업이 제한 시간 내에 기대한 상태에 도달하지 않았습니다.");
    }

    /// <summary>한 번 설치되면 GetSystemStatus가 재부팅 필요를 알리는 WUA.</summary>
    private sealed class InstallThenRebootWua : IWuaClient
    {
        private readonly WuaUpdate _update = NewUpdate();
        private int _installCount;

        public int InstallCount => Volatile.Read(ref _installCount);

        public Task<WuaScanResult> ScanAsync(
            bool includeDrivers, CancellationToken cancellationToken = default) =>
            Task.FromResult(new WuaScanResult { Updates = [_update] });

        public Task<WuaOperationResult> DownloadAsync(
            WuaUpdate update, CancellationToken cancellationToken = default) =>
            Task.FromResult(WuaOperationResult.Ok());

        public Task<WuaInstallResult> InstallAsync(
            WuaUpdate update, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _installCount);
            return Task.FromResult(WuaInstallResult.Ok(false));
        }

        public Task<WuaSystemStatus> GetSystemStatusAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new WuaSystemStatus
            {
                RebootRequired = Volatile.Read(ref _installCount) > 0,
            });

        public Task<bool> IsBusyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }

    /// <summary>검색마다 준비된 결과를 순서대로 돌려주는 WUA. 소진 후에는 빈 결과다.</summary>
    private sealed class ScriptedWua(params WuaUpdate[][] scans) : IWuaClient
    {
        private readonly Queue<WuaUpdate[]> _scans = new(scans);
        private int _installCount;

        public int InstallCount => Volatile.Read(ref _installCount);

        public Task<WuaScanResult> ScanAsync(
            bool includeDrivers, CancellationToken cancellationToken = default)
        {
            var updates = _scans.Count > 0 ? _scans.Dequeue() : [];
            return Task.FromResult(new WuaScanResult { Updates = updates });
        }

        public Task<WuaOperationResult> DownloadAsync(
            WuaUpdate update, CancellationToken cancellationToken = default) =>
            Task.FromResult(WuaOperationResult.Ok());

        public Task<WuaInstallResult> InstallAsync(
            WuaUpdate update, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _installCount);
            return Task.FromResult(WuaInstallResult.Ok(false));
        }

        public Task<WuaSystemStatus> GetSystemStatusAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new WuaSystemStatus { RebootRequired = false });

        public Task<bool> IsBusyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }

    /// <summary>지정한 횟수만큼 검색을 실패시키고 그 뒤에는 빈 결과를 돌려주는 WUA.</summary>
    private sealed class FailingScanWua(int failures) : IWuaClient
    {
        private int _scanCount;

        public int ScanCount => Volatile.Read(ref _scanCount);

        public Task<WuaScanResult> ScanAsync(
            bool includeDrivers, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _scanCount) <= failures)
            {
                // 재시도 대상이 아닌 일반 오류로 작업 실패 경로를 타게 한다.
                throw new WuaException("테스트 검색 오류", unchecked((int)0x80004005));
            }

            return Task.FromResult(new WuaScanResult());
        }

        public Task<WuaOperationResult> DownloadAsync(
            WuaUpdate update, CancellationToken cancellationToken = default) =>
            Task.FromResult(WuaOperationResult.Ok());

        public Task<WuaInstallResult> InstallAsync(
            WuaUpdate update, CancellationToken cancellationToken = default) =>
            Task.FromResult(WuaInstallResult.Ok(false));

        public Task<WuaSystemStatus> GetSystemStatusAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new WuaSystemStatus { RebootRequired = false });

        public Task<bool> IsBusyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }

    private sealed class FakeReboot : IRebootManager
    {
        private int _attemptCount;
        private int _scheduleCount;
        private int _cancelCount;

        public bool RejectWith1190 { get; init; }

        public int AttemptCount => Volatile.Read(ref _attemptCount);
        public int ScheduleCount => Volatile.Read(ref _scheduleCount);
        public int CancelCount => Volatile.Read(ref _cancelCount);

        public Task ScheduleRebootAsync(
            int delaySeconds, string reason, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _attemptCount);
            if (RejectWith1190)
            {
                throw new InvalidOperationException("다른 종료가 이미 예약되어 있습니다 (1190).");
            }

            Interlocked.Increment(ref _scheduleCount);
            return Task.CompletedTask;
        }

        public Task CancelRebootAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _cancelCount);
            return Task.CompletedTask;
        }

        public Task ScheduleShutdownAsync(
            int delaySeconds, string reason, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public RebootPendingProbeResult ProbeRebootPending() => RebootPendingProbeResult.Ok(false);
    }

    private sealed class FakeStore : IJobStore
    {
        public JobDetail? Detail { get; set; }

        public Task InitializeAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task SaveJobAsync(JobDetail detail, CancellationToken cancellationToken = default)
        {
            Detail = detail;
            return Task.CompletedTask;
        }

        public Task<JobDetail?> GetJobAsync(
            string jobId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Detail);

        public Task<JobDetail?> GetActiveJobAsync(
            string agentId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Detail is { Summary.IsTerminal: false } ? Detail : null);

        public Task<IReadOnlyList<JobSummary>> GetRecentJobsAsync(
            string agentId, int limit = 20, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<JobSummary>>([]);

        public Task<string?> GetSettingAsync(
            string key, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task SetSettingAsync(
            string key, string value, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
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
        public Task<MaestroDetectionResult> DetectAsync(
            CancellationToken cancellationToken = default) =>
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
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new RestoreMarker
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
                AgentId = "agent-1",
                Nonce = "safety-test",
            }));
    }

    private sealed class FakeSessions : IUserSessionProbe
    {
        public bool HasInteractiveUser() => false;

        public UserSessionProbeResult Probe() => UserSessionProbeResult.Success([]);
    }
}
