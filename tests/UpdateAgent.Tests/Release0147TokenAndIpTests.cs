using System.Text;
using System.Text.RegularExpressions;

namespace UpdateAgent.Tests;

/// <summary>
/// v0.1.47 regressions: embedded fixed tokens and IP-based deployment with opt-in discovery.
/// No token values are read or recorded by these tests.
/// </summary>
public sealed class Release0147TokenAndIpTests
{
    [Fact]
    public void DeployAgents_DiscoveryIsOptInAndFailClosed()
    {
        var text = Read("scripts/deploy-agents.ps1");

        Assert.Contains("[switch]$DiscoverLabManager", text);
        Assert.Contains("function Get-SubnetScanAddresses", text);
        Assert.Contains("function Test-TcpPortOpen", text);
        Assert.Contains("function Find-LabManagerAddresses", text);
        Assert.Contains("LabManager discovery found no matching host on TCP ports", text);
        Assert.Contains("LabManager discovery found {0} candidates", text);
        Assert.Contains("Explicit -LabManagerUrl supplied; skipping discovery.", text);
        Assert.Contains("DiscoveryMode       = $discoveryMode", text);
        Assert.DoesNotContain("-DiscoverLabManager", Read("scripts/build-inno.ps1"));
    }

    [Fact]
    public void DeployAgents_DiscoveryValidatesHealthAndWritesIpIni()
    {
        var text = Read("scripts/deploy-agents.ps1");

        Assert.Contains("Test-TcpPortOpen -Addresses $addresses -Port $port -TimeoutMs 400", text);
        Assert.Contains("/api/health", text);
        Assert.Contains("function Get-LabManagerHealthPayload", text);
        Assert.Contains("$statusProperty.Value -ne 'ok'", text);
        Assert.Contains("$productProperty.Value -ne 'UpdateAgent'", text);
        Assert.Contains("IsNullOrWhiteSpace([string]$versionProperty.Value)", text);
        Assert.Contains("$LabManagerUrl = \"http://$($found[0])\"", text);
        Assert.Contains("LabManagerUrl=__URL__", text);
        Assert.Contains("agent-install.ini uses an IP-based LabManager URL", text);
        Assert.Contains("file hashes and metadata only", text);
    }

    [Fact]
    public void PortPresets_ScriptsAcceptClassroomPorts()
    {
        var configure = Read("scripts/configure-labmanager.ps1");
        Assert.Contains("[string]$PortPreset", configure);
        Assert.Contains("Get-LabManagerPortPresetPort", configure);
        Assert.DoesNotContain("$uri.Port -ne 5080", configure);

        var allow = Read("scripts/allow-labmanager.ps1");
        Assert.Contains("[string]$PortPreset", allow);
        Assert.Contains("'class-b' { return 5081 }", allow);

        var setup = Read("scripts/setup-labmanager-lab.ps1");
        Assert.Contains("[string]$PortPreset", setup);
        Assert.Contains("Get-LabManagerPortPresetPort", setup);

        var deploy = Read("scripts/deploy-agents.ps1");
        Assert.Contains("Get-LabManagerDiscoveryPorts", deploy);
        Assert.Contains("5080, 5081, 5082, 5083, 5084", deploy);

        var labInstaller = Read("installer/InnoSetup/UpdateAgent.LabManager.iss");
        Assert.Contains("LoadStringsFromFile(LabManagerConfigFile", labInstaller);
    }

    [Fact]
    public void DeployAgents_UsesDecimalMaskAndRejectsUrlCredentials()
    {
        var text = Read("scripts/deploy-agents.ps1");

        Assert.Contains("([uint64]4294967295 -bxor $hostMask)", text);
        Assert.DoesNotContain("([uint64]0xFFFFFFFF -bxor $hostMask)", text);
        Assert.Contains("must not contain userinfo (user:password@host)", text);
        Assert.Contains("credentials are never written to agent-install.ini", text);
    }

    [Fact]
    public void DeployAgents_VerifyChecksConfigUrlAndDiscoveryMode()
    {
        var text = Read("scripts/deploy-agents.ps1");

        Assert.Contains("config LabManagerUrl mismatch", text);
        Assert.Contains("config has no LabManagerUrl", text);
        Assert.Contains("@('explicit', 'discovered') -notcontains", text);
        Assert.Contains("Deployment report is missing DiscoveryMode.", text);
        Assert.Contains("Deployment report LabManagerUrl must not contain userinfo.", text);
        Assert.Contains("Invoke-LabManagerHealthCheck -BaseUrl $reportLabManagerUrl", text);
        Assert.DoesNotContain("explicit (discovery skipped)", text);
    }

    [Fact]
    public void Docs_DescribeIpDeploymentAndAutoDiscovery()
    {
        var deployment = Read("docs/DEPLOYMENT.md");

        Assert.Contains("-DiscoverLabManager", deployment);
        Assert.Contains("http://<교사-PC-IP>:5080", deployment);
        Assert.Contains("0대거나 2대 이상이면 수동 지정", deployment);
        Assert.Contains("명시한 URL은 항상 자동 검색보다 우선합니다.", deployment);
        Assert.Contains("DiscoveryMode", deployment);

        Assert.Contains("v0.1.47 — 지정 토큰 내장 + IP 기반 배포", Read("docs/WORKLOG.md"));
    }

    [Fact]
    public void Version_Matches_Single_Source_Everywhere()
    {
        // 리터럴 버전을 박아 두면 다음 github-push.ps1 bump에서 테스트가 먼저 깨진다.
        var match = Regex.Match(Read("Directory.Build.props"), @"<Version>([^<]+)</Version>");
        Assert.True(match.Success);
        var version = match.Groups[1].Value;
        Assert.Matches(@"^\d+\.\d+\.\d+$", version);

        foreach (var relative in new[]
        {
            "installer/InnoSetup/UpdateAgent.Agent.iss",
            "installer/InnoSetup/UpdateAgent.LabManager.iss",
        })
        {
            Assert.Contains("#define AppVersion \"" + version + "\"", Read(relative));
        }
        Assert.Contains(
            "<ProductVersion Condition=\"'$(ProductVersion)' == ''\">" + version + "</ProductVersion>",
            Read("installer/UpdateAgent.Agent.Installer/UpdateAgent.Agent.Installer.wixproj"));

        // 현재 버전을 서술하는 문서도 같은 값이어야 한다(릴리스 체크리스트의 동기화 대상).
        var nextStage = Read("docs/NEXT-STAGE-FEATURES.md");
        Assert.Contains("현재 버전은 `v" + version + "`입니다.", nextStage);
        Assert.Contains(", 현재 v" + version + ")", nextStage);
        Assert.Contains("`v" + version + "`", Read("docs/IMPROVEMENT-ROADMAP.md"));
        Assert.Contains("<Version>" + version + "</Version>", Read("docs/RELEASE.md"));
        Assert.Contains("UpdateAgent.Agent-" + version + "-x64.msi", Read("docs/MSI.md"));
    }

    [Fact]
    public void Docs_RecordDeepAuditAndFixes()
    {
        var worklog = Read("docs/WORKLOG.md");
        Assert.Contains("v0.1.48 — 자아성찰·심층 감사와 오류 수정", worklog);
        Assert.Contains("`0xFFFFFFFF` 리터럴이 PowerShell에서 `-1`로 해석", worklog);
        Assert.Contains("PowerShell parses 0xFFFFFFFF as Int32 -1", Read("scripts/deploy-agents.ps1"));

        var deployment = Read("docs/DEPLOYMENT.md");
        Assert.Contains("자동 검색 문제 해결 (v0.1.48)", deployment);
        Assert.Contains("must not contain userinfo", deployment);

        var installer = Read("docs/INSTALLER.md");
        Assert.Contains("프리셋 포트(5080-5084) 헬스체크 응답을 자동 검색합니다", installer);

        var pilot = Read("docs/PILOT.md");
        Assert.Contains("IP를 직접 입력하거나 자동 검색해 각 패키지의 INI에 기록합니다", pilot);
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
