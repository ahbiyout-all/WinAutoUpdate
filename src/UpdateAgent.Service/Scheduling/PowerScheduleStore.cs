using System.Text.Json;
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
        }
        catch (Exception)
        {
            // 경로/권한 오류는 파일을 건드리지 않고 빈 규칙으로 시작한다.
            return;
        }

        try
        {
            // 한 개의 잘못된 규칙 때문에 예약 전체를 잃거나 서비스 기동이 실패하지 않도록
            // 복원 경로에서는 유효한 항목만 유지한다.
            var loaded = UpdateAgentJson.Deserialize<List<PowerScheduleRule>>(File.ReadAllText(path));
            if (loaded is not null) _rules = PowerScheduleRules.Validate(loaded, out _, tolerant: true);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            // 실제로 손상된 JSON만 격리한다. 다음 저장에서 정상 파일로 덮어쓴다.
            QuarantineCorruptedFile();
            _rules = [];
        }
        catch (Exception)
        {
            // 백신/백업이 파일을 잠깐 잡는 등 일시적 IO 오류는 원본을 보존하고 다음 기동에서 재시도한다.
            _rules = [];
        }
    }

    private void QuarantineCorruptedFile()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var target = _path + ".bad";
            // 이전 격리본을 덮어쓰지 않는다.
            if (File.Exists(target)) target = $"{_path}.bad.{DateTime.UtcNow.Ticks}.{Guid.NewGuid():N}";
            File.Move(_path, target, false);
        }
        catch (Exception) { /* 격리 실패는 시작을 막지 않는다. */ }
    }

    public IReadOnlyList<PowerScheduleRule> Rules
    {
        get { lock (_gate) return _rules.ToList(); }
    }

    /// <summary>같은 ID는 갱신(upsert)하고, 실제로 반영된 건수를 반환한다(저장 실패 시 0).</summary>
    public int Apply(IEnumerable<PowerScheduleRule> rules, bool overwrite) =>
        TryApply(rules, overwrite, out var changed) ? changed : 0;

    /// <summary>저장 성공 여부와 실제 변경 건수를 분리해 반환한다(결과 ACK용).</summary>
    public bool TryApply(IEnumerable<PowerScheduleRule> rules, bool overwrite, out int changed)
    {
        changed = 0;
        var validated = PowerScheduleRules.Validate(rules, out _);
        if (validated.Count == 0) return false;

        lock (_gate)
        {
            var previous = _rules;
            var previousById = new Dictionary<string, PowerScheduleRule>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in previous) previousById[item.Id] = item;

            var next = new List<PowerScheduleRule>(overwrite
                ? validated.Count
                : previous.Count + validated.Count);
            if (!overwrite) next.AddRange(previous);

            foreach (var incoming in validated)
            {
                previousById.TryGetValue(incoming.Id, out var existing);
                if (existing is not null &&
                    incoming.Type.Equals("interval", StringComparison.Ordinal) &&
                    incoming.CreatedAtWasGenerated)
                {
                    // 와이어에 created_at이 없는 interval 규칙을 재전송하면 매번 새 위상이
                    // 생성된다. 기존 생성 시각을 승계해 발화 슬롯이 초기화되지 않게 한다.
                    incoming.CreatedAt = existing.CreatedAt;
                    incoming.CreatedAtWasGenerated = false;
                }
                InheritExecutionState(incoming, existing);

                if (overwrite)
                {
                    next.Add(incoming);
                    if (existing is null || FingerprintChanged(existing, incoming) ||
                        existing.IsActive != incoming.IsActive) changed++;
                    continue;
                }

                if (existing is null)
                {
                    next.Add(incoming);
                    changed++;
                    continue;
                }

                var index = next.FindIndex(item =>
                    item.Id.Equals(incoming.Id, StringComparison.OrdinalIgnoreCase));
                // 지문이 같아도 IsActive 토글은 적용해야 한다. 지문은 실행 상태를 제외하므로
                // 끄기/켜기만 바뀐 규칙이 여기서 버려지면 병합 경로에서 토글이 무시된다.
                if (!FingerprintChanged(next[index], incoming) &&
                    next[index].IsActive == incoming.IsActive) continue; // 내용이 같으면 멱등 무시

                InheritExecutionState(incoming, next[index]);
                next[index] = incoming;
                changed++;
            }

            if (overwrite)
            {
                changed += previous.Count(item => !validated.Any(candidate =>
                    candidate.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase)));
            }

            // 내용이 같아도 디스크 상태까지 같다고 가정하지 않는다. 이전 저장 실패로 롤백했거나
            // 파일이 외부에서 삭제된 경우 변경 0건이어도 다시 써야 재시작 후 규칙이 살아남는다.
            _rules = next;
            if (!PersistLocked())
            {
                _rules = previous;
                changed = 0;
                return false;
            }
            return true;
        }
    }

    private static bool ScheduleChanged(PowerScheduleRule existing, PowerScheduleRule incoming) =>
        !string.Equals(existing.Type, incoming.Type, StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(existing.Mode, incoming.Mode, StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(existing.Time, incoming.Time, StringComparison.OrdinalIgnoreCase) ||
        !existing.Days.SequenceEqual(incoming.Days) ||
        existing.IntervalMinutes != incoming.IntervalMinutes;

    private static bool FingerprintChanged(PowerScheduleRule existing, PowerScheduleRule incoming) =>
        !PowerScheduleRules.Fingerprint(existing).Equals(
            PowerScheduleRules.Fingerprint(incoming), StringComparison.Ordinal);

    private static void InheritExecutionState(PowerScheduleRule incoming, PowerScheduleRule? existing)
    {
        if (existing is null) return;
        if (string.IsNullOrWhiteSpace(incoming.FiredSlot)) incoming.FiredSlot = existing.FiredSlot;
        if (string.IsNullOrWhiteSpace(incoming.LastExecuted)) incoming.LastExecuted = existing.LastExecuted;

        // interval 위상(created_at)이 바뀌면 이전 슬롯 번호는 의미가 없으므로 폐기한다.
        if (incoming.Type.Equals("interval", StringComparison.Ordinal) &&
            !string.Equals(incoming.CreatedAt, existing.CreatedAt, StringComparison.Ordinal))
        {
            incoming.FiredSlot = "";
        }

        // 실행 스케줄(Type/Mode/Time/Days/IntervalMinutes) 자체가 바뀌면 이전 슬롯은
        // 새 규칙과 맞지 않으므로 정리한다. 라벨처럼 실행에 영향 없는 필드 변경은 제외한다.
        if (ScheduleChanged(existing, incoming)) incoming.FiredSlot = "";

        // 이미 발화한 once 규칙을 재전송으로 되살리지 않는다(초기화는 Clear 후 재등록).
        if (existing.Type.Equals("once", StringComparison.Ordinal) &&
            !existing.IsActive && !string.IsNullOrWhiteSpace(incoming.FiredSlot))
        {
            incoming.IsActive = false;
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

    /// <summary>실행 확정 상태를 저장한다. 저장 실패 시 메모리 변경도 되돌린다.</summary>
    public bool MarkExecuted(string id, bool deactivate, string slot)
    {
        lock (_gate)
        {
            var rule = _rules.FirstOrDefault(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (rule is null) return false;

            var previousSlot = rule.FiredSlot;
            var previousLast = rule.LastExecuted;
            var previousActive = rule.IsActive;
            rule.FiredSlot = slot;
            rule.LastExecuted = UtcClock.FormatNow();
            if (deactivate) rule.IsActive = false;

            if (!PersistLocked())
            {
                rule.FiredSlot = previousSlot;
                rule.LastExecuted = previousLast;
                rule.IsActive = previousActive;
                return false;
            }
            return true;
        }
    }

    /// <summary>
    /// 전원 동작 실행 자체가 실패했을 때만 슬롯을 되돌린다. 이미 예약에 성공한 슬롯은
    /// 중복 종료를 막기 위해 유지해야 하므로 현재 슬롯이 일치할 때만 해제한다.
    /// </summary>
    public bool ReleaseSlot(string id, string slot, bool reactivate)
    {
        lock (_gate)
        {
            var rule = _rules.FirstOrDefault(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (rule is null ||
                !string.Equals(rule.FiredSlot, slot, StringComparison.OrdinalIgnoreCase)) return false;

            var previousSlot = rule.FiredSlot;
            var previousActive = rule.IsActive;
            rule.FiredSlot = "";
            if (reactivate) rule.IsActive = true;

            if (!PersistLocked())
            {
                rule.FiredSlot = previousSlot;
                rule.IsActive = previousActive;
                return false;
            }
            return true;
        }
    }

    private bool PersistLocked()
    {
        var temp = _path + ".tmp";
        try
        {
            File.WriteAllText(temp, UpdateAgentJson.Serialize(_rules), System.Text.Encoding.UTF8);
            File.Move(temp, _path, true);
            return true;
        }
        catch (Exception)
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception) { /* 임시 파일 정리 실패는 무시한다. */ }
            return false;
        }
    }
}
