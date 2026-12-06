using System.Diagnostics;
using System.IO;
using System.Windows;
using UpdateAgent.Guards;
using UpdateAgent.LabManager.Desktop.Services;

namespace UpdateAgent.LabManager.Desktop;

/// <summary>
/// 교사용 런처. 창을 띄우지 않고 로컬 LabManager 서버를 준비한 뒤
/// Edge/Chrome의 --app= 단독 창 모드로 대시보드를 연다.
/// --monitor 인자를 주면 실시간 작업 현황 모니터만 연다(전용 바로가기용).
/// 서버는 앱 모드 창을 닫아도 계속 실행되어 학생 PC 체크인을 유지한다.
/// </summary>
public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var monitorMode = e.Args.Any(arg =>
            arg.Equals("--monitor", StringComparison.OrdinalIgnoreCase));

        var settings = new DesktopSettings();
        var presetPersistPending = false;

        if (TryParsePortPresetArg(e.Args, out var presetId, out var presetInvalid))
        {
            if (presetInvalid || string.IsNullOrWhiteSpace(presetId))
            {
                ShowError("포트 프리셋 인자 값이 올바르지 않습니다.\n\n예: --preset=class-b");
                Shutdown();
                return;
            }

            if (!LabManagerPortPresets.TryGetById(presetId, out _))
            {
                var available = string.Join(", ", LabManagerPortPresets.All.Select(p => $"{p.Id} ({p.Port})"));
                ShowError($"알 수 없는 포트 프리셋입니다: {presetId}\n\n사용 가능: {available}");
                Shutdown();
                return;
            }

            // 이 실행에만 적용하고, 서버가 실제로 그 포트에서 응답한 뒤에만 저장한다.
            // (미리 저장하면 서버 설정과 어긋난 포트가 이후 실행까지 오염된다.)
            settings.TryApplyPortPreset(presetId, persist: false);
            presetPersistPending = true;
        }

        var server = new LabManagerServer(settings);

        bool ready;
        try
        {
            ready = await server.EnsureRunningAsync();
        }
        catch
        {
            ready = false;
        }

        if (!ready)
        {
            var hint = server.LocalServerExited
                ? "로컬 서버가 시작되지 않았습니다. 설정 파일과 로그를 확인하세요.\n" +
                  "설정: " + Path.Combine(AppContext.BaseDirectory, "appsettings.json") + "\n" +
                  "로그: " + Path.Combine(
                      Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                      "UpdateAgent", "LabManager", "logs")
                : "서버가 실행 중인지 확인한 뒤 다시 실행하세요.";

            ShowError(
                $"LabManager 서버에 연결할 수 없습니다.\n\n주소: {settings.ServerUrl}\n\n{hint}");
            Shutdown();
            return;
        }

        if (presetPersistPending && !settings.Save())
        {
            // 저장 실패가 이번 실행을 막지 않는다. 프리셋은 이번 실행에만 적용된다.
            Debug.WriteLine("[UpdateAgent.LabManager.Desktop] 런처 설정 저장 실패(이번 실행에만 프리셋 적용)");
        }

        var opened = monitorMode
            ? BrowserLauncher.OpenMonitor(settings.MonitorUrl, settings.Window.Width, settings.Window.Height)
            : BrowserLauncher.OpenDashboard(settings.DashboardUrl, settings.Window.Width, settings.Window.Height);

        if (!opened)
        {
            ShowError(
                "대시보드 브라우저 창을 열지 못했습니다.\n\n" +
                "Microsoft Edge 또는 Google Chrome 설치와 실행 권한을 확인한 뒤 다시 실행하세요.");
            Shutdown();
            return;
        }

        // 의도적으로 Stop()을 호출하지 않는다. 서버는 백그라운드에 남는다.
        Shutdown();
    }

    /// <summary>--preset=class-b / --preset class-b / --port-preset=class-b 인수에서 프리셋 ID를 읽는다.</summary>
    internal static bool TryParsePortPresetArg(string[] args, out string? presetId) =>
        TryParsePortPresetArg(args, out presetId, out var invalid) && !invalid;

    /// <summary>
    /// 프리셋 인자가 있으면 true. 값이 없거나 다음 인자가 다른 옵션(--monitor 등)이거나
    /// 서로 다른 프리셋이 반복되면 invalid=true로 구분한다(조용한 무시 방지).
    /// </summary>
    internal static bool TryParsePortPresetArg(string[] args, out string? presetId, out bool invalid)
    {
        presetId = null;
        invalid = false;
        var found = false;
        string? accepted = null;
        var invalidFlag = false;

        void Accept(string? value)
        {
            found = true;
            if (string.IsNullOrWhiteSpace(value))
            {
                invalidFlag = true;
                return;
            }

            if (accepted is null)
            {
                accepted = value;
            }
            else if (!string.Equals(accepted, value, StringComparison.OrdinalIgnoreCase))
            {
                invalidFlag = true;
            }
        }

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.StartsWith("--preset=", StringComparison.OrdinalIgnoreCase))
            {
                Accept(arg["--preset=".Length..]);
            }
            else if (arg.StartsWith("--port-preset=", StringComparison.OrdinalIgnoreCase))
            {
                Accept(arg["--port-preset=".Length..]);
            }
            else if (arg.Equals("--preset", StringComparison.OrdinalIgnoreCase) ||
                     arg.Equals("--port-preset", StringComparison.OrdinalIgnoreCase))
            {
                found = true;
                if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    invalidFlag = true;
                }
                else
                {
                    Accept(args[++i]);
                }
            }
        }

        presetId = accepted;
        invalid = invalidFlag;
        return found;
    }

    private static void ShowError(string message) =>
        MessageBox.Show(message, "UpdateAgent LabManager", MessageBoxButton.OK, MessageBoxImage.Error);
}
