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
/// "업데이트 완료 후 자동 재부팅하고 다시 업데이트 확인" 옵션과 반복 횟수를 고정한다.
/// 재부팅을 넘겨도 사용자가 설정한 옵션(정책)이 그대로 유지되는지 함께 검증한다.
/// </summary>
public sealed class RecheckAfterRebootTests
{
    private static readonly OsInfo Windows11 =
        WindowsOsInfoProvider.Create("Windows 11 Pro", "Professional", "25H2", 26200);

    [Fact]
    public void Policy_SanitizeClampsRecheckCountToRange()
    {
        Assert.Equal(0, (UpdatePolicy.Default with { MaxRecheckCount = -5 })
            .SanitizeFor(Windows11).MaxRecheckCount);
        Assert.Equal(10, (UpdatePolicy.Default with { MaxRecheckCount = 99 })
            .SanitizeFor(null).MaxRecheckCount);
        Assert.Equal(4, (UpdatePolicy.Default with { MaxRecheckCount = 4 })
            .SanitizeFor(Windows11).MaxRecheckCount);

        var notes = (UpdatePolicy.Default with { MaxRecheckCount = 99 }).SanitizationNotes(Windows11);
        Assert.Contains(notes, n => n.Contains("다시 확인", StringComparison.Ordinal));
    }

    [Fact]
    public void Policy_RecheckDefaultsOffAndRoundTripsThroughJson()
    {
        Assert.False(UpdatePolicy.Default.RecheckAfterReboot);

        var json = UpdateAgentJson.Serialize(new UpdatePolicy
        {
            RecheckAfterReboot = true,
            MaxRecheckCount = 2,
        });
        var parsed = UpdateAgentJson.Deserialize<UpdatePolicy>(json);

        Assert.NotNull(parsed);
        Assert.True(parsed!.RecheckAfterReboot);
        Assert.Equal(2, parsed.MaxRecheckCount);
    }

    [Fact]
    public void JobSummary_RecheckStateRoundTripsThroughJson()
    {
        var json = UpdateAgentJson.Serialize(new JobSummary
        {
            JobId = "job-1",
            RecheckCount = 2,
            RecheckPending = true,
        });
        var parsed = UpdateAgentJson.Deserialize<JobSummary>(json);

        Assert.NotNull(parsed);
        Assert.Equal(2, parsed!.RecheckCount);
        Assert.True(parsed.RecheckPending);
    }

    [Fact]
    public void ManualOptions_ApplyTo_CarriesRecheckIntoPolicy()
    {
        var options = new ManualUpdateOptions
        {
            PresetId = UpdatePolicyPresets.Custom,
            RecheckAfterReboot = true,
            MaxRecheckCount = 2,
        };

        var policy = options.ApplyTo(UpdatePolicy.Default with { MaxRecheckCount = 5 }, Windows11);

        Assert.True(policy.RecheckAfterReboot);
        Assert.Equal(2, policy.MaxRecheckCount);
        Assert.Equal(RebootPolicy.Auto, policy.RebootPolicy);
    }

    [Fact]
    public void ManualOptions_LimitTo_DisablesRecheckWhenServerForbidsAutoReboot()
    {
        var basePolicy = UpdatePolicy.Default with { RebootPolicy = RebootPolicy.Never };
        var options = new ManualUpdateOptions
        {
            RecheckAfterReboot = true,
            MaxRecheckCount = 3,
        };

        var limited = options.LimitTo(basePolicy, Windows11);

        Assert.False(limited.RecheckAfterReboot);
        Assert.Equal(0, limited.MaxRecheckCount);
    }

    [Fact]
    public void ManualOptions_LimitTo_DisablesRecheckWhenMaxRebootIsZero()
    {
        var basePolicy = UpdatePolicy.Default with { MaxRebootCount = 0 };
        var options = new ManualUpdateOptions
        {
            RecheckAfterReboot = true,
            MaxRecheckCount = 3,
        };

        Assert.False(options.LimitTo(basePolicy, Windows11).RecheckAfterReboot);
    }

    [Fact]
    public void ManualOptions_LimitTo_ClampsRecheckToServerAndRequest()
    {
        var basePolicy = UpdatePolicy.Default with { MaxRecheckCount = 5 };
        var options = new ManualUpdateOptions
        {
            RecheckAfterReboot = true,
            MaxRecheckCount = 4,
        };

        var limited = options.LimitTo(basePolicy, Windows11);
        Assert.True(limited.RecheckAfterReboot);
        Assert.Equal(4, limited.MaxRecheckCount);

        var capped = new ManualUpdateOptions { RecheckAfterReboot = true, MaxRecheckCount = 9 }
            .LimitTo(UpdatePolicy.Default with { MaxRecheckCount = 2 }, Windows11);
        Assert.Equal(2, capped.MaxRecheckCount);
    }

    [Fact]
    public void ManualOptions_FromPolicy_KeepsRecheckWhenEnabled()
    {
        var options = ManualUpdateOptions.FromPolicy(
            UpdatePolicy.Default with { RecheckAfterReboot = true, MaxRecheckCount = 4 },
            UpdatePolicyPresets.Custom,
            Windows11);

        Assert.True(options.RecheckAfterReboot);
        Assert.Equal(4, options.MaxRecheckCount);
    }

    [Fact]
    public async Task Runner_RecheckAfterReboot_RebootsThenCompletesOnEmptyRecheck()
    {
        var wua = new FakeWua();
        var store = new FakeStore();
        var reboot = new FakeReboot();
        await using var runner = CreateRunner(store, wua, reboot);
        await runner.InitializeAsync();

        var policy = NonManualPolicy() with
        {
            RecheckAfterReboot = true,
            MaxRecheckCount = 1,
            MaxRebootCount = 5,
        };

        await runner.StartAsync(policy, maestroConfirmed: false);
        await WaitUntilAsync(() => !runner.IsRunning &&
            runner.Current?.Summary.State is UpdateJobState.PendingReboot or UpdateJobState.Rebooting);

        // 첫 실행: 업데이트 설치 → 완료 직전 재확인 재부팅 1회.
        Assert.Equal(1, reboot.RebootCount);
        Assert.Equal(1, runner.Current!.Summary.RebootCount);
        Assert.Equal(1, runner.Current.Summary.RecheckCount);
        Assert.True(runner.Current.Summary.RecheckPending);

        // 재부팅 후 재개: 정책(사용자 설정)이 유지된 채 다시 검색하고, 새 항목이 없으면 완료한다.
        var resumed = await runner.ResumeIfNeededAsync();
        Assert.NotNull(resumed);
        await WaitUntilAsync(() => runner.Current?.Summary.IsTerminal == true);

        Assert.Equal(UpdateJobState.Completed, runner.Current!.Summary.State);
        Assert.Equal(1, reboot.RebootCount);
        Assert.Equal(1, runner.Current.Summary.RecheckCount);
        Assert.False(runner.Current.Summary.RecheckPending);
        Assert.Contains("재확인", runner.Current.Summary.Message);
    }

    [Fact]
    public async Task Runner_RecheckWithoutInstalledItems_DoesNotReboot()
    {
        var wua = new FakeWua { ReturnUpdate = false };
        var reboot = new FakeReboot();
        await using var runner = CreateRunner(new FakeStore(), wua, reboot);
        await runner.InitializeAsync();

        var policy = NonManualPolicy() with
        {
            RecheckAfterReboot = true,
            MaxRecheckCount = 3,
        };

        await runner.StartAsync(policy, maestroConfirmed: false);
        await WaitUntilAsync(() => runner.Current?.Summary.IsTerminal == true);

        Assert.Equal(UpdateJobState.Completed, runner.Current!.Summary.State);
        Assert.Equal(0, reboot.RebootCount);
        Assert.Equal(0, runner.Current.Summary.RecheckCount);
    }

    [Fact]
    public async Task Runner_RecheckWithManualRebootPolicy_DoesNotReboot()
    {
        var wua = new FakeWua();
        var reboot = new FakeReboot();
        await using var runner = CreateRunner(new FakeStore(), wua, reboot);
        await runner.InitializeAsync();

        var policy = NonManualPolicy() with
        {
            RecheckAfterReboot = true,
            MaxRecheckCount = 3,
            RebootPolicy = RebootPolicy.Never,
        };

        await runner.StartAsync(policy, maestroConfirmed: false);
        await WaitUntilAsync(() => runner.Current?.Summary.IsTerminal == true);

        Assert.Equal(UpdateJobState.Completed, runner.Current!.Summary.State);
        Assert.Equal(0, reboot.RebootCount);
        Assert.Equal(0, runner.Current.Summary.RecheckCount);
    }

    private static UpdatePolicy NonManualPolicy() => UpdatePolicy.Default with
    {
        RequireMaestroManualConfirmation = false,
    };

    private static UpdateJobRunner CreateRunner(
        FakeStore store,
        FakeWua wua,
        FakeReboot reboot) => new(
            wua,
            store,
            new FakePreflight(),
            new FakeMaestro(),
            reboot,
            new FakeSessions(),
            new NullSink(),
            NullLogger<UpdateJobRunner>.Instance,
            new UpdateJobRunnerOptions
            {
                AgentId = "agent-1",
                AgentName = "PC-TEST",
                OsOverride = Windows11,
                // 시작 전 재부팅은 PreStartRebootTests가 검증한다. 이 파일은 재확인 재부팅을 본다.
                SkipPreStartReboot = true,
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

        /// <summary>false면 검색 결과가 항상 비어 있어 설치할 항목이 없다.</summary>
        public bool ReturnUpdate { get; init; } = true;

        public int ScanCount => Volatile.Read(ref _scanCount);

        public Task<WuaScanResult> ScanAsync(
            bool includeDrivers, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _scanCount);
            if (!ReturnUpdate) return Task.FromResult(new WuaScanResult());

            var update = new WuaUpdate
            {
                Info = new UpdateItemInfo
                {
                    UpdateId = "11111111-1111-1111-1111-111111111111",
                    Title = "테스트 보안 업데이트",
                    Category = UpdateCategory.Security,
                    KbArticleIds = ["5000001"],
                },
            };
            return Task.FromResult(new WuaScanResult { Updates = [update] });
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
                Nonce = "recheck-test",
            }));
    }

    private sealed class FakeReboot : IRebootManager
    {
        private int _rebootCount;

        public int RebootCount => Volatile.Read(ref _rebootCount);

        public Task ScheduleRebootAsync(
            int delaySeconds, string reason, CancellationToken cancellationToken = default)
        {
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
