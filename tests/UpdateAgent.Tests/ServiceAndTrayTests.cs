using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using UpdateAgent.LabManager.Configuration;
using UpdateAgent.Shared;
using UpdateAgent.Tray;

namespace UpdateAgent.Tests;

/// <summary>
/// v0.1.49 regressions: both roles are Windows services and tray icons run in user sessions.
/// </summary>
public sealed class ServiceAndTrayTests
{
    [Fact]
    public void SharedNames_DefineBothWindowsServices()
    {
        Assert.Equal("UpdateAgentService", UpdateAgentConstants.ServiceName);
        Assert.Equal("UpdateAgent Service", UpdateAgentConstants.ServiceDisplayName);
        Assert.Equal("UpdateAgentLabManager", UpdateAgentConstants.LabManagerServiceName);
        Assert.Equal("UpdateAgent LabManager Service", UpdateAgentConstants.LabManagerServiceDisplayName);
    }

    [Fact]
    public async Task MonitorLaunchPipe_RespondsOkToOpenCommandAndFailToOthers()
    {
        var pipeName = "UpdateAgent.Test.Monitor." + Guid.NewGuid().ToString("N");
        var calls = 0;
        await using var server = new MonitorLaunchPipeServer(pipeName);
        server.OpenMonitorRequested += () =>
        {
            Interlocked.Increment(ref calls);
            return true;
        };
        server.Start();

        Assert.Equal("ok", await SendMonitorCommandAsync(pipeName, UpdateAgentConstants.MonitorOpenCommand));
        Assert.Equal(1, calls);
        Assert.Equal("fail", await SendMonitorCommandAsync(pipeName, "something-else"));
        Assert.Equal(1, calls);
    }

    private static async Task<string> SendMonitorCommandAsync(string pipeName, string command)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(1000);
                await pipe.WriteAsync(Encoding.UTF8.GetBytes(command + "\n"));
                pipe.WaitForPipeDrain();

                var bytes = new List<byte>();
                var buffer = new byte[1];
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while (bytes.Count < 64)
                {
                    var read = await pipe.ReadAsync(buffer.AsMemory(), timeout.Token);
                    if (read == 0 || buffer[0] == (byte)'\n') break;
                    bytes.Add(buffer[0]);
                }
                return Encoding.UTF8.GetString(bytes.ToArray());
            }
            catch (TimeoutException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(100);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(100);
            }
        }
    }

    [Theory]
    [InlineData("--mode=agent", "Agent")]
    [InlineData("--mode=LABMANAGER", "LabManager")]
    [InlineData("--mode agent", "Agent")]
    public void TrayArguments_AcceptsWhitelistedModes(string argument, string expected)
    {
        var args = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        Assert.True(TrayArguments.TryParse(args, out var mode, out var error));
        Assert.Equal(expected, mode.ToString());
        Assert.Equal(string.Empty, error);
    }

    [Theory]
    [InlineData("--mode=")]
    [InlineData("--mode=unknown")]
    [InlineData("--mode")]
    [InlineData("--mode=agent --mode=labmanager")]
    [InlineData("--debug")]
    [InlineData("")]
    public void TrayArguments_RejectsMissingOrUnknownModes(string argument)
    {
        var args = argument.Length == 0
            ? Array.Empty<string>()
            : argument.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        Assert.False(TrayArguments.TryParse(args, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void TrayMutex_IsPerSession()
    {
        var sessionId = Process.GetCurrentProcess().SessionId;

        Assert.Equal(
            $@"Local\UpdateAgent.Tray.Agent.{sessionId}",
            TrayEnvironment.MutexName(TrayMode.Agent));
        Assert.Equal(
            $@"Local\UpdateAgent.Tray.LabManager.{sessionId}",
            TrayEnvironment.MutexName(TrayMode.LabManager));
    }

    [Fact]
    public void LabManager_UsesWindowsServiceHostOnlyUnderScm()
    {
        var program = Read("src/UpdateAgent.LabManager/Program.cs");

        Assert.Contains("using Microsoft.Extensions.Hosting.WindowsServices;", program);
        Assert.Contains("if (WindowsServiceHelpers.IsWindowsService())", program);
        Assert.Contains("builder.Host.UseWindowsService();", program);
        Assert.Contains("!argument.StartsWith(\"--headless\"", program);
    }

    [Fact]
    public void AgentInstaller_RegistersTrayForAllUsers()
    {
        var installer = Read("installer/InnoSetup/UpdateAgent.Agent.iss");

        Assert.Contains("Source: \"{#StageRoot}\\Tray\\*\"; DestDir: \"{app}\\Tray\"", installer);
        Assert.Contains("Name: \"{commonstartup}\\UpdateAgent 상태\"", installer);
        Assert.Contains("Parameters: \"--mode=agent\"", installer);
        Assert.Contains("Filename: \"{app}\\Tray\\UpdateAgent.Tray.exe\"; Parameters: \"--mode=agent\"; WorkingDir: \"{app}\\Tray\"; Description: \"UpdateAgent 트레이 아이콘\"", installer);
        Assert.Contains("KillAndWait('UpdateAgent.Tray.exe', True)", installer);
        Assert.Contains("ServiceName = 'UpdateAgentService'", installer);
        Assert.Contains("EnsureService", installer);
    }

    [Fact]
    public void AgentTray_CanSetServerUrlLater()
    {
        var tray = Read("src/UpdateAgent.Tray/TrayApplication.cs");
        var form = Read("src/UpdateAgent.Tray/ServerUrlSettingForm.cs");

        Assert.Contains("\"서버 주소 설정...\"", tray);
        Assert.Contains("LocalControlActions.SetLabManagerUrl", tray);
        Assert.Contains("new ServerUrlSettingForm(_configuredServerUrl)", tray);
        Assert.Contains("주소를 비우면 서버 연결을 해제하고 로컬 전용으로 동작합니다.", form);
        Assert.Contains("같은 교실 서버 자동 찾기", form);
        Assert.Contains("LabManagerDiscovery.DiscoverAsync(", form);
        Assert.Contains("Shown += async", form);
        // 가상 어댑터 검색은 옵션이며 기본값은 꺼짐이어야 한다(스캔 범위를 실제 서브넷으로 유지).
        Assert.Contains("includeVirtualAdapters: _includeVirtualCheck.Checked", form);
        Assert.Contains("Checked = false", form);
    }

    [Fact]
    public void LabManagerInstaller_RegistersServiceAndTray()
    {
        var installer = Read("installer/InnoSetup/UpdateAgent.LabManager.iss");

        Assert.Contains("LabManagerServiceName = 'UpdateAgentLabManager'", installer);
        Assert.Contains("function EnsureLabManagerService", installer);
        Assert.Contains("' --headless\" start= auto DisplayName= \"' + LabManagerServiceDisplayName", installer);
        Assert.Contains("'failure ' + LabManagerServiceName", installer);
        Assert.Contains("'failureflag ' + LabManagerServiceName", installer);
        Assert.Contains("function WaitForLabManagerServiceRunning", installer);
        Assert.Contains("'start ' + LabManagerServiceName", installer);
        Assert.Contains("'delete ' + LabManagerServiceName", installer);
        Assert.Contains("Name: \"{commonstartup}\\UpdateAgent LabManager\"", installer);
        Assert.Contains("Parameters: \"--mode=labmanager\"", installer);
        Assert.Contains("KillAndWait('UpdateAgent.Tray.exe', True)", installer);
        Assert.Contains("RemoveLegacyLabManagerScheduledTask", installer);
        Assert.Contains("'UpdateAgent LabManager (headless)'", installer);
        Assert.DoesNotContain("Register-ScheduledTask", installer);
    }

    [Fact]
    public void Msi_PackagesTrayAndAllUsersAutostart()
    {
        var package = Read("installer/UpdateAgent.Agent.Installer/Package.wxs");

        Assert.Contains("<Directory Id=\"TrayDir\" Name=\"Tray\" />", package);
        Assert.Contains("<ComponentGroupRef Id=\"TrayFiles\" />", package);
        Assert.Contains("$(var.PublishRoot)\\agent\\tray\\**", package);
        Assert.Contains("SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Run", package);
        Assert.Contains("&quot;[TrayDir]UpdateAgent.Tray.exe&quot; --mode=agent", package);
    }

    [Fact]
    public void BuildScripts_StageRoleSpecificTrayIcons()
    {
        var publish = Read("scripts/publish.ps1");
        Assert.Contains("src\\UpdateAgent.Tray\\UpdateAgent.Tray.csproj", publish);
        Assert.Contains("agent\\tray\\UpdateAgent.Agent.ico", publish);
        Assert.Contains("labmanager\\tray\\UpdateAgent.LabManager.ico", publish);
        Assert.Contains("AgentTray", publish);
        Assert.Contains("LabManagerTray", publish);

        var build = Read("scripts/build-inno.ps1");
        Assert.Contains("agentTraySource", build);
        Assert.Contains("labManagerTraySource", build);
        Assert.Contains("Tray\\UpdateAgent.Tray.exe", build);
        Assert.Contains("Tray\\UpdateAgent.Agent.ico", build);
        Assert.Contains("Tray\\UpdateAgent.LabManager.ico", build);

        var msiBuild = Read("scripts/build-msi.ps1");
        Assert.Contains("$agentTraySource     = Join-Path $PublishRoot \"agent\\tray\"", msiBuild);
        Assert.Contains("agent\\tray\") }", msiBuild);
    }

    [Fact]
    public void TeacherSetup_ServiceReplacesScheduledTask()
    {
        var setup = Read("scripts/setup-labmanager-lab.ps1");

        Assert.Contains("[string]$ServiceName = 'UpdateAgentLabManager'", setup);
        Assert.Contains("New-Service -Name $ServiceName", setup);
        Assert.Contains("sc.exe config $ServiceName", setup);
        Assert.Contains("Unregister-ScheduledTask -TaskName $TaskName", setup);
        Assert.DoesNotContain("Register-ScheduledTask", setup);
        Assert.Contains("Start-Service -Name $ServiceName", setup);
    }

    [Fact]
    public void LabManager_ServiceUsesSharedProgramDataDirectory()
    {
        var options = new LabManagerOptions
        {
            DataDirectory = Path.Combine(Path.GetTempPath(), "UpdateAgent.SharedData")
        };

        Assert.Equal(options.DataDirectory, options.ResolveDataDirectory());
        Assert.Equal(Path.Combine(options.DataDirectory, "labmanager.db"), options.ResolveDatabasePath());

        var appSettings = Read("src/UpdateAgent.LabManager/appsettings.json");
        Assert.Contains("C:\\\\ProgramData\\\\UpdateAgent\\\\LabManager", appSettings);

        var program = Read("src/UpdateAgent.LabManager/Program.cs");
        Assert.Contains("var logDirectory = Path.Combine(dataDirectory, \"logs\");", program);

        Assert.False(File.Exists(Path.Combine(
            FindRepoRoot(), "src", "UpdateAgent.LabManager", "Auth", "AdminTokenStore.cs")));

        var installer = Read("installer/InnoSetup/UpdateAgent.LabManager.iss");
        Assert.Contains("function EnsureLabManagerDataDirectoryConfig", installer);
        Assert.Contains("procedure FindLabManagerObject", installer);
        Assert.Contains(
            "Obj := Copy(Obj, 1, I - 1) + ',' + KeyPattern + ':' + NewValue +",
            installer);
        Assert.Contains("function MigrateLabManagerDataDirectory", installer);
        Assert.DoesNotContain(
            "RuntimeTokenPath := ExpandConstant('{localappdata}\\UpdateAgent\\LabManager\\runtime-admin-token.json');",
            installer);

        var setup = Read("scripts/setup-labmanager-lab.ps1");
        Assert.Contains("function Set-LabManagerSharedDataDirectory", setup);
        Assert.Contains("Join-Path $env:ProgramData 'UpdateAgent\\LabManager'", setup);
    }

    [Fact]
    public void Docs_DescribeServicesAndTrayAutostart()
    {
        var readme = Read("README.md");
        Assert.Contains("UpdateAgentLabManager", readme);
        Assert.Contains("시스템 트레이 아이콘", readme);

        var installer = Read("docs/INSTALLER.md");
        Assert.Contains("UpdateAgentLabManager", installer);
        Assert.Contains("{commonstartup}", installer);
        Assert.Contains("--mode=labmanager", installer);

        var msi = Read("docs/MSI.md");
        Assert.Contains("UpdateAgentLabManager", msi);
        Assert.DoesNotContain("| LabManager는 Windows 서비스가 아님 |", msi);

        var worklog = Read("docs/WORKLOG.md");
        Assert.Contains("v0.1.49 — 에이전트/서버 서비스 등록과 트레이 아이콘", worklog);
        Assert.Contains("v0.1.50 — 대화형 설치의 LabManager 서버 주소 확인/수정", worklog);
        Assert.Contains("v0.1.51 — 구버전 설정 업그레이드의 DataDirectory 누락 수정", worklog);
        Assert.Contains("v0.1.52 — IP 기반 UpdateAgent↔LabManager 연결성 강화", worklog);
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
