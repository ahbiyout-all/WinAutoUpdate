using UpdateAgent.LabManager.Desktop;
using UpdateAgent.LabManager.Desktop.Services;
using UpdateAgent.LabManager.Live;
using UpdateAgent.LabManager.Services;
using UpdateAgent.LabManager.Storage;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Tests;

public sealed class MonitorLiveTests
{
    [Fact]
    public async Task LiveEventBus_SignalWakesWaitersAndIncrementsVersion()
    {
        var bus = new LiveEventBus();
        var version = bus.Version;
        var waiter = bus.WaitAsync(version, CancellationToken.None);

        Assert.False(waiter.IsCompleted);

        bus.Signal();
        await waiter.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(version + 1, bus.Version);
        // 신호 이후의 대기는 놓친 변경이 없어도 즉시 반환된다(스냅샷 재전송).
        await bus.WaitAsync(version, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task LiveEventBus_BroadcastsOneSignalToAllWaiters()
    {
        var bus = new LiveEventBus();
        var version = bus.Version;
        var waiters = Enumerable.Range(0, 3)
            .Select(_ => bus.WaitAsync(version, CancellationToken.None))
            .ToArray();

        Assert.All(waiters, waiter => Assert.False(waiter.IsCompleted));

        bus.Signal();
        await Task.WhenAll(waiters).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(version + 1, bus.Version);
    }

    [Fact]
    public void DesktopSettings_MonitorUrl_PointsToMonitorPageAndNormalizesLocalhost()
    {
        var settings = new DesktopSettings { ServerUrl = "http://localhost:5080" };

        Assert.Equal("http://127.0.0.1:5080/", settings.DashboardUrl);
        Assert.Equal("http://127.0.0.1:5080/monitor.html", settings.MonitorUrl);
    }

    [Fact]
    public void DesktopSettings_MonitorUrl_KeepsRemoteServerPath()
    {
        var settings = new DesktopSettings { ServerUrl = "https://lab.example.com:8443/ua/" };

        Assert.Equal("https://lab.example.com:8443/ua/monitor.html", settings.MonitorUrl);
    }

    [Fact]
    public void DesktopSettings_TryApplyPortPreset_ReplacesPortAndKeepsHost()
    {
        var settings = new DesktopSettings { ServerUrl = "http://192.168.0.10:5080" };

        Assert.True(settings.TryApplyPortPreset("class-b", persist: false));
        Assert.Equal("http://192.168.0.10:5081", settings.ServerUrl);
        Assert.Equal("class-b", settings.CurrentPortPreset?.Id);
        Assert.Equal("http://192.168.0.10:5081/", settings.DashboardUrl);
    }

    [Fact]
    public void DesktopSettings_TryApplyPortPreset_UnknownPresetLeavesUrlUnchanged()
    {
        var settings = new DesktopSettings { ServerUrl = "http://localhost:5080" };

        Assert.False(settings.TryApplyPortPreset("class-z", persist: false));
        Assert.Equal("http://localhost:5080", settings.ServerUrl);
    }

    [Fact]
    public void AppTryParsePortPresetArg_ReadsEqualsAndSeparateForms()
    {
        Assert.True(App.TryParsePortPresetArg(["--preset=class-c"], out var equalsForm));
        Assert.Equal("class-c", equalsForm);
        Assert.True(App.TryParsePortPresetArg(["--monitor", "--port-preset", "class-d"], out var separateForm));
        Assert.Equal("class-d", separateForm);
        Assert.False(App.TryParsePortPresetArg(["--monitor"], out _));
        Assert.False(App.TryParsePortPresetArg(["--preset="], out _));

        // 값이 없거나 다음 옵션을 값으로 삼거나 서로 다른 프리셋이 반복되면 invalid로 구분한다.
        Assert.True(App.TryParsePortPresetArg(["--preset="], out _, out var emptyInvalid) && emptyInvalid);
        Assert.True(App.TryParsePortPresetArg(["--preset", "--monitor"], out _, out var missingInvalid) && missingInvalid);
        Assert.True(App.TryParsePortPresetArg(
            ["--preset=class-a", "--preset=class-b"], out _, out var conflictInvalid) && conflictInvalid);
        Assert.True(App.TryParsePortPresetArg(
            ["--preset=class-a", "--preset=class-a"], out var repeated, out var repeatedInvalid));
        Assert.False(repeatedInvalid);
        Assert.Equal("class-a", repeated);
    }

    [Fact]
    public void BrowserLauncher_MonitorUrl_UsesAppModeWithMonitorHtml()
    {
        var monitorUrl = new DesktopSettings { ServerUrl = "http://localhost:5080" }.MonitorUrl;

        var startInfo = BrowserLauncher.BuildStartInfo(
            @"C:\Fake\msedge.exe", monitorUrl, 1280, 800);

        Assert.Equal("--app=http://127.0.0.1:5080/monitor.html", startInfo.ArgumentList.First());
    }

    [Fact]
    public void Monitor_ShowsAgentUpdateCounts()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? root = null;
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Directory.Build.props"))) { root = dir.FullName; break; }
            dir = dir.Parent;
        }
        Assert.NotNull(root);

        var monitor = File.ReadAllText(Path.Combine(
            root!, "src", "UpdateAgent.LabManager", "wwwroot", "monitor.js"));
        Assert.Contains("activeTotalUpdates", monitor);
        Assert.Contains("activeCompletedUpdates", monitor);
        Assert.Contains("건 중", monitor);
        Assert.Contains("건 진행", monitor);
        // 모니터 작업 행에도 일시중지/재개·취소 버튼이 있어야 한다.
        Assert.Contains("data-job-action", monitor);
        Assert.Contains("/api/admin/jobs/", monitor);

        var dashboard = File.ReadAllText(Path.Combine(
            root!, "src", "UpdateAgent.LabManager", "wwwroot", "app.js"));
        Assert.Contains("detail-pause-button", dashboard);
        Assert.Contains("detail-cancel-button", dashboard);
        Assert.Contains("detail-force-button", dashboard);
    }

    [Fact]
    public async Task LiveSnapshotBuilder_CountsAgentsJobsAndAttention()
    {
        var root = Path.Combine(Path.GetTempPath(), "UpdateAgentTests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LabStore(Path.Combine(root, "lab.db"));
            await store.InitializeAsync();

            var activeJob = new JobSummary
            {
                JobId = "job-active",
                AgentId = "agent-1",
                AgentName = "PC-01",
                State = UpdateJobState.Installing,
                Phase = "설치 중",
                ProgressPercent = 42,
                CompletedItems = 3,
                TotalItems = 7,
                RequiresMaestroAttention = true,
                UpdatedAt = DateTimeOffset.Now,
            };

            await store.UpsertAgentAsync(
                new AgentInfo
                {
                    AgentId = "agent-1",
                    MachineName = "PC-01",
                    MaestroInstalled = true,
                },
                new AgentTelemetry
                {
                    AgentId = "agent-1",
                    State = AgentState.Busy,
                    CurrentJob = activeJob,
                    CurrentPhase = "설치 중",
                    RebootPending = false,
                });

            await store.SaveJobSummaryAsync(activeJob, "PC-01");
            await store.SaveJobSummaryAsync(
                new JobSummary
                {
                    JobId = "job-done",
                    AgentId = "agent-1",
                    AgentName = "PC-01",
                    State = UpdateJobState.Completed,
                    UpdatedAt = DateTimeOffset.Now,
                },
                "PC-01");

            var snapshot = await LiveSnapshotBuilder.BuildAsync(store, new AgentIntegrityService(store));

            Assert.Equal(1, snapshot.AgentCount);
            Assert.Equal(1, snapshot.OnlineCount);
            Assert.Equal(1, snapshot.BusyCount);
            Assert.Equal(1, snapshot.ActiveJobCount);
            Assert.Equal(1, snapshot.AttentionCount);
            Assert.Equal(2, snapshot.Jobs.Count);

            var agent = Assert.Single(snapshot.Agents);
            Assert.Equal("PC-01", agent.MachineName);
            Assert.True(agent.HasActiveJob);
            Assert.True(agent.MaestroInstalled);
            Assert.Equal(42, agent.ProgressPercent);
            Assert.Equal(7, agent.TotalItems);
            Assert.Equal(3, agent.CompletedItems);
            Assert.Equal(7, snapshot.ActiveTotalUpdates);
            Assert.Equal(3, snapshot.ActiveCompletedUpdates);

            var job = Assert.Single(snapshot.Jobs, item => item.JobId == "job-active");
            Assert.Equal("Installing", job.State);
            Assert.Equal("설치 중", job.Phase);
            Assert.True(job.RequiresMaestroAttention);
        }
        finally
        {
            try
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
            catch
            {
                // SQLite 연결 풀이 파일을 잡고 있으면 정리를 건너뛴다.
            }
        }
    }

    [Fact]
    public async Task LiveSnapshot_PreservesUnverifiedProbeAndDryRunFlags()
    {
        var root = Path.Combine(Path.GetTempPath(), "UpdateAgentTests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LabStore(Path.Combine(root, "lab.db"));
            await store.InitializeAsync();

            var dryRunJob = new JobSummary
            {
                JobId = "job-dry",
                AgentId = "agent-1",
                State = UpdateJobState.Installing,
                IsDryRun = true,
                UpdatedAt = DateTimeOffset.Now,
            };
            await store.UpsertAgentAsync(
                new AgentInfo
                {
                    AgentId = "agent-1",
                    MachineName = "PC-01",
                    MaestroDetectionFailed = true,
                },
                new AgentTelemetry
                {
                    AgentId = "agent-1",
                    WuBusyProbeFailed = true,
                    Maestro = MaestroDetectionResult.Failed,
                });
            await store.SaveJobSummaryAsync(dryRunJob, "PC-01");

            var snapshot = await LiveSnapshotBuilder.BuildAsync(store, new AgentIntegrityService(store));

            var agent = Assert.Single(snapshot.Agents);
            Assert.True(agent.MaestroDetectionFailed);
            Assert.True(Assert.Single(snapshot.Jobs, job => job.JobId == "job-dry").IsDryRun);
        }
        finally
        {
            try
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
            catch
            {
                // SQLite 연결 풀이 파일을 잡고 있으면 정리를 건너뛴다.
            }
        }
    }
}
