using System.Drawing;
using System.Windows.Forms;
using UpdateAgent.Core.Comms;

namespace UpdateAgent.Tray;

/// <summary>
/// LabManager 서버 주소를 입력/수정하는 창.
/// 주소를 비워 두면 서버 연결 해제(로컬 전용)로 저장한다.
/// 주소가 비어 있으면 같은 교실 네트워크에서 서버를 자동으로 찾는다.
/// </summary>
internal sealed class ServerUrlSettingForm : Form
{
    private readonly TextBox _urlTextBox;
    private readonly Button _discoverButton;
    private readonly CheckBox _includeVirtualCheck;
    private readonly Label _candidateLabel;
    private readonly ComboBox _candidateBox;
    private readonly Label _statusLabel;
    private CancellationTokenSource? _discoveryCts;
    private bool _discoveryInFlight;
    private bool _disposed;

    public ServerUrlSettingForm(string currentUrl)
    {
        Text = "UpdateAgent 서버 주소 설정";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        TopMost = true;
        ClientSize = new Size(520, 336);
        Font = new Font("Malgun Gothic", 10F);

        var title = new Label
        {
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft,
            Bounds = new Rectangle(16, 14, 488, 60),
            Text = "교사 PC의 LabManager 주소를 입력하세요.\n" +
                   "예: http://192.168.0.10:5080\n" +
                   "주소를 비우면 서버 연결을 해제하고 로컬 전용으로 동작합니다.",
        };
        Controls.Add(title);

        _urlTextBox = new TextBox
        {
            Text = currentUrl,
            Bounds = new Rectangle(16, 82, 488, 24),
        };
        Controls.Add(_urlTextBox);

        _discoverButton = new Button
        {
            Text = "같은 교실 서버 자동 찾기",
            Bounds = new Rectangle(16, 114, 220, 34),
        };
        _discoverButton.Click += async (_, _) => await DiscoverAsync();
        Controls.Add(_discoverButton);

        var hint = new Label
        {
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft,
            Bounds = new Rectangle(248, 110, 256, 42),
            Text = "현재 네트워크(서브넷)에서\n5080-5084 포트를 확인합니다.",
        };
        Controls.Add(hint);

        _candidateLabel = new Label
        {
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft,
            Bounds = new Rectangle(16, 154, 488, 18),
            Text = "찾은 서버",
            Visible = false,
        };
        Controls.Add(_candidateLabel);

        _candidateBox = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Bounds = new Rectangle(16, 174, 488, 24),
            Visible = false,
        };
        _candidateBox.SelectedIndexChanged += (_, _) =>
        {
            if (_candidateBox.SelectedItem is CandidateItem item)
            {
                _urlTextBox.Text = item.Candidate.BaseUrl;
            }
        };
        Controls.Add(_candidateBox);

        _statusLabel = new Label
        {
            AutoSize = false,
            TextAlign = ContentAlignment.TopLeft,
            Bounds = new Rectangle(16, 204, 488, 44),
        };
        Controls.Add(_statusLabel);

        // 기본은 끔: 설치된 컴퓨터가 실제로 통신하는 인터페이스만 검색한다.
        // VMware/Hyper-V 같은 가상 어댑터는 스캔 범위를 불필요하게 늘린다.
        _includeVirtualCheck = new CheckBox
        {
            Text = "가상 네트워크 어댑터 서브넷도 검색",
            Bounds = new Rectangle(16, 252, 488, 22),
            Checked = false,
        };
        Controls.Add(_includeVirtualCheck);

        var cancelButton = new Button
        {
            Text = "취소",
            DialogResult = DialogResult.Cancel,
            Bounds = new Rectangle(268, 288, 110, 34),
        };
        Controls.Add(cancelButton);

        var saveButton = new Button
        {
            Text = "저장",
            DialogResult = DialogResult.OK,
            Bounds = new Rectangle(388, 288, 116, 34),
        };
        Controls.Add(saveButton);
        AcceptButton = saveButton;
        CancelButton = cancelButton;

        // 주소가 없는(로컬 전용) PC는 설정 창을 열면 바로 같은 교실 서버를 찾는다.
        Shown += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(currentUrl))
            {
                await DiscoverAsync();
            }
        };
        FormClosed += (_, _) =>
        {
            _disposed = true;
            _discoveryCts?.Cancel();
        };
    }

    /// <summary>입력한 주소(앞뒤 공백 제거). 비어 있으면 서버 연결 해제를 뜻한다.</summary>
    internal string UrlValue => _urlTextBox.Text.Trim();

    private async Task DiscoverAsync()
    {
        if (_disposed || _discoveryInFlight) return;

        _discoveryInFlight = true;
        _discoverButton.Enabled = false;
        _candidateLabel.Visible = false;
        _candidateBox.Visible = false;
        _candidateBox.Items.Clear();
        _statusLabel.ForeColor = SystemColors.ControlText;
        _statusLabel.Text = "같은 교실 네트워크에서 LabManager를 찾는 중...";
        UseWaitCursor = true;

        _discoveryCts?.Dispose();
        var cts = new CancellationTokenSource();
        _discoveryCts = cts;
        try
        {
            var result = await LabManagerDiscovery.DiscoverAsync(
                TryReadConfiguredPort(_urlTextBox.Text),
                cts.Token,
                includeVirtualAdapters: _includeVirtualCheck.Checked);
            if (_disposed || cts.IsCancellationRequested) return;
            ApplyResult(result);
        }
        catch (OperationCanceledException)
        {
            // 창을 닫았거나 새 검색으로 교체됐다.
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                _statusLabel.ForeColor = Color.Firebrick;
                _statusLabel.Text = $"자동 검색에 실패했습니다: {ex.Message}";
            }
        }
        finally
        {
            if (ReferenceEquals(_discoveryCts, cts))
            {
                _discoveryCts = null;
            }
            cts.Dispose();
            _discoveryInFlight = false;
            if (!_disposed)
            {
                _discoverButton.Enabled = true;
                UseWaitCursor = false;
            }
        }
    }

    private void ApplyResult(LabManagerDiscoveryResult result)
    {
        if (result.Candidates.Count == 0)
        {
            _statusLabel.ForeColor = Color.Firebrick;
            _statusLabel.Text = result.ScannedAddressCount == 0
                ? "검색할 수 있는 같은 교실 IPv4 네트워크를 찾지 못했습니다. 주소를 직접 입력하세요."
                : $"같은 교실 네트워크 {result.ScannedAddressCount}개 주소를 확인했지만 " +
                  "LabManager를 찾지 못했습니다. 주소를 직접 입력하세요.";
            if (result.SkippedNetworks.Count > 0)
            {
                _statusLabel.Text += "\n(너무 큰 네트워크는 자동 검색에서 건너뜁니다.)";
            }
            return;
        }

        _candidateBox.BeginUpdate();
        try
        {
            foreach (var candidate in result.Candidates)
            {
                _candidateBox.Items.Add(new CandidateItem(candidate));
            }
        }
        finally
        {
            _candidateBox.EndUpdate();
        }

        _candidateLabel.Visible = true;
        _candidateBox.Visible = true;

        // 이미 설정된 주소가 있으면 그 서버를 먼저 선택한다. 사용자가 검색 중에
        // 직접 입력한 다른 주소는 자동 선택으로 덮어쓰지 않는다.
        var current = _urlTextBox.Text.Trim().TrimEnd('/');
        var selected = current.Length == 0 ? 0 : -1;
        for (var i = 0; i < result.Candidates.Count; i++)
        {
            if (string.Equals(
                result.Candidates[i].BaseUrl.TrimEnd('/'),
                current,
                StringComparison.OrdinalIgnoreCase))
            {
                selected = i;
                break;
            }
        }
        _candidateBox.SelectedIndex = selected;

        _statusLabel.ForeColor = Color.ForestGreen;
        _statusLabel.Text = selected < 0
            ? $"같은 교실에서 서버 {result.Candidates.Count}개를 찾았습니다. 목록에서 선택하거나 현재 주소를 그대로 저장하세요."
            : result.Candidates.Count == 1
                ? "같은 교실에서 서버를 찾았습니다. 저장하면 이 서버로 연결합니다."
                : $"{result.Candidates.Count}개 서버를 찾았습니다. 사용할 서버를 선택하세요.";
    }

    private static int? TryReadConfiguredPort(string value)
    {
        if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri)) return null;
        return uri.IsDefaultPort ? null : uri.Port;
    }

    private sealed class CandidateItem(LabManagerDiscoveryCandidate candidate)
    {
        public LabManagerDiscoveryCandidate Candidate { get; } = candidate;

        public override string ToString() => Candidate.DisplayName;
    }
}
