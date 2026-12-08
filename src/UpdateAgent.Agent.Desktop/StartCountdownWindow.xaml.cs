using System.Windows;
using System.Windows.Threading;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Agent.Desktop;

/// <summary>
/// 수동 업데이트를 실제로 시작하기 전에 30초 안내를 보여주는 창.
/// 사용자는 "지금 시작"으로 기다리지 않고 바로 시작하거나 "취소"로 되돌릴 수 있다.
/// </summary>
public partial class StartCountdownWindow : Window
{
    private readonly StartCountdown _countdown;
    private readonly DispatcherTimer _timer;
    private bool _finished;

    public StartCountdownWindow(ManualUpdateOptions options, int seconds = StartCountdown.DefaultSeconds)
    {
        InitializeComponent();
        _countdown = new StartCountdown(seconds);

        ModeText.Text = DescribeMode(options);
        WarningText.Text = options.PreventAutomaticReboot
            ? "저장하지 않은 작업을 지금 저장하세요. 자동 재부팅은 꺼져 있지만 업데이트 중 PC를 끄면 작업이 중단될 수 있습니다."
            : "저장하지 않은 작업을 지금 저장하세요. 업데이트 중 PC가 자동으로 재부팅될 수 있습니다.";
        UpdateCount();

        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, OnTick, Dispatcher);
        Loaded += (_, _) => _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    private static string DescribeMode(ManualUpdateOptions options)
    {
        if (!options.OverlayEnabled)
        {
            return "이번 작업은 업데이트 중 화면을 잠그지 않습니다.";
        }

        return options.OverlayMode == OverlayMode.NotificationPanel
            ? "시작 후 오른쪽 위에 큰 진행 알림판이 표시됩니다. 화면은 잠기지 않아 계속 사용할 수 있습니다."
            : "시작 후 화면 전체가 잠기고 마우스·키보드가 차단됩니다. 긴급 중단은 Ctrl+Shift+U를 두 번 눌러 요청할 수 있습니다.";
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_countdown.Tick())
        {
            Finish(started: true);
            return;
        }

        UpdateCount();
    }

    private void UpdateCount() => CountText.Text = _countdown.RemainingSeconds.ToString();

    private void StartNowButton_Click(object sender, RoutedEventArgs e) => Finish(started: true);

    private void CancelButton_Click(object sender, RoutedEventArgs e) => Finish(started: false);

    private void Finish(bool started)
    {
        // IsCancel 기본 동작과 Click 핸들러가 겹쳐도 한 번만 닫는다.
        if (_finished) return;
        _finished = true;
        _timer.Stop();
        DialogResult = started;
    }
}
