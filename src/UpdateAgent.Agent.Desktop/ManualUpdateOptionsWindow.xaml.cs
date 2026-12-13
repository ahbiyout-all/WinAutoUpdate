using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UpdateAgent.Core.Windows;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Agent.Desktop;

/// <summary>
/// 학생이 다음 업데이트 시작에 쓸 설정을 미리 고르는 창(업데이트 설정).
/// 실제 시작은 저장된 설정을 사용해 별도의 확인 창에서 진행한다.
/// 정책은 서버에서 내리는 명령으로 적용되며, 이 창에서는 정책 제한을 표시하지 않는다.
/// </summary>
public partial class ManualUpdateOptionsWindow : Window
{
    private readonly OsInfo _os;
    private bool _applyingPreset;

    public ManualUpdateOptions Options { get; private set; } = new();

    public ManualUpdateOptionsWindow(ManualUpdateOptions? initial = null)
    {
        InitializeComponent();

        _os = WindowsOsInfoProvider.GetCurrent();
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
            RecheckCountCombo.Items.Add(count);
        }

        PresetCombo.SelectionChanged += PresetCombo_SelectionChanged;
        MaxRebootsCombo.SelectionChanged += DetailChanged;
        RecheckCountCombo.SelectionChanged += DetailChanged;
        foreach (var check in new[]
                 {
                     SecurityCheck, CriticalCheck, ImportantCheck, OptionalCheck,
                     DriversCheck, DefinitionsCheck, FeatureCheck, LatestUpdatesCheck,
                     MicrosoftProductsCheck, OverlayCheck, NoRebootCheck, RecheckCheck,
                 })
        {
            check.Checked += DetailChanged;
            check.Unchecked += DetailChanged;
        }
        OverlayCheck.Checked += OverlayCheck_Changed;
        OverlayCheck.Unchecked += OverlayCheck_Changed;
        NoRebootCheck.Checked += NoRebootCheck_Changed;
        NoRebootCheck.Unchecked += NoRebootCheck_Changed;
        RecheckCheck.Checked += RecheckCheck_Changed;
        RecheckCheck.Unchecked += RecheckCheck_Changed;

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
        RefreshScopeSummary();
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

    /// <summary>기존 선택값을 UI에 그대로 반영한다.</summary>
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
            RecheckCheck.IsChecked = options.RecheckAfterReboot;
            RecheckCountCombo.SelectedItem = options.MaxRecheckCount;
            RecoveryCheck.IsChecked = options.CheckRecoveryProgram;
        }
        finally
        {
            _applyingPreset = false;
        }

        UpdateRebootControlState();
        SelectPreset(options.PresetId ?? UpdatePolicyPresets.Custom, applyValues: false);
        RefreshScopeSummary();
    }

    /// <summary>현재 화면에서 선택한 값을 그대로 모은다.</summary>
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
            RecheckAfterReboot = RecheckCheck.IsChecked == true && NoRebootCheck.IsChecked != true,
            MaxRecheckCount = RecheckCountCombo.SelectedItem is int recheckCount
                ? recheckCount
                : ManualUpdateOptions.DefaultMaxRecheckCount,
            CheckRecoveryProgram = RecoveryCheck.IsChecked != false,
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
    }

    private void NoRebootCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_applyingPreset) return;
        if (NoRebootCheck.IsChecked == true)
        {
            // 재확인은 자동 재부팅을 전제로 하므로 함께 끈다.
            RecheckCheck.IsChecked = false;
        }

        UpdateRebootControlState();
    }

    private void RecheckCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_applyingPreset) return;
        UpdateRebootControlState();
    }

    /// <summary>자동 재부팅이 꺼져 있으면 재확인 선택을 사용할 수 없게 한다.</summary>
    private void UpdateRebootControlState()
    {
        var autoReboot = NoRebootCheck.IsChecked != true;
        if (!autoReboot && RecheckCheck.IsChecked == true)
        {
            RecheckCheck.IsChecked = false;
        }

        RecheckCheck.IsEnabled = autoReboot;
        RecheckCountCombo.IsEnabled = autoReboot && RecheckCheck.IsChecked == true;
    }

    private static int CountSelectedScopes(ManualUpdateOptions options) =>
        (options.IncludeSecurity ? 1 : 0) +
        (options.IncludeCritical ? 1 : 0) +
        (options.IncludeImportant ? 1 : 0) +
        (options.IncludeOptional ? 1 : 0) +
        (options.IncludeDrivers ? 1 : 0) +
        (options.IncludeDefinitionUpdates ? 1 : 0) +
        (options.IncludeFeatureUpdates ? 1 : 0) +
        (options.GetLatestUpdatesImmediately ? 1 : 0);

    /// <summary>선택한 범위 수를 요약 문구에 즉시 반영한다.</summary>
    private void RefreshScopeSummary()
    {
        var selected = CountSelectedScopes(BuildSelection());
        if (selected == 0)
        {
            ScopeSummaryText.Text = "선택된 업데이트 범위: 없음 — 하나 이상 선택해야 합니다.";
            ScopeSummaryText.Foreground = Brushes.Firebrick;
            return;
        }

        ScopeSummaryText.Text = $"선택된 업데이트 범위: {selected}개";
        ScopeSummaryText.Foreground = Brushes.Gray;
    }

    private void SelectAllScopesButton_Click(object sender, RoutedEventArgs e) => SetAllScopes(true);

    private void ClearScopesButton_Click(object sender, RoutedEventArgs e) => SetAllScopes(false);

    private void SetAllScopes(bool value)
    {
        _applyingPreset = true;
        try
        {
            foreach (var check in new[]
                     {
                         SecurityCheck, CriticalCheck, ImportantCheck, OptionalCheck,
                         DriversCheck, DefinitionsCheck, FeatureCheck, LatestUpdatesCheck,
                         MicrosoftProductsCheck,
                     })
            {
                check.IsChecked = value;
            }
        }
        finally
        {
            _applyingPreset = false;
        }

        ValidationText.Text = "";
        SelectPreset(UpdatePolicyPresets.Custom, applyValues: false);
        RefreshScopeSummary();
    }

    private void UpdatePresetHint(string presetId)
    {
        PresetHintText.Text = presetId == UpdatePolicyPresets.Custom
            ? "선택한 항목을 직접 조정합니다. 기능 업데이트는 OS 업그레이드이므로 필요할 때만 선택하세요."
            : UpdatePolicyPresets.All.FirstOrDefault(p => p.Id == presetId)?.Description ?? "";
    }

    private void StartButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = BuildSelection();
        if (!selected.HasAnyUpdateCategory)
        {
            ValidationText.Text = "업데이트 범위를 하나 이상 선택해야 합니다.";
            return;
        }

        Options = selected;
        DialogResult = true;
        Close();
    }
}
