using UpdateAgent.Core.Windows;
using UpdateAgent.Core.Windows.Update;
using UpdateAgent.LabManager.Services;
using UpdateAgent.Shared.Compatibility;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Tests;

/// <summary>Windows 자체 업데이트 일시중지 명령·숨은 최대 일수·서버/에이전트 UI 연결을 고정한다.</summary>
public sealed class WindowsUpdatePauseTests
{
    private static readonly DateTimeOffset T1 = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void NewCommands_AreAppendedAndCapabilityGated()
    {
        Assert.Equal(17, (int)CommandType.PauseWindowsUpdate);
        Assert.Equal(18, (int)CommandType.ResumeWindowsUpdate);
        Assert.Contains(CommandType.PauseWindowsUpdate, CommandCapabilities.Gated);
        Assert.Contains(CommandType.ResumeWindowsUpdate, CommandCapabilities.Gated);

        var legacy = new AgentInfo { AgentId = "pc-1" };
        Assert.False(CommandCapabilities.Supports(legacy, CommandType.PauseWindowsUpdate));
        Assert.False(CommandCapabilities.Supports(legacy, CommandType.ResumeWindowsUpdate));

        var current = new AgentInfo
        {
            AgentId = "pc-1",
            SupportedCommandTypes = [CommandType.PauseWindowsUpdate, CommandType.ResumeWindowsUpdate],
        };
        Assert.True(CommandCapabilities.Supports(current, CommandType.PauseWindowsUpdate));
        Assert.True(CommandCapabilities.Supports(current, CommandType.ResumeWindowsUpdate));
    }

    [Fact]
    public void CommandPolicy_WindowsPauseHasShortTtl()
    {
        Assert.Equal(T1.AddMinutes(30), CommandPolicy.ExpiresAt(CommandType.PauseWindowsUpdate, T1));
        Assert.Equal(T1.AddMinutes(30), CommandPolicy.ExpiresAt(CommandType.ResumeWindowsUpdate, T1));
    }

    [Fact]
    public void ResolveMaxPauseDays_UsesHiddenValueOverOsDefault()
    {
        var windows11 = WindowsOsInfoProvider.Create("Windows 11 Pro", "Professional", "25H2", 26200);
        var ltsc = WindowsOsInfoProvider.Create("Windows 11 Enterprise LTSC", "EnterpriseS", "24H2", 26100);

        // 이 PC처럼 숨은 상한이 365일로 설정된 경우 그 값을 그대로 쓴다.
        Assert.Equal(365, WindowsUpdatePause.ResolveMaxPauseDays(windows11, 365));
        // 숨은 값이 없으면 OS 버전별 기본 상한(클라이언트 35일, LTSC/Server 30일)을 쓴다.
        Assert.Equal(35, WindowsUpdatePause.ResolveMaxPauseDays(windows11, null));
        Assert.Equal(30, WindowsUpdatePause.ResolveMaxPauseDays(ltsc, null));
        // 0/음수는 없는 값으로 보고, 과도한 값은 절대 상한으로 자른다.
        Assert.Equal(35, WindowsUpdatePause.ResolveMaxPauseDays(windows11, 0));
        Assert.Equal(3650, WindowsUpdatePause.ResolveMaxPauseDays(windows11, 5000));
    }

    [Fact]
    public void ComputeWindowAndTimestamp_RoundTripAsUtc()
    {
        var (start, end) = WindowsUpdatePause.ComputeWindow(T1, TimeSpan.FromDays(365));
        Assert.Equal(T1, start);
        Assert.Equal(T1.AddDays(365), end);

        var text = WindowsUpdatePause.FormatTimestamp(end);
        Assert.Equal("2027-12-01T00:00:00Z", text);
        Assert.Equal(end, WindowsUpdatePause.ParseTimestamp(text));
    }

    [Fact]
    public void LocalControlActions_IncludeWindowsPauseAndAreNotReadOnly()
    {
        Assert.Equal("pause-windows-update", LocalControlActions.PauseWindowsUpdate);
        Assert.Equal("resume-windows-update", LocalControlActions.ResumeWindowsUpdate);
        Assert.False(LocalControlActions.IsReadOnly(LocalControlActions.PauseWindowsUpdate));
        Assert.False(LocalControlActions.IsReadOnly(LocalControlActions.ResumeWindowsUpdate));
    }

    [Fact]
    public void ServerAndAgentUi_ExposeWindowsUpdatePauseButtons()
    {
        var root = FindRepositoryRoot();
        var html = File.ReadAllText(Path.Combine(
            root, "src", "UpdateAgent.LabManager", "wwwroot", "index.html"));
        var app = File.ReadAllText(Path.Combine(
            root, "src", "UpdateAgent.LabManager", "wwwroot", "app.js"));
        var tray = File.ReadAllText(Path.Combine(
            root, "src", "UpdateAgent.Tray", "TrayApplication.cs"));
        var desktopXaml = File.ReadAllText(Path.Combine(
            root, "src", "UpdateAgent.Agent.Desktop", "MainWindow.xaml"));
        var desktop = File.ReadAllText(Path.Combine(
            root, "src", "UpdateAgent.Agent.Desktop", "MainWindow.xaml.cs"));

        Assert.Contains("bulk-windows-pause", html);
        Assert.Contains("bulk-windows-resume", html);
        Assert.Contains("windows-update/pause", app);
        Assert.Contains("windows-update/resume", app);
        Assert.Contains("windowsUpdatePausedUntil", app);

        Assert.Contains("Windows 업데이트 일시중지", tray);
        Assert.Contains("PauseWindowsUpdate", tray);

        Assert.Contains("WindowsPauseButton", desktopXaml);
        Assert.Contains("WindowsResumeButton", desktopXaml);
        Assert.Contains("PauseWindowsUpdateAsync", desktop);
        Assert.Contains("WindowsUpdateMaxPauseDays", desktop);
    }

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Directory.Build.props")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("저장소 루트를 찾지 못했습니다.");
    }
}
