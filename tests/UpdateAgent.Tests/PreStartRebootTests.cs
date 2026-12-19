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

namespace UpdateAgent.Tests;

/// <summary>
/// 작업 시작 전 재부팅(항상, 안내 시간)을 고정하는 회귀 테스트.
/// 재부팅 대기 여부와 무관하게 검색 전에 한 번 재부팅하고, DRY RUN·수동 정책·재부팅 상한이면 하지 않는다.
/// </summary>
public sealed class PreStartRebootTests
{
    private static readonly OsInfo Windows11 =
        WindowsOsInfoProvider.Create("Windows 11 Pro", "Professional", "25H2", 26200);

    [Fact]
    public void Policy_DefaultsToThirtySecondsAndClampsNotice()
    {
        Assert.Equal(30, UpdatePolicy.Default.PreStartRebootNoticeSeconds);
        Assert.Equal(10, (UpdatePolicy.Default with { PreStartRebootNoticeSeconds = 1 })
            .SanitizeFor(Windows11).PreStartRebootNoticeSeconds);
        Assert.Equal(600, (UpdatePolicy.Default with { PreStartRebootNoticeSeconds = 99_999 })
            .SanitizeFor(null).PreStartRebootNoticeSeconds);
        Assert.Equal(45, (UpdatePolicy.Default with { PreStartRebootNoticeSeconds = 45 })
            .SanitizeFor(Windows11).PreStartRebootNoticeSeconds);
        Assert.Equal(PreStartRebootNotice.MinimumSeconds, PreStartRebootNotice.Normalize(-1));
        Assert.Equal(PreStartRebootNotice.MaximumSeconds, PreStartRebootNotice.Normalize(int.MaxValue));
    }

    [Fact]
    public async Task Start_RebootsBeforeScanThenResumesWithoutLogon()
    {
        var wua = new FakeWua { RebootPending = true };
        var store = new FakeStore();
        var reboot = new FakeReboot();
        await using var runner = CreateRunner(store, wua, reboot: reboot);
        await runner.InitializeAsync();

        var started = await runner.StartAsync(NonManualPolicy(), maestroConfirmed: false);

        Assert.True(started.Started);
        await WaitUntilAsync(() => !runner.IsRunning &&
            runner.Current?.Summary.State == UpdateJobState.Rebooting);

        // 검색 전에 한 번만 재부팅하고, 기본 안내 시간 30초를 사용한다.
        Assert.Equal(1, reboot.RebootCount);
        Assert.Equal(30, reboot.LastDelaySeconds);
        Assert.Equal(0, wua.ScanCount);
        Assert.Equal(1, runner.Current!.Summary.RebootCount);
        Assert.Contains("30초", runner.Current.Summary.Message);

        // 재부팅 후 서비스가 로그온 없이 재개하는 경로를 그대로 탄다.
        wua.RebootPending = false;
        var resumed = await runner.ResumeIfNeededAsync();
        Assert.NotNull(resumed);
        await WaitUntilAsync(() => runner.Current?.Summary.IsTerminal == true);

        Assert.Equal(UpdateJobState.Completed, runner.Current!.Summary.State);
        Assert.Equal(1, wua.ScanCount);
        Assert.Equal(1, reboot.RebootCount);
        Assert.Equal(1, runner.Current.Summary.RebootCount);
    }

    [Fact]
    public async Task Start_UsesConfiguredNoticeSeconds()
    {
        var wua = new FakeWua { RebootPending = true };
        var reboot = new FakeReboot();
        await using var runner = CreateRunner(new FakeStore(), wua, reboot: reboot);
        await runner.InitializeAsync();

        var policy = NonManualPolicy() with { PreStartRebootNoticeSeconds = 45 };
        await runner.StartAsync(policy, maestroConfirmed: false);
        await WaitUntilAsync(() => reboot.RebootCount > 0);

        Assert.Equal(45, reboot.LastDelaySeconds);
        Assert.Contains("45초", runner.Current!.Summary.Message);
    }

    [Fact]
    public async Task Start_WithoutPendingReboot_StillRebootsBeforeScan()
    {
        // 교사 요청: 재부팅 대기 여부와 무관하게 검색 전에 항상 재부팅한다.
        var wua = new FakeWua { RebootPending = false };
        var reboot = new FakeReboot();
        await using var runner = CreateRunner(new FakeStore(), wua, reboot: reboot);
        await runner.InitializeAsync();

        await runner.StartAsync(NonManualPolicy(), maestroConfirmed: false);
        await WaitUntilAsync(() => !runner.IsRunning &&
            runner.Current?.Summary.State == UpdateJobState.Rebooting);

        Assert.Equal(1, reboot.RebootCount);
        Assert.Equal(30, reboot.LastDelaySeconds);
        Assert.Equal(0, wua.ScanCount);

        var resumed = await runner.ResumeIfNeededAsync();
        Assert.NotNull(resumed);
        await WaitUntilAsync(() => runner.Current?.Summary.IsTerminal == true);

        Assert.Equal(UpdateJobState.Completed, runner.Current!.Summary.State);
        Assert.Equal(1, wua.ScanCount);
        Assert.Equal(1, reboot.RebootCount);
    }

    [Fact]
    public async Task Start_DryRunWithPendingReboot_DoesNotReboot()
    {
        var wua = new FakeWua { RebootPending = true };
        var reboot = new FakeReboot();
        await using var runner = CreateRunner(
            new FakeStore(),
            wua,
            reboot: reboot,
            options: new UpdateJobRunnerOptions
            {
                AgentId = "agent-1",
                AgentName = "PC-TEST",
                DryRun = true,
                OsOverride = Windows11,
            });
        await runner.InitializeAsync();

        await runner.StartAsync(NonManualPolicy(), maestroConfirmed: false);
        await WaitUntilAsync(() => runner.Current?.Summary.IsTerminal == true);

        Assert.Equal(UpdateJobState.Completed, runner.Current!.Summary.State);
        Assert.Equal(0, reboot.RebootCount);
        Assert.Equal(1, wua.ScanCount);
    }

    [Fact]
    public async Task Start_ManualRebootPolicy_DoesNotRebootBeforeScan()
    {
        var wua = new FakeWua { RebootPending = true };
        var reboot = new FakeReboot();
        await using var runner = CreateRunner(new FakeStore(), wua, reboot: reboot);
        await runner.InitializeAsync();

        var policy = NonManualPolicy() with { RebootPolicy = RebootPolicy.Never };
        await runner.StartAsync(policy, maestroConfirmed: false);
        await WaitUntilAsync(() => runner.Current?.Summary.IsTerminal == true);

        Assert.Equal(UpdateJobState.Completed, runner.Current!.Summary.State);
        Assert.Equal(0, reboot.RebootCount);
        Assert.Equal(1, wua.ScanCount);
    }

    [Fact]
    public async Task Start_ZeroMaxReboots_DoesNotRebootBeforeScan()
    {
        var wua = new FakeWua { RebootPending = true };
        var reboot = new FakeReboot();
        await using var runner = CreateRunner(new FakeStore(), wua, reboot: reboot);
        await runner.InitializeAsync();

        var policy = NonManualPolicy() with { MaxRebootCount = 0 };
        await runner.StartAsync(policy, maestroConfirmed: false);
        await WaitUntilAsync(() => runner.Current?.Summary.IsTerminal == true);

        Assert.Equal(UpdateJobState.Completed, runner.Current!.Summary.State);
        Assert.Equal(0, reboot.RebootCount);
        Assert.Equal(1, wua.ScanCount);
    }

    private static UpdatePolicy NonManualPolicy() => UpdatePolicy.Default with
    {
        RequireMaestroManualConfirmation = false,
    };

    private static UpdateJobRunner CreateRunner(
        FakeStore store,
        FakeWua? wua = null,
        FakeReboot? reboot = null,
        UpdateJobRunnerOptions? options = null) => new(
            wua ?? new FakeWua(),
            store,
            new FakePreflight(),
            new FakeMaestro(),
            reboot ?? new FakeReboot(),
            new FakeSessions(),
            new NullSink(),
            NullLogger<UpdateJobRunner>.Instance,
            options ?? new UpdateJobRunnerOptions
            {
                AgentId = "agent-1",
                AgentName = "PC-TEST",
                OsOverride = Windows11,
            });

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

    private sealed class FakeWua : IWuaClient
    {
        private int _scanCount;
        private int _statusCount;

        public bool RebootPending { get; set; }
        public int ScanCount => Volatile.Read(ref _scanCount);
        public int StatusCount => Volatile.Read(ref _statusCount);

        public Task<WuaScanResult> ScanAsync(
            bool includeDrivers, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _scanCount);
            return Task.FromResult(new WuaScanResult());
        }

        public Task<WuaOperationResult> DownloadAsync(
            WuaUpdate update, CancellationToken cancellationToken = default) =>
            Task.FromResult(WuaOperationResult.Ok());

        public Task<WuaInstallResult> InstallAsync(
            WuaUpdate update, CancellationToken cancellationToken = default) =>
            Task.FromResult(WuaInstallResult.Ok(false));

        public Task<WuaSystemStatus> GetSystemStatusAsync(
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _statusCount);
            return Task.FromResult(new WuaSystemStatus { RebootRequired = RebootPending });
        }

        public Task<bool> IsBusyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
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
                Nonce = "pre-start-reboot-test",
            }));
    }

    private sealed class FakeReboot : IRebootManager
    {
        private int _rebootCount;
        private int _lastDelaySeconds;

        public int RebootCount => Volatile.Read(ref _rebootCount);
        public int LastDelaySeconds => Volatile.Read(ref _lastDelaySeconds);

        public Task ScheduleRebootAsync(
            int delaySeconds, string reason, CancellationToken cancellationToken = default)
        {
            Volatile.Write(ref _lastDelaySeconds, delaySeconds);
            Interlocked.Increment(ref _rebootCount);
            return Task.CompletedTask;
        }

        public Task CancelRebootAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task ScheduleShutdownAsync(
            int delaySeconds, string reason, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public RebootPendingProbeResult ProbeRebootPending() =>
            RebootPendingProbeResult.Ok(false);
    }

    private sealed class FakeSessions : IUserSessionProbe
    {
        public UserSessionProbeResult Probe() => UserSessionProbeResult.Success([]);

        public bool HasInteractiveUser() => false;
    }

    private sealed class NullSink : IJobProgressSink
    {
        public Task OnProgressAsync(
            JobDetail detail, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
