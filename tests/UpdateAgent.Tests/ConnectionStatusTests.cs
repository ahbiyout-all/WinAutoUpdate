using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using UpdateAgent.Service.Comms;
using UpdateAgent.Service.Configuration;
using UpdateAgent.Shared.Models;
using UpdateAgent.Tray;

namespace UpdateAgent.Tests;

/// <summary>
/// v0.1.55: 에이전트 상태 창/트레이가 서버 연결 상태를 정확히 표시하는지 검증한다.
/// 판정 규칙은 OS/네트워크에 의존하지 않으므로 실행 중인 서비스 없이 검증할 수 있다.
/// </summary>
public sealed class ConnectionStatusTests
{
    [Theory]
    [InlineData(false, true, true, null, 0, LabManagerConnectionState.LocalOnly)]
    [InlineData(true, false, false, null, 0, LabManagerConnectionState.LocalOnly)]
    [InlineData(true, true, false, null, 0, LabManagerConnectionState.Offline)]
    [InlineData(true, true, true, null, 0, LabManagerConnectionState.Waiting)]
    [InlineData(true, true, true, null, 2, LabManagerConnectionState.Offline)]
    [InlineData(true, true, true, 0, 0, LabManagerConnectionState.Connected)]
    public void Resolver_MapsAllStates(
        bool checkInEnabled,
        bool hasConfiguredUrl,
        bool hasValidUrl,
        int? lastSuccessMinutesAgo,
        int consecutiveFailures,
        LabManagerConnectionState expected)
    {
        var lastSuccess = lastSuccessMinutesAgo is { } minutes
            ? DateTimeOffset.Now.AddMinutes(-minutes)
            : (DateTimeOffset?)null;

        var state = LabManagerConnectionResolver.Resolve(
            checkInEnabled,
            hasConfiguredUrl,
            hasValidUrl,
            lastSuccess,
            consecutiveFailures);

        Assert.Equal(expected, state);
    }

    [Fact]
    public void GetStatus_IsReadOnly_SoItDoesNotTriggerImmediateCheckIn()
    {
        Assert.True(LocalControlActions.IsReadOnly(LocalControlActions.GetStatus));
        Assert.True(LocalControlActions.IsReadOnly("GET-STATUS"));
        Assert.False(LocalControlActions.IsReadOnly(LocalControlActions.StartUpdate));
        Assert.False(LocalControlActions.IsReadOnly(LocalControlActions.CancelUpdate));
        Assert.False(LocalControlActions.IsReadOnly(""));
    }

    [Fact]
    public void ConnectionStatus_WaitsBeforeFirstSuccessfulCheckIn()
    {
        var client = CreateClient(Options("http://localhost:5080"), new SequenceHandler());

        var status = client.GetConnectionStatus();

        Assert.Equal(LabManagerConnectionState.Waiting, status.State);
        Assert.True(status.CheckInEnabled);
        Assert.Equal("http://localhost:5080", status.LabManagerUrl);
        Assert.Null(status.LastSuccess);
        Assert.Equal(0, status.ConsecutiveFailures);
    }

    [Fact]
    public async Task ConnectionStatus_ReportsOfflineAndErrorAfterFailure()
    {
        var handler = new SequenceHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var client = CreateClient(Options("http://localhost:5080"), handler);

        Assert.Null(await client.CheckInAsync(NewRequest()));

        var status = client.GetConnectionStatus();
        Assert.Equal(LabManagerConnectionState.Offline, status.State);
        Assert.Equal(1, status.ConsecutiveFailures);
        Assert.NotNull(status.LastFailureAt);
        Assert.Contains("503", status.LastError);
    }

    [Fact]
    public async Task ConnectionStatus_ReportsConnectedAfterRecovery()
    {
        var handler = new SequenceHandler(
            _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            OkJson);
        var client = CreateClient(Options("http://localhost:5080"), handler);

        Assert.Null(await client.CheckInAsync(NewRequest()));
        Assert.NotNull(await client.CheckInAsync(NewRequest()));

        var status = client.GetConnectionStatus();
        Assert.Equal(LabManagerConnectionState.Connected, status.State);
        Assert.NotNull(status.LastSuccess);
        Assert.Equal(0, status.ConsecutiveFailures);
        Assert.Null(status.LastFailureAt);
    }

    [Fact]
    public void ConnectionStatus_LocalOnlyWhenCheckInDisabledOrUrlMissing()
    {
        Assert.Equal(
            LabManagerConnectionState.LocalOnly,
            CreateClient(Options("http://localhost:5080", checkInEnabled: false), new SequenceHandler())
                .GetConnectionStatus().State);
        Assert.Equal(
            LabManagerConnectionState.LocalOnly,
            CreateClient(Options(""), new SequenceHandler()).GetConnectionStatus().State);
    }

    [Fact]
    public void ConnectionStatus_InvalidUrlIsOfflineAndNeverEchoed()
    {
        var client = CreateClient(Options("ftp://localhost:5080"), new SequenceHandler());

        var status = client.GetConnectionStatus();

        Assert.Equal(LabManagerConnectionState.Offline, status.State);
        Assert.Null(status.LabManagerUrl);
    }

    [Theory]
    [InlineData(LabManagerConnectionState.Connected, 0, "연결됨")]
    [InlineData(LabManagerConnectionState.Waiting, 0, "대기 중")]
    [InlineData(LabManagerConnectionState.LocalOnly, 0, "로컬 모드")]
    [InlineData(LabManagerConnectionState.Offline, 0, "오프라인")]
    [InlineData(LabManagerConnectionState.Offline, 3, "오프라인(3회 실패)")]
    [InlineData(LabManagerConnectionState.Unknown, 0, "확인 불가")]
    public void TrayFormatter_ProducesShortLabels(
        LabManagerConnectionState state,
        int failures,
        string expected)
    {
        var status = new LabManagerConnectionStatus
        {
            State = state,
            ConsecutiveFailures = failures,
        };

        Assert.Equal(expected, TrayApplication.DescribeConnection(status));
    }

    private static AgentOptions Options(string url, bool checkInEnabled = true) => new()
    {
        LabManagerUrl = url,
        PollIntervalSeconds = 30,
        CheckInEnabled = checkInEnabled,
    };

    private static AgentCheckInRequest NewRequest() => new()
    {
        Agent = new AgentInfo { AgentId = "test-agent" },
        Telemetry = new AgentTelemetry { AgentId = "test-agent" },
    };

    private static LabManagerClient CreateClient(AgentOptions options, HttpMessageHandler handler) =>
        new(
            new SingleClientFactory(new HttpClient(handler)),
            new TestOptionsMonitor(options),
            NullLogger<LabManagerClient>.Instance);

    private static HttpResponseMessage OkJson(CancellationToken _) => new(HttpStatusCode.OK)
    {
        Content = new StringContent("{}", Encoding.UTF8, "application/json"),
    };

    private sealed class SequenceHandler : HttpMessageHandler
    {
        private readonly Queue<Func<CancellationToken, HttpResponseMessage>> _steps;

        public SequenceHandler(params Func<CancellationToken, HttpResponseMessage>[] steps)
        {
            _steps = new Queue<Func<CancellationToken, HttpResponseMessage>>(steps);
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (_steps.Count == 0) throw new InvalidOperationException("예약된 응답이 없습니다.");
            return Task.FromResult(_steps.Dequeue()(cancellationToken));
        }
    }

    private sealed class SingleClientFactory : IHttpClientFactory
    {
        private readonly HttpClient _client;

        public SingleClientFactory(HttpClient client)
        {
            _client = client;
        }

        public HttpClient CreateClient(string name) => _client;
    }

    private sealed class TestOptionsMonitor : IOptionsMonitor<AgentOptions>
    {
        private readonly AgentOptions _value;

        public TestOptionsMonitor(AgentOptions value)
        {
            _value = value;
        }

        public AgentOptions CurrentValue => _value;

        public AgentOptions Get(string? name) => _value;

        public IDisposable OnChange(Action<AgentOptions, string?> listener) => new NoopDisposable();
    }

    private sealed class NoopDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
