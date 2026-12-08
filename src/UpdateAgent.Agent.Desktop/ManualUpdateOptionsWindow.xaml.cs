using System.Windows;
using System.Windows.Controls;
using UpdateAgent.Core.Windows;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Agent.Desktop;

/// <summary>학생이 수동 업데이트를 시작하기 전 프리셋과 세부 옵션을 고르는 창.</summary>
public partial class ManualUpdateOptionsWindow : Window
{
    private readonly OsInfo _os;
    private readonly UpdatePolicy _teacherPolicy;
    private bool _applyingPreset;

    public ManualUpdateOptions Options { get; private set; } = new();

    /// <summary>정책 제한을 적용하기 전, 화면에서 사용자가 고른 값.</summary>
    public ManualUpdateOptions SelectedOptions { get; private set; } = new();

    public bool MaestroConfirmed => MaestroCheck.IsChecked == true;

    private readonly bool _configureOnly;

    public ManualUpdateOptionsWindow(UpdatePolicy teacherPolicy, bool configureOnly = false, ManualUpdateOptions? initial = null)
    {
        InitializeComponent();
        _configureOnly = configureOnly;
        if (_configureOnly)
        {
            StartButton.Content = "적용";
            MaestroGroup.Visibility = Visibility.Collapsed;
        }
        else
        {
            Title = "수동 업데이트 시작";
        }

        _os = WindowsOsInfoProvider.GetCurrent();
        _teacherPolicy = teacherPolicy.SanitizeFor(_os);
        OsText.Text = $"이 PC: {_os.SupportSummary}";

        OverlayModeCombo.Items.Add(new ComboBoxItem
        {
            Content = "전체 화면 잠금 (마우스·키보드 차단)",
            Tag = OverlayMode.FullOverlay,
        });
        OverlayModeCombo.Items.Add(new ComboBoxItem
        {
            Content = "오른쪽 위 알림판 (입력 사용 가능)",
            Tag = OverlayMode.NotificationPanel,
        });
        OverlayModeCombo.SelectedIndex = 0;

        if (!_os.SupportsOverlay)
        {
            OverlayCheck.IsEnabled = false;
            OverlayCheck.ToolTip = "Server Core에는 업데이트 화면을 표시할 수 없습니다.";
            OverlayModeCombo.IsEnabled = false;
        }

        PresetCombo.Items.Add(new ComboBoxItem
        {
            Content = "사용자 설정",
            Tag = UpdatePolicyPresets.Custom,
        });
        foreach (var preset in UpdatePolicyPresets.All)
        {
            PresetCombo.Items.Add(new ComboBoxItem { Content = preset.Label, Tag = preset.Id });
        }

        for (var count = 0; count <= 10; count++)
        {
            MaxRebootsCombo.Items.Add(count);
        }

        PresetCombo.SelectionChanged += PresetCombo_SelectionChanged;
        MaxRebootsCombo.SelectionChanged += DetailChanged;
        foreach (var check in new[]
                 {
                     SecurityCheck, CriticalCheck, ImportantCheck, OptionalCheck,
                     DriversCheck, DefinitionsCheck, FeatureCheck, LatestUpdatesCheck,
                     MicrosoftProductsCheck, OverlayCheck, NoRebootCheck,
                 })
        {
            check.Checked += DetailChanged;
            check.Unchecked += DetailChanged;
        }
        OverlayCheck.Checked += OverlayCheck_Changed;
        OverlayCheck.Unchecked += OverlayCheck_Changed;
        MaestroCheck.Checked += (_, _) => ValidationText.Text = "";

        if (initial is not null)
        {
            ApplyOptions(initial);
        }
        else
        {
            SelectPreset(UpdatePolicyPresets.Standard);
        }
    }

    private void PresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_applyingPreset) return;
        // 프리셋을 다시 고르면 이전에 띄운 범위 오류 문구를 지운다.
        ValidationText.Text = "";
        if (PresetCombo.SelectedItem is ComboBoxItem { Tag: string presetId })
        {
            // 체크박스 변경 이벤트가 "사용자 설정"으로 되돌리지 않도록 값 적용 동안 잠근다.
            _applyingPreset = true;
            try
            {
                ApplyPresetValues(presetId);
            }
            finally
            {
                _applyingPreset = false;
            }
        }
    }

    private void DetailChanged(object sender, RoutedEventArgs e)
    {
        if (_applyingPreset) return;
        ValidationText.Text = "";
        SelectPreset(UpdatePolicyPresets.Custom, applyValues: false);
        RefreshPolicyLimitNote();
    }

    private void SelectPreset(string presetId, bool applyValues = true)
    {
        _applyingPreset = true;
        try
        {
            for (var i = 0; i < PresetCombo.Items.Count; i++)
            {
                if (PresetCombo.Items[i] is ComboBoxItem { Tag: string id } && id == presetId)
                {
                    PresetCombo.SelectedIndex = i;
                    break;
                }
            }

            if (applyValues)
            {
                ApplyPresetValues(presetId);
            }
            else
            {
                UpdatePresetHint(presetId);
            }
        }
        finally
        {
            _applyingPreset = false;
        }
    }

    private void ApplyPresetValues(string presetId)
    {
        ApplyOptions(ManualUpdateOptions.FromPreset(presetId, _os));
    }

    /// <summary>
    /// 기존 선택값을 UI에 반영한다. 교사 정책 제한은 여기서 잘라내지 않고,
    /// 실제 작업을 시작할 때만 적용한다(프리셋을 골랐을 때 체크 상태가 그대로 보이도록).
    /// </summary>
    private void ApplyOptions(ManualUpdateOptions options)
    {
        _applyingPreset = true;
        try
        {
            SecurityCheck.IsChecked = options.IncludeSecurity;
            CriticalCheck.IsChecked = options.IncludeCritical;
            ImportantCheck.IsChecked = options.IncludeImportant;
            OptionalCheck.IsChecked = options.IncludeOptional;
            DriversCheck.IsChecked = options.IncludeDrivers;
            DefinitionsCheck.IsChecked = options.IncludeDefinitionUpdates;
            FeatureCheck.IsChecked = options.IncludeFeatureUpdates;
            LatestUpdatesCheck.IsChecked = options.GetLatestUpdatesImmediately;
            MicrosoftProductsCheck.IsChecked = options.ReceiveOtherMicrosoftProductUpdates;
            OverlayCheck.IsChecked = options.OverlayEnabled && _os.SupportsOverlay;
            SelectOverlayMode(options.OverlayMode);
            NoRebootCheck.IsChecked = options.PreventAutomaticReboot;
            MaxRebootsCombo.SelectedItem = options.MaxRebootCount;
        }
        finally
        {
            _applyingPreset = false;
        }

        SelectPreset(options.PresetId ?? UpdatePolicyPresets.Custom, applyValues: false);
        RefreshPolicyLimitNote();
    }

    /// <summary>현재 화면에서 선택한 값을 그대로 모은다(교사 정책 제한 전).</summary>
    private ManualUpdateOptions BuildSelection() =>
        new()
        {
            PresetId = (PresetCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? UpdatePolicyPresets.Custom,
            IncludeSecurity = SecurityCheck.IsChecked == true,
            IncludeCritical = CriticalCheck.IsChecked == true,
            IncludeImportant = ImportantCheck.IsChecked == true,
            IncludeOptional = OptionalCheck.IsChecked == true,
            IncludeDrivers = DriversCheck.IsChecked == true,
            IncludeDefinitionUpdates = DefinitionsCheck.IsChecked == true,
            IncludeFeatureUpdates = FeatureCheck.IsChecked == true,
            GetLatestUpdatesImmediately = LatestUpdatesCheck.IsChecked == true,
            ReceiveOtherMicrosoftProductUpdates = MicrosoftProductsCheck.IsChecked == true,
            OverlayEnabled = OverlayCheck.IsChecked == true && _os.SupportsOverlay,
            OverlayMode = OverlayCheck.IsChecked == true ? SelectedOverlayMode : OverlayMode.Hidden,
            PreventAutomaticReboot = NoRebootCheck.IsChecked == true,
            MaxRebootCount = MaxRebootsCombo.SelectedItem is int count ? count : 5,
        };

    private OverlayMode SelectedOverlayMode =>
        (OverlayModeCombo.SelectedItem as ComboBoxItem)?.Tag is OverlayMode mode
            ? mode
            : OverlayMode.FullOverlay;

    private void SelectOverlayMode(OverlayMode mode)
    {
        for (var i = 0; i < OverlayModeCombo.Items.Count; i++)
        {
            if (OverlayModeCombo.Items[i] is ComboBoxItem { Tag: OverlayMode candidate } &&
                candidate == mode)
            {
                OverlayModeCombo.SelectedIndex = i;
                return;
            }
        }

        OverlayModeCombo.SelectedIndex = 0;
    }

    private void OverlayCheck_Changed(object sender, RoutedEventArgs e)
    {
        // 화면 표시를 끄면 표시 방식 선택도 함께 비활성화한다.
        OverlayModeCombo.IsEnabled = OverlayCheck.IsChecked == true && _os.SupportsOverlay;
        if (_applyingPreset) return;
        RefreshPolicyLimitNote();
    }

    /// <summary>선택한 항목 중 교사 정책 때문에 실제 작업에서 빠지는 항목을 알려준다.</summary>
    private void RefreshPolicyLimitNote()
    {
        var selection = BuildSelection();
        var blocked = new List<string>();
        if (selection.IncludeOptional && !_teacherPolicy.IncludeOptional) blocked.Add("선택적 업데이트");
        if (selection.IncludeDrivers && !_teacherPolicy.IncludeDrivers) blocked.Add("드라이버");
        if (selection.IncludeDefinitionUpdates && !_teacherPolicy.IncludeDefinitionUpdates)
            blocked.Add("Defender 정의 업데이트");
        if (selection.OverlayEnabled && !_teacherPolicy.OverlayEnabled)
            blocked.Add("업데이트 중 화면 표시");
        if (!selection.PreventAutomaticReboot && selection.MaxRebootCount > _teacherPolicy.MaxRebootCount)
            blocked.Add($"최대 재부팅 {_teacherPolicy.MaxRebootCount}회");

        if (blocked.Count == 0)
        {
            PolicyLimitText.Text = "";
            PolicyLimitText.Visibility = Visibility.Collapsed;
            return;
        }

        PolicyLimitText.Text =
            $"교사 정책 제한: {string.Join(", ", blocked)} 항목은 선택해도 실제 작업에서 제외됩니다.";
        PolicyLimitText.Visibility = Visibility.Visible;
    }

    private void UpdatePresetHint(string presetId)
    {
        PresetHintText.Text = presetId == UpdatePolicyPresets.Custom
            ? "선택한 항목을 직접 조정합니다. 기능 업데이트는 OS 업그레이드이므로 필요할 때만 선택하세요."
            : UpdatePolicyPresets.All.FirstOrDefault(p => p.Id == presetId)?.Description ?? "";
    }

    private void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_configureOnly && !MaestroConfirmed)
        {
            ValidationText.Text = "Maestro 복원 보호를 수동 복구/해제로 전환하고 확인해야 합니다.";
            return;
        }

        var raw = BuildSelection();
        var selected = raw.LimitTo(_teacherPolicy, _os);

        if (!selected.HasAnyUpdateCategory)
        {
            ValidationText.Text = raw.HasAnyUpdateCategory
                ? "교사 정책상 이번 작업에 적용할 수 있는 업데이트 범위가 없습니다. 교사에게 정책 변경을 요청하세요."
                : "업데이트 범위를 하나 이상 선택해야 합니다.";
            return;
        }

        // 옵션 적용 모드에서는 사용자가 고른 값을 그대로 저장해 다음 시작 창에 미리 채운다.
        // 실제 '업데이트 시작'에서는 교사 정책 상한을 적용한 값만 서비스로 보낸다.
        SelectedOptions = raw;
        Options = _configureOnly ? raw : selected;
        DialogResult = true;
        Close();
    }
}
