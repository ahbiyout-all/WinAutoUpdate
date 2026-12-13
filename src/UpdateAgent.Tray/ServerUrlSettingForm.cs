using System.Windows.Forms;

namespace UpdateAgent.Tray;

/// <summary>
/// LabManager 서버 주소를 입력/수정하는 창.
/// 주소를 비워 두면 서버 연결 해제(로컬 전용)로 저장한다.
/// </summary>
internal sealed class ServerUrlSettingForm : Form
{
    private readonly TextBox _urlTextBox;

    public ServerUrlSettingForm(string currentUrl)
    {
        Text = "UpdateAgent 서버 주소 설정";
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
            Text = "교사 PC의 LabManager 주소를 입력하세요.\n" +
                   "예: http://192.168.0.10:5080\n" +
                   "주소를 비우면 서버 연결을 해제하고 로컬 전용으로 동작합니다.",
        };
        Controls.Add(title);

        _urlTextBox = new TextBox
        {
            Text = currentUrl,
            Bounds = new Rectangle(16, 90, 428, 24),
        };
        Controls.Add(_urlTextBox);

        var cancelButton = new Button
        {
            Text = "취소",
            DialogResult = DialogResult.Cancel,
            Bounds = new Rectangle(196, 132, 120, 34),
        };
        Controls.Add(cancelButton);

        var saveButton = new Button
        {
            Text = "저장",
            DialogResult = DialogResult.OK,
            Bounds = new Rectangle(324, 132, 120, 34),
        };
        Controls.Add(saveButton);
        AcceptButton = saveButton;
        CancelButton = cancelButton;
    }

    /// <summary>입력한 주소(앞뒤 공백 제거). 비어 있으면 서버 연결 해제를 뜻한다.</summary>
    internal string UrlValue => _urlTextBox.Text.Trim();
}
