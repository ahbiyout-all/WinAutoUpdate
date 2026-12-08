using UpdateAgent.Shared.Models;

namespace UpdateAgent.Tests;

/// <summary>
/// 업데이트 중 화면 표시 방식(전체 화면 잠금 / 오른쪽 위 알림판)과
/// 시작 전 안내 카운트다운, 전체화면 입력 차단 동작을 고정한다.
/// </summary>
public sealed class OverlayModeAndCountdownTests
{
    [Fact]
    public void ManualUpdateOptions_DefaultsToFullOverlay()
    {
        var options = new ManualUpdateOptions();

        Assert.True(options.OverlayEnabled);
        Assert.Equal(OverlayMode.FullOverlay, options.OverlayMode);
    }

    [Fact]
    public void LimitTo_KeepsNotificationPanelWhenTeacherAllowsOverlay()
    {
        var policy = new UpdatePolicy { OverlayEnabled = true, OverlayMode = OverlayMode.FullOverlay };
        var options = new ManualUpdateOptions
        {
            OverlayEnabled = true,
            OverlayMode = OverlayMode.NotificationPanel,
        };

        var limited = options.LimitTo(policy);

        Assert.True(limited.OverlayEnabled);
        Assert.Equal(OverlayMode.NotificationPanel, limited.OverlayMode);
    }

    [Fact]
    public void LimitTo_ForcesHiddenWhenTeacherDisablesOverlay()
    {
        var policy = new UpdatePolicy { OverlayEnabled = false };
        var options = new ManualUpdateOptions
        {
            OverlayEnabled = true,
            OverlayMode = OverlayMode.NotificationPanel,
        };

        var limited = options.LimitTo(policy);

        Assert.False(limited.OverlayEnabled);
        Assert.Equal(OverlayMode.Hidden, limited.OverlayMode);
    }

    [Fact]
    public void ApplyTo_CarriesNotificationPanelIntoJobPolicy()
    {
        var basePolicy = new UpdatePolicy { OverlayEnabled = true, OverlayMode = OverlayMode.FullOverlay };
        var options = new ManualUpdateOptions
        {
            OverlayEnabled = true,
            OverlayMode = OverlayMode.NotificationPanel,
        };

        var policy = options.ApplyTo(basePolicy);

        Assert.True(policy.OverlayEnabled);
        Assert.Equal(OverlayMode.NotificationPanel, policy.OverlayMode);
    }

    [Fact]
    public void FromPolicy_MapsOverlayMode()
    {
        var panel = ManualUpdateOptions.FromPolicy(
            new UpdatePolicy { OverlayEnabled = true, OverlayMode = OverlayMode.NotificationPanel });
        Assert.Equal(OverlayMode.NotificationPanel, panel.OverlayMode);

        var hidden = ManualUpdateOptions.FromPolicy(new UpdatePolicy { OverlayEnabled = false });
        Assert.False(hidden.OverlayEnabled);
        Assert.Equal(OverlayMode.Hidden, hidden.OverlayMode);
    }

    [Fact]
    public void OverlayMessage_CarriesMode()
    {
        var summary = new JobSummary { JobId = "job-1" };

        Assert.Equal(OverlayMode.NotificationPanel,
            OverlayMessage.Update(summary, OverlayMode.NotificationPanel).Mode);
        Assert.Equal(OverlayMode.NotificationPanel,
            OverlayMessage.Show(summary, OverlayMode.NotificationPanel).Mode);
        // 기본값은 이전 서비스와의 호환을 위해 전체화면이다.
        Assert.Equal(OverlayMode.FullOverlay, OverlayMessage.Update(summary).Mode);
    }

    [Fact]
    public void StartCountdown_TicksDownAndFinishesOnZero()
    {
        var countdown = new StartCountdown(3);

        Assert.Equal(3, countdown.RemainingSeconds);
        Assert.False(countdown.Tick());
        Assert.False(countdown.Tick());
        Assert.True(countdown.Tick());
        Assert.True(countdown.IsFinished);
        // 끝난 뒤에도 다시 끝난 상태를 유지한다.
        Assert.True(countdown.Tick());
    }

    [Fact]
    public void StartCountdown_StartNowFinishesImmediately()
    {
        var countdown = new StartCountdown(30);

        countdown.StartNow();

        Assert.True(countdown.IsFinished);
        Assert.Equal(0, countdown.RemainingSeconds);
        Assert.Equal(countdown.TotalSeconds, countdown.ElapsedSeconds);
    }

    [Fact]
    public void StartCountdown_ClampsToAtLeastOneSecond()
    {
        var countdown = new StartCountdown(0);

        Assert.Equal(1, countdown.TotalSeconds);
        Assert.False(countdown.IsFinished);
        Assert.True(countdown.Tick());
    }

    [Fact]
    public void OverlayEnum_HasNotificationPanelValue()
    {
        Assert.Equal(2, (int)OverlayMode.NotificationPanel);
        Assert.Equal(0, (int)OverlayMode.FullOverlay);
        Assert.Equal(1, (int)OverlayMode.Hidden);
    }

    [Fact]
    public void SessionHelper_BlocksMouseAndKeyboardInFullScreen()
    {
        var source = ReadSource("src", "UpdateAgent.SessionHelper", "MainWindow.xaml.cs");

        // 전체화면 잠금은 키보드·마우스 훅을 모두 설치한다.
        Assert.Contains("new KeyboardBlocker()", source);
        Assert.Contains("new MouseBlocker()", source);
        // 두 훅 모두 모든 입력을 삼킨다(BlockInput 미사용).
        Assert.Contains("return new IntPtr(1);", source);
        Assert.Contains("nCode >= 0 ? new IntPtr(1)", source);
        // 잠금 해제 시 마우스 훅도 반드시 정리한다.
        Assert.Contains("_mouseBlocker.Dispose();", source);
        // 알림판 모드는 화면을 잠그지 않으므로 훅을 해제한다.
        Assert.Contains("StopFullScreenGuards();", source);
        Assert.Contains("OverlayMode.NotificationPanel", source);
    }

    [Fact]
    public void OverlaySink_PassesSelectedModeToHelper()
    {
        var source = ReadSource("src", "UpdateAgent.Service", "Overlay", "OverlayJobProgressSink.cs");

        Assert.Contains("OverlayMessage.Update(summary, mode)", source);
        Assert.Contains("OverlayMessage.Show(summary, policy.OverlayMode)", source);
    }

    [Fact]
    public void StartFlow_ShowsCountdownBeforeStartingJob()
    {
        var source = ReadSource("src", "UpdateAgent.Agent.Desktop", "MainWindow.xaml.cs");

        var countdownIndex = source.IndexOf("new StartCountdownWindow(options)", StringComparison.Ordinal);
        var startIndex = source.IndexOf(".StartAsync(maestroConfirmed, options", StringComparison.Ordinal);

        Assert.True(countdownIndex >= 0, "시작 전 카운트다운 창 호출이 있어야 합니다.");
        Assert.True(startIndex >= 0, "업데이트 시작 호출이 있어야 합니다.");
        Assert.True(countdownIndex < startIndex,
            "카운트다운은 실제 시작 요청보다 먼저 표시되어야 합니다.");
    }

    [Fact]
    public void OptionsWindow_OffersBothDisplayModes()
    {
        var window = ReadSource("src", "UpdateAgent.Agent.Desktop", "ManualUpdateOptionsWindow.xaml.cs");

        Assert.Contains("OverlayModeCombo", window);
        Assert.Contains("OverlayMode.FullOverlay", window);
        Assert.Contains("OverlayMode.NotificationPanel", window);
    }

    private static string ReadSource(params string[] parts)
    {
        var root = FindRepositoryRoot();
        var path = Path.Combine(new[] { root }.Concat(parts).ToArray());
        return File.ReadAllText(path);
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
