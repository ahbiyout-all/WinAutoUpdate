using System.Reflection;
using System.Text;
using UpdateAgent.Guards;
using UpdateAgent.LabManager.Desktop.Services;
using UpdateAgent.Service.Comms;
using UpdateAgent.Service.Configuration;
using UpdateAgent.Shared.Comms;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Tests;

/// <summary>
/// v0.1.52 connectivity hardening: private-IP HTTP, proxy bypass, URL hygiene and live health checks.
/// No token value is read or recorded by these tests.
/// </summary>
public sealed class Release0152IpConnectivityTests
{
    [Fact]
    public void UrlGuard_AllowsPrivateLanHttpForLabManagerOnly()
    {
        Assert.True(UrlGuard.IsSafeLabManagerUrl("http://192.168.0.10:5080"));
        Assert.True(UrlGuard.IsSafeLabManagerUrl("http://10.0.0.5:5080/ua"));
        Assert.True(UrlGuard.IsSafeLabManagerUrl("http://127.0.0.1:5080"));
        Assert.True(UrlGuard.IsSafeLabManagerUrl("https://lab.example.com:8443/"));

        Assert.False(UrlGuard.IsSafeLabManagerUrl("http://lab.example.com:5080"));
        Assert.False(UrlGuard.IsSafeLabManagerUrl("http://8.8.8.8:5080"));
        Assert.False(UrlGuard.IsSafeLabManagerUrl("http://user:pass@192.168.0.10:5080"));
        Assert.False(UrlGuard.IsSafeLabManagerUrl(string.Empty));
    }

    [Fact]
    public void UrlGuard_NormalizesPrivateIpWithoutLosingPort()
    {
        Assert.Equal(
            "http://192.168.0.10:5080/",
            UrlGuard.NormalizeLabManagerUrl("http://192.168.0.10:5080"));
        Assert.Equal(
            "http://127.0.0.1:5080/",
            UrlGuard.NormalizeLabManagerUrl("http://localhost:5080"));
        Assert.Null(UrlGuard.NormalizeLabManagerUrl("http://user:pass@192.168.0.10:5080"));
        Assert.Equal(
            "http://192.168.0.10:5080/api/health",
            UrlGuard.CombineLabManagerUrl("http://192.168.0.10:5080", "api/health"));
    }

    [Fact]
    public void DesktopSettings_AcceptsPrivateTeacherIpAndStillRejectsCredentials()
    {
        var settings = new DesktopSettings { ServerUrl = "http://192.168.0.10:5080" };

        Assert.Equal("http://192.168.0.10:5080/", settings.DashboardUrl);
        Assert.Equal("http://192.168.0.10:5080/monitor.html", settings.MonitorUrl);

        var startInfo = BrowserLauncher.BuildStartInfo(
            "msedge.exe", settings.DashboardUrl, 1280, 800);
        Assert.Contains(startInfo.ArgumentList, argument => argument == $"--app={settings.DashboardUrl}");
        Assert.Throws<ArgumentException>(() => BrowserLauncher.BuildStartInfo(
            "msedge.exe", "http://user:pass@192.168.0.10:5080", 1280, 800));
    }

    [Fact]
    public void AgentStatusReader_DoesNotShowUrlCredentials()
    {
        var root = Path.Combine(Path.GetTempPath(), "ua-ip-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var config = Path.Combine(root, "agent.json");
            File.WriteAllText(
                config,
                "{\"Agent\":{\"LabManagerUrl\":\"http://user:pass@192.168.0.10:5080/secret?x=1\"}}");

            Assert.Equal(
                "http://192.168.0.10:5080/secret",
                ReadLabManagerUrlViaReflection(config));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LabManagerClient_RejectsCredentialsAndKeepsIpPort()
    {
        Assert.False(LabManagerClient.TryCreateBaseAddress(
            "http://user:pass@192.168.0.10:5080", out _));
        Assert.False(LabManagerClient.TryCreateBaseAddress(string.Empty, out _));
        Assert.False(LabManagerClient.TryCreateBaseAddress("ftp://192.168.0.10:5080", out _));

        Assert.True(LabManagerClient.TryCreateBaseAddress("http://192.168.0.10:5080", out var baseAddress));
        Assert.NotNull(baseAddress);
        Assert.Equal("http://192.168.0.10:5080/", baseAddress!.AbsoluteUri);
        Assert.Equal("http://192.168.0.10:5080", LabManagerClient.SafeEndpoint(baseAddress));
    }

    [Theory]
    [InlineData("http://user:pass@192.168.0.10:5080")]
    [InlineData("http://")]
    [InlineData("")]
    public void Validator_RejectsUnsafeLabManagerUrl(string url)
    {
        var options = new AgentOptions
        {
            LabManagerUrl = url,
            AgentToken = "connectivity-real-token",
        };

        Assert.False(new AgentOptionsValidator().Validate(null, options).Succeeded);
    }

    [Fact]
    public void Validator_AcceptsPrivateLabUrl()
    {
        var options = new AgentOptions
        {
            LabManagerUrl = "http://192.168.0.10:5080",
            AgentToken = "connectivity-real-token",
        };

        Assert.True(new AgentOptionsValidator().Validate(null, options).Succeeded);
    }

    [Fact]
    public void Deployment_HasNoImplicitDnsAliasAndReChecksHealth()
    {
        var deploy = Read("scripts/deploy-agents.ps1");

        Assert.Contains("LabManagerUrl is required. Pass -LabManagerUrl", deploy);
        Assert.DoesNotContain("[string]$LabManagerUrl = 'http://", deploy);
        Assert.Contains("DNS aliases are not used by deployment packages.", deploy);
        Assert.Contains("Invoke-LabManagerHealthCheck -BaseUrl $reportLabManagerUrl", deploy);
        Assert.Contains("did not return a valid UpdateAgent response", deploy);
        Assert.Contains("$handler.UseProxy = $false", deploy);
        Assert.Contains("@('explicit', 'discovered') -notcontains", deploy);
        Assert.Contains("without credentials.", deploy);
    }

    [Fact]
    public void Installers_AndScripts_RejectUrlCredentials()
    {
        foreach (var relative in new[]
        {
            "scripts/install-service.ps1",
            "scripts/install-agent-msi.ps1",
            "scripts/configure-agent.ps1",
            "scripts/configure-labmanager.ps1",
        })
        {
            var text = Read(relative);
            Assert.Contains("userinfo (user:password@host)", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("without credentials.", text);
        }

        var installer = Read("installer/InnoSetup/UpdateAgent.Agent.iss");
        Assert.Contains("사용자 정보(user:password@)", installer);
        Assert.Contains("function HasUrlUserInfo", installer);
        Assert.DoesNotContain("http://labmanager:5080", installer);
        Assert.Contains("/LabManagerUrl=http://<교사-PC-IP>:5080", installer);
    }

    [Fact]
    public void RuntimeAndTeacherTools_BypassProxyForLabLan()
    {
        Assert.Contains("UseProxy = false", Read("src/UpdateAgent.Service/Program.cs"));
        Assert.Contains("UseProxy = false", Read("src/UpdateAgent.LabManager.Desktop/Services/LabManagerServer.cs"));
        Assert.Contains("$handler.UseProxy = $false", Read("scripts/setup-labmanager-lab.ps1"));
        Assert.Contains("$script:httpHandler.UseProxy = $false", Read("scripts/load-rehearsal.ps1"));
    }

    [Fact]
    public void ConfigureLabManager_OnlyOpensTheDocumentedPort()
    {
        var configure = Read("scripts/configure-labmanager.ps1");

        Assert.Contains("$uri.Port -ne 5080", configure);
        Assert.Contains("the teacher firewall only opens TCP 5080", configure);
        Assert.Contains("userinfo (user:password@host)", configure);
    }

    [Fact]
    public void Docs_AndReleaseNotes_DoNotAdvertiseAnImplicitAlias()
    {
        foreach (var relative in new[]
        {
            "docs/DEPLOYMENT.md",
            "docs/INSTALLER.md",
            "docs/PILOT.md",
        })
        {
            Assert.DoesNotContain("http://labmanager:5080", Read(relative));
        }

        var workflow = Read(".github/workflows/release.yml");
        var notesStart = workflow.IndexOf("Prepare release notes", StringComparison.Ordinal);
        var notesEnd = workflow.IndexOf("Create or update GitHub release", notesStart, StringComparison.Ordinal);
        Assert.True(notesStart >= 0 && notesEnd > notesStart);
        var notes = workflow.Substring(notesStart, notesEnd - notesStart);
        Assert.DoesNotContain("http://labmanager:5080", notes);
        Assert.Contains("둘 다 없으면 패키지를 만들지 않습니다", notes);

        Assert.Contains("IP 기반 UpdateAgent↔LabManager 연결성 강화", Read("docs/WORKLOG.md"));
    }

    [Fact]
    public void EncodingRules_ArePreserved()
    {
        var issuerBytes = File.ReadAllBytes(Path.Combine(FindRepoRoot(), "installer", "InnoSetup", "UpdateAgent.Agent.iss"));
        Assert.True(issuerBytes.Length >= 3 && issuerBytes[0] == 0xEF && issuerBytes[1] == 0xBB && issuerBytes[2] == 0xBF);

        var sampleBytes = File.ReadAllBytes(Path.Combine(FindRepoRoot(), "scripts", "agent-install.sample.ini"));
        Assert.False(sampleBytes.Length >= 3 && sampleBytes[0] == 0xEF && sampleBytes[1] == 0xBB && sampleBytes[2] == 0xBF);
    }

    private static string ReadLabManagerUrlViaReflection(params string[] paths)
    {
        var root = FindRepoRoot();
        var assemblyPath = Path.Combine(
            root, "src", "UpdateAgent.Agent.Desktop", "bin", "Debug", "net10.0-windows",
            "UpdateAgent.Agent.Desktop.dll");
        if (!File.Exists(assemblyPath))
        {
            assemblyPath = Path.Combine(
                root, "src", "UpdateAgent.Agent.Desktop", "bin", "Release", "net10.0-windows",
                "UpdateAgent.Agent.Desktop.dll");
        }

        var assembly = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(candidate => candidate.GetName().Name == "UpdateAgent.Agent.Desktop")
            ?? Assembly.LoadFrom(assemblyPath);
        var type = assembly.GetType(
            "UpdateAgent.Agent.Desktop.Services.AgentStatusReader", throwOnError: true)!;
        var method = type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(m => m.Name == "ReadLabManagerUrl" && m.GetParameters().Length == 1);
        return (string)method.Invoke(null, [(IEnumerable<string>)paths])!;
    }

    private static string Read(string relativePath)
    {
        var path = Path.Combine(FindRepoRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(path), $"Missing repository file: {relativePath}");
        return File.ReadAllText(path, Encoding.UTF8).Replace("\r\n", "\n");
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Directory.Build.props")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Repository root not found.");
    }
}
