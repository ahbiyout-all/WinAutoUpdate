using System.Windows.Forms;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Tray;

/// <summary>
/// 셀프 업데이트 설치 전 사용자 확인 창. 제한 시간 안에 답하지 않으면 닫히고
/// 서비스 쪽에서도 보류로 처리한다.
/// </summary>
internal sealed class SelfUpdatePromptForm : Form
{
    private readonly SelfUpdateConfirmationInfo _info;
    private readonly Label _countdownLabel;
    private readonly System.Windows.Forms.Timer _timer;

    public SelfUpdatePromptForm(SelfUpdateConfirmationInfo info)
    {
        _info = info;
        Text = "UpdateAgent 업데이트 확인";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        TopMost = true;
        ClientSize = new Size(460, 190);
        Font = new Font("Malgun Gothic", 10F);

        var title = new Label
        {
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft,
            Bounds = new Rectangle(16, 14, 428, 66),
            Text = $"UpdateAgent 새 버전(v{info.Version})이 준비되었습니다.\n" +
                   "지금 업데이트하면 서비스가 잠시 재시작될 수 있습니다.\n" +
                   "응답이 없으면 업데이트를 보류합니다.",
        };
        Controls.Add(title);

        _countdownLabel = new Label
        {
            AutoSize = false,
            Bounds = new Rectangle(16, 86, 428, 22),
        };
        Controls.Add(_countdownLabel);

        var laterButton = new Button
        {
            Text = "나중에",
            DialogResult = DialogResult.No,
            Bounds = new Rectangle(250, 132, 120, 34),
        };
        Controls.Add(laterButton);

        var nowButton = new Button
        {
            Text = "지금 업데이트",
            DialogResult = DialogResult.Yes,
            Bounds = new Rectangle(324, 132, 120, 34),
        };
        Controls.Add(nowButton);
        AcceptButton = nowButton;
        CancelButton = laterButton;

        _timer = new System.Windows.Forms.Timer { Interval = 1000 };
        _timer.Tick += (_, _) => RefreshCountdown(expire: true);
        RefreshCountdown(expire: false);
        _timer.Start();
    }

    private void RefreshCountdown(bool expire)
    {
        var remaining = _info.ExpiresAt - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            _countdownLabel.Text = "확인 시간이 지났습니다.";
            if (expire && DialogResult == DialogResult.None)
            {
                DialogResult = DialogResult.Cancel;
                Close();
            }
            return;
        }
        _countdownLabel.Text = $"남은 시간: {FormatRemaining(remaining)}";
    }

    internal static string FormatRemaining(TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero) return "0:00";
        var totalSeconds = (int)Math.Ceiling(remaining.TotalSeconds);
        return $"{totalSeconds / 60}:{totalSeconds % 60:00}";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}
