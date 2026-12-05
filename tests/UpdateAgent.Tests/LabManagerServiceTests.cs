using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using UpdateAgent.LabManager.Services;

namespace UpdateAgent.Tests;

public sealed class LabManagerServiceTests
{
    [Fact]
    public async Task UpdateCheckService_CachesSuccessfulChecksUnlessForced()
    {
        const string json = """
        {
          "tag_name": "v9.9.9",
          "assets": [
            { "name": "UpdateAgent.Agent-Setup-9.9.9-x64.exe", "browser_download_url": "https://example.test/setup.exe", "size": 10 }
          ]
        }
        """;

        using var handler = new CountingHandler(json);
        using var http = new HttpClient(handler);
        var factory = new SingleClientFactory(http);
        var service = new UpdateCheckService(factory, NullLogger<UpdateCheckService>.Instance);

        var first = await service.GetAsync(force: false, CancellationToken.None);
        var second = await service.GetAsync(force: false, CancellationToken.None);
        var forced = await service.GetAsync(force: true, CancellationToken.None);

        Assert.True(first.CheckSucceeded);
        Assert.Same(first, second);
        Assert.NotSame(first, forced);
        Assert.Equal(2, factory.CreateCount);
        Assert.Equal(2, handler.RequestCount);
    }

    [Fact]
    public async Task UpdateCheckService_CachesFailedChecksBrieflyUnlessForced()
    {
        using var handler = new FailingHandler();
        using var http = new HttpClient(handler);
        var factory = new SingleClientFactory(http);
        var service = new UpdateCheckService(factory, NullLogger<UpdateCheckService>.Instance);

        var first = await service.GetAsync(force: false, CancellationToken.None);
        var second = await service.GetAsync(force: false, CancellationToken.None);
        var forced = await service.GetAsync(force: true, CancellationToken.None);

        Assert.False(first.CheckSucceeded);
        Assert.Same(first, second);
        Assert.NotSame(first, forced);
        Assert.Equal(2, handler.RequestCount);
    }

    private sealed class SingleClientFactory : IHttpClientFactory
    {
        private readonly HttpClient _client;

        public SingleClientFactory(HttpClient client)
        {
            _client = client;
        }

        public int CreateCount { get; private set; }

        public HttpClient CreateClient(string name)
        {
            CreateCount++;
            return _client;
        }
    }

    private sealed class FailingHandler : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        }
    }

    private sealed class CountingHandler : HttpMessageHandler
    {
        private readonly string _json;

        public CountingHandler(string json)
        {
            _json = json;
        }

        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_json, Encoding.UTF8, "application/json"),
            });
        }
    }
}
