using System.IO;
using System.Text.Json;
using UpdateAgent.Guards;

namespace UpdateAgent.LabManager.Desktop.Services;

/// <summary>
/// 런처 설정. 서버 주소와 앱 창 크기를 로컬 설정 파일에서 읽는다.
/// </summary>
public sealed class DesktopSettings
{
    private const string DefaultServerUrl = "http://localhost:5080";

    private readonly string _directory;
    private readonly string _settingsPath;

    public DesktopSettings()
    {
        _directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "UpdateAgent",
            "LabManager");
        _settingsPath = Path.Combine(_directory, "desktop-settings.json");
        Load();
    }

    /// <summary>LabManager API 주소.</summary>
    public string ServerUrl { get; set; } = DefaultServerUrl;

    /// <summary>브라우저 앱 모드로 열 대시보드 주소. 로컬 주소는 루프백 IP로 정규화한다.</summary>
    public string DashboardUrl => BuildUrl("/");

    /// <summary>브라우저 앱 모드로 열 실시간 작업 현황 모니터 주소.</summary>
    public string MonitorUrl => BuildUrl("/monitor.html");

    private string BuildUrl(string path) =>
        UrlGuard.CombineLabManagerUrl(ServerUrl, path) ?? DefaultServerUrl;

    /// <summary>앱 모드 창 크기.</summary>
    public WindowPlacement Window { get; set; } = new();

    /// <summary>현재 서버 주소의 포트가 프리셋이면 그 프리셋을 돌려준다.</summary>
    public LabManagerPortPreset? CurrentPortPreset =>
        UrlGuard.IsHttpUrl(ServerUrl, out var uri) && uri is not null &&
        LabManagerPortPresets.TryGetByPort(uri.Port, out var preset)
            ? preset
            : null;

    /// <summary>
    /// 프리셋 ID로 서버 주소의 포트만 바꿔 적용한다(호스트와 경로는 유지).
    /// 알 수 없는 프리셋이면 false를 돌려주고 기존 설정을 바꾸지 않는다.
    /// </summary>
    public bool TryApplyPortPreset(string? presetId, bool persist = true)
    {
        if (!LabManagerPortPresets.TryGetById(presetId, out var preset)) return false;
        if (!UrlGuard.IsHttpUrl(ServerUrl, out var uri) || uri is null) return false;

        var builder = new UriBuilder(uri) { Port = preset.Port };
        ServerUrl = builder.Uri.GetLeftPart(UriPartial.Authority) +
                    (uri.AbsolutePath == "/" ? string.Empty : uri.AbsolutePath) +
                    builder.Uri.Query + builder.Uri.Fragment;
        if (persist) Save();
        return true;
    }

    /// <summary>현재 설정을 로컬 설정 파일에 원자적으로 저장한다. 실패하면 false를 돌려준다.</summary>
    public bool Save()
    {
        var temp = _settingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(_directory);
            var dto = new SettingsDto { ServerUrl = ServerUrl, Window = Window };
            var json = JsonSerializer.Serialize(dto, JsonOptions);
            File.WriteAllText(temp, json);
            File.Move(temp, _settingsPath, true);
            return true;
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            return false;
        }
    }

    public bool IsLocalServer
    {
        get
        {
            if (!UrlGuard.IsHttpUrl(ServerUrl, out var uri) || uri is null) return false;
            return UrlGuard.IsLoopbackHost(uri.Host);
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_settingsPath))
            {
                return;
            }

            var dto = JsonSerializer.Deserialize<SettingsDto>(
                File.ReadAllText(_settingsPath), JsonOptions);
            if (dto is null)
            {
                return;
            }

            // 잘못된 주소는 앱 모드 창에서 임의 사이트를 여는 경로가 되므로 무시한다.
            if (UrlGuard.IsSafeLabManagerUrl(dto.ServerUrl))
            {
                ServerUrl = dto.ServerUrl;
            }

            var requested = dto.Window ?? new WindowPlacement();
            var size = WindowSizeGuard.Normalize(requested.Width, requested.Height);
            Window = new WindowPlacement { Width = size.Width, Height = size.Height };
        }
        catch
        {
            // 손상된 설정은 기본값으로 대체한다.
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private sealed class SettingsDto
    {
        public string ServerUrl { get; set; } = DefaultServerUrl;
        public WindowPlacement? Window { get; set; }
    }
}

/// <summary>앱 모드 창 크기.</summary>
public sealed class WindowPlacement
{
    public double Width { get; set; } = 1320;
    public double Height { get; set; } = 820;
}
