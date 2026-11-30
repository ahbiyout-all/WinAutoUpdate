using UpdateAgent.Guards;
using UpdateAgent.Shared;
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;

namespace UpdateAgent.Service.Scheduling;

/// <summary>
/// 체크인으로 전달받은 예약 규칙을 메모리와 디스크에 보관한다.
/// 저장 실패 시 메모리 상태를 롤백해 "저장 후 ACK" 규칙을 유지한다.
/// </summary>
public sealed class PowerScheduleStore
{
    private readonly object _gate = new();
    private readonly string _path;
    private List<PowerScheduleRule> _rules = [];

    public PowerScheduleStore()
        : this(Path.Combine(UpdateAgentConstants.DataDirectory, "power-schedule.json"))
    {
    }

    internal PowerScheduleStore(string path)
    {
        _path = path;
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            if (!File.Exists(path)) return;

            var loaded = UpdateAgentJson.Deserialize<List<PowerScheduleRule>>(File.ReadAllText(path));
            if (loaded is not null) _rules = PowerScheduleRules.Validate(loaded, out _);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public IReadOnlyList<PowerScheduleRule> Rules
    {
        get { lock (_gate) return _rules.ToList(); }
    }

    public bool Apply(IEnumerable<PowerScheduleRule> rules, bool overwrite)
    {
        var validated = PowerScheduleRules.Validate(rules, out _);
        if (validated.Count == 0) return false;

        lock (_gate)
        {
            var previous = _rules;
            _rules = overwrite
                ? validated
                : [.. previous, .. validated.Where(rule =>
                    !previous.Any(existing => existing.Id.Equals(rule.Id, StringComparison.OrdinalIgnoreCase)))];

            if (!PersistLocked())
            {
                _rules = previous;
                return false;
            }
            return true;
        }
    }

    public bool Clear()
    {
        lock (_gate)
        {
            var previous = _rules;
            _rules = [];
            if (!PersistLocked())
            {
                _rules = previous;
                return false;
            }
            return true;
        }
    }

    public void MarkExecuted(string id, bool deactivate)
    {
        lock (_gate)
        {
            var rule = _rules.FirstOrDefault(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (rule is null) return;
            rule.LastExecuted = UtcClock.FormatNow();
            if (deactivate) rule.IsActive = false;
            PersistLocked();
        }
    }

    private bool PersistLocked()
    {
        try
        {
            var temp = _path + ".tmp";
            File.WriteAllText(temp, UpdateAgentJson.Serialize(_rules), System.Text.Encoding.UTF8);
            File.Move(temp, _path, true);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
