using System.Net;
using System.Text;
using UpdateAgent.Shared;
using UpdateAgent.Shared.Updates;

namespace UpdateAgent.Tests;

public sealed class GitHubReleaseCheckerTests
{
    [Theory]
    [InlineData("v0.1.0", "0.1.0", false)]
    [InlineData("0.2.0", "0.1.0", true)]
    [InlineData("v0.1.0-beta", "0.1.0", false)]
    [InlineData("0.10.0", "0.9.0", true)]
    [InlineData("1.0.0", "0.99.99", true)]
    [InlineData("release-2026", "0.1.0", false)]
    public void IsNewer_ComparesVersionsNumerically(string candidate, string current, bool expected)
    {
        Assert.Equal(expected, GitHubReleaseChecker.IsNewer(candidate, current));
    }

    [Theory]
    [InlineData("v1.2.3", "1.2.3")]
    [InlineData(" V1.2.3 ", "1.2.3")]
    [InlineData("1.2.3", "1.2.3")]
    public void NormalizeVersion_StripsPrefixAndWhitespace(string value, string expected)
    {
        Assert.Equal(expected, GitHubReleaseChecker.NormalizeVersion(value));
    }

    [Fact]
    public void LatestReleaseApiUrl_UsesTheCanonicalRepository()
    {
        Assert.Equal(
            "https://api.github.com/repos/ahbiyout-all/WinAutoUpdate/releases/latest",
            UpdateAgentConstants.LatestReleaseApiUrl);
    }

    [Fact]
    public async Task CheckAsync_OnFailure_DoesNotFabricateLatestVersion()
    {
        using var handler = new StubHandler("{}", HttpStatusCode.ServiceUnavailable);
        using var http = new HttpClient(handler);

        var info = await new GitHubReleaseChecker(http).CheckAsync(UpdateProduct.LabManager);

        Assert.False(info.CheckSucceeded);
        Assert.False(info.UpdateAvailable);
        Assert.Equal("", info.LatestVersion);
        Assert.Equal(UpdateAgentConstants.LabManagerVersion, info.CurrentVersion);
        Assert.NotNull(info.Error);
    }

    [Fact]
    public async Task CheckAsync_RequestsTheExactLatestReleaseEndpoint()
    {
        using var handler = new StubHandler("{}", HttpStatusCode.NotFound);
        using var http = new HttpClient(handler);

        await new GitHubReleaseChecker(http).CheckAsync(UpdateProduct.Agent);

        Assert.Equal(
            "https://api.github.com/repos/ahbiyout-all/WinAutoUpdate/releases/latest",
            handler.RequestUri?.ToString());
    }

    [Fact]
    public async Task CheckAsync_ParsesReleaseAndSelectsMsiAsset()
    {
        const string json = """
        {
          "tag_name": "v9.9.9",
          "name": "UpdateAgent 9.9.9",
          "body": "릴리스 노트",
          "html_url": "https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v9.9.9",
          "published_at": "2026-11-16T00:00:00Z",
          "assets": [
            { "name": "notes.txt", "browser_download_url": "https://example.test/notes.txt", "size": 10 },
            { "name": "UpdateAgent.Agent-9.9.9-x64.msi", "browser_download_url": "https://example.test/app.msi", "size": 1234 }
          ]
        }
        """;

        using var http = new HttpClient(new StubHandler(json, HttpStatusCode.OK));
        var info = await new GitHubReleaseChecker(http).CheckAsync(UpdateProduct.Agent);

        Assert.True(info.CheckSucceeded);
        Assert.True(info.UpdateAvailable);
        Assert.Equal("9.9.9", info.LatestVersion);
        Assert.Equal("UpdateAgent 9.9.9", info.ReleaseName);
        Assert.Equal("릴리스 노트", info.ReleaseNotes);
        Assert.Equal("UpdateAgent.Agent-9.9.9-x64.msi", info.AssetName);
        Assert.Equal("https://example.test/app.msi", info.AssetUrl);
        Assert.Equal(1234, info.AssetSizeBytes);
        Assert.Null(info.Error);
    }

    [Fact]
    public async Task CheckAsync_PrefersInnoSetupExeOverMsi()
    {
        const string json = """
        {
          "tag_name": "v9.9.9",
          "assets": [
            { "name": "UpdateAgent.Agent-9.9.9-x64.msi", "browser_download_url": "https://example.test/app.msi", "size": 10 },
            { "name": "UpdateAgent.Agent-Setup-9.9.9-x64.exe", "browser_download_url": "https://example.test/app-setup.exe", "size": 20 }
          ]
        }
        """;

        using var http = new HttpClient(new StubHandler(json, HttpStatusCode.OK));
        var info = await new GitHubReleaseChecker(http).CheckAsync(UpdateProduct.Agent);

        Assert.True(info.UpdateAvailable);
        Assert.Equal("UpdateAgent.Agent-Setup-9.9.9-x64.exe", info.AssetName);
        Assert.Equal("https://example.test/app-setup.exe", info.AssetUrl);
    }

    [Fact]
    public async Task CheckAsync_SelectsTheRequestedProductSetupFromMixedAssets()
    {
        const string json = """
        {
          "tag_name": "v9.9.9",
          "assets": [
            { "name": "UpdateAgent.Agent-9.9.9-x64.msi", "browser_download_url": "https://example.test/agent.msi", "size": 10 },
            { "name": "UpdateAgent.LabManager-Setup-9.9.9-x64.exe", "browser_download_url": "https://example.test/labmanager-setup.exe", "size": 20 },
            { "name": "UpdateAgent.Agent-Setup-9.9.9-x64.exe", "browser_download_url": "https://example.test/agent-setup.exe", "size": 30 },
            { "name": "UpdateAgent.LabManager-9.9.9-x64.msi", "browser_download_url": "https://example.test/labmanager.msi", "size": 40 }
          ]
        }
        """;

        using var labHandler = new StubHandler(json, HttpStatusCode.OK);
        using var labHttp = new HttpClient(labHandler);
        var lab = await new GitHubReleaseChecker(labHttp).CheckAsync(UpdateProduct.LabManager);

        using var agentHandler = new StubHandler(json, HttpStatusCode.OK);
        using var agentHttp = new HttpClient(agentHandler);
        var agent = await new GitHubReleaseChecker(agentHttp).CheckAsync(UpdateProduct.Agent);

        Assert.True(lab.CheckSucceeded);
        Assert.True(agent.CheckSucceeded);
        Assert.Equal("UpdateAgent.LabManager-Setup-9.9.9-x64.exe", lab.AssetName);
        Assert.Equal("https://example.test/labmanager-setup.exe", lab.AssetUrl);
        Assert.Equal("UpdateAgent.Agent-Setup-9.9.9-x64.exe", agent.AssetName);
        Assert.Equal("https://example.test/agent-setup.exe", agent.AssetUrl);
        Assert.Equal(
            "https://api.github.com/repos/ahbiyout-all/WinAutoUpdate/releases/latest",
            labHandler.RequestUri?.ToString());
        Assert.Equal(
            "https://api.github.com/repos/ahbiyout-all/WinAutoUpdate/releases/latest",
            agentHandler.RequestUri?.ToString());
    }

    [Fact]
    public async Task CheckAsync_FallsBackToProductAssetWhenNoInstallerExists()
    {
        const string json = """
        {
          "tag_name": "v9.9.9",
          "assets": [
            { "name": "UpdateAgent.Agent-Setup-9.9.9-x64.exe", "browser_download_url": "https://example.test/agent-setup.exe", "size": 10 },
            { "name": "UpdateAgent.LabManager-9.9.9-x64.sha256", "browser_download_url": "https://example.test/labmanager.sha256", "size": 20 }
          ]
        }
        """;

        using var http = new HttpClient(new StubHandler(json, HttpStatusCode.OK));
        var info = await new GitHubReleaseChecker(http).CheckAsync(UpdateProduct.LabManager);

        Assert.True(info.CheckSucceeded);
        Assert.Equal("UpdateAgent.LabManager-9.9.9-x64.sha256", info.AssetName);
    }

    [Fact]
    public async Task CheckAsync_DoesNotOfferAnotherProductsInstaller()
    {
        const string json = """
        {
          "tag_name": "v9.9.9",
          "assets": [
            { "name": "UpdateAgent.Agent-Setup-9.9.9-x64.exe", "browser_download_url": "https://example.test/agent-setup.exe", "size": 10 }
          ]
        }
        """;

        using var http = new HttpClient(new StubHandler(json, HttpStatusCode.OK));
        var info = await new GitHubReleaseChecker(http).CheckAsync(UpdateProduct.LabManager);

        Assert.True(info.CheckSucceeded);
        Assert.Null(info.AssetName);
        Assert.Null(info.AssetUrl);
    }

    [Fact]
    public async Task CheckAsync_ReportsFailureOnHttpError()
    {
        using var http = new HttpClient(new StubHandler("{}", HttpStatusCode.NotFound));
        var info = await new GitHubReleaseChecker(http).CheckAsync(UpdateProduct.Agent);

        Assert.False(info.CheckSucceeded);
        Assert.False(info.UpdateAvailable);
        Assert.Contains("404", info.Error);
    }

    [Fact]
    public async Task CheckAsync_ReportsGitHubRateLimitWithResetTime()
    {
        var reset = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        using var handler = new StubHandler("{}", HttpStatusCode.Forbidden, response =>
        {
            response.Headers.Add("X-RateLimit-Remaining", "0");
            response.Headers.Add("X-RateLimit-Reset", reset.ToUnixTimeSeconds().ToString());
        });
        using var http = new HttpClient(handler);

        var info = await new GitHubReleaseChecker(http).CheckAsync(UpdateProduct.Agent);

        Assert.False(info.CheckSucceeded);
        Assert.Contains("한도", info.Error);
        Assert.Contains("403", info.Error);
        Assert.Contains(reset.ToLocalTime().ToString("MM-dd HH:mm"), info.Error);
    }

    [Fact]
    public void DescribeHttpFailure_UsesRetryAfterForSecondaryLimits()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter =
            new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(2));

        var message = GitHubReleaseChecker.DescribeHttpFailure(response);

        Assert.Contains("429", message);
        Assert.Contains("2분", message);
    }

    [Fact]
    public void DescribeHttpFailure_UsesRetryAfterForForbiddenSecondaryLimit()
    {
        // GitHub 2차(남용) 제한은 남은 횟수가 0이 아니어도 403 + Retry-After로 온다.
        using var response = new HttpResponseMessage(HttpStatusCode.Forbidden);
        response.Headers.RetryAfter =
            new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(2));

        var message = GitHubReleaseChecker.DescribeHttpFailure(response);

        Assert.Contains("403", message);
        Assert.Contains("한도", message);
        Assert.Contains("2분", message);
    }

    [Fact]
    public void DescribeHttpFailure_UsesResetHeaderForTooManyRequestsWithoutRetryAfter()
    {
        // 429인데 Retry-After가 없고 X-RateLimit-Reset만 있는 경우에도 재시도 시각을 안내한다.
        var reset = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        using var response = new HttpResponseMessage((HttpStatusCode)429);
        response.Headers.Add("X-RateLimit-Reset", reset.ToUnixTimeSeconds().ToString());

        var message = GitHubReleaseChecker.DescribeHttpFailure(response);

        Assert.Contains("한도", message);
        Assert.Contains("429", message);
        Assert.Contains(reset.ToLocalTime().ToString("MM-dd HH:mm"), message);
    }

    [Fact]
    public void DescribeHttpFailure_UsesRetryAfterDate()
    {
        // Retry-After가 초 단위가 아니라 HTTP 날짜로 오는 경우도 안내한다.
        var retryAt = DateTimeOffset.UtcNow.AddMinutes(10);
        using var response = new HttpResponseMessage((HttpStatusCode)429);
        response.Headers.RetryAfter =
            new System.Net.Http.Headers.RetryConditionHeaderValue(retryAt);

        var message = GitHubReleaseChecker.DescribeHttpFailure(response);

        Assert.Contains("한도", message);
        Assert.Contains(retryAt.ToLocalTime().ToString("MM-dd HH:mm"), message);
    }

    [Fact]
    public void DescribeHttpFailure_ForbiddenWithoutLimitHeaders_StaysGeneric()
    {
        // 한도 헤더가 없는 403(권한 오류 등)은 제한으로 오인하지 않는다.
        using var response = new HttpResponseMessage(HttpStatusCode.Forbidden);

        Assert.Equal("GitHub API 응답 403", GitHubReleaseChecker.DescribeHttpFailure(response));
    }

    [Fact]
    public void DescribeHttpFailure_KeepsGenericStatusForOtherErrors()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.NotFound);

        Assert.Equal("GitHub API 응답 404", GitHubReleaseChecker.DescribeHttpFailure(response));
    }

    [Fact]
    public async Task CheckAsync_ReportsFailureOnInvalidJson()
    {
        using var http = new HttpClient(new StubHandler("{not-json", HttpStatusCode.OK));
        var info = await new GitHubReleaseChecker(http).CheckAsync(UpdateProduct.Agent);

        Assert.False(info.CheckSucceeded);
        Assert.NotNull(info.Error);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly string _content;
        private readonly HttpStatusCode _status;
        private readonly Action<HttpResponseMessage>? _configure;

        public StubHandler(
            string content,
            HttpStatusCode status,
            Action<HttpResponseMessage>? configure = null)
        {
            _content = content;
            _status = status;
            _configure = configure;
        }

        public Uri? RequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            var response = new HttpResponseMessage(_status)
            {
                Content = new StringContent(_content, Encoding.UTF8, "application/json"),
            };
            _configure?.Invoke(response);
            return Task.FromResult(response);
        }
    }
}
