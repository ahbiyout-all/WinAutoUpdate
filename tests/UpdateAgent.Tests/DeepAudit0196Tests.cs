using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using UpdateAgent.Core.Storage;
using UpdateAgent.Service.Comms;
using UpdateAgent.Service.Configuration;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Tests;

/// <summary>
/// v0.1.96 자아성찰·심층 감사에서 수정한 결함의 회귀 테스트.
/// </summary>
public sealed class DeepAudit0196Tests
{
    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "")]
    [InlineData(false, "http://192.168.0.10:5080")]
    public void Validator_RejectsOutOfRangeCommandLimitEvenInLocalOnly(bool checkInEnabled, string url)
    {
        var options = new AgentOptions
        {
            CheckInEnabled = checkInEnabled,
            LabManagerUrl = url,
            MaxCommandsPerCheckIn = 0,
        };

        Assert.True(new AgentOptionsValidator().Validate(null, options).Failed);
    }

    [Fact]
    public void CanSkipRecoveryCheck_RequiresNoDetectionEvidence()
    {
        Assert.True(LocalUpdateTrigger.CanSkipRecoveryCheck(new MaestroDetectionResult()));
        Assert.False(LocalUpdateTrigger.CanSkipRecoveryCheck(
            new MaestroDetectionResult { Installed = true }));
        Assert.False(LocalUpdateTrigger.CanSkipRecoveryCheck(
            new MaestroDetectionResult { DetectionFailed = true }));
    }

    [Fact]
    public async Task SetLabManagerUrl_WhenReloadNeverApplies_ReportsFailureButKeepsFile()
    {
        var path = TempConfigPath();
        try
        {
            var policies = new ServerPolicyProvider((_, _) => Task.FromResult<string?>(null));
            var trigger = new LocalUpdateTrigger(
                (_, _, _, _) => throw new NotImplementedException(),
                policies,
                NullLogger<LocalUpdateTrigger>.Instance,
                serverConfig: new AgentServerConfigStore(path),
                optionsMonitor: new FixedMonitor(new AgentOptions
                {
                    LabManagerUrl = "http://old.example:5080",
                    CheckInEnabled = true,
                }));

            var response = await trigger.HandleAsync(new LocalControlRequest
            {
                Action = LocalControlActions.SetLabManagerUrl,
                LabManagerUrl = "http://192.168.0.10:5080",
            });

            Assert.False(response.Success);
            Assert.Contains("즉시 적용되지 않았습니다", response.Message);
            // 파일에는 새 주소가 저장되어 있다(다음 시작 시 적용).
            Assert.Contains("http://192.168.0.10:5080", File.ReadAllText(path));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
        }
        finally
        {
            DeleteTemp(path);
        }
    }

    [Fact]
    public async Task SqliteJobStore_ClearSettingIfUnchanged_OnlyClearsWhenValueMatches()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ua-store-{Guid.NewGuid():N}", "agent.db");
        try
        {
            var store = new SqliteJobStore(path);
            await store.InitializeAsync();
            await store.SetSettingAsync("k", "v1");

            Assert.False(await store.ClearSettingIfUnchangedAsync("k", "wrong"));
            Assert.Equal("v1", await store.GetSettingAsync("k"));

            Assert.True(await store.ClearSettingIfUnchangedAsync("k", "v1"));
            Assert.Equal("", await store.GetSettingAsync("k"));
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); }
            catch { /* 정리 실패는 결과를 가리지 않는다. */ }
        }
    }

    [Fact]
    public void SessionProbe_TreatsUsernameQueryFailureAsProbeFailure()
    {
        var probe = Read("src/UpdateAgent.Core/Sessions/UserSessionProbe.cs");

        Assert.Contains("private static string? QueryString", probe);
        Assert.Contains("WTS 세션 {info.SessionID}의 사용자 이름을 확인할 수 없습니다.", probe);
    }

    [Fact]
    public void LabManager_GenericCommandsAndPolicyGuardsPresent()
    {
        var program = Read("src/UpdateAgent.LabManager/Program.cs");

        Assert.Contains("작업 시작/에이전트 업데이트/설치 제거는 전용 API를 사용하세요.", program);
        Assert.Contains("아직 시작되지 않은 예약 작업입니다. 취소로 중단하세요.", program);
        Assert.Equal(2, CountOccurrences(program, "업데이트 범위를 하나 이상 선택하세요."));

        var store = Read("src/UpdateAgent.LabManager/Storage/LabStore.cs");
        Assert.Contains("선택~거부 확정~비밀 폐기를 하나의 쓰기 트랜잭션으로 묶는다.", store);
        Assert.Contains("\"agent-integrity:\" + canonicalId", store);
    }

    [Fact]
    public void Dashboard_GuardsPresent()
    {
        var appJs = Read("src/UpdateAgent.LabManager/wwwroot/app.js");

        Assert.Contains("function clampMaxReboots(value)", appJs);
        Assert.Contains("policy.getLatestUpdatesImmediately !== undefined", appJs);
        Assert.Contains("let bulkBusy = false;", appJs);
        Assert.Contains("button.disabled = bulkBusy || !hasTargets;", appJs);
        Assert.Contains("...(body.errors || [])", appJs);

        var monitorJs = Read("src/UpdateAgent.LabManager/wwwroot/monitor.js");
        Assert.Contains("...(body.errors || [])", monitorJs);
    }

    [Fact]
    public void Scripts_ReEnableCheckInWhenSettingUrl()
    {
        Assert.Contains("\"CheckInEnabled\" $true", Read("scripts/configure-agent.ps1"));
        Assert.Contains("\"CheckInEnabled\" $false", Read("scripts/configure-agent.ps1"));
        Assert.Contains("\"CheckInEnabled\" $true", Read("scripts/install-agent-msi.ps1"));
        Assert.Contains("\"CheckInEnabled\" $true", Read("scripts/install-service.ps1"));
        Assert.Contains("Get-PublishedThreePartVersion", Read("scripts/build-inno.ps1"));
    }

    [Fact]
    public void DesktopAndInstallerAuditGuardsPresent()
    {
        var agentIss = Read("installer/InnoSetup/UpdateAgent.Agent.iss");
        Assert.Contains(
            "WizardSilent and (not CmdParamExists('/LabManagerUrl=')) and FileHasUtf8Bom(IniPath)",
            agentIss);
        Assert.Contains("Trim(Copy(Obj, 2, I - 2)) = ''", agentIss);
        Assert.Contains("Trim(Copy(Obj, 2, I - 2)) = ''",
            Read("installer/InnoSetup/UpdateAgent.LabManager.iss"));

        var reader = Read("src/UpdateAgent.Agent.Desktop/Services/LocalPolicyReader.cs");
        Assert.DoesNotContain("catch", reader);

        var tray = Read("src/UpdateAgent.Tray/TrayApplication.cs");
        Assert.Contains("_serverUrlKnown", tray);
        Assert.Contains("서버 주소를 아직 확인하지 못했습니다.", tray);

        var settingsWindow = Read("src/UpdateAgent.Agent.Desktop/ManualUpdateOptionsWindow.xaml.cs");
        Assert.Contains("SecurityCheck.IsChecked = _teacherPolicy.IncludeSecurity", settingsWindow);
        Assert.DoesNotContain("var effective = BuildSelection().LimitTo", settingsWindow);
    }

    private sealed class FixedMonitor(AgentOptions value) : IOptionsMonitor<AgentOptions>
    {
        public AgentOptions CurrentValue => value;

        public AgentOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<AgentOptions, string?> listener) => null;
    }

    private static int CountOccurrences(string text, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }

    private static string TempConfigPath()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ua-agent-{Guid.NewGuid():N}", "agent.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    private static void DeleteTemp(string path)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
            // 테스트 정리 실패는 결과를 가리지 않는다.
        }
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
