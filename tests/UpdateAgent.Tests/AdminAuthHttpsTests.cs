using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using UpdateAgent.LabManager.Auth;
using UpdateAgent.LabManager.Configuration;

namespace UpdateAgent.Tests;

/// <summary>
/// v0.1.136 선택적 관리자 인증/HTTPS 설정 회귀 테스트.
/// 기본값(토큰 없음·HTTPS 꺼짐)에서는 기존 무인증 동작이 그대로 유지되어야 한다.
/// </summary>
public sealed class AdminAuthHttpsTests
{
    private const string Token = "correct-horse-battery-staple-0123456789";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Options_DisabledWhenTokenIsEmpty(string? value)
    {
        var options = new AdminAuthOptions { Token = value };

        Assert.False(options.IsEnabled);
        Assert.Null(options.ResolveToken());
        Assert.True(new AdminAuthenticator(options.ResolveToken()).IsAuthenticated(new DefaultHttpContext().Request));
    }

    [Fact]
    public void Options_ResolveTokenTrimsOuterWhitespace()
    {
        var options = new AdminAuthOptions { Token = "  " + Token + "  " };

        Assert.True(options.IsEnabled);
        Assert.Equal(Token, options.ResolveToken());
    }

    [Fact]
    public void Authenticator_RequiresExactHeaderOrBearerToken()
    {
        var authenticator = new AdminAuthenticator(Token);

        Assert.True(authenticator.IsEnabled);
        Assert.True(authenticator.IsAuthenticated(Request(("X-Admin-Token", Token))));
        Assert.True(authenticator.IsAuthenticated(Request(("X-Admin-Token", "  " + Token + "  "))));
        Assert.True(authenticator.IsAuthenticated(Request(("Authorization", "Bearer " + Token))));
        Assert.True(authenticator.IsAuthenticated(Request(("Authorization", "bearer " + Token))));

        Assert.False(authenticator.IsAuthenticated(Request()));
        Assert.False(authenticator.IsAuthenticated(Request(("X-Admin-Token", Token + "-wrong"))));
        Assert.False(authenticator.IsAuthenticated(Request(("X-Admin-Token", Token[..16]))));
        Assert.False(authenticator.IsAuthenticated(Request(("Authorization", "Basic " + Token))));
        Assert.False(authenticator.IsAuthenticated(Request(("Authorization", "Bearer " + Token + "x"))));
    }

    [Fact]
    public void Authenticator_RejectsQueryStringAndCookieTokens()
    {
        var authenticator = new AdminAuthenticator(Token);

        var query = new DefaultHttpContext();
        query.Request.QueryString = new QueryString("?token=" + Token);
        Assert.False(authenticator.IsAuthenticated(query.Request));

        var cookie = new DefaultHttpContext();
        cookie.Request.Headers.Cookie = "ua_admin_token=" + Token;
        Assert.False(authenticator.IsAuthenticated(cookie.Request));
    }

    [Fact]
    public void Authenticator_RejectsAmbiguousMultipleHeaders()
    {
        var authenticator = new AdminAuthenticator(Token);

        var tokenHeaders = new DefaultHttpContext();
        tokenHeaders.Request.Headers["X-Admin-Token"] = new StringValues([Token, Token]);
        Assert.False(authenticator.IsAuthenticated(tokenHeaders.Request));

        var authHeaders = new DefaultHttpContext();
        authHeaders.Request.Headers.Authorization = new StringValues(["Bearer " + Token, "Bearer " + Token]);
        Assert.False(authenticator.IsAuthenticated(authHeaders.Request));
    }

    [Fact]
    public async Task Middleware_RejectsAdminWithoutToken_AndDoesNotCallNext()
    {
        var called = false;
        var middleware = new AdminAuthMiddleware(
            _ => { called = true; return Task.CompletedTask; },
            new AdminAuthenticator(Token));
        var context = AdminContext("/api/admin/overview");

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        Assert.False(called);
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
        Assert.Contains("application/json", context.Response.ContentType);
        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body);
        var body = await reader.ReadToEndAsync();
        Assert.Contains("관리자 인증이 필요합니다", body);
    }

    [Theory]
    [InlineData("X-Admin-Token")]
    [InlineData("Bearer")]
    public async Task Middleware_AllowsAdminWithValidToken(string mode)
    {
        var called = false;
        var middleware = new AdminAuthMiddleware(
            _ => { called = true; return Task.CompletedTask; },
            new AdminAuthenticator(Token));
        var context = AdminContext("/api/admin/jobs/job-1");
        if (mode == "Bearer")
            context.Request.Headers.Authorization = "Bearer " + Token;
        else
            context.Request.Headers["X-Admin-Token"] = Token;

        await middleware.InvokeAsync(context);

        Assert.True(called);
        Assert.NotEqual(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
    }

    [Theory]
    [InlineData("/api/health")]
    [InlineData("/api/agents/checkin")]
    [InlineData("/api/agents/diagnostics")]
    [InlineData("/monitor.html")]
    [InlineData("/api/administrator")]
    public async Task Middleware_LeavesPublicAndNonAdminPathsOpen(string path)
    {
        var called = false;
        var middleware = new AdminAuthMiddleware(
            _ => { called = true; return Task.CompletedTask; },
            new AdminAuthenticator(Token));
        var context = AdminContext(path);

        await middleware.InvokeAsync(context);

        Assert.True(called);
    }

    [Fact]
    public async Task Middleware_IsTransparentWhenTokenIsDisabled()
    {
        var called = false;
        var middleware = new AdminAuthMiddleware(
            _ => { called = true; return Task.CompletedTask; },
            new AdminAuthenticator(null));
        var context = AdminContext("/api/admin/overview");

        await middleware.InvokeAsync(context);

        Assert.True(called);
    }

    [Fact]
    public void IsAdminPath_MatchesOnlyAdminSegment()
    {
        Assert.True(AdminAuthMiddleware.IsAdminPath("/api/admin"));
        Assert.True(AdminAuthMiddleware.IsAdminPath("/api/admin/"));
        Assert.True(AdminAuthMiddleware.IsAdminPath("/API/ADMIN/agents"));
        Assert.False(AdminAuthMiddleware.IsAdminPath("/api/administrator"));
        Assert.False(AdminAuthMiddleware.IsAdminPath("/api/health"));
    }

    [Fact]
    public void Https_ResolvePort_UsesExplicitOrConfiguredUrlOrDefault()
    {
        var options = new HttpsOptions();
        Assert.Equal(5080, options.ResolvePort(null));
        Assert.Equal(5080, options.ResolvePort(""));
        Assert.Equal(5081, options.ResolvePort("http://0.0.0.0:5081"));
        Assert.Equal(5082, options.ResolvePort("https://0.0.0.0:5082"));
        Assert.Equal(5083, options.ResolvePort("not-a-url;http://0.0.0.0:5083"));

        var explicitPort = new HttpsOptions { Port = 5443 };
        Assert.Equal(5443, explicitPort.ResolvePort("http://0.0.0.0:5081"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(80)]
    [InlineData(70000)]
    public void Https_ResolvePort_RejectsOutOfRangeExplicitPort(int port)
    {
        var options = new HttpsOptions { Port = port };
        Assert.Throws<InvalidOperationException>(() => options.ResolvePort(null));
    }

    [Fact]
    public void Https_ValidateForStartup_IsOffByDefault()
    {
        var options = new HttpsOptions();
        options.ValidateForStartup("http://0.0.0.0:5080", AppContext.BaseDirectory);
    }

    [Fact]
    public void Https_ValidateForStartup_RequiresExistingCertificateFile()
    {
        var root = Path.Combine(Path.GetTempPath(), "UpdateAgentTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var missing = new HttpsOptions
            {
                Enabled = true,
                CertificatePath = Path.Combine(root, "missing.pfx"),
            };
            Assert.Throws<FileNotFoundException>(() =>
                missing.ValidateForStartup("http://0.0.0.0:5080", root));

            var missingPath = new HttpsOptions { Enabled = true, CertificatePath = " " };
            Assert.Throws<InvalidOperationException>(() =>
                missingPath.ValidateForStartup("http://0.0.0.0:5080", root));

            var certFile = Path.Combine(root, "lab.pfx");
            File.WriteAllBytes(certFile, [0]);
            var relative = new HttpsOptions { Enabled = true, CertificatePath = "lab.pfx" };
            relative.ValidateForStartup("http://0.0.0.0:5080", root);
            Assert.Equal(certFile, relative.ResolveCertificatePath(root));

            var absolute = new HttpsOptions { Enabled = true, CertificatePath = certFile };
            Assert.Equal(certFile, absolute.ResolveCertificatePath(root));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void DefaultAppSettings_KeepAuthAndHttpsDisabled()
    {
        var root = FindRepoRoot();
        using var document = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(root, "src", "UpdateAgent.LabManager", "appsettings.json")));
        var lab = document.RootElement.GetProperty("LabManager");

        Assert.Equal("", lab.GetProperty("AdminAuth").GetProperty("Token").GetString());
        Assert.False(lab.GetProperty("Https").GetProperty("Enabled").GetBoolean());
        Assert.Equal("", lab.GetProperty("Https").GetProperty("CertificatePath").GetString());
    }

    [Fact]
    public void Program_WiresOptionalAuthAndHttps()
    {
        var program = ReadRepoFile("src/UpdateAgent.LabManager/Program.cs");

        Assert.Contains("using UpdateAgent.LabManager.Auth;", program);
        Assert.Contains("startupOptions.Https.ValidateForStartup", program);
        Assert.Contains("options.ListenAnyIP(httpsPort, listen => listen.UseHttps(", program);
        Assert.Contains("app.UseMiddleware<AdminAuthMiddleware>();", program);
        Assert.Contains("adminAuthRequired = auth.IsEnabled", program);
        Assert.Contains("/api/admin/auth/check", program);
        Assert.Contains("AddSingleton(new AdminAuthenticator(", program);
    }

    [Fact]
    public void Frontend_UsesSharedAuthForApiSseDownloadsAndBothPages()
    {
        var root = FindRepoRoot();
        var index = ReadRepoFile("src/UpdateAgent.LabManager/wwwroot/index.html");
        var monitorHtml = ReadRepoFile("src/UpdateAgent.LabManager/wwwroot/monitor.html");
        var auth = ReadRepoFile("src/UpdateAgent.LabManager/wwwroot/auth.js");
        var app = ReadRepoFile("src/UpdateAgent.LabManager/wwwroot/app.js");
        var monitor = ReadRepoFile("src/UpdateAgent.LabManager/wwwroot/monitor.js");
        var styles = ReadRepoFile("src/UpdateAgent.LabManager/wwwroot/styles.css");

        Assert.True(index.IndexOf("auth.js", StringComparison.Ordinal) >= 0);
        Assert.True(index.IndexOf("auth.js", StringComparison.Ordinal) <
                    index.IndexOf("app.js", StringComparison.Ordinal));
        Assert.True(monitorHtml.IndexOf("auth.js", StringComparison.Ordinal) >= 0);
        Assert.True(monitorHtml.IndexOf("auth.js", StringComparison.Ordinal) <
                    monitorHtml.IndexOf("monitor.js", StringComparison.Ordinal));

        Assert.Contains("sessionStorage", auth);
        Assert.Contains("X-Admin-Token", auth);
        Assert.Contains("/api/admin/auth/check", auth);
        Assert.Contains("adminAuthRequired", auth);
        Assert.Contains("location.origin", auth);
        Assert.Contains("관리자 인증", auth);
        Assert.DoesNotContain("localStorage", auth);
        Assert.DoesNotContain("?token=", auth);

        Assert.Contains("UaAdminAuth.adminFetch", app);
        Assert.Contains("response.blob()", app);
        Assert.DoesNotContain("await fetch(", app);
        Assert.Contains("UaAdminAuth.adminFetch", monitor);
        Assert.DoesNotContain("await fetch(", monitor);
        Assert.Contains(".auth-gate", styles);
    }

    private static HttpRequest Request(params (string Name, string Value)[] headers)
    {
        var context = new DefaultHttpContext();
        foreach (var (name, value) in headers)
        {
            context.Request.Headers[name] = value;
        }
        return context.Request;
    }

    private static DefaultHttpContext AdminContext(string path)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.Response.Body = new MemoryStream();
        return context;
    }

    private static string ReadRepoFile(string relativePath) =>
        File.ReadAllText(Path.Combine(
            FindRepoRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar)));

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
