using WinAutoUpdate.PowerController.Core;
using WinAutoUpdate.PowerController.Core.Models;

namespace WinAutoUpdate.PowerController.Commander;

/// <summary>재시도 버튼/CLI용 실패 원장 영속 사본. 연산별로 덮어쓰지 않고 키를 분리합니다.</summary>
public sealed class FailureJournal
{
    private readonly object _gate = new();
    private readonly string _path;
    private readonly Dictionary<string, FailureEntry> _entries = new();

    public FailureJournal(string path)
    {
        _path = path;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        Load();
    }

    public IReadOnlyList<FailureEntry> Entries
    {
        get { lock (_gate) return _entries.Values.ToList(); }
    }

    public void Record(string ip, string operation, string message, object? payload = null)
    {
        lock (_gate)
        {
            _entries[Key(ip, operation)] = new FailureEntry
            {
                Label = operation,
                Desc = payload is null ? "" : PowerJson.Serialize(payload),
                WorkerKey = ip,
                LastError = message,
                Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
            };
            SaveLocked();
        }
    }

    public void Clear(string ip, string operation)
    {
        lock (_gate)
        {
            if (_entries.Remove(Key(ip, operation))) SaveLocked();
        }
    }

    public void ClearAll()
    {
        lock (_gate)
        {
            _entries.Clear();
            SaveLocked();
        }
    }

    private static string Key(string ip, string operation) => $"{ip}\u001f{operation}";

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var items = PowerJson.Deserialize<List<FailureEntry>>(File.ReadAllText(_path)) ?? [];
            foreach (var item in items)
            {
                if (string.IsNullOrWhiteSpace(item.WorkerKey) || string.IsNullOrWhiteSpace(item.Label)) continue;
                _entries[Key(item.WorkerKey, item.Label)] = item;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void SaveLocked()
    {
        try
        {
            File.WriteAllText(_path, PowerJson.Serialize(_entries.Values.ToList()));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
