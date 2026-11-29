using WinAutoUpdate.PowerController.Core.Models;

namespace WinAutoUpdate.PowerController.Core.Storage;

/// <summary>규칙/설정 JSON 저장소. ACK 전에 동기적으로 기록하고 실패 여부를 bool로 반환합니다.</summary>
public sealed class RuleStore
{
    private readonly object _gate = new();
    private readonly string _path;

    public RuleStore(string path)
    {
        _path = path;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
    }

    public List<ScheduleRule> Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path)) return [];
                return PowerJson.Deserialize<List<ScheduleRule>>(File.ReadAllText(_path)) ?? [];
            }
            catch (IOException) { return []; }
            catch (UnauthorizedAccessException) { return []; }
        }
    }

    public bool Save(IEnumerable<ScheduleRule> rules)
    {
        lock (_gate)
        {
            try
            {
                var temp = _path + ".tmp";
                File.WriteAllText(temp, PowerJson.Serialize(rules.ToList()), System.Text.Encoding.UTF8);
                File.Move(temp, _path, true);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}

public sealed class SettingsStore
{
    private readonly object _gate = new();
    private readonly string _path;

    public SettingsStore(string path)
    {
        _path = path;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
    }

    public PowerTimerSettings Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path)) return new PowerTimerSettings();
                return PowerJson.Deserialize<PowerTimerSettings>(File.ReadAllText(_path)) ?? new PowerTimerSettings();
            }
            catch (IOException) { return new PowerTimerSettings(); }
            catch (UnauthorizedAccessException) { return new PowerTimerSettings(); }
        }
    }

    public bool Save(PowerTimerSettings settings)
    {
        lock (_gate)
        {
            try
            {
                File.WriteAllText(_path, PowerJson.Serialize(settings), System.Text.Encoding.UTF8);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}
