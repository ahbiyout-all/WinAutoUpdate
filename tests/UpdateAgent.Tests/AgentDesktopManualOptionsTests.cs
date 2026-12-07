namespace UpdateAgent.Tests;

/// <summary>
/// 학생용 상태 창의 '수동 업데이트 옵션'과 '업데이트 시작'이 같은 동작을 하지 않도록 고정한다.
/// 옵션 버튼은 시작 없이 옵션만 적용하고, 시작 버튼만 실제 작업을 요청해야 한다.
/// </summary>
public sealed class AgentDesktopManualOptionsTests
{
    [Fact]
    public void OptionsButton_ConfiguresWithoutStarting()
    {
        var mainWindow = ReadSource("src", "UpdateAgent.Agent.Desktop", "MainWindow.xaml.cs");

        Assert.Contains(
            "OptionsButton_Click(object sender, RoutedEventArgs e) => _ = ConfigureManualOptionsAsync();",
            mainWindow);
        Assert.Contains(
            "StartButton_Click(object sender, RoutedEventArgs e) => _ = StartUpdateAsync();",
            mainWindow);
        Assert.Contains("configureOnly: true", mainWindow);
        Assert.DoesNotContain(
            "OptionsButton_Click(object sender, RoutedEventArgs e) => _ = StartUpdateAsync();",
            mainWindow);
    }

    [Fact]
    public void OptionsWindow_ConfigureOnlySkipsMaestroGate()
    {
        var window = ReadSource("src", "UpdateAgent.Agent.Desktop", "ManualUpdateOptionsWindow.xaml.cs");
        var xaml = ReadSource("src", "UpdateAgent.Agent.Desktop", "ManualUpdateOptionsWindow.xaml");

        Assert.Contains("private readonly bool _configureOnly;", window);
        Assert.Contains("if (!_configureOnly && !MaestroConfirmed)", window);
        Assert.Contains("MaestroGroup.Visibility = Visibility.Collapsed", window);
        // 적용 모드에서도 선택한 범주가 없으면 저장하지 않는다.
        Assert.Contains("HasAnyUpdateCategory", window);
        Assert.Contains("x:Name=\"PolicyLimitText\"", xaml);
    }

    [Fact]
    public void OptionsWindow_PresetsApplyBeforeTeacherPolicyLimit()
    {
        var window = ReadSource("src", "UpdateAgent.Agent.Desktop", "ManualUpdateOptionsWindow.xaml.cs");

        // 프리셋을 고르면 체크 상태가 그대로 바뀌어야 한다(적용 단계에서 미리 잘라내지 않음).
        Assert.DoesNotContain("var options = source.LimitTo", window);
        Assert.Contains("RefreshPolicyLimitNote();", window);
        // 실제 시작에만 교사 정책 상한을 적용한다.
        Assert.Contains("var selected = raw.LimitTo(_teacherPolicy, _os);", window);
        Assert.Contains("SelectedOptions = raw;", window);
        Assert.Contains("Options = _configureOnly ? raw : selected;", window);
    }

    [Fact]
    public void OptionsWindow_StartModeKeepsMaestroConfirmation()
    {
        var window = ReadSource("src", "UpdateAgent.Agent.Desktop", "ManualUpdateOptionsWindow.xaml.cs");

        Assert.Contains("MaestroConfirmed => MaestroCheck.IsChecked == true", window);
        Assert.Contains("Title = \"수동 업데이트 시작\";", window);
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
