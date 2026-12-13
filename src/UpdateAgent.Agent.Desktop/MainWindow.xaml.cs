using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using UpdateAgent.Agent.Desktop.Services;
using UpdateAgent.Core.Windows;
using UpdateAgent.Guards;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Agent.Desktop;

public partial class MainWindow : Window
{
    private static readonly Brush ConnectedBrush = CreateBrush(0x10, 0x7C, 0x10);
    private static readonly Brush OfflineBrush = CreateBrush(0xC0, 0x00, 0x00);
    private static readonly Brush WaitingBrush = CreateBrush(0x9A, 0x67, 0x00);
    private static readonly Brush NeutralBrush = CreateBrush(0x66, 0x66, 0x66);

    private readonly AgentStatusReader _reader = new();
    private readonly LocalPolicyReader _policyReader = new();
    private readonly LocalUpdateClient _updateClient = new();
    private readonly ManualUpdateSettingsStore _settingsStore = new();
    private readonly DispatcherTimer _autoRefresh = new() { Interval = TimeSpan.FromSeconds(10) };
    private CancellationTokenSource? _startCts;
    private CancellationTokenSource? _controlCts;
    private CancellationTokenSource? _windowsPauseCts;
    private CancellationTokenSource? _autoLogonCts;
    private int _refreshGeneration;
    private bool _refreshInFlight;
    private bool _refreshPending;
    private bool _startRequestInFlight;
    private bool _controlInFlight;
    private bool _windowsPauseInFlight;
    private bool _autoLogonInFlight;
    private int _windowsUpdateMaxPauseDays = 35;
    private bool _windowsUpdatePaused;
    private AutoLogonInfo? _autoLogonStatus;
    private UpdateJobState? _activeJobState;
    private ManualUpdateOptions? _manualOptions;
    private bool _closing;

    public MainWindow()
    {
        InitializeComponent();
        // 앱을 다시 열어도 이전에 적용한 업데이트 설정을 사용한다.
        _manualOptions = _settingsStore.Load();
        _autoRefresh.Tick += (_, _) =>
        {
            if (!_startRequestInFlight && !_closing) _ = RefreshAsync();
        };
        Loaded += (_, _) =>
        {
            _autoRefresh.Start();
            _ = RefreshAsync();
        };
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) return;
        // 창이 실제로 닫힐 때만 진행 중인 파이프 요청을 취소하고 결과 창을 생략한다.
        _closing = true;
        _autoRefresh.Stop();
        _startCts?.Cancel();
        _controlCts?.Cancel();
        _windowsPauseCts?.Cancel();
        _autoLogonCts?.Cancel();
    }

    private static Brush CreateBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    /// <summary>동시에 여러 조회가 돌아도 마지막 요청만 화면에 반영한다.</summary>
    private async Task RefreshAsync()
    {
        // 조회 중 들어온 후속 요청은 버리지 않고 끝나면 한 번 더 조회한다.
        // 시작 직후의 새로고침이 진행 중 조회에 흡수돼 시작 전 스냅샷이 남는 것을 막는다.
        if (_refreshInFlight)
        {
            _refreshPending = true;
            return;
        }

        _refreshInFlight = true;
        try
        {
            while (true)
            {
                _refreshPending = false;
                await RefreshOnceAsync().ConfigureAwait(true);
                if (_closing || !_refreshPending) break;
            }
        }
        finally
        {
            _refreshInFlight = false;
            if (!_startRequestInFlight && !_closing) RefreshButton.IsEnabled = true;
        }
    }

    private async Task RefreshOnceAsync()
    {
        var generation = ++_refreshGeneration;
        RefreshButton.IsEnabled = false;
        try
        {
            var status = await _reader.ReadAsync().ConfigureAwait(true);
            if (_closing || generation != _refreshGeneration) return;

            ServiceText.Text = status.ServiceStatus;
            MachineText.Text = status.MachineName;
            AgentIdText.Text = status.AgentId;
            // 서비스가 실제로 사용하는 URL(환경 변수 포함 최종 설정)이 파일에서 읽은 값보다
            // 우선한다. 연결 상태가 없으면(서비스 중지 등) 파일 값을 보여준다.
            var displayedUrl = !string.IsNullOrWhiteSpace(status.Connection?.LabManagerUrl)
                ? status.Connection!.LabManagerUrl!
                : status.LabManagerUrl;
            var presetSuffix = string.Empty;
            if (Uri.TryCreate(displayedUrl, UriKind.Absolute, out var displayedUri) &&
                displayedUri is not null &&
                LabManagerPortPresets.TryGetByPort(displayedUri.Port, out var displayedPreset))
            {
                presetSuffix = $" ({displayedPreset.DisplayName})";
            }
            UrlText.Text = displayedUrl + presetSuffix;
            ApplyConnection(status.ServiceStatus, status.Connection);

            _windowsUpdateMaxPauseDays = status.WindowsUpdateMaxPauseDays is int maxDays && maxDays > 0
                ? maxDays
                : _windowsUpdateMaxPauseDays;
            _windowsUpdatePaused = status.WindowsUpdatePausedUntil is { } pausedUntil &&
                                   pausedUntil > DateTimeOffset.Now;
            var windowsPauseAvailable = status.WindowsUpdateMaxPauseDays.HasValue;
            WindowsPauseStatusText.Text = _windowsUpdatePaused
                ? $"일시중지됨 · {status.WindowsUpdatePausedUntil!.Value.ToLocalTime():yyyy-MM-dd HH:mm} 까지"
                : "일시중지 아님";
            WindowsPauseHintText.Text = windowsPauseAvailable
                ? $"이 PC의 Windows 버전이 허용하는 숨은 최대 일시중지 기간은 {_windowsUpdateMaxPauseDays}일입니다. " +
                  "Windows 설정의 일시중지와 같은 장치 설정을 바꾸며, 진행 중인 UpdateAgent 작업과는 별개입니다."
                : "서비스가 실행 중일 때 Windows 업데이트 일시중지를 제어할 수 있습니다.";
            WindowsPauseButton.IsEnabled =
                windowsPauseAvailable && !_windowsUpdatePaused && !_windowsPauseInFlight;
            WindowsResumeButton.IsEnabled =
                windowsPauseAvailable && _windowsUpdatePaused && !_windowsPauseInFlight;

            ApplyAutoLogon(status.AutoLogon);

            var hasError = !string.IsNullOrWhiteSpace(status.Error);
            ErrorText.Visibility = hasError ? Visibility.Visible : Visibility.Collapsed;
            ErrorText.Text = hasError ? "작업 기록을 읽지 못했습니다: " + status.Error : string.Empty;

            if (status.ActiveJob is { } active)
            {
                _activeJobState = active.State;
                ActiveCard.Visibility = Visibility.Visible;
                ActiveStateText.Text = active.StateLabel + " · " + active.Phase;
                ActiveMessageText.Text = string.IsNullOrWhiteSpace(active.Message)
                    ? active.CurrentKb ?? string.Empty
                    : active.Message;
                ActiveProgress.Value = active.ProgressPercent;
                ActiveProgressText.Text =
                    $"{active.ProgressPercent}% ({active.CompletedItems}/{active.TotalItems})";
                PauseResumeButton.Content = active.State == UpdateJobState.Paused ? "재개" : "일시중지";
                var canControl = !active.IsTerminal && !_controlInFlight;
                PauseResumeButton.IsEnabled = canControl;
                CancelJobButton.IsEnabled = canControl;
            }
            else
            {
                _activeJobState = null;
                ActiveCard.Visibility = Visibility.Collapsed;
                PauseResumeButton.IsEnabled = false;
                CancelJobButton.IsEnabled = false;
            }

            var canStart = !_startRequestInFlight &&
                           (status.ActiveJob is null || status.ActiveJob.IsTerminal);
            StartButton.IsEnabled = canStart;
            OptionsButton.IsEnabled = canStart;

            RecentList.ItemsSource = status.RecentJobs;
            EmptyText.Visibility = status.RecentJobs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdatedText.Text = "자동 10초 · 마지막 새로고침: " + DateTime.Now.ToString("HH:mm:ss");
        }
        catch (Exception ex)
        {
            if (generation != _refreshGeneration) return;
            ErrorText.Visibility = Visibility.Visible;
            ErrorText.Text = "상태를 새로고침하지 못했습니다: " + ex.Message;
            // 조회가 실패해도 시작 요청이 영구히 막히지 않게 한다. 중복 시작은 서비스가 거부한다.
            if (!_startRequestInFlight && !_closing)
            {
                StartButton.IsEnabled = true;
                OptionsButton.IsEnabled = true;
            }
        }
        finally
        {
            // 시작 요청 중이거나 더 최신 조회가 있으면 버튼 상태를 바꾸지 않는다.
            if (!_refreshPending && generation == _refreshGeneration && !_startRequestInFlight && !_closing)
                RefreshButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// 서비스가 보고한 LabManager 연결 상태를 색상 점과 함께 표시한다.
    /// 서비스가 중지됐거나 상태를 받지 못하면 추측하지 않고 확인 불가로 표시한다.
    /// </summary>
    private void ApplyConnection(string serviceStatus, LabManagerConnectionStatus? connection)
    {
        if (connection is null)
        {
            var (text, detail) = serviceStatus switch
            {
                "실행 중" => ("확인 불가", "서비스에서 연결 상태를 받지 못했습니다. 잠시 후 다시 시도합니다."),
                "중지됨" => ("서비스 중지", "서비스가 실행 중일 때 서버 연결 상태를 확인할 수 있습니다."),
                _ => ("확인 불가", "서비스 상태를 확인할 수 없어 서버 연결도 확인하지 못했습니다."),
            };
            SetConnectionVisual(text, NeutralBrush, detail);
            return;
        }

        var (label, brush) = connection.State switch
        {
            LabManagerConnectionState.Connected => ("연결됨", ConnectedBrush),
            LabManagerConnectionState.Offline => ("오프라인", OfflineBrush),
            LabManagerConnectionState.Waiting => ("연결 대기 중", WaitingBrush),
            LabManagerConnectionState.LocalOnly => ("로컬 모드", NeutralBrush),
            _ => ("확인 불가", NeutralBrush),
        };

        SetConnectionVisual(label, brush, DescribeConnection(connection));
    }

    private void SetConnectionVisual(string label, Brush brush, string detail)
    {
        ConnectionText.Text = label;
        ConnectionText.Foreground = brush;
        ConnectionDot.Fill = brush;
        ConnectionDetailText.Text = detail;
    }

    private static string DescribeConnection(LabManagerConnectionStatus connection)
    {
        if (connection.State == LabManagerConnectionState.LocalOnly)
        {
            return connection.CheckInEnabled
                ? "LabManager 주소가 설정되지 않아 서버와 통신하지 않습니다."
                : "체크인이 꺼져 있어 서버와 통신하지 않습니다.";
        }

        var parts = new List<string>();
        if (connection.LastSuccess is { } success)
            parts.Add($"마지막 연결 {success.LocalDateTime:MM-dd HH:mm:ss}");
        else
            parts.Add("아직 서버에 연결된 기록이 없습니다.");

        // 연결이 정상일 때는 복구 안내 문구를 오류처럼 보여주지 않는다.
        if (connection.State != LabManagerConnectionState.Connected)
        {
            if (connection.ConsecutiveFailures > 0)
                parts.Add($"연속 실패 {connection.ConsecutiveFailures}회");

            if (!string.IsNullOrWhiteSpace(connection.LastError))
                parts.Add(connection.LastError!);
        }

        return string.Join(" · ", parts);
    }

    /// <summary>
    /// 서비스가 보고한 자동 로그온 상태를 표시한다. 암호는 어떤 경우에도 화면에 다시 쓰지 않는다.
    /// </summary>
    private void ApplyAutoLogon(AutoLogonInfo? autoLogon)
    {
        _autoLogonStatus = autoLogon;
        var available = autoLogon is not null;
        if (autoLogon is not null)
        {
            // 계정 정보는 서비스가 기억한 값을 참고용으로 채운다. 사용자가 입력 중이면 덮어쓰지 않는다.
            if (!string.IsNullOrWhiteSpace(autoLogon.UserName) &&
                string.IsNullOrWhiteSpace(AutoLogonUserText.Text))
            {
                AutoLogonUserText.Text = autoLogon.UserName!;
            }
            if (!string.IsNullOrWhiteSpace(autoLogon.Domain) &&
                string.IsNullOrWhiteSpace(AutoLogonDomainText.Text))
            {
                AutoLogonDomainText.Text = autoLogon.Domain!;
            }

            var parts = new List<string>();
            if (autoLogon.Configured)
            {
                parts.Add($"설정됨 · {autoLogon.Domain}\\{autoLogon.UserName}");
                if (autoLogon.UpdatedAt is { } updated)
                    parts.Add($"마지막 설정 {updated.LocalDateTime:MM-dd HH:mm}");
            }
            else if (autoLogon.Enabled || autoLogon.HasStoredCredential)
            {
                parts.Add("일부 설정만 남아 있음 · 계정과 암호를 다시 저장하세요");
            }
            else
            {
                parts.Add("설정되지 않음");
            }

            if (autoLogon.PlaintextPasswordPresent)
                parts.Add("평문 DefaultPassword 값이 남아 있어 저장 또는 해제로 정리해야 합니다");

            AutoLogonStatusText.Text = string.Join(" · ", parts);
            AutoLogonHintText.Text = autoLogon.Configured
                ? "이미 자동 로그온이 설정되어 있습니다. 계정이 같으면 암호를 다시 입력하지 않아도 됩니다. " +
                  "암호는 Winlogon LSA 비밀과 DPAPI로만 저장되고 이 화면에 다시 표시되지 않습니다. " +
                  "업데이트 작업이 끝나면 자동으로 해제됩니다."
                : "업데이트 재부팅 후 자동으로 로그인해 남은 작업을 이어갑니다. " +
                  "암호는 Winlogon LSA 비밀과 DPAPI로만 저장되고 이 화면에 다시 표시되지 않습니다. " +
                  "업데이트 작업이 끝나면 자동으로 해제됩니다.";
        }
        else
        {
            AutoLogonStatusText.Text = "확인할 수 없음";
            AutoLogonHintText.Text = "서비스가 실행 중일 때 Windows 자동 로그온을 설정할 수 있습니다.";
        }

        var hasConfiguration = autoLogon is
            { Enabled: true } or { HasStoredCredential: true } or { PlaintextPasswordPresent: true };
        AutoLogonSaveButton.IsEnabled = available && !_autoLogonInFlight;
        AutoLogonClearButton.IsEnabled = available && hasConfiguration && !_autoLogonInFlight;
    }

    /// <summary>설정 버튼: 업데이트를 시작하지 않고 다음 시작에 쓸 설정을 저장한다.</summary>
    private async Task ConfigureUpdateSettingsAsync()
    {
        if (_startRequestInFlight) return;

        _startRequestInFlight = true;
        StartButton.IsEnabled = false;
        OptionsButton.IsEnabled = false;
        RefreshButton.IsEnabled = false;
        _startCts = new CancellationTokenSource();
        try
        {
            var teacherPolicy = await _policyReader.ReadAsync(_startCts.Token).ConfigureAwait(true);
            if (_closing) return;
            var optionsWindow = new ManualUpdateOptionsWindow(teacherPolicy, _manualOptions) { Owner = this };
            if (optionsWindow.ShowDialog() != true) return;

            _manualOptions = optionsWindow.Options;
            var persisted = _settingsStore.TrySave(_manualOptions, out var persistError);
            MessageBox.Show(
                "업데이트 설정을 적용했습니다.\n\n" +
                $"설정: {DescribeOptions(_manualOptions)}\n\n" +
                "교사 정책에서 제한된 항목은 실제 시작 시 자동으로 제외됩니다.\n" +
                "다음 '업데이트 시작'에서 이 설정을 사용합니다. " +
                "컴퓨터 복구 프로그램 확인이 켜져 있으면 시작할 때 다시 한 번 확인합니다." +
                (persisted
                    ? ""
                    : $"\n\n단, 설정 파일 저장에 실패해 이 화면을 닫으면 설정이 유지되지 않습니다: {persistError}"),
                "업데이트 설정",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (OperationCanceledException) when (_closing)
        {
            // 창을 닫으면서 취소한 요청이므로 결과 창을 띄우지 않는다.
        }
        catch (Exception ex)
        {
            if (_closing) return;
            MessageBox.Show(
                "업데이트 설정을 적용하지 못했습니다.\n\n" + ex.Message,
                "업데이트 설정",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _startCts?.Dispose();
            _startCts = null;
            _startRequestInFlight = false;
            if (!_closing)
            {
                RefreshButton.IsEnabled = true;
                await RefreshAsync().ConfigureAwait(true);
            }
        }
    }

    private async Task StartUpdateAsync()
    {
        // 정책 로딩/대화상자 표시 전에 재진입을 막는다.
        if (_startRequestInFlight) return;

        _startRequestInFlight = true;
        StartButton.IsEnabled = false;
        OptionsButton.IsEnabled = false;
        RefreshButton.IsEnabled = false;
        _startCts = new CancellationTokenSource();
        try
        {
            var teacherPolicy = await _policyReader.ReadAsync(_startCts.Token).ConfigureAwait(true);
            if (_closing) return;

            // 업데이트 시작은 저장된 설정으로만 동작한다. 범위 등은 '업데이트 설정'에서 미리 정하고,
            // 시작 창에서는 설정 요약과 컴퓨터 복구 프로그램 확인만 표시한다.
            var os = WindowsOsInfoProvider.GetCurrent();
            var savedOptions = _manualOptions ?? ManualUpdateOptions.FromPolicy(teacherPolicy, os: os);
            var options = savedOptions.LimitTo(teacherPolicy, os);
            if (!options.HasAnyUpdateCategory)
            {
                MessageBox.Show(
                    "교사 정책상 이번 작업에 적용할 수 있는 업데이트 범위가 없습니다.\n" +
                    "'업데이트 설정'에서 범위를 확인하세요.",
                    "업데이트 시작 실패",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var confirmWindow = new UpdateStartConfirmWindow(options, options.CheckRecoveryProgram) { Owner = this };
            if (confirmWindow.ShowDialog() != true) return;

            var maestroConfirmed = confirmWindow.MaestroConfirmed;
            _manualOptions = savedOptions;

            // 실제 작업을 시작하기 전에 사용자에게 안내(30초)를 제공한다.
            // "지금 시작"을 누르면 기다리지 않고 바로 시작한다.
            var countdown = new StartCountdownWindow(options) { Owner = this };
            if (countdown.ShowDialog() != true) return;

            var response = await _updateClient
                .StartAsync(maestroConfirmed, options, _startCts.Token)
                .ConfigureAwait(true);
            if (_closing) return;

            if (response.Success)
            {
                MessageBox.Show(
                    $"업데이트 작업을 시작했습니다.\n" +
                    $"요청 옵션: {DescribeOptions(options)}\n" +
                    $"작업 ID: {response.JobId}\n\n" +
                    "진행 상황은 이 창과 교사 대시보드에서 확인할 수 있습니다.",
                    "업데이트 시작",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show(
                    "업데이트 작업을 시작하지 못했습니다.\n\n" + response.Message,
                    "업데이트 시작 실패",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        catch (OperationCanceledException) when (_closing)
        {
            // 창을 닫으면서 취소한 요청이므로 결과 창을 띄우지 않는다.
        }
        catch (Exception ex)
        {
            if (_closing) return;
            MessageBox.Show(
                "업데이트를 시작하지 못했습니다.\n\n" + ex.Message,
                "업데이트 시작 실패",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _startCts?.Dispose();
            _startCts = null;
            _startRequestInFlight = false;
            if (!_closing)
            {
                RefreshButton.IsEnabled = true;
                // 시작 버튼은 최신 작업 상태를 반영하는 새 스냅샷에서 다시 활성화한다.
                await RefreshAsync().ConfigureAwait(true);
            }
        }
    }

    /// <summary>정책이 변경돼 실제 적용값이 달라질 수 있으므로 프리셋 이름 대신 요청한 항목을 표시한다.</summary>
    internal static string DescribeOptions(ManualUpdateOptions options)
    {
        var categories = new List<string>();
        if (options.IncludeSecurity) categories.Add("보안");
        if (options.IncludeCritical) categories.Add("중요");
        if (options.IncludeImportant) categories.Add("권장");
        if (options.IncludeOptional) categories.Add("선택");
        if (options.IncludeDrivers) categories.Add("드라이버");
        if (options.IncludeDefinitionUpdates) categories.Add("정의 업데이트");
        if (options.IncludeFeatureUpdates) categories.Add("기능 업데이트");
        if (options.GetLatestUpdatesImmediately) categories.Add("최신 업데이트 즉시 받기");
        if (options.ReceiveOtherMicrosoftProductUpdates) categories.Add("다른 Microsoft 제품");

        var reboot = options.PreventAutomaticReboot
            ? "자동 재부팅 끔"
            : $"자동 재부팅 최대 {options.MaxRebootCount}회";
        var overlay = !options.OverlayEnabled
            ? "화면 표시 안 함"
            : options.OverlayMode == OverlayMode.NotificationPanel
                ? "오른쪽 위 알림판"
                : "전체 화면 잠금";
        var scope = categories.Count == 0 ? "없음" : string.Join(", ", categories);
        return $"범위 {scope} · {reboot} · {overlay}";
    }

    /// <summary>서버가 시작한 작업을 포함해 현재 작업을 이 PC에서 취소/일시중지/재개한다.</summary>
    private async Task ControlJobAsync(bool cancel)
    {
        if (_controlInFlight || _closing) return;

        if (cancel)
        {
            var answer = MessageBox.Show(
                "진행 중인 업데이트 작업을 취소할까요?\n" +
                "서버에서 시작한 작업도 이 PC에서 취소할 수 있습니다.\n" +
                "취소한 업데이트는 다시 시작해야 설치됩니다.",
                "업데이트 취소",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes || _closing) return;
        }

        _controlInFlight = true;
        PauseResumeButton.IsEnabled = false;
        CancelJobButton.IsEnabled = false;
        _controlCts = new CancellationTokenSource();
        try
        {
            var response = cancel
                ? await _updateClient.CancelAsync(_controlCts.Token).ConfigureAwait(true)
                : _activeJobState == UpdateJobState.Paused
                    ? await _updateClient.ResumeAsync(_controlCts.Token).ConfigureAwait(true)
                    : await _updateClient.PauseAsync(_controlCts.Token).ConfigureAwait(true);
            if (_closing) return;

            if (!response.Success)
            {
                MessageBox.Show(
                    response.Message,
                    cancel ? "업데이트 취소 실패" : "작업 제어 실패",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            else if (cancel)
            {
                MessageBox.Show(
                    "업데이트 작업을 취소했습니다.\n남은 업데이트는 설치되지 않습니다.",
                    "업데이트 취소",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }
        catch (OperationCanceledException) when (_closing)
        {
            // 창을 닫으면서 취소한 요청이므로 결과 창을 띄우지 않는다.
        }
        catch (Exception ex)
        {
            if (!_closing)
            {
                MessageBox.Show(
                    "작업을 제어하지 못했습니다.\n\n" + ex.Message,
                    "작업 제어 실패",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
        finally
        {
            _controlCts?.Dispose();
            _controlCts = null;
            _controlInFlight = false;
            if (!_closing) await RefreshAsync().ConfigureAwait(true);
        }
    }

    /// <summary>상태 앱에서 입력한 Windows 계정/암호로 자동 로그온을 설정한다.</summary>
    private async Task ConfigureAutoLogonAsync()
    {
        if (_autoLogonInFlight || _closing) return;

        var userName = AutoLogonUserText.Text.Trim();
        var domain = AutoLogonDomainText.Text.Trim();
        var password = AutoLogonPassword.Password;
        if (userName.Length == 0)
        {
            MessageBox.Show("자동 로그온에 사용할 Windows 사용자 이름을 입력하세요.",
                "Windows 자동 로그온", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var existing = _autoLogonStatus;
        var sameAccount = AutoLogonAccount.MatchesConfigured(
            existing, userName, domain, Environment.MachineName);
        if (password.Length == 0)
        {
            if (sameAccount && existing is not null)
            {
                // 이미 구성된 계정과 같으면 암호를 다시 받지 않고 현재 설정을 유지한다.
                MessageBox.Show(
                    "이미 Windows 자동 로그온이 설정되어 있습니다.\n\n" +
                    $"{existing.Domain}\\{existing.UserName}\n\n" +
                    "계정이 같아 암호를 다시 입력하지 않아도 됩니다. " +
                    "계정을 바꾸려면 사용자 이름과 새 암호를 입력하세요.",
                    "Windows 자동 로그온",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            MessageBox.Show(
                existing is { Configured: true }
                    ? "이미 설정된 계정과 다릅니다. 계정을 바꾸려면 Windows 계정 암호를 입력하세요."
                    : "Windows 계정 암호를 입력하세요.",
                "Windows 자동 로그온", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var answer = MessageBox.Show(
            $"{Environment.MachineName}\\{userName} 계정으로 다음 Windows 부팅부터 자동 로그온되게 설정할까요?\n\n" +
            "· 암호는 이 PC의 Winlogon LSA 비밀과 DPAPI 보호 파일에만 저장됩니다.\n" +
            "· 화면에는 암호를 다시 표시하지 않습니다.\n" +
            "· 업데이트 작업이 완료/실패/취소되면 자동으로 해제됩니다.\n\n" +
            "Windows 계정 암호가 맞는지 확인하세요. 틀리면 다음 부팅 로그온이 실패합니다.",
            "Windows 자동 로그온",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes || _closing) return;

        _autoLogonInFlight = true;
        AutoLogonSaveButton.IsEnabled = false;
        AutoLogonClearButton.IsEnabled = false;
        _autoLogonCts = new CancellationTokenSource();
        try
        {
            var response = await _updateClient
                .ConfigureAutoLogonAsync(userName, domain, password, _autoLogonCts.Token)
                .ConfigureAwait(true);
            if (_closing) return;

            MessageBox.Show(
                response.Message + (response.Success
                    ? "\n\n다음 Windows 부팅부터 적용됩니다. 업데이트가 끝나면 자동으로 해제됩니다."
                    : string.Empty),
                response.Success ? "Windows 자동 로그온" : "Windows 자동 로그온 실패",
                MessageBoxButton.OK,
                response.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (OperationCanceledException) when (_closing)
        {
            // 창을 닫으면서 취소한 요청은 결과 창을 띄우지 않는다.
        }
        catch (Exception ex)
        {
            if (!_closing)
            {
                MessageBox.Show(
                    "Windows 자동 로그온을 설정하지 못했습니다.\n\n" + ex.Message,
                    "Windows 자동 로그온 실패",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
        finally
        {
            // 성공/실패와 무관하게 화면에 남은 암호를 지운다.
            AutoLogonPassword.Clear();
            _autoLogonCts?.Dispose();
            _autoLogonCts = null;
            _autoLogonInFlight = false;
            if (!_closing) await RefreshAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Windows 자동 로그온과 저장된 자격 증명을 해제한다.</summary>
    private async Task ClearAutoLogonSettingsAsync()
    {
        if (_autoLogonInFlight || _closing) return;

        var answer = MessageBox.Show(
            "Windows 자동 로그온 설정과 저장된 계정 암호를 모두 삭제할까요?\n\n" +
            "다음 부팅부터 자동 로그온되지 않으며, 남은 업데이트가 있으면 수동으로 로그인해야 합니다.",
            "Windows 자동 로그온 해제",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes || _closing) return;

        _autoLogonInFlight = true;
        AutoLogonSaveButton.IsEnabled = false;
        AutoLogonClearButton.IsEnabled = false;
        _autoLogonCts = new CancellationTokenSource();
        try
        {
            var response = await _updateClient
                .ClearAutoLogonAsync(_autoLogonCts.Token)
                .ConfigureAwait(true);
            if (_closing) return;

            MessageBox.Show(
                response.Message,
                response.Success ? "Windows 자동 로그온 해제" : "Windows 자동 로그온 해제 실패",
                MessageBoxButton.OK,
                response.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (OperationCanceledException) when (_closing)
        {
        }
        catch (Exception ex)
        {
            if (!_closing)
            {
                MessageBox.Show(
                    "Windows 자동 로그온을 해제하지 못했습니다.\n\n" + ex.Message,
                    "Windows 자동 로그온 해제 실패",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
        finally
        {
            AutoLogonPassword.Clear();
            _autoLogonCts?.Dispose();
            _autoLogonCts = null;
            _autoLogonInFlight = false;
            if (!_closing) await RefreshAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Windows 자체 업데이트 일시중지/재개. UpdateAgent 작업 제어와 별개다.</summary>
    private async Task ControlWindowsUpdateAsync(bool resume)
    {
        if (_windowsPauseInFlight || _closing) return;

        if (!resume)
        {
            var answer = MessageBox.Show(
                $"Windows 업데이트를 이 PC의 숨은 최대 기간인 {_windowsUpdateMaxPauseDays}일까지 일시중지할까요?\n\n" +
                "Windows 설정의 \"업데이트 일시중지\"와 같은 장치 설정을 바꿉니다.\n" +
                "진행 중인 UpdateAgent 작업 일시중지와는 별개입니다.",
                "Windows 업데이트 일시중지",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes || _closing) return;
        }

        _windowsPauseInFlight = true;
        WindowsPauseButton.IsEnabled = false;
        WindowsResumeButton.IsEnabled = false;
        _windowsPauseCts = new CancellationTokenSource();
        try
        {
            var response = resume
                ? await _updateClient.ResumeWindowsUpdateAsync(_windowsPauseCts.Token).ConfigureAwait(true)
                : await _updateClient.PauseWindowsUpdateAsync(_windowsPauseCts.Token).ConfigureAwait(true);
            if (_closing) return;

            if (!response.Success)
            {
                MessageBox.Show(
                    response.Message,
                    "Windows 업데이트 제어 실패",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            else
            {
                MessageBox.Show(
                    response.Message,
                    "Windows 업데이트 일시중지",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }
        catch (OperationCanceledException) when (_closing)
        {
            // 창을 닫으면서 취소한 요청은 결과 창을 띄우지 않는다.
        }
        catch (Exception ex)
        {
            if (!_closing)
            {
                MessageBox.Show(
                    "Windows 업데이트를 제어하지 못했습니다.\n\n" + ex.Message,
                    "Windows 업데이트 제어 실패",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
        finally
        {
            _windowsPauseCts?.Dispose();
            _windowsPauseCts = null;
            _windowsPauseInFlight = false;
            if (!_closing) await RefreshAsync().ConfigureAwait(true);
        }
    }

    private void WindowsPauseButton_Click(object sender, RoutedEventArgs e) =>
        _ = ControlWindowsUpdateAsync(resume: false);

    private void WindowsResumeButton_Click(object sender, RoutedEventArgs e) =>
        _ = ControlWindowsUpdateAsync(resume: true);

    private void AutoLogonSaveButton_Click(object sender, RoutedEventArgs e) =>
        _ = ConfigureAutoLogonAsync();

    private void AutoLogonClearButton_Click(object sender, RoutedEventArgs e) =>
        _ = ClearAutoLogonSettingsAsync();

    private void PauseResumeButton_Click(object sender, RoutedEventArgs e) => _ = ControlJobAsync(cancel: false);

    private void CancelButton_Click(object sender, RoutedEventArgs e) => _ = ControlJobAsync(cancel: true);

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => _ = RefreshAsync();

    private void OptionsButton_Click(object sender, RoutedEventArgs e) => _ = ConfigureUpdateSettingsAsync();

    private void StartButton_Click(object sender, RoutedEventArgs e) => _ = StartUpdateAsync();

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
