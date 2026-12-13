using System.Text;

namespace UpdateAgent.Tests;

/// <summary>
/// 2차 50회 자아성찰에서 수정한 인스톨러/빌드 스크립트의 정적 회귀 테스트.
/// 토큰 값은 읽지 않고 소스 코드의 안전 장치만 확인한다.
/// </summary>
public sealed class Audit50Round2BuildScriptTests
{
    [Fact]
    public void AgentInstaller_UsesRawBomCheckAndCorrectScQueryQuoting()
    {
        var text = Read("installer/InnoSetup/UpdateAgent.Agent.iss");

        Assert.Contains("LoadStringFromFile(Path, Raw)", text);
        Assert.Contains("Ord(Raw[1]) = $EF", text);
        Assert.Contains("'/c \"\"' + ExpandConstant('{sys}\\sc.exe')", text);
        Assert.Contains("function RemoveAgentConfigBackup", text);
        Assert.Contains("if FileExists(BackupPath) and (not RemoveAgentConfigBackup(BackupPath))", text);
    }

    [Fact]
    public void AgentInstaller_StopsBeforeChangingFirewallWhenTerminationFails()
    {
        var text = Read("installer/InnoSetup/UpdateAgent.Agent.iss");

        var terminate = text.IndexOf(
            "Terminated := TerminateAgentApps;", StringComparison.Ordinal);
        var raise = text.IndexOf(
            "if not Terminated then\n      RaiseException", StringComparison.Ordinal);
        var remove = text.IndexOf("RemoveFirewallRules;", terminate, StringComparison.Ordinal);

        Assert.True(terminate >= 0);
        Assert.True(raise > terminate);
        Assert.True(remove > raise);
    }

    [Fact]
    public void AgentInstaller_KillsServiceWithoutProcessTree()
    {
        var text = Read("installer/InnoSetup/UpdateAgent.Agent.iss");

        // 원격 업데이트는 서비스가 설치 프로그램을 자식 프로세스로 실행한다.
        // 서비스 종료에 /T를 쓰면 설치 프로그램 자신까지 종료되어 설치가 중단된다.
        Assert.Contains("KillAndWait('UpdateAgent.Service.exe', False)", text);
        Assert.DoesNotContain("KillAndWait('UpdateAgent.Service.exe', True)", text);
        Assert.DoesNotContain("KillAndWait('UpdateAgent.Service.exe')", text);
    }

    [Fact]
    public void LabManagerInstaller_KillsServiceWithoutProcessTree()
    {
        var text = Read("installer/InnoSetup/UpdateAgent.LabManager.iss");

        Assert.Contains("KillAndWait('UpdateAgent.LabManager.exe', False)", text);
        Assert.DoesNotContain("KillAndWait('UpdateAgent.LabManager.exe', True)", text);
        Assert.DoesNotContain("KillAndWait('UpdateAgent.LabManager.exe')", text);
    }

    [Fact]
    public void LabManagerInstaller_CleansBackupsAndStopsBeforeFirewall()
    {
        var text = Read("installer/InnoSetup/UpdateAgent.LabManager.iss");

        Assert.Contains("function RemoveLabManagerConfigBackup", text);
        Assert.Contains("function FailWithLabManagerBackupCleanup", text);
        Assert.Contains("if not RemoveLabManagerConfigBackup(LabManagerConfigBackup)", text);

        var terminate = text.IndexOf(
            "Terminated := TerminateLabManagerApps;", StringComparison.Ordinal);
        var raise = text.IndexOf(
            "if not Terminated then\n      RaiseException", StringComparison.Ordinal);
        var remove = text.IndexOf("RemoveFirewallRules;", terminate, StringComparison.Ordinal);

        Assert.True(terminate >= 0);
        Assert.True(raise > terminate);
        Assert.True(remove > raise);
    }

    [Fact]
    public void LabManagerInstaller_HasNoTokenAuthenticationFlow()
    {
        var text = Read("installer/InnoSetup/UpdateAgent.LabManager.iss");

        Assert.DoesNotContain("LabManagerTokenFile", text);
        Assert.DoesNotContain("AdminToken", text);
        Assert.DoesNotContain("AgentToken", text);
        Assert.DoesNotContain("ValidateBundledLabManagerTokens", text);
        Assert.DoesNotContain("ApplyReplacementLabManagerTokens", text);
    }

    [Fact]
    public void BuildInno_CleansStagingAndBuildsBothInstallers()
    {
        var text = Read("scripts/build-inno.ps1");

        Assert.Contains("Remove-Item -LiteralPath $StagingRoot -Recurse -Force", text);
        Assert.Contains("if (-not $AgentOnly) {", text);
        Assert.DoesNotContain("Assert-BundledTokenValue", text);
        Assert.DoesNotContain("Write-BundledTokenFile", text);
    }

    [Fact]
    public void BuildMsi_HasNoTokenPlaceholderChecks()
    {
        var text = Read("scripts/build-msi.ps1");

        Assert.DoesNotContain("change-me-|sample-", text);
        Assert.DoesNotContain("AdminToken", text);
        Assert.DoesNotContain("AgentToken", text);
    }

    [Fact]
    public void ConfigureScripts_HaveNoTokenFileFlow()
    {
        foreach (var relative in new[]
        {
            "scripts/configure-labmanager.ps1",
            "scripts/configure-agent.ps1",
            "scripts/install-service.ps1",
            "scripts/install-agent-msi.ps1",
        })
        {
            var text = Read(relative);
            Assert.DoesNotContain("AgentTokenFile", text);
            Assert.DoesNotContain("AdminTokenFile", text);
            Assert.DoesNotContain("-TotalCount 1", text);
        }
    }

    [Fact]
    public void UninstallAgentMsi_Requires64BitPowerShell()
    {
        var text = Read("scripts/uninstall-agent-msi.ps1");

        Assert.Contains("function Assert-64BitProcess", text);
        Assert.Contains("Assert-Administrator\nAssert-64BitProcess", text);
    }

    [Fact]
    public void DeployAgents_VerifyHashesInstallWrapper()
    {
        var text = Read("scripts/deploy-agents.ps1");

        Assert.Contains("CmdName         = 'install-agent.cmd'", text);
        Assert.Contains("install wrapper SHA-256 mismatch", text);
    }

    [Fact]
    public void GithubPush_SecretScanContinuesAfterPerFileCap()
    {
        var root = FindRepoRoot();
        var scriptPath = Path.Combine(root, "scripts", "github-push.ps1");

        // 로컬 전용 스크립트는 CI 체크아웃에 포함되지 않는다.
        // CI에서는 저장소에서 제외된 것만 확인하고, 로컬에서는 실제 안전 장치를 검사한다.
        if (!File.Exists(scriptPath))
        {
            Assert.Contains("scripts/github-push.ps1", Read(".gitignore"));
            return;
        }

        var text = Read("scripts/github-push.ps1");

        Assert.Contains("findings capped at 50 for this file; scanning continued", text);
        Assert.DoesNotContain("... scan stopped after 50 findings.", text);
    }

    [Fact]
    public void ReleaseWorkflow_MarksTruncatedChangeList()
    {
        var text = Read(".github/workflows/release.yml");

        Assert.Contains("표시되지 않은 변경 {0}건은 이 릴리스 노트에서 확인 불가", text);
    }

    private static string Read(string relativePath)
    {
        var root = FindRepoRoot();
        var path = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(path), $"Missing repository file: {relativePath}");
        return File.ReadAllText(path, Encoding.UTF8).Replace("\r\n", "\n");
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
}
