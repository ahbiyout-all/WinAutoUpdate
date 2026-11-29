using System.Diagnostics;
using System.Drawing;
using System.ServiceProcess;
using System.Windows.Forms;
using UpdateAgent.Shared;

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
    private readonly System.Windows.Forms.Timer _timer;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _openItem;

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
        _openItem = new ToolStripMenuItem(mode == TrayMode.Agent ? "상태 창 열기" : "대시보드 열기");
        _openItem.Click += (_, _) => OpenTarget();

        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(_openItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("새로고침", null, (_, _) => RefreshStatus()));
        menu.Items.Add(new ToolStripMenuItem("트레이 종료", null, (_, _) => Application.Exit()));

        _icon = new NotifyIcon
        {
            Icon = LoadIcon(),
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

    private Icon LoadIcon()
    {
        var fileName = _mode == TrayMode.Agent
            ? "UpdateAgent.Agent.ico"
            : "UpdateAgent.LabManager.ico";
        var path = Path.Combine(AppContext.BaseDirectory, fileName);
        try
        {
            if (File.Exists(path)) return new Icon(path);
        }
        catch
        {
            // 아이콘 파일이 없거나 손상되면 시스템 아이콘으로 대체한다.
        }

        return SystemIcons.Application;
    }

    private void RefreshStatus()
    {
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
            ServiceControllerStatus.Running => ("실행 중", SystemIcons.Application),
            ServiceControllerStatus.Stopped => ("중지됨", SystemIcons.Error),
            ServiceControllerStatus.StartPending => ("시작 중", SystemIcons.Question),
            ServiceControllerStatus.StopPending => ("중지 중", SystemIcons.Question),
            ServiceControllerStatus.Paused => ("일시 중지", SystemIcons.Warning),
            ServiceControllerStatus.ContinuePending => ("재개 중", SystemIcons.Question),
            _ => ("확인 불가", SystemIcons.Question)
        };

        _statusItem.Text = $"상태: {label}";
        _icon.Text = $"{_title} — {label}";
        _icon.Icon = icon;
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
            Process.Start(new ProcessStartInfo(target)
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
            _timer.Dispose();
            _icon.Visible = false;
            _icon.Dispose();
            _icon.ContextMenuStrip?.Dispose();
        }

        base.Dispose(disposing);
    }
}
