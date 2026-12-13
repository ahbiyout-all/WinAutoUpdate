namespace UpdateAgent.Tests;

/// <summary>
/// 학생용 상태 창의 '업데이트 설정'과 '업데이트 시작'이 분리되었는지 고정한다.
/// 설정 버튼은 시작 없이 설정만 저장하고, 시작 버튼은 저장된 설정 + 복구 확인만으로 시작한다.
/// </summary>
public sealed class AgentDesktopManualOptionsTests
{
    [Fact]
    public void SettingsButton_ConfiguresWithoutStarting()
    {
        var mainWindow = ReadSource("src", "UpdateAgent.Agent.Desktop", "MainWindow.xaml.cs");
        var mainXaml = ReadSource("src", "UpdateAgent.Agent.Desktop", "MainWindow.xaml");

        Assert.Contains(
            "OptionsButton_Click(object sender, RoutedEventArgs e) => _ = ConfigureUpdateSettingsAsync();",
            mainWindow);
        Assert.Contains(
            "StartButton_Click(object sender, RoutedEventArgs e) => _ = StartUpdateAsync();",
            mainWindow);
        Assert.Contains("new ManualUpdateOptionsWindow(teacherPolicy, _manualOptions)", mainWindow);
        // 적용한 설정은 파일에 저장돼 앱을 다시 열어도 유지된다.
        Assert.Contains("_manualOptions = _settingsStore.Load();", mainWindow);
        Assert.Contains("_settingsStore.TrySave(_manualOptions, out var persistError)", mainWindow);
        Assert.Contains("Content=\"업데이트 설정\"", mainXaml);
        Assert.DoesNotContain("수동 업데이트 옵션", mainWindow);
        Assert.DoesNotContain(
            "OptionsButton_Click(object sender, RoutedEventArgs e) => _ = StartUpdateAsync();",
            mainWindow);
    }

    [Fact]
    public void StartFlow_UsesSettingsWithOnlyRecoveryConfirmation()
    {
        var mainWindow = ReadSource("src", "UpdateAgent.Agent.Desktop", "MainWindow.xaml.cs");
        var confirmWindow = ReadSource("src", "UpdateAgent.Agent.Desktop", "UpdateStartConfirmWindow.xaml.cs");
        var confirmXaml = ReadSource("src", "UpdateAgent.Agent.Desktop", "UpdateStartConfirmWindow.xaml");

        // 시작은 저장된 설정을 정책 상한으로 제한한 값만 사용한다(창에서 범위 편집 없음).
        Assert.Contains(
            "var options = savedOptions.LimitTo(teacherPolicy, os);",
            mainWindow);
        Assert.Contains(
            "new UpdateStartConfirmWindow(options, options.CheckRecoveryProgram)",
            mainWindow);
        Assert.Contains("HasAnyUpdateCategory", mainWindow);

        // 확인 창은 복구 프로그램 확인만 다룬다.
        Assert.Contains("MaestroConfirmed => !_recoveryCheckRequired || MaestroCheck.IsChecked == true", confirmWindow);
        Assert.Contains("컴퓨터 복구 프로그램 확인", confirmXaml);
        Assert.DoesNotContain("업데이트 범위", confirmXaml);
    }

    [Fact]
    public void SettingsWindow_HasRecoveryProgramUseCheck()
    {
        var window = ReadSource("src", "UpdateAgent.Agent.Desktop", "ManualUpdateOptionsWindow.xaml.cs");
        var xaml = ReadSource("src", "UpdateAgent.Agent.Desktop", "ManualUpdateOptionsWindow.xaml");

        Assert.Contains("x:Name=\"RecoveryCheck\"", xaml);
        Assert.Contains("컴퓨터 복구 프로그램 확인", xaml);
        Assert.Contains("RecoveryCheck.IsChecked = options.CheckRecoveryProgram;", window);
        Assert.Contains("CheckRecoveryProgram = RecoveryCheck.IsChecked != false,", window);
        // 설정 창 자체는 시작 게이트를 갖지 않는다(확인 없음, 범위 검증만).
        Assert.Contains("HasAnyUpdateCategory", window);
        Assert.DoesNotContain("MaestroCheck", window);
    }

    [Fact]
    public void SettingsWindow_ScopeCheckIsStrengthened()
    {
        var window = ReadSource("src", "UpdateAgent.Agent.Desktop", "ManualUpdateOptionsWindow.xaml.cs");
        var xaml = ReadSource("src", "UpdateAgent.Agent.Desktop", "ManualUpdateOptionsWindow.xaml");

        // 선택 수 실시간 요약 + 전체 선택/해제.
        Assert.Contains("x:Name=\"ScopeSummaryText\"", xaml);
        Assert.Contains("Content=\"전체 선택\"", xaml);
        Assert.Contains("Content=\"전체 해제\"", xaml);
        Assert.Contains("선택된 업데이트 범위: 없음 — 하나 이상 선택해야 합니다.", window);
        Assert.Contains("RefreshScopeSummary();", window);

        // 실제 적용 범위(교사 정책 제한 후)까지 구분해 표시한다.
        Assert.Contains("교사 정책으로 실제 적용되는 범위가 없습니다.", window);
        Assert.Contains("· 실제 적용: {applied}개 (교사 정책 제외 항목 있음)", window);
        Assert.Contains("CountSelectedScopes(raw.LimitTo(_teacherPolicy, _os))", window);

        // 정책이 허용하는 범위만 남기는 단축 동작.
        Assert.Contains("Content=\"정책 허용만 선택\"", xaml);
        Assert.Contains("PolicyAllowedButton_Click", window);

        // 교사 정책에서 제외되는 항목명은 화면에서 바로 알려준다.
        Assert.Contains("(교사 정책 제외)", window);
        Assert.Contains("x:Name=\"PolicyLimitText\"", xaml);
    }

    [Fact]
    public void SettingsWindow_PresetsApplyBeforeTeacherPolicyLimit()
    {
        var window = ReadSource("src", "UpdateAgent.Agent.Desktop", "ManualUpdateOptionsWindow.xaml.cs");

        // 프리셋을 고르면 체크 상태가 그대로 바뀌어야 한다(적용 단계에서 미리 잘라내지 않음).
        Assert.DoesNotContain("var options = source.LimitTo", window);
        Assert.Contains("RefreshPolicyLimitNote();", window);
        // 범위 검증에만 정책 상한 적용 결과를 쓰고, 저장값은 화면 선택 그대로다.
        Assert.Contains("var selected = raw.LimitTo(_teacherPolicy, _os);", window);
        Assert.Contains("SelectedOptions = raw;", window);
        Assert.Contains("Options = raw;", window);
    }

    private static string ReadSource(params string[] parts)
    {
        var root = FindRepositoryRoot();
        var path = Path.Combine(new[] { root }.Concat(parts).ToArray());
        return File.ReadAllText(path);
    }

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Directory.Build.props")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("저장소 루트를 찾지 못했습니다.");
    }
}
