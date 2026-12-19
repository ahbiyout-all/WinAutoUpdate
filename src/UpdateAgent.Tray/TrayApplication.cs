using System.Diagnostics;
using System.Drawing;
using System.ServiceProcess;
using System.Windows.Forms;
using UpdateAgent.Core.Comms;
using UpdateAgent.Guards;
using UpdateAgent.Shared;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Tray;

/// <summary>
/// 서비스 상태를 표시하고 사용자 세션 UI를 여는 트레이 아이콘.
/// 서비스 자체는 Session 0에 남고, 이 프로세스는 로그온 세션에서만 실행된다.
/// </summary>
internal sealed class TrayApplication : ApplicationContext
{
    private readonly TrayMode _mode;
    private readonly string _serviceName;
    private readonly string _title;
    private readonly NotifyIcon _icon;
    private readonly Icon _roleIcon;
    private readonly bool _ownsRoleIcon;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _connectionItem;
    private readonly ToolStripMenuItem _openItem;
    private readonly ToolStripMenuItem? _pauseResumeItem;
    private readonly ToolStripMenuItem? _cancelItem;
    private readonly ToolStripMenuItem? _windowsUpdatePauseItem;
    private readonly ToolStripMenuItem? _serverUrlItem;
    private readonly ToolStripMenuItem? _clearLogsItem;
    private readonly ToolStripMenuItem? _autoApproveAppUpdateItem;
    private readonly MonitorLaunchPipeServer? _monitorPipe;
    private string _serviceLabel = "확인 중";
    private string _connectionLabel = "확인 중";
    private string _configuredServerUrl = "";
    private bool _serverUrlKnown;
    private bool _connectionRefreshInFlight;
    private bool _controlInFlight;
    private bool _serverUrlInFlight;
    private bool _autoApproveInFlight;
    private bool _jobPaused;
    private bool _windowsUpdatePaused;
    private int _windowsUpdateMaxPauseDays = 35;
    private bool _disposed;
    private int _statusGeneration;
    private readonly SelfUpdatePromptTracker _selfUpdatePrompts = new();
    private bool _selfUpdatePromptInFlight;

    public TrayApplication(TrayMode mode)
    {
        _mode = mode;
        _serviceName = mode == TrayMode.Agent
            ? UpdateAgentConstants.ServiceName
            : UpdateAgentConstants.LabManagerServiceName;
        _title = mode == TrayMode.Agent
            ? "UpdateAgent 에이전트"
            : "UpdateAgent LabManager";

        _statusItem = new ToolStripMenuItem("상태: 확인 중") { Enabled = false };
        _connectionItem = new ToolStripMenuItem("서버 연결: 확인 중") { Enabled = false };
        _openItem = new ToolStripMenuItem(mode == TrayMode.Agent ? "상태 창 열기" : "대시보드 열기");
        _openItem.Click += (_, _) => OpenTarget();

        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        // LabManager 트레이는 서버 자신이므로 서버 연결 항목을 표시하지 않는다.
        if (mode == TrayMode.Agent)
        {
            menu.Items.Add(_connectionItem);
            _pauseResumeItem = new ToolStripMenuItem("업데이트 일시중지") { Enabled = false };
            _pauseResumeItem.Click += (_, _) => _ = ControlJobAsync(cancel: false);
            _cancelItem = new ToolStripMenuItem("업데이트 취소") { Enabled = false };
            _cancelItem.Click += (_, _) => _ = ControlJobAsync(cancel: true);
            _windowsUpdatePauseItem = new ToolStripMenuItem("Windows 업데이트 일시중지") { Enabled = false };
            _windowsUpdatePauseItem.Click += (_, _) => _ = ToggleWindowsUpdatePauseAsync();
            _serverUrlItem = new ToolStripMenuItem("서버 주소 설정...");
            _serverUrlItem.Click += (_, _) => OpenServerUrlSetting();
            _clearLogsItem = new ToolStripMenuItem("로그 제거...");
            _clearLogsItem.Click += (_, _) => ClearLogs();
            // 기본은 승인(체크). 서비스가 보내는 현재 값으로 RefreshStatus가 다시 맞춘다.
            _autoApproveAppUpdateItem = new ToolStripMenuItem("앱 자동 업데이트 승인")
            {
                CheckOnClick = true,
                Checked = true,
            };
            _autoApproveAppUpdateItem.Click += (_, _) =>
                _ = SaveAutoApproveAppUpdateAsync(_autoApproveAppUpdateItem.Checked);
            menu.Items.Add(_pauseResumeItem);
            menu.Items.Add(_cancelItem);
            menu.Items.Add(_windowsUpdatePauseItem);
            menu.Items.Add(_serverUrlItem);
            menu.Items.Add(_autoApproveAppUpdateItem);
            menu.Items.Add(_clearLogsItem);
        }

        if (mode == TrayMode.LabManager)
        {
            _monitorPipe = new MonitorLaunchPipeServer();
            _monitorPipe.OpenMonitorRequested += OpenMonitorWindow;
            _monitorPipe.Start();
        }
        menu.Items.Add(_openItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("새로고침", null, (_, _) => RefreshStatus()));
        menu.Items.Add(new ToolStripMenuItem("트레이 종료", null, (_, _) => Application.Exit()));

        _roleIcon = LoadIcon(out _ownsRoleIcon);

        _icon = new NotifyIcon
        {
            Icon = _roleIcon,
            Text = _title,
            ContextMenuStrip = menu,
            Visible = true
        };
        _icon.DoubleClick += (_, _) => OpenTarget();

        _timer = new System.Windows.Forms.Timer { Interval = 10_000 };

        _timer.Tick += (_, _) => RefreshStatus();
        _timer.Start();

        RefreshStatus();
    }

    private Icon LoadIcon(out bool ownsIcon)
    {
        var fileName = _mode == TrayMode.Agent
            ? "UpdateAgent.Agent.ico"
            : "UpdateAgent.LabManager.ico";
        var path = Path.Combine(AppContext.BaseDirectory, fileName);
        try
        {
            if (File.Exists(path))
            {
                ownsIcon = true;
                return new Icon(path);
            }
        }
        catch
        {
            // 아이콘 파일이 없거나 손상되면 시스템 아이콘으로 대체한다.
        }

        ownsIcon = false;
        return SystemIcons.Application;
    }

    private void RefreshStatus()
    {
        var generation = ++_statusGeneration;
        ServiceControllerStatus? status = null;
        try
        {
            using var controller = new ServiceController(_serviceName);
            status = controller.Status;
        }
        catch
        {
            // 서비스가 없거나 SCM에 접근할 수 없으면 추측하지 않고 확인 불가로 표시한다.
        }

        var (label, icon) = status switch
        {
            ServiceControllerStatus.Running => ("실행 중", _roleIcon),
            ServiceControllerStatus.Stopped => ("중지됨", SystemIcons.Error),
            ServiceControllerStatus.StartPending => ("시작 중", SystemIcons.Question),
            ServiceControllerStatus.StopPending => ("중지 중", SystemIcons.Question),
            ServiceControllerStatus.Paused => ("일시 중지", SystemIcons.Warning),
            ServiceControllerStatus.ContinuePending => ("재개 중", SystemIcons.Question),
            _ => ("확인 불가", SystemIcons.Question)
        };

        _serviceLabel = label;
        _statusItem.Text = $"상태: {label}";
        _icon.Icon = icon;

        if (_mode != TrayMode.Agent)
        {
            RefreshConnectionText();
            return;
        }

        if (status == ServiceControllerStatus.Running)
        {
            _ = RefreshConnectionAsync(generation);
        }
        else
        {
            _connectionLabel = status is null ? "확인 불가" : "서비스 중지";
            RefreshConnectionText();
        }
    }

    /// <summary>
    /// 서비스의 로컬 제어 파이프에서 LabManager 연결 상태를 읽어 트레이 메뉴/도움말에 표시한다.
    /// 서비스가 중지됐거나 응답이 없으면 추측하지 않고 "확인 불가"로 둔다.
    /// </summary>
    private async Task RefreshConnectionAsync(int generation)
    {
        if (_connectionRefreshInFlight || _disposed) return;
        _connectionRefreshInFlight = true;
        try
        {
            var response = await new LocalControlPipeClient().SendAsync(
                new LocalControlRequest { Action = LocalControlActions.GetStatus }).ConfigureAwait(true);
            // 그 사이 서비스가 중지됐거나 새 조회가 시작됐으면 오래된 결과를 버린다.
            if (_disposed || generation != Volatile.Read(ref _statusGeneration)) return;

            _connectionLabel = response.Success && response.Connection is { } connection
                ? DescribeConnection(connection)
                : "확인 불가";
            if (response.Success)
            {
                _configuredServerUrl = response.Connection?.LabManagerUrl ?? "";
                _serverUrlKnown = true;
                if (response.AutoApproveAppUpdate is { } autoApprove &&
                    _autoApproveAppUpdateItem is not null)
                {
                    _autoApproveAppUpdateItem.Checked = autoApprove;
                }
            }
            if (_connectionLabel == "연결됨" &&
                response.Connection?.LabManagerUrl is { } connectionUrl &&
                Uri.TryCreate(connectionUrl, UriKind.Absolute, out var connectionUri) &&
                connectionUri is not null &&
                LabManagerPortPresets.TryGetByPort(connectionUri.Port, out var connectionPreset))
            {
                _connectionLabel += $" ({connectionPreset.Label})";
            }
            RefreshConnectionText();
            UpdateJobMenuItems(response);

            // 셀프 업데이트 확인이 대기 중이면 사용자에게 묻는다. 이 메서드는 UI 스레드에서 이어진다.
            if (response.SelfUpdateConfirmation is { } pending)
            {
                PromptSelfUpdate(pending);
            }
        }
        catch
        {
            if (!_disposed && generation == Volatile.Read(ref _statusGeneration))
            {
                _connectionLabel = "확인 불가";
                RefreshConnectionText();
            }
        }
        finally
        {
            _connectionRefreshInFlight = false;
        }
    }

    /// <summary>모니터 전용 런처(--monitor)를 실행해 별도 앱 모드 창으로 연다.</summary>
    private bool OpenMonitorWindow()
    {
        try
        {
            var relative = Path.Combine("..", "UpdateAgent.LabManager.Desktop.exe");
            var target = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, relative));
            if (!File.Exists(target)) return false;

            using var started = Process.Start(new ProcessStartInfo(target)
            {
                UseShellExecute = false,
                ArgumentList = { "--monitor" },
                WorkingDirectory = Path.GetDirectoryName(target) ?? AppContext.BaseDirectory,
            });
            return started is not null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>셀프 업데이트 확인 창을 띄우고 답변을 서비스에 전달한다.</summary>
    private void PromptSelfUpdate(SelfUpdateConfirmationInfo info)
    {
        if (_disposed || _selfUpdatePromptInFlight) return;
        if (!_selfUpdatePrompts.TryBeginPrompt(info.RequestId)) return;

        _selfUpdatePromptInFlight = true;
        try
        {
            DialogResult answer;
            using (var form = new SelfUpdatePromptForm(info))
            {
                answer = form.ShowDialog();
            }

            if (!_disposed && answer is DialogResult.Yes or DialogResult.No)
            {
                _ = AnswerSelfUpdateAsync(info.RequestId, answer == DialogResult.Yes);
            }
        }
        catch
        {
            // 확인 창 자체가 실패하면 응답을 보낼 수 없으므로 다음 주기에 다시 시도한다.
            _selfUpdatePrompts.Release(info.RequestId);
        }
        finally
        {
            _selfUpdatePromptInFlight = false;
        }
    }

    private async Task AnswerSelfUpdateAsync(string requestId, bool approved)
    {
        LocalControlResponse? response = null;
        try
        {
            response = await new LocalControlPipeClient().SendAsync(new LocalControlRequest
            {
                Action = LocalControlActions.AnswerSelfUpdate,
                SelfUpdateRequestId = requestId,
                SelfUpdateApproved = approved,
            }).ConfigureAwait(true);
        }
        catch
        {
            // 전송 예외도 아래에서 "전달 실패"로 함께 처리한다.
        }

        if (_disposed) return;
        if (response is { Success: true })
        {
            _icon.ShowBalloonTip(3000, _title,
                approved ? "에이전트 업데이트를 승인했습니다." : "에이전트 업데이트를 연기했습니다.",
                ToolTipIcon.Info);
            return;
        }

        // 응답이 서비스에 닿지 못했다. 요청이 아직 대기 중이면 다음 주기에 다시 묻도록 기억을 해제한다.
        // 이미 만료/처리된 요청이면 서비스가 대기 정보를 주지 않으므로 다시 묻지 않는다.
        _selfUpdatePrompts.Release(requestId);
        _icon.ShowBalloonTip(5000, _title,
            response?.Message ?? "업데이트 확인 응답을 서비스에 전달하지 못했습니다. 잠시 후 다시 시도하세요.",
            ToolTipIcon.Warning);
    }

    /// <summary>현재 작업 상태로 트레이의 일시중지/재개·취소 메뉴를 맞춘다.</summary>
    private void UpdateJobMenuItems(LocalControlResponse response)
    {
        if (_pauseResumeItem is null || _cancelItem is null) return;

        var state = response.ActiveJobState;
        var hasActive = response.Success &&
                        !string.IsNullOrWhiteSpace(state) &&
                        !JobStateRules.IsTerminal(state);
        _jobPaused = string.Equals(state, nameof(UpdateJobState.Paused), StringComparison.OrdinalIgnoreCase);
        _pauseResumeItem.Enabled = hasActive && !_controlInFlight;
        _cancelItem.Enabled = hasActive && !_controlInFlight;
        _pauseResumeItem.Text = _jobPaused ? "업데이트 재개" : "업데이트 일시중지";

        if (_windowsUpdatePauseItem is not null)
        {
            _windowsUpdatePaused = response.WindowsUpdatePausedUntil is { } until &&
                                   until > DateTimeOffset.Now;
            _windowsUpdateMaxPauseDays = response.WindowsUpdateMaxPauseDays is int max && max > 0
                ? max
                : _windowsUpdateMaxPauseDays;
            _windowsUpdatePauseItem.Enabled = response.Success && !_controlInFlight;
            _windowsUpdatePauseItem.Text = _windowsUpdatePaused
                ? "Windows 업데이트 재개"
                : $"Windows 업데이트 일시중지 (최대 {_windowsUpdateMaxPauseDays}일)";
        }
    }

    /// <summary>서버가 시작한 작업을 포함해 현재 작업을 이 PC에서 취소/일시중지/재개한다.</summary>
    private async Task ControlJobAsync(bool cancel)
    {
        if (_disposed || _controlInFlight) return;

        if (cancel)
        {
            var answer = MessageBox.Show(
                "진행 중인 업데이트 작업을 취소할까요?\n" +
                "서버에서 시작한 작업도 이 PC에서 취소할 수 있습니다.",
                _title,
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);
            if (answer != DialogResult.Yes || _disposed) return;
        }

        _controlInFlight = true;
        if (_pauseResumeItem is not null) _pauseResumeItem.Enabled = false;
        if (_cancelItem is not null) _cancelItem.Enabled = false;
        try
        {
            var action = cancel
                ? LocalControlActions.RequestCancel
                : _jobPaused ? LocalControlActions.ResumeUpdate : LocalControlActions.PauseUpdate;
            var response = await new LocalControlPipeClient().SendAsync(
                new LocalControlRequest { Action = action }).ConfigureAwait(true);
            if (_disposed) return;

            if (response.Success)
            {
                _icon.ShowBalloonTip(3000, _title,
                    cancel ? "업데이트 작업을 취소했습니다."
                        : _jobPaused ? "작업을 재개했습니다." : "작업을 일시중지했습니다.",
                    ToolTipIcon.Info);
            }
            else
            {
                MessageBox.Show(response.Message, _title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        catch
        {
            if (!_disposed)
            {
                MessageBox.Show("서비스에 연결할 수 없습니다.", _title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally
        {
            _controlInFlight = false;
            if (!_disposed) RefreshStatus();
        }
    }

    /// <summary>Windows 자체 업데이트를 OS별 숨은 최대 일수까지 일시중지하거나 해제한다.</summary>
    private async Task ToggleWindowsUpdatePauseAsync()
    {
        if (_disposed || _controlInFlight) return;

        var resume = _windowsUpdatePaused;
        if (!resume)
        {
            var answer = MessageBox.Show(
                $"Windows 업데이트를 이 PC의 숨은 최대 기간인 {_windowsUpdateMaxPauseDays}일까지 일시중지할까요?\n\n" +
                "Windows 설정의 \"업데이트 일시중지\"와 같은 장치 설정을 바꿉니다.\n" +
                "진행 중인 UpdateAgent 작업 일시중지와는 별개입니다.",
                _title,
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);
            if (answer != DialogResult.Yes || _disposed) return;
        }

        _controlInFlight = true;
        if (_windowsUpdatePauseItem is not null) _windowsUpdatePauseItem.Enabled = false;
        try
        {
            var response = await new LocalControlPipeClient().SendAsync(new LocalControlRequest
            {
                Action = resume
                    ? LocalControlActions.ResumeWindowsUpdate
                    : LocalControlActions.PauseWindowsUpdate,
            }).ConfigureAwait(true);
            if (_disposed) return;

            if (response.Success)
            {
                _icon.ShowBalloonTip(3000, _title, response.Message, ToolTipIcon.Info);
            }
            else
            {
                MessageBox.Show(response.Message, _title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        catch
        {
            if (!_disposed)
            {
                MessageBox.Show("서비스에 연결할 수 없습니다.", _title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally
        {
            _controlInFlight = false;
            if (!_disposed) RefreshStatus();
        }
    }

    /// <summary>서버 주소 설정 창을 열고, 저장하면 서비스에 새 주소를 전달한다.</summary>
    private void OpenServerUrlSetting()
    {
        if (_disposed || _serverUrlInFlight) return;

        // 현재 주소를 아직 확인하지 못했어도 설정 창은 연다. 현재 주소는 빈 값으로 표시되며,
        // 저장 시 서비스에 새 주소를 전달한다. 서비스가 꺼져 있으면 저장 결과는 실패 메시지로 돌아온다.
        if (!_serverUrlKnown)
        {
            RefreshStatus();
            MessageBox.Show(
                "서버 주소를 아직 확인하지 못했습니다. 현재 주소는 빈 값으로 표시됩니다.\n주소를 입력한 후 저장하면 서비스에 전달됩니다.",
                _title,
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }

        DialogResult answer;
        string url;
        using (var form = new ServerUrlSettingForm(_configuredServerUrl))
        {
            answer = form.ShowDialog();
            url = form.UrlValue;
        }

        if (answer != DialogResult.OK || _disposed) return;

        if (url.Length > 0 &&
            (!UrlGuard.IsHttpUrl(url, out var uri) || uri is null || !string.IsNullOrEmpty(uri.UserInfo)))
        {
            MessageBox.Show(
                "LabManagerUrl은 사용자 정보가 없는 http(s) 절대 주소여야 합니다.\n예: http://192.168.0.10:5080",
                _title,
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        _ = SaveServerUrlAsync(url);
    }

    /// <summary>서버 주소를 서비스에 저장한다. 빈 문자열이면 서버 연결 해제(로컬 전용)이다.</summary>
    private async Task SaveServerUrlAsync(string url)
    {
        if (_disposed || _serverUrlInFlight) return;
        _serverUrlInFlight = true;
        if (_serverUrlItem is not null) _serverUrlItem.Enabled = false;
        try
        {
            var response = await new LocalControlPipeClient().SendAsync(new LocalControlRequest
            {
                Action = LocalControlActions.SetLabManagerUrl,
                LabManagerUrl = url,
            }).ConfigureAwait(true);
            if (_disposed) return;

            if (response.Success)
            {
                _configuredServerUrl = url;
                _serverUrlKnown = true;
                _icon.ShowBalloonTip(3000, _title, response.Message, ToolTipIcon.Info);
            }
            else
            {
                MessageBox.Show(response.Message, _title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        catch
        {
            if (!_disposed)
            {
                MessageBox.Show("서비스에 연결할 수 없습니다.", _title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally
        {
            _serverUrlInFlight = false;
            if (_serverUrlItem is not null) _serverUrlItem.Enabled = true;
            if (!_disposed) RefreshStatus();
        }
    }

    /// <summary>앱 자동 업데이트 승인 옵션을 서비스에 저장한다.</summary>
    private async Task SaveAutoApproveAppUpdateAsync(bool approved)
    {
        if (_disposed || _autoApproveInFlight) return;
        _autoApproveInFlight = true;
        if (_autoApproveAppUpdateItem is not null) _autoApproveAppUpdateItem.Enabled = false;
        try
        {
            var response = await new LocalControlPipeClient().SendAsync(new LocalControlRequest
            {
                Action = LocalControlActions.SetAutoApproveAppUpdate,
                AutoApproveAppUpdate = approved,
            }).ConfigureAwait(true);
            if (_disposed) return;

            if (response.Success)
            {
                _icon.ShowBalloonTip(3000, _title, response.Message, ToolTipIcon.Info);
            }
            else
            {
                // 저장 실패 시 체크 표시를 실제 설정과 맞춘다.
                if (_autoApproveAppUpdateItem is not null)
                    _autoApproveAppUpdateItem.Checked = !approved;
                MessageBox.Show(response.Message, _title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        catch
        {
            if (_autoApproveAppUpdateItem is not null)
                _autoApproveAppUpdateItem.Checked = !approved;
            if (!_disposed)
            {
                MessageBox.Show("서비스에 연결할 수 없습니다.", _title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally
        {
            _autoApproveInFlight = false;
            if (_autoApproveAppUpdateItem is not null) _autoApproveAppUpdateItem.Enabled = true;
        }
    }

    /// <summary>서비스에 에이전트 로그 제거를 요청한다.</summary>
    private async void ClearLogs()
    {
        if (_disposed || _controlInFlight) return;
        _controlInFlight = true;
        if (_clearLogsItem is not null) _clearLogsItem.Enabled = false;
        try
        {
            var response = await new LocalControlPipeClient().SendAsync(new LocalControlRequest
            {
                Action = LocalControlActions.ClearLogs,
                LogTarget = "all",
            }).ConfigureAwait(true);
            if (_disposed) return;

            if (response.Success)
            {
                _icon.ShowBalloonTip(3000, _title, response.Message, ToolTipIcon.Info);
            }
            else
            {
                MessageBox.Show(response.Message, _title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        catch
        {
            if (!_disposed)
            {
                MessageBox.Show("서비스에 연결할 수 없습니다.", _title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally
        {
            _controlInFlight = false;
            if (_clearLogsItem is not null) _clearLogsItem.Enabled = true;
            if (!_disposed) RefreshStatus();
        }
    }

    internal static string DescribeConnection(LabManagerConnectionStatus connection) =>
        connection.State switch
        {
            LabManagerConnectionState.Connected => "연결됨",
            LabManagerConnectionState.Offline => connection.ConsecutiveFailures > 0
                ? $"오프라인({connection.ConsecutiveFailures}회 실패)"
                : "오프라인",
            LabManagerConnectionState.Waiting => "대기 중",
            LabManagerConnectionState.LocalOnly => "로컬 모드",
            _ => "확인 불가",
        };

    private void RefreshConnectionText()
    {
        if (_disposed) return;

        if (_mode == TrayMode.Agent)
        {
            _connectionItem.Text = "서버 연결: " + _connectionLabel;
        }

        _icon.Text = BuildTooltip();
    }

    private string BuildTooltip()
    {
        var text = $"{_title} — {_serviceLabel}";
        if (_mode == TrayMode.Agent) text += $" · 서버 {_connectionLabel}";
        // NotifyIcon.Text 는 63자 제한이 있어 넘치면 안전하게 자른다.
        return text.Length <= 63 ? text : text[..63];
    }

    private void OpenTarget()
    {
        var relative = _mode == TrayMode.Agent
            ? Path.Combine("..", "Desktop", "UpdateAgent.Agent.Desktop.exe")
            : Path.Combine("..", "UpdateAgent.LabManager.Desktop.exe");
        var target = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, relative));

        if (!File.Exists(target))
        {
            MessageBox.Show(
                $"실행 파일을 찾을 수 없습니다: {target}",
                _title,
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        try
        {
            using var started = Process.Start(new ProcessStartInfo(target)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(target) ?? AppContext.BaseDirectory
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"창을 열지 못했습니다: {ex.Message}",
                _title,
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _disposed = true;
            _statusGeneration++;
            _timer.Dispose();
            _icon.Visible = false;
            _icon.Dispose();
            if (_ownsRoleIcon) _roleIcon.Dispose();
            _icon.ContextMenuStrip?.Dispose();
            if (_monitorPipe is not null) _ = _monitorPipe.DisposeAsync();
        }

        base.Dispose(disposing);
    }
}
