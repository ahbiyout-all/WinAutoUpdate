using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using UpdateAgent.Core.Orchestration;
using UpdateAgent.Core.Storage;
using UpdateAgent.Service.Commands;
using UpdateAgent.Service.Comms;
using UpdateAgent.Service.Configuration;
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;

namespace UpdateAgent.Tests;

/// <summary>셀프 업데이트 사용자 확인 구조의 회귀 테스트.</summary>
public sealed class SelfUpdateConfirmationTests
{
    private const string ValidUrl =
        "https://github.com/ahbiyout-all/WinAutoUpdate/releases/download/v999.0.0/UpdateAgent.Agent-Setup-999.0.0-x64.exe";

    [Fact]
    public async Task Request_WithoutLoggedOnUser_ReturnsNoUserImmediately()
    {
        var service = new SelfUpdateConfirmationService(() => false, TimeSpan.FromSeconds(30));

        var outcome = await service.RequestAsync("999.0.0");

        Assert.Equal(SelfUpdateConfirmationOutcome.NoUser, outcome);
        Assert.Null(service.GetPendingInfo());
    }

    [Fact]
    public async Task Request_ApprovedByUserAnswer()
    {
        var service = new SelfUpdateConfirmationService(() => true, TimeSpan.FromSeconds(30));
        var pending = service.RequestAsync("999.0.0");

        var info = await WaitForPendingAsync(service);
        Assert.Equal("999.0.0", info.Version);
        Assert.True(service.TryAnswer(info.RequestId, approved: true));

        Assert.Equal(SelfUpdateConfirmationOutcome.Approved, await pending);
        Assert.Null(service.GetPendingInfo());
    }

    [Fact]
    public async Task Request_DeclinedByUserAnswer()
    {
        var service = new SelfUpdateConfirmationService(() => true, TimeSpan.FromSeconds(30));
        var pending = service.RequestAsync("999.0.0");
        var info = await WaitForPendingAsync(service);

        Assert.True(service.TryAnswer(info.RequestId, approved: false));
        Assert.Equal(SelfUpdateConfirmationOutcome.Declined, await pending);
    }

    [Fact]
    public async Task Request_TimesOutAndClearsPending()
    {
        var service = new SelfUpdateConfirmationService(() => true, TimeSpan.FromMilliseconds(50));

        var outcome = await service.RequestAsync("999.0.0");

        Assert.Equal(SelfUpdateConfirmationOutcome.TimedOut, outcome);
        Assert.Null(service.GetPendingInfo());
    }

    [Fact]
    public async Task TryAnswer_WrongId_DoesNotCompletePending()
    {
        var service = new SelfUpdateConfirmationService(() => true, TimeSpan.FromSeconds(30));
        var pending = service.RequestAsync("999.0.0");
        var info = await WaitForPendingAsync(service);

        Assert.False(service.TryAnswer("wrong-id", approved: true));
        Assert.False(pending.IsCompleted);
        Assert.True(service.TryAnswer(info.RequestId, approved: true));
        Assert.Equal(SelfUpdateConfirmationOutcome.Approved, await pending);
    }

    [Fact]
    public async Task GetPendingInfo_ExpiresPendingRequest()
    {
        var service = new SelfUpdateConfirmationService(() => true, TimeSpan.FromMilliseconds(40));
        var pending = service.RequestAsync("999.0.0");
        var info = await WaitForPendingAsync(service);
        Assert.NotNull(info);

        await Task.Delay(80);

        Assert.Null(service.GetPendingInfo());
        Assert.Equal(SelfUpdateConfirmationOutcome.TimedOut, await pending);
    }

    [Fact]
    public async Task Executor_ConfirmationDeclined_DoesNotDownloadOrInstall()
    {
        var root = NewTempDirectory();
        var store = new SqliteJobStore(Path.Combine(root, "agent.db"));
        await store.InitializeAsync();
        var confirmer = new SelfUpdateConfirmationService(() => true, TimeSpan.FromSeconds(30));
        var logger = new CollectingLogger();
        var executor = new CommandExecutor(
            null!,
            null!,
            null!,
            store,
            new ServerPolicyProvider(store),
            logger,
            schedules: null,
            // 사용자 확인 흐름을 검증하려면 자동 승인(기본값)을 끈다.
            options: new StubOptionsMonitor(new AgentOptions { AutoApproveAppUpdate = false }),
            selfUpdateConfirmation: confirmer);

        var execution = executor.ExecuteAsync([UpdateCommand(requireConfirmation: true)]);
        var info = await WaitForPendingAsync(confirmer);
        Assert.True(confirmer.TryAnswer(info.RequestId, approved: false));
        await execution;

        var result = Assert.Single(executor.SnapshotResults());
        Assert.False(result.Success);
        Assert.Contains("연기", result.Message);
        // 서버 DB뿐 아니라 에이전트 로그에서도 원인을 볼 수 있어야 한다.
        Assert.Contains(logger.Messages, m => m.Contains("연기"));
    }

    [Fact]
    public async Task Executor_ConfirmationTimeout_FailsAsDeferred()
    {
        var root = NewTempDirectory();
        var store = new SqliteJobStore(Path.Combine(root, "agent.db"));
        await store.InitializeAsync();
        var confirmer = new SelfUpdateConfirmationService(() => true, TimeSpan.FromMilliseconds(50));
        var logger = new CollectingLogger();
        var executor = new CommandExecutor(
            null!,
            null!,
            null!,
            store,
            new ServerPolicyProvider(store),
            logger,
            schedules: null,
            // 사용자 확인 흐름을 검증하려면 자동 승인(기본값)을 끈다.
            options: new StubOptionsMonitor(new AgentOptions { AutoApproveAppUpdate = false }),
            selfUpdateConfirmation: confirmer);

        await executor.ExecuteAsync([UpdateCommand(requireConfirmation: true)]);

        var result = Assert.Single(executor.SnapshotResults());
        Assert.False(result.Success);
        Assert.Contains("보류", result.Message);
        Assert.Contains(logger.Messages, m => m.Contains("보류"));
    }

    [Fact]
    public async Task Trigger_AnswerSelfUpdate_CompletesPendingRequest()
    {
        var confirmer = new SelfUpdateConfirmationService(() => true, TimeSpan.FromSeconds(30));
        var pending = confirmer.RequestAsync("999.0.0");
        var info = await WaitForPendingAsync(confirmer);
        var trigger = new LocalUpdateTrigger(
            (_, _, _, _) => throw new NotImplementedException(),
            new ServerPolicyProvider(new SqliteJobStore(Path.Combine(NewTempDirectory(), "a.db"))),
            NullLogger<LocalUpdateTrigger>.Instance,
            selfUpdateConfirmation: confirmer);

        var wrong = await trigger.HandleAsync(new LocalControlRequest
        {
            Action = LocalControlActions.AnswerSelfUpdate,
            SelfUpdateRequestId = "wrong-id",
            SelfUpdateApproved = true,
        });
        Assert.False(wrong.Success);

        var ok = await trigger.HandleAsync(new LocalControlRequest
        {
            Action = LocalControlActions.AnswerSelfUpdate,
            SelfUpdateRequestId = info.RequestId,
            SelfUpdateApproved = true,
        });
        Assert.True(ok.Success);
        Assert.Equal(SelfUpdateConfirmationOutcome.Approved, await pending);
    }

    [Fact]
    public void Payload_DefaultsToNoConfirmation_ServerDefaultsToRequire()
    {
        Assert.False(new AgentUpdateCommandPayload { Version = "1.0.0", DownloadUrl = ValidUrl }
            .RequireUserConfirmation);

        var program = Read("src/UpdateAgent.LabManager/Program.cs");
        Assert.Contains("request?.RequireUserConfirmation ?? true", program);
        Assert.Contains("RequireUserConfirmation = requireUserConfirmation", program);
        // 발급 전 검증이 에이전트 검증과 같은 계약(구간 수·태그 구간·최신 강제 확인)을 쓰는지.
        Assert.Contains("assetSegments.Length != 6", program);
        Assert.Contains("GetAsync(UpdateProduct.Agent, force: true", program);

        var app = Read("src/UpdateAgent.LabManager/wwwroot/app.js");
        Assert.Contains("requireUserConfirmation: true", app);

        var tray = Read("src/UpdateAgent.Tray/TrayApplication.cs");
        Assert.Contains("SelfUpdateConfirmation", tray);
        Assert.Contains("AnswerSelfUpdate", tray);
        Assert.Contains("MonitorLaunchPipeServer", tray);
        Assert.Contains("/api/admin/monitor/open", Read("src/UpdateAgent.LabManager/Program.cs"));
        Assert.Contains("/api/admin/monitor/open", Read("src/UpdateAgent.LabManager/wwwroot/app.js"));
        // 에이전트 로컬에서 서버 명령 작업을 취소/일시중지/재개하는 경로가 화면에 연결돼 있다.
        Assert.Contains("업데이트 취소", tray);
        Assert.Contains("RequestCancel", tray);
        Assert.Contains("ResumeUpdate", tray);

        var desktopXaml = Read("src/UpdateAgent.Agent.Desktop/MainWindow.xaml");
        Assert.Contains("CancelJobButton", desktopXaml);
        Assert.Contains("PauseResumeButton", desktopXaml);
        var desktopCode = Read("src/UpdateAgent.Agent.Desktop/MainWindow.xaml.cs");
        Assert.Contains("CancelAsync", desktopCode);
        Assert.Contains("PauseAsync", desktopCode);
        Assert.Contains("ResumeAsync", desktopCode);
    }

    [Theory]
    [InlineData("https://github.com/owner/repo/releases/download/v1/x.exe", true)]
    [InlineData("https://objects.githubusercontent.com/x", true)]
    [InlineData("https://release-assets.githubusercontent.com/x", true)]
    [InlineData("https://evilgithubusercontent.com/x", false)]
    [InlineData("https://githubusercontent.com.evil.com/x", false)]
    [InlineData("http://github.com/x", false)]
    [InlineData("https://example.com/x", false)]
    public void FinalHost_AllowlistMatchesGitHubAssetRedirects(string url, bool expected)
    {
        Assert.Equal(expected, AgentUpdateInstaller.IsAllowedFinalHost(new Uri(url)));
    }

    [Fact]
    public async Task DownloadAndVerify_AcceptsReleaseAssetsRedirectHost()
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes("fake-installer-bytes");
        var hash = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
        var payload = new AgentUpdateCommandPayload
        {
            Version = "999.0.0",
            DownloadUrl = ValidUrl,
            Sha256 = hash,
            SizeBytes = bytes.Length,
        };
        using var http = new HttpClient(new RedirectStubHandler(
            bytes, "https://release-assets.githubusercontent.com/signed/asset"));

        var path = await AgentUpdateInstaller.DownloadAndVerifyAsync(
            http, payload, NewTempDirectory(), CancellationToken.None);

        Assert.True(File.Exists(path));
    }

    [Fact]
    public void BatchResultSuppression_DoesNotRelyOnAsyncLocal()
    {
        // AsyncLocal 값은 호출자로 돌아오지 않는다(실측). 그에 기대면 셀프 업데이트 설치 시작
        // 즉시 성공 결과가 서버에 남고(서버는 첫 결과만 수락) 이후 실제 실패가 무시된다.
        // 결과 처리 여부는 명시적인 실행 컨텍스트로 전달해야 한다.
        var executor = Read("src/UpdateAgent.Service/Commands/CommandExecutor.cs");

        Assert.DoesNotContain("AsyncLocal<", executor);
        Assert.Contains("context.ResultHandled = true", executor);
        Assert.Contains("if (!context.ResultHandled)", executor);
    }

    [Fact]
    public void LocalControl_AnswerIsNotReadOnly()
    {
        Assert.False(LocalControlActions.IsReadOnly(LocalControlActions.AnswerSelfUpdate));
        Assert.True(LocalControlActions.IsReadOnly(LocalControlActions.GetStatus));
    }

    private static AgentCommand UpdateCommand(bool requireConfirmation) => new()
    {
        CommandId = Guid.NewGuid().ToString("N"),
        AgentId = "pc-1",
        Type = CommandType.UpdateAgent,
        PayloadJson = UpdateAgentJson.Serialize(new AgentUpdateCommandPayload
        {
            Version = "999.0.0",
            DownloadUrl = ValidUrl,
            Sha256 = new string('a', 64),
            RequireUserConfirmation = requireConfirmation,
        }),
        IssuedBy = "teacher",
        CreatedAt = DateTimeOffset.UtcNow,
        ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
    };

    private static async Task<SelfUpdateConfirmationInfo> WaitForPendingAsync(
        SelfUpdateConfirmationService service)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(2);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (service.GetPendingInfo() is { } info) return info;
            await Task.Delay(10);
        }
        throw new TimeoutException("확인 요청이 생성되지 않았습니다.");
    }

    private static string NewTempDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "UpdateAgentSelfUpdate", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static string Read(string relativePath)
    {
        var path = Path.Combine(FindRepoRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar));
        return File.ReadAllText(path);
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

    private sealed class CollectingLogger : ILogger<CommandExecutor>
    {
        public List<string> Messages { get; } = [];

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => new NoopDisposable();

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }
    }

    private sealed class NoopDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }

    private sealed class RedirectStubHandler(byte[] bytes, string finalUrl) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes),
                RequestMessage = new HttpRequestMessage(HttpMethod.Get, finalUrl),
            });
    }

    private sealed class StubOptionsMonitor(AgentOptions value) : IOptionsMonitor<AgentOptions>
    {
        public AgentOptions CurrentValue => value;

        public AgentOptions Get(string? name) => value;

        public IDisposable OnChange(Action<AgentOptions, string?> listener) => new NoopDisposable();

        private sealed class NoopDisposable : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
