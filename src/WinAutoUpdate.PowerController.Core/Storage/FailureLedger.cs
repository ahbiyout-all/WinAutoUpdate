using System.Collections.Concurrent;
using WinAutoUpdate.PowerController.Core.Models;

namespace WinAutoUpdate.PowerController.Core.Storage;

/// <summary>
/// 실패 원장 {ip: {operation: entry}}를 스레드 안전하게 관리합니다(11회 감사).
/// 같은 PC의 이종 명령 실패가 서로 덮어써지지 않고, UI/코디네이터가 동시에 접근해도 안전합니다.
/// </summary>
public sealed class FailureLedger
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Dictionary<string, FailureEntry>> _entries = new();

    public void Record(string ip, string operation, FailureEntry entry)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(ip, out var bucket))
                _entries[ip] = bucket = new Dictionary<string, FailureEntry>();
            bucket[operation] = entry;
        }
    }

    public void Clear(string ip, params string[] operations)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(ip, out var bucket)) return;
            foreach (var operation in operations) bucket.Remove(operation);
            if (bucket.Count == 0) _entries.Remove(ip);
        }
    }

    public void RemoveHost(string ip)
    {
        lock (_gate) { _entries.Remove(ip); }
    }

    public IReadOnlyList<string> FailedHosts()
    {
        lock (_gate)
        {
            return _entries.Where(kv => kv.Value.Values.Any(e => e.Label != "Poll Status"))
                .Select(kv => kv.Key).OrderBy(ip => ip, StringComparer.Ordinal).ToList();
        }
    }

    public Dictionary<string, List<FailureEntry>> GroupByOperation(IEnumerable<string>? hosts = null)
    {
        lock (_gate)
        {
            var result = new Dictionary<string, List<FailureEntry>>();
            foreach (var ip in hosts ?? _entries.Keys)
            {
                if (!_entries.TryGetValue(ip, out var bucket)) continue;
                foreach (var entry in bucket.Values.Where(e => e.Label != "Poll Status"))
                {
                    var key = string.IsNullOrWhiteSpace(entry.WorkerKey) ? entry.Label : entry.WorkerKey;
                    if (!result.TryGetValue(key, out var list)) result[key] = list = new List<FailureEntry>();
                    if (!list.Any(e => e.Label == entry.Label)) list.Add(entry);
                }
            }
            return result;
        }
    }
}
