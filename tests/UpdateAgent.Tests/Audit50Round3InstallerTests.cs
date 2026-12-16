using System.Text.RegularExpressions;

namespace UpdateAgent.Tests;

/// <summary>
/// 3차 50회 자아성찰에서 확인한 인스톨러 정적 회귀 테스트.
/// 실제 토큰 값은 읽지 않고 소스의 안전 장치만 확인한다.
/// </summary>
public sealed class Audit50Round3InstallerTests
{
    [Fact]
    public void AgentInstaller_StopsWhenServiceStatusCannotBeRead()
    {
        var text = Read("installer/InnoSetup/UpdateAgent.Agent.iss");

        Assert.Contains(
            "if not LoadStringsFromFile(StatusFile, Lines) then\n" +
            "    begin\n" +
            "      Result := False;",
            text);
    }

    [Fact]
    public void AgentInstaller_CleansAppsettingsBackupOnFailureAndSuccessPaths()
    {
        var text = Read("installer/InnoSetup/UpdateAgent.Agent.iss");

        var cleanupCalls = Count(text, "FailWithAgentBackupCleanup(");
        // forward + 구현 + 준비 단계 실패 5곳
        Assert.True(cleanupCalls >= 7, $"FailWithAgentBackupCleanup calls: {cleanupCalls}");
        Assert.Contains(
            "if not RemoveAgentConfigBackup(AgentConfigBackup) then\n" +
            "        RaiseException('임시 Agent 설정 백업을 삭제하지 못해 설치를 중단합니다. ' +",
            text);
    }

    [Fact]
    public void AgentInstaller_ExplicitEmptyCommandLineInstallsWithoutServer()
    {
        var text = Read("installer/InnoSetup/UpdateAgent.Agent.iss");

        Assert.Contains(
            "if CmdParamExists('/LabManagerUrl=') and (Trim(CmdParamValue('/LabManagerUrl=')) = '') then",
            text);
        Assert.Contains("AgentConfigNoServer := True;", text);
        Assert.DoesNotContain(
            "AgentConfigError := '/LabManagerUrl= 값이 비어 있습니다.", text);
        Assert.DoesNotContain("AgentTokenFile", text);
    }

    [Fact]
    public void AgentInstaller_AllowsInstallingWithoutServerUrl()
    {
        var text = Read("installer/InnoSetup/UpdateAgent.Agent.iss");

        // 대화형 화면에서 주소를 비우면 중단하지 않고 로컬 전용으로 설치한다.
        Assert.DoesNotContain("LabManager 서버 주소를 입력하세요. 서버 주소 화면에서 값을 확인하세요.", text);
        Assert.Contains("AgentConfigNoServer := WizardUrl = '';", text);
        Assert.Contains("비워 두면 서버 없이 설치되며, 설치 후 트레이 아이콘에서 서버 주소를 설정할 수 있습니다.", text);

        // 주소가 어디에도 없을 때 첫 설치도 서버 없이 진행한다.
        Assert.Contains("No LabManager URL supplied; installing without a server (local-only mode).", text);

        // 서버 없이 설치하면 빈 주소와 함께 CheckInEnabled=false를 기록한다.
        Assert.Contains("function SetJsonBoolValue(var Text: String; const Key: String; Value: Boolean): Boolean;", text);
        Assert.Contains(
            "(not SetJsonBoolValue(ConfigText, 'CheckInEnabled', not AgentConfigNoServer))", text);
        Assert.Contains(
            "Lines[3] := '    \"CheckInEnabled\": ' + BoolText(not AgentConfigNoServer) + ',';", text);

        // 주소가 비어 있던 기존 설정도 업그레이드에서 구조를 유지한 채 재사용한다.
        Assert.Contains("function IsExistingAgentConfigStructure(const Path: String): Boolean;", text);
        Assert.Contains(
            "CanKeepExisting := IsExistingAgentConfigStructure(ExistingConfigPath);", text);
        Assert.Contains(
            "if IsExistingAgentConfigStructure(ConfigPath) and LoadStringsFromFile(ConfigPath, ExistingLines) then", text);
    }

    [Fact]
    public void AgentInstaller_ShowsEditableServerUrlFromIni()
    {
        var text = Read("installer/InnoSetup/UpdateAgent.Agent.iss");

        Assert.Contains("ServerUrlPage: TInputQueryWizardPage;", text);
        Assert.Contains("ServerUrlPage := CreateInputQueryPage(wpWelcome,", text);
        Assert.Contains("'LabManager 서버 주소'", text);
        Assert.Contains("ServerUrlPage.Add('LabManager URL:', False);", text);
        Assert.Contains("function WizardLabManagerUrl: String;", text);
        Assert.Contains(
            "if (ServerUrlPage <> nil) and (PageID = ServerUrlPage.ID) then\n" +
            "    Result := WizardSilent;",
            text);
        Assert.Contains("WizardUrl := WizardLabManagerUrl;", text);
        Assert.Contains("SourceText := InstallConfigFileName;", text);
        Assert.Contains("SourceText := '명령줄'", text);
    }

    [Fact]
    public void AgentInstaller_CleansTemporaryConfigWithFailClosedHelper()
    {
        var text = Read("installer/InnoSetup/UpdateAgent.Agent.iss");

        var cleanupCalls = Count(text, "RemoveAgentConfigBackup(TempPath)");
        Assert.True(cleanupCalls >= 5, $"TempPath cleanup calls: {cleanupCalls}");
        Assert.Contains("LastAgentBackupCleanupError := '임시 Agent 설정 백업을 삭제하지 못했습니다: '", text);
    }

    [Fact]
    public void AgentService_ReloadsAgentJsonForLaterServerSettings()
    {
        var program = Read("src/UpdateAgent.Service/Program.cs");

        Assert.Contains(
            "AddJsonFile(UpdateAgentConstants.ConfigFilePath, optional: true, reloadOnChange: true)",
            program);
        Assert.Contains("AddSingleton<AgentServerConfigStore>()", program);
        Assert.Contains("AddSingleton<LabManagerAutoDiscoveryService>()", program);
    }

    [Fact]
    public void LabManagerInstaller_HasNoTokenFileOrTokenSwitchFlow()
    {
        var text = Read("installer/InnoSetup/UpdateAgent.LabManager.iss");

        Assert.DoesNotContain("ReplaceExistingToken", text);
        Assert.DoesNotContain("ExternalTokenSwitch", text);
        Assert.DoesNotContain("ExternalAdminToken", text);
        Assert.DoesNotContain("ExternalAgentToken", text);
        Assert.DoesNotContain("TokenChoicePage", text);
    }

    [Fact]
    public void InnoInstallers_RetainUtf8BomAndKoreanText()
    {
        foreach (var relative in new[]
        {
            "installer/InnoSetup/UpdateAgent.Agent.iss",
            "installer/InnoSetup/UpdateAgent.LabManager.iss",
        })
        {
            var path = Path.Combine(FindRepoRoot(), relative.Replace('/', Path.DirectorySeparatorChar));
            var bytes = File.ReadAllBytes(path);
            Assert.True(bytes.Length >= 3);
            Assert.Equal(0xEF, bytes[0]);
            Assert.Equal(0xBB, bytes[1]);
            Assert.Equal(0xBF, bytes[2]);
        }

        Assert.Contains("LabManager URL", Read("installer/InnoSetup/UpdateAgent.Agent.iss"));
        Assert.Contains("appsettings.json", Read("installer/InnoSetup/UpdateAgent.LabManager.iss"));
    }

    [Fact]
    public void InstallerFirewallRulesAreTeacherOnlyFixedPortDomainPrivate()
    {
        var agent = Read("installer/InnoSetup/UpdateAgent.Agent.iss");
        var lab = Read("installer/InnoSetup/UpdateAgent.LabManager.iss");

        Assert.Contains("FirewallGroup = 'UpdateAgent';", agent);
        Assert.DoesNotContain("New-NetFirewallRule", agent);
        Assert.Contains("FirewallGroup = 'UpdateAgent LabManager';", lab);
        Assert.Contains("Result := '5080';", lab);
        Assert.Contains("' -Action Allow -Protocol TCP -LocalPort ' + FirewallPort", lab);
        Assert.Contains("' -Enabled True -Profile Domain,Private -Group ' + PsLiteral(FirewallGroup)", lab);

        foreach (var text in new[] { agent, lab })
        {
            // 주석 설명은 허용하고, 실행 가능한 netsh/group= 사용만 금지한다.
            Assert.DoesNotMatch(@"(?im)^\s*(?!;|[{]).*netsh\s+advfirewall", text);
            Assert.DoesNotMatch(@"(?im)^\s*(?!;|[{]).*netsh.*group\s*=", text);
        }
    }

    [Fact]
    public void UninstallTerminationFailurePrecedesFirewallAndRecoveryChanges()
    {
        var agent = Read("installer/InnoSetup/UpdateAgent.Agent.iss");
        var lab = Read("installer/InnoSetup/UpdateAgent.LabManager.iss");

        foreach (var text in new[] { agent, lab })
        {
            var uninstall = text.Substring(text.IndexOf("procedure CurUninstallStepChanged", StringComparison.Ordinal));
            var raise = uninstall.IndexOf("if not Terminated then", StringComparison.Ordinal);
            var firewall = uninstall.IndexOf("RemoveFirewallRules;", StringComparison.Ordinal);
            Assert.True(raise >= 0, "Missing termination guard in uninstall.");
            Assert.True(firewall > raise, "Firewall cleanup must not run after failed termination.");
        }

        var agentUninstall = agent.Substring(agent.IndexOf("procedure CurUninstallStepChanged", StringComparison.Ordinal));
        var recovery = agentUninstall.IndexOf("if not RestoreServiceRecovery then", StringComparison.Ordinal);
        Assert.True(recovery > agentUninstall.IndexOf("if not Terminated then", StringComparison.Ordinal),
            "Recovery changes must not run after failed termination.");
    }

    [Fact]
    public void LabManagerInstaller_AddsMissingDataDirectoryToLegacyConfig()
    {
        var text = Read("installer/InnoSetup/UpdateAgent.LabManager.iss");

        Assert.Contains(
            "procedure FindLabManagerObject(const Text: String; var StartPos, EndPos: Integer; var Found: Boolean); forward;",
            text);
        Assert.Contains("FindLabManagerObject(Text, StartPos, EndPos, Found);", text);
        Assert.Contains("if not SetJsonStringValueAnywhere(Text, 'DataDirectory', DataDir) then Exit;", text);
        Assert.Contains(
            "Obj := Copy(Obj, 1, I - 1) + ',' + KeyPattern + ':' + NewValue +",
            text);
        Assert.Contains("Copy(Obj, I, Length(Obj) - I + 1);", text);
        Assert.DoesNotContain("InsertAt", text);
    }

    [Fact]
    public void InstallerVersionFallbacksMatchPublishedTag()
    {
        var match = Regex.Match(Read("Directory.Build.props"), @"<Version>([^<]+)</Version>");
        Assert.True(match.Success);
        var version = match.Groups[1].Value;
        Assert.Contains("#define AppVersion \"" + version + "\"", Read("installer/InnoSetup/UpdateAgent.Agent.iss"));
        Assert.Contains("#define AppVersion \"" + version + "\"", Read("installer/InnoSetup/UpdateAgent.LabManager.iss"));
        Assert.Contains(
            "<ProductVersion Condition=\"'$(ProductVersion)' == ''\">" + version + "</ProductVersion>",
            Read("installer/UpdateAgent.Agent.Installer/UpdateAgent.Agent.Installer.wixproj"));
        var pureDll = Read("docs/PURE-DLL.md");
        Assert.Contains("적용 버전: `" + version + "`", pureDll);
        Assert.Contains("(현재 `" + version + "`)", pureDll);
    }

    private static int Count(string text, string pattern)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(pattern, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += pattern.Length;
        }
        return count;
    }

    private static string Read(string relativePath)
    {
        var root = FindRepoRoot();
        var path = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(path), $"Missing repository file: {relativePath}");
        return File.ReadAllText(path).Replace("\r\n", "\n");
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
