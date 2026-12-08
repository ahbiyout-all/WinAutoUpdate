using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using UpdateAgent.Core.Comms;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.SessionHelper;

/// <summary>
/// 업데이트 진행 오버레이. 전체화면 모드에서는 마우스/키보드를 차단하고
/// 긴급 중단(Ctrl+Shift+U 두 번)만 통과시킨다. 알림판 모드에서는 화면을 잠그지 않고
/// 오른쪽 위에 큰 진행판만 표시한다. Ctrl+Alt+Del은 소프트 오버레이로 차단할 수 없다.
/// </summary>
public partial class MainWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private static readonly IntPtr HwndTopmost = new(-1);
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;

    // 알림판 모드 크기/여백(장치 독립 단위). 화면을 잠그지 않을 만큼만 차지한다.
    private const double PanelWidth = 480;
    private const double PanelHeight = 400;
    private const double PanelMargin = 24;

    private readonly OverlayViewModel _viewModel = new();
    private readonly LocalControlPipeClient _localControl = new();
    private readonly int _sessionId;
    private readonly DispatcherTimer _topmostTimer;
    private readonly DispatcherTimer _cursorTimer;
    private DispatcherTimer? _noticeTimer;
    private DispatcherTimer? _stopArmTimer;
    private KeyboardBlocker? _keyboardBlocker;
    private MouseBlocker? _mouseBlocker;
    private bool _allowClose;
    private bool _emergencyNoticeActive;
    private bool _stopNoticeActive;
    private bool _stopArmed;
    private bool _stopInFlight;
    private bool _isPanelMode;

    public MainWindow(int sessionId)
    {
        InitializeComponent();
        _sessionId = sessionId;
        DataContext = _viewModel;
        SessionText.Text = sessionId > 0 ? $"session {sessionId}" : "";

        _topmostTimer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background,
            (_, _) => ReassertTopmost(), Dispatcher);
        _cursorTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background,
            (_, _) => RefreshCursor(), Dispatcher);

        Closing += OnClosing;
        Deactivated += (_, _) => ReassertTopmost();
        MouseMove += (_, _) => RefreshCursor();
    }

    public void ApplyMessage(OverlayMessage message)
    {
        switch (message.Kind)
        {
            case OverlayMessageKind.Show:
            case OverlayMessageKind.Update:
                if (message.Mode == OverlayMode.Hidden)
                {
                    HideOverlay();
                    return;
                }

                if (message.Summary is { } summary)
                {
                    _viewModel.Apply(summary);
                }

                // 새 작업 표시에서는 이전 중지 확인 상태를 초기화한다.
                if (message.Kind == OverlayMessageKind.Show)
                {
                    ResetStopUi();
                }

                ShowOverlay(message.Mode);
                break;

            case OverlayMessageKind.Hide:
                HideOverlay(message.Notice);
                break;
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        // 작업 표시줄/Alt+Tab 목록에 나타나지 않게 한다.
        ApplyWindowMode(panelMode: false);
    }

    private void ShowOverlay(OverlayMode mode)
    {
        var panelMode = mode == OverlayMode.NotificationPanel;
        ApplyWindowMode(panelMode);

        // 긴급/중지 확인 안내는 진행률 갱신으로 지우지 않는다. 일반 숨김 안내는 새 표시 때 정리한다.
        if (!_emergencyNoticeActive && !_stopNoticeActive)
        {
            _noticeTimer?.Stop();
            _viewModel.ClearNotice();
        }

        if (!IsVisible)
        {
            Show();
        }

        Topmost = true;
        ReassertTopmost();

        if (panelMode)
        {
            // 알림판 모드는 화면을 잠그지 않는다. 훅을 확실히 해제하고 커서를 복원한다.
            StopFullScreenGuards();
            Mouse.OverrideCursor = null;
            return;
        }

        RefreshCursor();
        if (!StartFullScreenGuards())
        {
            HideOverlay("입력 잠금을 시작하지 못했습니다. 서비스 로그를 확인하세요.");
            return;
        }
    }

    private void ApplyWindowMode(bool panelMode)
    {
        _isPanelMode = panelMode;
        FullRoot.Visibility = panelMode ? Visibility.Collapsed : Visibility.Visible;
        PanelRoot.Visibility = panelMode ? Visibility.Visible : Visibility.Collapsed;
        ApplyWindowModeStyles(panelMode);

        if (panelMode)
        {
            PositionPanel();
        }
        else
        {
            PositionFullScreen();
        }
    }

    private void ApplyWindowModeStyles(bool panelMode)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;

        var style = NativeMethods.GetWindowLongPtr(handle, GwlExStyle).ToInt64();
        style |= WsExToolWindow | WsExNoActivate;
        // 알림판에도 '업데이트 중지' 버튼이 있으므로 창 전체를 클릭 통과시키지 않는다.
        // 대신 알림판이 차지하는 오른쪽 위 영역만 입력을 받고 나머지 데스크톱은 그대로 쓸 수 있다.
        style &= ~WsExTransparent;
        NativeMethods.SetWindowLongPtr(handle, GwlExStyle, new IntPtr(style));
    }

    private bool StartFullScreenGuards()
    {
        if (_keyboardBlocker is null)
        {
            try
            {
                _keyboardBlocker = new KeyboardBlocker();
                _keyboardBlocker.EmergencyArmed += OnEmergencyArmed;
                _keyboardBlocker.EmergencyStopTriggered += OnEmergencyStopTriggered;
            }
            catch (Exception ex)
            {
                // 훅 설치 실패는 소프트 입력 잠금이 없다는 뜻이다. 잠긴 척하지 않는다.
                System.Diagnostics.Debug.WriteLine(
                    $"[UpdateAgent.SessionHelper] 키보드 훅 설치 실패: {ex.GetType().Name}");
                return false;
            }
        }

        if (_mouseBlocker is null)
        {
            try
            {
                // 전체 화면 잠금에서도 '업데이트 중지' 버튼 위의 마우스 입력만 통과시킨다.
                _mouseBlocker = new MouseBlocker(IsScreenPointOverStopButton);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[UpdateAgent.SessionHelper] 마우스 훅 설치 실패: {ex.GetType().Name}");
                return false;
            }
        }

        _topmostTimer.Start();
        _cursorTimer.Start();
        return true;
    }

    private void StopFullScreenGuards()
    {
        _topmostTimer.Stop();
        _cursorTimer.Stop();
        if (_keyboardBlocker is not null)
        {
            _keyboardBlocker.EmergencyArmed -= OnEmergencyArmed;
            _keyboardBlocker.EmergencyStopTriggered -= OnEmergencyStopTriggered;
            _keyboardBlocker.Dispose();
            _keyboardBlocker = null;
        }

        if (_mouseBlocker is not null)
        {
            _mouseBlocker.Dispose();
            _mouseBlocker = null;
        }
    }

    internal void HideOverlay(string? notice = null)
    {
        // 입력 잠금은 즉시 해제한다.
        StopFullScreenGuards();
        Mouse.OverrideCursor = null;
        _stopNoticeActive = false;
        ResetStopUi();

        // 안내가 있으면 짧게 보여준 뒤 숨긴다. 안내가 없으면(자동 숨김/재동기화) 즉시 숨긴다.
        if (ApplyHideNotice(_viewModel, notice))
        {
            _emergencyNoticeActive = false;
            // 잠금이 끝나면 데스크톱을 즉시 돌려주고, 안내는 오른쪽 위 알림판으로 보여준다.
            ApplyWindowMode(panelMode: true);
            if (!IsVisible)
            {
                Show();
            }

            _noticeTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(4), DispatcherPriority.Normal,
                (_, _) => FinishHide(), Dispatcher);
            _noticeTimer.Stop();
            _noticeTimer.Start();
            return;
        }

        FinishHide();
    }

    /// <summary>숨김 안내를 뷰모델에 반영한다. 창 표시 여부와 무관하게 안내를 보존한다.</summary>
    internal static bool ApplyHideNotice(OverlayViewModel viewModel, string? notice)
    {
        if (string.IsNullOrWhiteSpace(notice)) return false;
        viewModel.SetNotice(notice);
        return true;
    }

    private void FinishHide()
    {
        _emergencyNoticeActive = false;
        _stopNoticeActive = false;
        _noticeTimer?.Stop();
        _viewModel.ClearNotice();
        Hide();
    }

    private void OnEmergencyArmed() =>
        Dispatcher.BeginInvoke(() =>
        {
            _emergencyNoticeActive = true;
            _viewModel.SetNotice("긴급 중단: Ctrl+Shift+U를 한 번 더 누르면 업데이트를 중단합니다.");
        });

    private void OnEmergencyStopTriggered() =>
        Dispatcher.BeginInvoke(() => _ = SendEmergencyStopAsync());

    private async Task SendEmergencyStopAsync()
    {
        try
        {
            _emergencyNoticeActive = true;
            _viewModel.SetNotice("긴급 중단 요청을 보냈습니다.");
            var response = await _localControl.SendAsync(new LocalControlRequest
            {
                Action = LocalControlActions.CancelUpdate,
            }).ConfigureAwait(true);

            // 서비스가 준 상세 메시지는 서비스 로그에 남고, 학생 화면에는 고정 문구만 보여준다.
            _viewModel.SetNotice(response.Success
                ? "긴급 중단 요청이 처리되었습니다."
                : "중단 요청을 처리하지 못했습니다.");
        }
        catch (Exception ex)
        {
            var errorId = Guid.NewGuid().ToString("N")[..8];
            System.Diagnostics.Debug.WriteLine(
                $"[UpdateAgent.SessionHelper] 중단 요청 전송 실패 ({errorId}): {ex}");
            _viewModel.SetNotice("중단 요청을 전송하지 못했습니다.");
        }
    }

    /// <summary>
    /// 오버레이의 '업데이트 중지' 버튼. 한 번 누르면 확인 상태로 두고,
    /// 5초 안에 한 번 더 누르면 서버 명령으로 시작한 작업도 중지 요청을 보낸다.
    /// </summary>
    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        if (_stopInFlight) return;

        if (!_stopArmed)
        {
            _stopArmed = true;
            _stopNoticeActive = true;
            SetStopButtonText("한 번 더 눌러 중지");
            _viewModel.SetNotice(
                "업데이트 중지: 5초 안에 버튼을 한 번 더 누르면 서버에서 시작한 작업도 중지합니다.");
            _stopArmTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Normal,
                (_, _) => DisarmStop(), Dispatcher);
            _stopArmTimer.Stop();
            _stopArmTimer.Start();
            return;
        }

        _ = StopUpdateFromOverlayAsync();
    }

    private void DisarmStop()
    {
        _stopArmTimer?.Stop();
        if (!_stopArmed) return;
        _stopArmed = false;
        _stopNoticeActive = false;
        SetStopButtonText("업데이트 중지");
        if (!_emergencyNoticeActive)
        {
            _viewModel.ClearNotice();
        }
    }

    private async Task StopUpdateFromOverlayAsync()
    {
        _stopInFlight = true;
        _stopArmed = false;
        _stopArmTimer?.Stop();
        _stopNoticeActive = true;
        SetStopButtonText("중지 요청 중...");
        SetStopButtonsEnabled(false);
        _viewModel.SetNotice("업데이트 중지 요청을 보냈습니다. 잠시만 기다려 주세요.");

        try
        {
            var response = await _localControl.SendAsync(new LocalControlRequest
            {
                Action = LocalControlActions.CancelUpdate,
            }).ConfigureAwait(true);

            if (!response.Success)
            {
                _viewModel.SetNotice("업데이트를 중지하지 못했습니다. " + response.Message);
                SetStopButtonText("업데이트 중지");
                SetStopButtonsEnabled(true);
                return;
            }

            // 서비스의 숨김 메시지를 기다리지 않고 입력 잠금을 즉시 해제한다.
            HideOverlay("업데이트 중지 요청이 처리되었습니다.");
        }
        catch (Exception ex)
        {
            var errorId = Guid.NewGuid().ToString("N")[..8];
            System.Diagnostics.Debug.WriteLine(
                $"[UpdateAgent.SessionHelper] 중지 요청 전송 실패 ({errorId}): {ex}");
            _viewModel.SetNotice("중지 요청을 전송하지 못했습니다.");
            SetStopButtonText("업데이트 중지");
            SetStopButtonsEnabled(true);
        }
        finally
        {
            _stopInFlight = false;
        }
    }

    private void ResetStopUi()
    {
        _stopArmed = false;
        _stopArmTimer?.Stop();
        SetStopButtonText("업데이트 중지");
        SetStopButtonsEnabled(!_stopInFlight);
    }

    private void SetStopButtonText(string text)
    {
        FullStopButton.Content = text;
        PanelStopButton.Content = text;
    }

    private void SetStopButtonsEnabled(bool enabled)
    {
        FullStopButton.IsEnabled = enabled;
        PanelStopButton.IsEnabled = enabled;
    }

    /// <summary>저수준 마우스 훅이 '업데이트 중지' 버튼 위 입력만 통과시킬지 판단한다.</summary>
    private bool IsScreenPointOverStopButton(int x, int y) =>
        IsScreenPointOverButton(FullStopButton, x, y) ||
        IsScreenPointOverButton(PanelStopButton, x, y);

    private static bool IsScreenPointOverButton(FrameworkElement button, int x, int y)
    {
        if (!button.IsVisible || !button.IsEnabled ||
            button.ActualWidth <= 0 || button.ActualHeight <= 0)
        {
            return false;
        }

        try
        {
            var point = button.PointFromScreen(new Point(x, y));
            return point.X >= 0 && point.Y >= 0 &&
                   point.X <= button.ActualWidth && point.Y <= button.ActualHeight;
        }
        catch
        {
            return false;
        }
    }

    private bool IsCursorOverStopButton() =>
        NativeMethods.GetCursorPos(out var point) && IsScreenPointOverStopButton(point.X, point.Y);

    private void RefreshCursor()
    {
        if (!IsVisible || _isPanelMode)
        {
            Mouse.OverrideCursor = null;
            return;
        }

        // 전체 화면 잠금에서도 중지 버튼을 찾을 수 있도록 그 위에서는 커서를 보여 준다.
        Mouse.OverrideCursor = IsCursorOverStopButton() ? Cursors.Arrow : Cursors.None;
    }

    private void PositionPanel()
    {
        Width = PanelWidth;
        Height = PanelHeight;
        var work = SystemParameters.WorkArea;
        Left = Math.Max(work.Left, work.Right - PanelWidth - PanelMargin);
        Top = work.Top + PanelMargin;
    }

    private void PositionFullScreen()
    {
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = Math.Max(1, SystemParameters.VirtualScreenWidth);
        Height = Math.Max(1, SystemParameters.VirtualScreenHeight);

        // 콘텐츠는 주 모니터 중앙에 배치한다.
        // WPF 좌표에서 주 모니터의 원점은 항상 (0,0)이다.
        var left = -SystemParameters.VirtualScreenLeft;
        var top = -SystemParameters.VirtualScreenTop;
        var right = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth
                    - SystemParameters.PrimaryScreenWidth;
        var bottom = SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight
                     - SystemParameters.PrimaryScreenHeight;

        FullContentHost.Margin = new Thickness(
            Math.Max(0, left),
            Math.Max(0, top),
            Math.Max(0, right),
            Math.Max(0, bottom));
    }

    private void ReassertTopmost()
    {
        if (!IsVisible) return;

        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;

        NativeMethods.SetWindowPos(
            handle,
            HwndTopmost,
            0, 0, 0, 0,
            SwpNoMove | SwpNoSize | SwpNoActivate);
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_allowClose) return;

        // Alt+F4/작업 관리자 종료로 오버레이가 사라지지 않게 한다.
        // 서비스가 Hide 메시지를 보내면 숨기기만 하고 프로세스는 유지된다.
        e.Cancel = true;
        HideOverlay();
    }

    protected override void OnClosed(EventArgs e)
    {
        _allowClose = true;
        StopFullScreenGuards();
        base.OnClosed(e);
    }
}

/// <summary>
/// 전체화면 잠금 중 모든 키 입력을 삼키는 저수준 키보드 훅.
/// 긴급 중단 조합(Ctrl+Shift+U)은 훅이 직접 감지하므로 키를 통과시키지 않아도 동작한다.
/// </summary>
internal sealed class KeyboardBlocker : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;

    internal const int VkTab = 0x09;
    internal const int VkEscape = 0x1B;
    internal const int VkF4 = 0x73;
    internal const int VkLWin = 0x5B;
    internal const int VkRWin = 0x5C;
    internal const int VkShift = 0x10;
    internal const int VkLShift = 0xA0;
    internal const int VkRShift = 0xA1;
    internal const int VkControl = 0x11;
    internal const int VkLControl = 0xA2;
    internal const int VkRControl = 0xA3;
    internal const int VkMenu = 0x12;
    internal const int VkLMenu = 0xA4;
    internal const int VkRMenu = 0xA5;
    internal const int VkD = 0x44;
    internal const int VkM = 0x4D;
    internal const int VkU = 0x55;

    private const int KfRepeat = 0x80;

    private readonly NativeMethods.LowLevelKeyboardProc _proc;
    private readonly EmergencyStopDetector _emergency = new();
    private IntPtr _hook;
    private bool _ctrlDown;
    private bool _shiftDown;
    private bool _altDown;
    private bool _winDown;

    /// <summary>Ctrl+Shift+U 첫 입력. 두 번째 입력 전까지 안내를 표시한다.</summary>
    internal event Action? EmergencyArmed;

    /// <summary>Ctrl+Shift+U 두 번 입력. 오버레이가 긴급 중단 요청을 보낸다.</summary>
    internal event Action? EmergencyStopTriggered;

    public KeyboardBlocker()
    {
        _emergency.Armed += () => EmergencyArmed?.Invoke();
        _emergency.Triggered += () => EmergencyStopTriggered?.Invoke();
        _proc = HookCallback;
        _hook = NativeMethods.SetWindowsHookEx(WhKeyboardLl, _proc,
            NativeMethods.GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
        {
            throw new InvalidOperationException("저수준 키보드 훅을 설치하지 못했습니다.");
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var isDown = wParam == WmKeyDown || wParam == WmSysKeyDown;
            var isUp = wParam == WmKeyUp || wParam == WmSysKeyUp;
            if (isDown || isUp)
            {
                var info = Marshal.PtrToStructure<NativeMethods.KbdLlHookStruct>(lParam);

                // 키를 누른 채 반복되는 자동 반복 입력은 중단 카운트로 세지 않는다.
                if (isDown && (info.flags & KfRepeat) == 0 &&
                    EmergencyStopDetector.IsCombo(
                        info.vkCode, _ctrlDown, _shiftDown, _altDown, _winDown))
                {
                    _emergency.RegisterPress(Environment.TickCount64);
                }

                UpdateModifierState(info.vkCode, isDown);

                // 전체화면 잠금이므로 모든 키 입력을 삼킨다(BlockInput은 사용하지 않는다).
                return new IntPtr(1);
            }
        }

        return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private void UpdateModifierState(int vk, bool down)
    {
        switch (vk)
        {
            case VkControl or VkLControl or VkRControl:
                _ctrlDown = down;
                break;
            case VkShift or VkLShift or VkRShift:
                _shiftDown = down;
                break;
            case VkMenu or VkLMenu or VkRMenu:
                _altDown = down;
                break;
            case VkLWin or VkRWin:
                _winDown = down;
                break;
        }
    }

    public void Dispose()
    {
        if (_hook == IntPtr.Zero) return;
        NativeMethods.UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }
}

/// <summary>
/// 전체화면 잠금 중 마우스 입력을 삼키는 저수준 마우스 훅.
/// 예외적으로 '업데이트 중지' 버튼 위에서 시작한 입력만 통과시킨다.
/// </summary>
internal sealed class MouseBlocker : IDisposable
{
    private const int WhMouseLl = 14;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmRButtonDown = 0x0204;
    private const int WmRButtonUp = 0x0205;
    private const int WmMButtonDown = 0x0207;
    private const int WmMButtonUp = 0x0208;
    private const int WmXButtonDown = 0x020B;
    private const int WmXButtonUp = 0x020C;

    private readonly NativeMethods.LowLevelMouseProc _proc;
    private readonly Func<int, int, bool>? _isAllowed;
    private IntPtr _hook;
    private bool _dragStartedOnButton;

    public MouseBlocker(Func<int, int, bool>? isAllowed = null)
    {
        _isAllowed = isAllowed;
        _proc = HookCallback;
        _hook = NativeMethods.SetWindowsHookEx(WhMouseLl, _proc,
            NativeMethods.GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
        {
            throw new InvalidOperationException("저수준 마우스 훅을 설치하지 못했습니다.");
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0)
        {
            return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        var info = Marshal.PtrToStructure<NativeMethods.MsLlHookStruct>(lParam);
        var overButton = IsAllowed(info.pt.X, info.pt.Y);
        if (overButton)
        {
            if (IsButtonDown(wParam)) _dragStartedOnButton = true;
            return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        // 버튼에서 누른 마우스를 밖으로 끌어도 버튼이 눌린 상태로 남지 않게 up까지 통과시킨다.
        if (_dragStartedOnButton)
        {
            if (IsButtonUp(wParam)) _dragStartedOnButton = false;
            return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        return new IntPtr(1);
    }

    private bool IsAllowed(int x, int y)
    {
        try
        {
            return _isAllowed?.Invoke(x, y) == true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsButtonDown(IntPtr wParam) =>
        wParam == new IntPtr(WmLButtonDown) ||
        wParam == new IntPtr(WmRButtonDown) ||
        wParam == new IntPtr(WmMButtonDown) ||
        wParam == new IntPtr(WmXButtonDown);

    private static bool IsButtonUp(IntPtr wParam) =>
        wParam == new IntPtr(WmLButtonUp) ||
        wParam == new IntPtr(WmRButtonUp) ||
        wParam == new IntPtr(WmMButtonUp) ||
        wParam == new IntPtr(WmXButtonUp);

    public void Dispose()
    {
        if (_hook == IntPtr.Zero) return;
        NativeMethods.UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }
}

/// <summary>
/// 지정한 시간 창 안에 Ctrl+Shift+U를 두 번 눌러야만 발동하는 긴급 중단 감지기.
/// 시간 값을 인자로 받아 단위 테스트에서 결정적으로 검증할 수 있다.
/// </summary>
internal sealed class EmergencyStopDetector
{
    private const long NoPress = long.MinValue;
    private readonly long _windowMs;
    private long _firstPressAt = NoPress;

    public EmergencyStopDetector(long windowMs = 2000) => _windowMs = windowMs;

    internal event Action? Armed;
    internal event Action? Triggered;

    internal static bool IsCombo(int vk, bool ctrl, bool shift, bool alt, bool win) =>
        vk == KeyboardBlocker.VkU && ctrl && shift && !alt && !win;

    /// <summary>조합키 입력을 등록한다. true를 반환하면 두 번째 입력으로 발동된 것이다.</summary>
    internal bool RegisterPress(long nowTicks)
    {
        if (_firstPressAt == NoPress || nowTicks - _firstPressAt > _windowMs)
        {
            _firstPressAt = nowTicks;
            Armed?.Invoke();
            return false;
        }

        _firstPressAt = NoPress;
        Triggered?.Invoke();
        return true;
    }

    internal void Reset() => _firstPressAt = NoPress;
}

internal static partial class NativeMethods
{
    internal delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
    internal delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    internal struct KbdLlHookStruct
    {
        public int vkCode;
        public int scanCode;
        public int flags;
        public int time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MsLlHookStruct
    {
        public Point pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern IntPtr SetWindowsHookEx(
        int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern IntPtr SetWindowsHookEx(
        int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    internal static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    internal static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    internal static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    internal static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
}
