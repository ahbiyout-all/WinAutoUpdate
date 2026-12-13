using System.IO;
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;

namespace UpdateAgent.Agent.Desktop.Services;

/// <summary>
/// 학생용 앱의 업데이트 설정(범위·동작·복구 프로그램 확인)을 사용자 폴더에 저장한다.
/// 앱을 다시 열어도 이전에 적용한 설정을 그대로 불러오기 위한 저장소다.
/// 파일이 없거나 손상됐으면 null을 돌려 호출자가 기본 프리셋 값을 사용하게 한다.
/// </summary>
public sealed class ManualUpdateSettingsStore
{
    private readonly string _path;
    private readonly object _gate = new();

    public ManualUpdateSettingsStore()
        : this(DefaultPath)
    {
    }

    public ManualUpdateSettingsStore(string path)
    {
        _path = path;
    }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "UpdateAgent",
        "manual-update-settings.json");

    public ManualUpdateOptions? Load()
    {
        try
        {
            if (!File.Exists(_path)) return null;
            var options = UpdateAgentJson.Deserialize<ManualUpdateOptions>(File.ReadAllText(_path));
            return options is null ? null : Normalize(options);
        }
        catch
        {
            // 손상된 설정 파일은 기본값으로 대체한다(앱 시작을 막지 않는다).
            return null;
        }
    }

    public bool TrySave(ManualUpdateOptions options, out string error)
    {
        error = "";
        string? tempPath = null;
        try
        {
            lock (_gate)
            {
                var directory = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                // 상태 창을 여러 개 열어도 임시 파일이 서로 겹치지 않도록 이름을 유일하게 만든다.
                tempPath = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(tempPath, UpdateAgentJson.Serialize(Normalize(options)));
                File.Move(tempPath, _path, overwrite: true);
                tempPath = null;
                return true;
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            if (tempPath is not null)
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); }
                catch { /* 정리 실패는 원본 오류를 가리지 않는다. */ }
            }
        }
    }

    private static ManualUpdateOptions Normalize(ManualUpdateOptions options) =>
        options with
        {
            MaxRebootCount = Math.Clamp(options.MaxRebootCount, 0, 10),
            MaxRecheckCount = Math.Clamp(options.MaxRecheckCount, 0, 10),
        };
}
