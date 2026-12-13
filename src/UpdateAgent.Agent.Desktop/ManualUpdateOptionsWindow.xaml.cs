using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UpdateAgent.Core.Windows;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Agent.Desktop;

/// <summary>
/// 학생이 다음 업데이트 시작에 쓸 설정을 미리 고르는 창(업데이트 설정).
/// 실제 시작은 저장된 설정을 사용해 별도의 확인 창에서 진행한다.
/// </summary>
public partial class ManualUpdateOptionsWindow : Window
{
    private readonly OsInfo _os;
    private readonly UpdatePolicy _teacherPolicy;
    private readonly Dictionary<CheckBox, string> _scopeBaseContents = new();
    private bool _applyingPreset;

    public ManualUpdateOptions Options { get; private set; } = new();

    /// <summary>정책 제한을 적용하기 전, 화면에서 사용자가 고른 값.</summary>
    public ManualUpdateOptions SelectedOptions { get; private set; } = new();

    public ManualUpdateOptionsWindow(UpdatePolicy teacherPolicy, ManualUpdateOptions? initial = null)
    {
        InitializeComponent();

        foreach (var check in new[]
                 {
                     SecurityCheck, CriticalCheck, ImportantCheck, OptionalCheck,
                     DriversCheck, DefinitionsCheck,
                 })
        {
            _scopeBaseContents[check] = check.Content as string ?? "";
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
            RecoveryCheck.IsChecked = options.CheckRecoveryProgram;
        }
        finally
        {
            _applyingPreset = false;
        }

        SelectPreset(options.PresetId ?? UpdatePolicyPresets.Custom, applyValues: false);
        RefreshPolicyLimitNote();
        RefreshScopeSummary();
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
        if (_applyingPreset) return;
        RefreshPolicyLimitNote();
    }

    /// <summary>항목명에 교사 정책 제외 여부를 함께 표시한다.</summary>
    private void SetPolicyBlockedLabel(CheckBox check, bool blocked)
    {
        if (!_scopeBaseContents.TryGetValue(check, out var baseContent)) return;
        check.Content = blocked ? baseContent + " (교사 정책 제외)" : baseContent;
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

    /// <summary>선택한 범위와 교사 정책을 적용한 실제 적용 범위를 요약 문구에 즉시 반영한다.</summary>
    private void RefreshScopeSummary()
    {
        var raw = BuildSelection();
        var selected = CountSelectedScopes(raw);
        if (selected == 0)
        {
            ScopeSummaryText.Text = "선택된 업데이트 범위: 없음 — 하나 이상 선택해야 합니다.";
            ScopeSummaryText.Foreground = Brushes.Firebrick;
            return;
        }

        var applied = CountSelectedScopes(raw.LimitTo(_teacherPolicy, _os));
        if (applied == 0)
        {
            ScopeSummaryText.Text = $"선택된 범위: {selected}개이나 교사 정책으로 실제 적용되는 범위가 없습니다.";
            ScopeSummaryText.Foreground = Brushes.Firebrick;
        }
        else if (applied < selected)
        {
            ScopeSummaryText.Text = $"선택된 범위: {selected}개 · 실제 적용: {applied}개 (교사 정책 제외 항목 있음)";
            ScopeSummaryText.Foreground = Brushes.Gray;
        }
        else
        {
            ScopeSummaryText.Text = $"선택된 업데이트 범위: {selected}개";
            ScopeSummaryText.Foreground = Brushes.Gray;
        }
    }

    private void PolicyAllowedButton_Click(object sender, RoutedEventArgs e)
    {
        // 범위 체크만 교사 정책 허용 범위로 맞춘다. 재부팅/오버레이 등 나머지 선호는 건드리지 않는다.
        _applyingPreset = true;
        try
        {
            SecurityCheck.IsChecked = _teacherPolicy.IncludeSecurity && SecurityCheck.IsChecked == true;
            CriticalCheck.IsChecked = _teacherPolicy.IncludeCritical && CriticalCheck.IsChecked == true;
            ImportantCheck.IsChecked = _teacherPolicy.IncludeImportant && ImportantCheck.IsChecked == true;
            OptionalCheck.IsChecked = _teacherPolicy.IncludeOptional && OptionalCheck.IsChecked == true;
            DriversCheck.IsChecked = _teacherPolicy.IncludeDrivers && DriversCheck.IsChecked == true;
            DefinitionsCheck.IsChecked = _teacherPolicy.IncludeDefinitionUpdates && DefinitionsCheck.IsChecked == true;
        }
        finally
        {
            _applyingPreset = false;
        }

        ValidationText.Text = "";
        SelectPreset(UpdatePolicyPresets.Custom, applyValues: false);
        RefreshPolicyLimitNote();
        RefreshScopeSummary();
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
        RefreshPolicyLimitNote();
        RefreshScopeSummary();
    }

    /// <summary>선택한 항목 중 교사 정책 때문에 실제 작업에서 빠지는 항목을 알려준다.</summary>
    private void RefreshPolicyLimitNote()
    {
        var selection = BuildSelection();
        SetPolicyBlockedLabel(SecurityCheck, !_teacherPolicy.IncludeSecurity);
        SetPolicyBlockedLabel(CriticalCheck, !_teacherPolicy.IncludeCritical);
        SetPolicyBlockedLabel(ImportantCheck, !_teacherPolicy.IncludeImportant);
        SetPolicyBlockedLabel(OptionalCheck, !_teacherPolicy.IncludeOptional);
        SetPolicyBlockedLabel(DriversCheck, !_teacherPolicy.IncludeDrivers);
        SetPolicyBlockedLabel(DefinitionsCheck, !_teacherPolicy.IncludeDefinitionUpdates);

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
        var raw = BuildSelection();
        var selected = raw.LimitTo(_teacherPolicy, _os);

        if (!selected.HasAnyUpdateCategory)
        {
            ValidationText.Text = raw.HasAnyUpdateCategory
                ? "교사 정책상 이번 작업에 적용할 수 있는 업데이트 범위가 없습니다. 교사에게 정책 변경을 요청하세요."
                : "업데이트 범위를 하나 이상 선택해야 합니다.";
            return;
        }

        // 설정 창에서는 사용자가 고른 값을 그대로 저장한다. 교사 정책 상한은 실제 시작 시 적용한다.
        SelectedOptions = raw;
        Options = raw;
        DialogResult = true;
        Close();
    }
}
