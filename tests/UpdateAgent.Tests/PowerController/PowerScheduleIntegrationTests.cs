using UpdateAgent.Service.Scheduling;
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;
using WinAutoUpdate.PowerController.Core.Data;
using WinAutoUpdate.PowerController.Core.Models;

namespace UpdateAgent.Tests.PowerController;

/// <summary>
/// PowerController에서 선별한 예약 전원 기능이 WinAutoUpdate 체크인 모델에서
/// 안전하게 동작하는지 검증한다.
/// </summary>
public class PowerScheduleIntegrationTests
{
    [Fact]
    public void Validation_Rejects_Session_Only_Modes_But_Accepts_Shutdown_And_Reboot()
    {
        var rejected = PowerScheduleRules.Validate(
            [Rule("shutdown"), Rule("lock"), Rule("alarm")], out var error);

        Assert.Empty(rejected);
        Assert.Contains("지원하지 않는 전원 동작", error);

        var accepted = PowerScheduleRules.Validate(
            [Rule("shutdown"), Rule("reboot")], out var acceptedError);

        Assert.Equal(2, accepted.Count);
        Assert.Equal("", acceptedError);
        Assert.All(accepted, rule => Assert.True(PowerScheduleRules.IsAllowedMode(rule.Mode)));
    }

    [Fact]
    public void Validation_Normalizes_Wire_Fields_And_Drops_PreCommand()
    {
        var rule = Rule("shutdown");
        rule.Type = "weekly";
        rule.Time = " 18:30 ";
        rule.Days = [-1, 1, 1, 7, 3];
        rule.GracePeriodSec = 99999;
        rule.PreCommand = "cmd.exe /c dangerous";

        var validated = PowerScheduleRules.Validate([rule], out var error);

        Assert.Equal("", error);
        var result = Assert.Single(validated);
        Assert.Equal("18:30", result.Time);
        Assert.Equal(new[] { 1, 3 }, result.Days);
        Assert.Equal(3600, result.GracePeriodSec);
        Assert.Equal("", result.PreCommand);
        Assert.False(string.IsNullOrWhiteSpace(result.CreatedAt));
    }

    [Fact]
    public void Validation_Rejects_Invalid_Time_And_Too_Many_Rules()
    {
        var badTime = Rule("shutdown");
        badTime.Time = "25:99";
        Assert.Empty(PowerScheduleRules.Validate([badTime], out var timeError));
        Assert.Contains("잘못된 예약 시각", timeError);

        var many = Enumerable.Range(0, PowerScheduleRules.MaxRules + 1)
            .Select(index => { var rule = Rule("reboot"); rule.Label = $"rule-{index}"; return rule; });
        Assert.Empty(PowerScheduleRules.Validate(many, out var countError));
        Assert.Contains("최대", countError);
    }

    [Fact]
    public void Validation_Truncates_Oversized_Wire_Text()
    {
        var rule = Rule("shutdown");
        rule.Id = new string('i', 5000);
        rule.Label = new string('l', 5000);
        rule.WarningMessage = new string('w', 5000);

        var validated = PowerScheduleRules.Validate([rule], out var error);

        Assert.Equal("", error);
        var result = Assert.Single(validated);
        Assert.Equal(128, result.Id.Length);
        Assert.Equal(128, result.Label.Length);
        Assert.Equal(512, result.WarningMessage.Length);
    }

    [Fact]
    public void Validation_Uses_Legacy_IntervalMin_When_IntervalMinutes_Is_Missing()
    {
        var rule = Rule("shutdown");
        rule.Type = "interval";
        rule.IntervalMinutes = 0;
        rule.IntervalMin = 15;

        var result = Assert.Single(PowerScheduleRules.Validate([rule], out var error));

        Assert.Equal("", error);
        Assert.Equal(15, result.IntervalMinutes);
    }

    [Fact]
    public void Validation_Assigns_Stable_Ids_And_Rejects_Conflicting_Duplicates()
    {
        var first = Rule("shutdown");
        var second = Rule("shutdown");
        var conflicting = Rule("reboot");

        var validated = PowerScheduleRules.Validate([first, second], out var error);
        Assert.Equal("", error);
        var deduplicated = Assert.Single(validated); // 내용이 같으면 멱등하게 제거된다.
        Assert.False(string.IsNullOrWhiteSpace(deduplicated.Id));
        Assert.StartsWith("s-", deduplicated.Id);

        var distinct = PowerScheduleRules.Validate([Rule("shutdown"), Rule("reboot")], out _);
        Assert.Equal(2, distinct.Count);
        Assert.NotEqual(distinct[0].Id, distinct[1].Id);

        first.Id = "fixed";
        conflicting.Id = "fixed";
        Assert.Empty(PowerScheduleRules.Validate([first, conflicting], out var duplicateError));
        Assert.Contains("중복", duplicateError);
    }

    [Fact]
    public void Store_Upserts_By_Id_And_Clears()
    {
        var directory = NewDirectory();
        try
        {
            var store = new PowerScheduleStore(Path.Combine(directory, "power-schedule.json"));
            var first = Rule("shutdown");
            first.Id = "rule-a";

            Assert.Equal(1, store.Apply([first], true));
            Assert.Single(store.Rules);

            Assert.Equal(0, store.Apply([first], false)); // 내용이 같은 재전송은 변경 0건
            Assert.Single(store.Rules); // 같은 ID는 추가되지 않는다.

            var updated = Rule("reboot");
            updated.Id = "rule-a";
            updated.Time = "19:00";
            Assert.Equal(1, store.Apply([updated], false));
            Assert.Single(store.Rules);
            Assert.Equal("19:00", store.Rules[0].Time);

            var second = Rule("reboot");
            second.Id = "rule-b";
            Assert.Equal(1, store.Apply([second], false));
            Assert.Equal(2, store.Rules.Count);

            Assert.True(store.Clear());
            Assert.Empty(store.Rules);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Store_Rolls_Back_When_Persist_Path_Is_Unavailable()
    {
        var directory = NewDirectory();
        var blockingFile = Path.Combine(directory, "not-a-directory");
        File.WriteAllText(blockingFile, "x");
        try
        {
            var store = new PowerScheduleStore(Path.Combine(blockingFile, "power-schedule.json"));
            Assert.Equal(0, store.Apply([Rule("shutdown")], true));
            Assert.Empty(store.Rules);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Store_Survives_Corrupted_Json_And_Quarantines_It()
    {
        var directory = NewDirectory();
        var path = Path.Combine(directory, "power-schedule.json");
        File.WriteAllText(path, "{ broken json");
        try
        {
            var store = new PowerScheduleStore(path);
            Assert.Empty(store.Rules);
            Assert.True(File.Exists(path + ".bad"));

            // 다음 저장은 정상 파일로 덮어쓴다.
            Assert.Equal(1, store.Apply([Rule("shutdown")], true));
            Assert.Single(new PowerScheduleStore(path).Rules);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Store_Keeps_Valid_Rules_When_Loaded_File_Has_One_Bad_Rule()
    {
        var directory = NewDirectory();
        var path = Path.Combine(directory, "power-schedule.json");
        try
        {
            var good = Rule("shutdown");
            good.Id = "good";
            var bad = Rule("lock");
            bad.Id = "bad";
            File.WriteAllText(path, UpdateAgentJson.Serialize(new[] { good, bad }));

            var rules = new PowerScheduleStore(path).Rules;
            Assert.Single(rules);
            Assert.Equal("good", rules[0].Id);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void MarkExecuted_Persists_Fired_Slot_And_Rolls_Back_On_Failure()
    {
        var directory = NewDirectory();
        var path = Path.Combine(directory, "power-schedule.json");
        try
        {
            var store = new PowerScheduleStore(path);
            var rule = Rule("shutdown");
            rule.Id = "once-rule";
            rule.Type = "once";
            Assert.Equal(1, store.Apply([rule], true));

            Assert.True(store.MarkExecuted("once-rule", true, "42"));
            var restored = new PowerScheduleStore(path);
            Assert.Equal("42", Assert.Single(restored.Rules).FiredSlot);
            Assert.False(restored.Rules[0].IsActive);

            // 경로를 파일로 바꿔 저장 실패를 주입한다.
            File.Delete(path);
            Directory.Delete(directory, true);
            File.WriteAllText(directory, "blocked");

            Assert.False(store.MarkExecuted("once-rule", false, "43"));
            Assert.Equal("42", Assert.Single(store.Rules).FiredSlot);
        }
        finally
        {
            if (File.Exists(directory)) File.Delete(directory);
            else if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void Worker_Gate_Blocks_Update_RebootPending_And_LoggedOn_IdleRules()
    {
        var now = new DateTime(2026, 11, 30, 18, 30, 0); // 월요일
        var rule = Rule("shutdown");
        rule.Type = "weekly";
        rule.Days = [1];
        rule.Time = "18:30";

        Assert.True(PowerScheduleWorker.ShouldExecute(rule, now, false, false, false));
        Assert.False(PowerScheduleWorker.ShouldExecute(rule, now, true, false, false));
        Assert.False(PowerScheduleWorker.ShouldExecute(rule, now, false, true, false));

        rule.IdleOnly = true;
        Assert.False(PowerScheduleWorker.ShouldExecute(rule, now, false, false, true));
        Assert.True(PowerScheduleWorker.ShouldExecute(rule, now, false, false, false));

        rule.IsActive = false;
        Assert.False(PowerScheduleWorker.ShouldExecute(rule, now, false, false, false));
    }

    [Fact]
    public void Worker_Ignores_Time_For_Interval_And_Handles_15Second_Ticks()
    {
        // 생성 시각에 밀리초가 있어도 분 단위 슬롯으로 판정해야 한다.
        var created = new DateTime(2026, 11, 30, 19, 23, 47, 123).AddTicks(4567000);
        var rule = Rule("shutdown");
        rule.Type = "interval";
        rule.Time = "18:30"; // 원본은 interval에서 Time을 보지 않는다.
        rule.IntervalMinutes = 30;
        rule.CreatedAt = created.ToString("O");

        var early = created.AddMinutes(29).AddSeconds(58);
        Assert.False(PowerScheduleWorker.ShouldExecute(rule, early, false, false, false));

        // 15초 틱은 정확한 배수 시각을 지나치므로 1~15초 범위에서 발화해야 한다.
        var tick = created.AddMinutes(30).AddSeconds(3);
        Assert.True(PowerScheduleWorker.ShouldExecute(rule, tick, false, false, false, out var slot));
        Assert.Equal("30", slot);

        var nextTick = created.AddMinutes(30).AddSeconds(18);
        Assert.True(PowerScheduleWorker.ShouldExecute(rule, nextTick, false, false, false, out var sameSlot));
        Assert.Equal(slot, sameSlot);

        Assert.False(PowerScheduleWorker.ShouldExecute(rule, created.AddMinutes(45), false, false, false));
    }

    [Fact]
    public void Worker_Matches_Weekly_Daily_And_Daily_Slot_Is_Stable()
    {
        var now = new DateTime(2026, 11, 30, 18, 30, 0);
        var weekly = Rule("reboot");
        weekly.Type = "weekly";
        weekly.Time = "18:30";
        weekly.Days = [1];
        Assert.True(PowerScheduleWorker.ShouldExecute(weekly, now, false, false, false, out var weeklySlot));
        Assert.Equal("2026-11-30 18:30", weeklySlot);

        weekly.Days = [2];
        Assert.False(PowerScheduleWorker.ShouldExecute(weekly, now, false, false, false));

        var daily = Rule("shutdown");
        daily.Type = "daily";
        daily.Time = "18:31";
        Assert.False(PowerScheduleWorker.ShouldExecute(daily, now, false, false, false));
    }

    [Fact]
    public void Payload_RoundTrip_Keeps_SnakeCase_Rule_Fields()
    {
        var payload = new PowerSchedulePayload
        {
            Overwrite = true,
            Rules = [Rule("shutdown")],
        };

        var json = UpdateAgentJson.Serialize(payload);
        Assert.Contains("\"grace_period_sec\":10", json);
        Assert.Contains("\"idle_only\":false", json);

        var restored = UpdateAgentJson.Deserialize<PowerSchedulePayload>(json);
        Assert.NotNull(restored);
        Assert.True(restored.Overwrite);
        Assert.Single(restored.Rules);
        Assert.Equal("shutdown", restored.Rules[0].Mode);
    }

    [Fact]
    public void Profiles_Keep_Only_Service_Safe_Rules()
    {
        var profile = LabProfiles.Get("profile_standard_day");
        Assert.NotNull(profile);

        var safe = profile.Where(rule => PowerScheduleRules.IsAllowedMode(rule.Mode)).ToList();
        var validated = PowerScheduleRules.Validate(safe.Select(SharedRule), out var error);

        Assert.Equal("", error);
        Assert.Equal(2, validated.Count); // 점심 재부팅 + 하교 종료
        Assert.DoesNotContain(validated, rule => rule.Mode == "alarm");
    }

    [Fact]
    public void Validation_Accepts_Empty_Time_For_Interval_Rules()
    {
        var rule = Rule("shutdown");
        rule.Type = "interval";
        rule.Time = ""; // Python 원본은 interval 규칙의 time을 비워 둔다.
        rule.CreatedAt = "2026-11-30T19:23:47.123456";

        var validated = PowerScheduleRules.Validate([rule], out var error);

        Assert.Equal("", error);
        Assert.Single(validated);
    }

    [Fact]
    public void Store_Overwrite_Preserves_Executed_Once_Rule_State()
    {
        var directory = NewDirectory();
        var path = Path.Combine(directory, "power-schedule.json");
        try
        {
            var store = new PowerScheduleStore(path);
            var rule = Rule("shutdown");
            rule.Id = "once-rule";
            rule.Type = "once";
            Assert.True(store.TryApply([rule], true, out var firstChanged));
            Assert.Equal(1, firstChanged);
            Assert.True(store.MarkExecuted("once-rule", true, "7"));

            var resent = Rule("shutdown"); // 프리셋 재적용은 is_active=true, fired_slot=""로 전달된다.
            resent.Id = "once-rule";
            resent.Type = "once";
            Assert.True(store.TryApply([resent], true, out var resentChanged));
            Assert.Equal(0, resentChanged);

            var restored = Assert.Single(new PowerScheduleStore(path).Rules);
            Assert.Equal("7", restored.FiredSlot);
            Assert.False(restored.IsActive);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Store_Reports_Only_Actual_Changes()
    {
        var directory = NewDirectory();
        try
        {
            var store = new PowerScheduleStore(Path.Combine(directory, "power-schedule.json"));
            var rule = Rule("shutdown");
            rule.Id = "rule-a";

            Assert.True(store.TryApply([rule], true, out var added));
            Assert.Equal(1, added);

            Assert.True(store.TryApply([rule], false, out var unchanged));
            Assert.Equal(0, unchanged);

            var updated = Rule("shutdown");
            updated.Id = "rule-a";
            updated.WarningMessage = "경고 변경";
            Assert.True(store.TryApply([updated], false, out var inertOnly));
            Assert.Equal(0, inertOnly);

            updated.GracePeriodSec = 99;
            Assert.True(store.TryApply([updated], false, out var modified));
            Assert.Equal(1, modified);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Store_Merge_AppliesIsActiveToggleOnlyChange()
    {
        var directory = NewDirectory();
        try
        {
            var store = new PowerScheduleStore(Path.Combine(directory, "power-schedule.json"));
            var rule = Rule("shutdown");
            rule.Id = "toggle-rule";
            Assert.True(store.TryApply([rule], true, out var added));
            Assert.Equal(1, added);
            Assert.True(store.MarkExecuted("toggle-rule", false, "2026-11-30 18:30"));

            var disabled = Rule("shutdown");
            disabled.Id = "toggle-rule";
            disabled.IsActive = false;
            Assert.True(store.TryApply([disabled], false, out var toggleChanged));
            Assert.Equal(1, toggleChanged);
            var stored = Assert.Single(store.Rules);
            Assert.False(stored.IsActive);
            // 토글만으로는 이미 발화한 슬롯을 지우지 않는다(같은 슬롯 중복 실행 방지).
            Assert.Equal("2026-11-30 18:30", stored.FiredSlot);

            var enabled = Rule("shutdown");
            enabled.Id = "toggle-rule";
            Assert.True(store.TryApply([enabled], false, out var reenabled));
            Assert.Equal(1, reenabled);
            Assert.True(Assert.Single(store.Rules).IsActive);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Store_ScheduleChangeClearsFiredSlot()
    {
        var directory = NewDirectory();
        try
        {
            var store = new PowerScheduleStore(Path.Combine(directory, "power-schedule.json"));
            var rule = Rule("shutdown");
            rule.Id = "slot-rule";
            rule.Time = "18:30";
            Assert.True(store.TryApply([rule], true, out _));
            Assert.True(store.MarkExecuted("slot-rule", false, "2026-11-30 18:30"));

            var moved = Rule("shutdown");
            moved.Id = "slot-rule";
            moved.Time = "19:00";
            Assert.True(store.TryApply([moved], false, out var changed));
            Assert.Equal(1, changed);
            Assert.Equal("", Assert.Single(store.Rules).FiredSlot);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Store_Changed_Interval_Phase_Clears_Previous_Slot()
    {
        var directory = NewDirectory();
        var path = Path.Combine(directory, "power-schedule.json");
        try
        {
            var store = new PowerScheduleStore(path);
            var rule = Rule("shutdown");
            rule.Id = "interval-rule";
            rule.Type = "interval";
            rule.CreatedAt = "2026-11-30T10:00:00Z";
            Assert.True(store.Apply([rule], true) > 0);
            Assert.True(store.MarkExecuted("interval-rule", false, "30"));

            var shifted = Rule("shutdown");
            shifted.Id = "interval-rule";
            shifted.Type = "interval";
            shifted.CreatedAt = "2026-11-30T11:00:00Z";
            Assert.True(store.TryApply([shifted], false, out var changed));
            Assert.Equal(1, changed);
            Assert.Equal("", Assert.Single(store.Rules).FiredSlot);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Store_Does_Not_Quarantine_Transient_IO_Error()
    {
        var directory = NewDirectory();
        var path = Path.Combine(directory, "power-schedule.json");
        var rule = Rule("shutdown");
        rule.Id = "x";
        File.WriteAllText(path, UpdateAgentJson.Serialize(new List<PowerScheduleRule> { rule }));
        try
        {
            using var lockdown = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            var store = new PowerScheduleStore(path);
            Assert.Empty(store.Rules);
            Assert.False(File.Exists(path + ".bad"));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Store_Quarantine_Preserves_Previous_Bad_File()
    {
        var directory = NewDirectory();
        var path = Path.Combine(directory, "power-schedule.json");
        File.WriteAllText(path, "{ broken json");
        File.WriteAllText(path + ".bad", "previous evidence");
        try
        {
            var store = new PowerScheduleStore(path);
            Assert.Empty(store.Rules);
            Assert.Equal("previous evidence", File.ReadAllText(path + ".bad"));
            Assert.NotEmpty(Directory.GetFiles(directory, "power-schedule.json.bad.*"));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Worker_Grace_Wait_Excludes_Minimum_Shutdown_Delay()
    {
        Assert.Equal(0, PowerScheduleWorker.GraceWaitSeconds(10));
        Assert.Equal(0, PowerScheduleWorker.GraceWaitSeconds(5));
        Assert.Equal(20, PowerScheduleWorker.GraceWaitSeconds(30));
    }

    [Fact]
    public void Worker_Interval_Slot_Uses_Absolute_Time_Across_Offsets()
    {
        var rule = Rule("shutdown");
        rule.Type = "interval";
        rule.IntervalMinutes = 30;
        var createdUtc = new DateTime(2026, 11, 30, 10, 23, 47, DateTimeKind.Utc);
        rule.CreatedAt = createdUtc.ToString("O");
        var now = createdUtc.ToLocalTime().AddMinutes(30).AddSeconds(3);

        Assert.True(PowerScheduleWorker.ShouldExecute(rule, now, false, false, false, out var slot));
        Assert.Equal("30", slot);
    }

    [Fact]
    public void Rule_Fingerprint_Tracks_ExecutableFields_But_NotInertOrExecutionState()
    {
        var rule = Rule("shutdown");
        var baseline = PowerScheduleRules.Fingerprint(rule);

        var warningChanged = Rule("shutdown");
        warningChanged.WarningMessage = "다른 경고";
        Assert.Equal(baseline, PowerScheduleRules.Fingerprint(warningChanged));

        var graceChanged = Rule("shutdown");
        graceChanged.GracePeriodSec = 99;
        Assert.NotEqual(baseline, PowerScheduleRules.Fingerprint(graceChanged));

        var executed = Rule("shutdown");
        executed.FiredSlot = "30";
        executed.IsActive = false;
        Assert.Equal(baseline, PowerScheduleRules.Fingerprint(executed));
    }

    [Fact]
    public void LabManager_Maps_Power_Admin_Routes_And_Handles_Null_AgentIds()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root.Parent is not null && !File.Exists(Path.Combine(root.FullName, "UpdateAgent.sln")))
            root = root.Parent;
        var program = File.ReadAllText(Path.Combine(root.FullName, "src", "UpdateAgent.LabManager", "Program.cs"));

        Assert.Contains("app.MapPost(\"/api/admin/agents/{agentId}/power-schedule\"", program);
        Assert.Contains("app.MapPost(\"/api/admin/agents/{agentId}/power-schedule/clear\"", program);
        Assert.Contains("app.MapGet(\"/api/admin/power/profiles\"", program);
        Assert.Contains("app.MapPost(\"/api/admin/power/profiles/apply\"", program);
        Assert.Contains("app.MapPost(\"/api/admin/power/wake-roster\"", program);
        Assert.Contains("request.AgentIds ?? []", program); // null은 빈 배열로 처리한다.
    }

    private static string NewDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ua-power-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static PowerScheduleRule Rule(string mode) => new()
    {
        Mode = mode,
        Type = "daily",
        Time = "18:30",
        GracePeriodSec = 10,
    };

    private static PowerScheduleRule SharedRule(ScheduleRule rule) => new()
    {
        Id = rule.Id,
        Label = rule.Label,
        Type = rule.Type,
        Mode = rule.Mode,
        Time = rule.Time,
        Days = [.. rule.Days],
        GracePeriodSec = rule.GracePeriodSec,
        IdleOnly = rule.IdleOnly,
        IdleMinutes = rule.IdleMinutes,
        IsActive = rule.IsActive,
        CreatedAt = rule.CreatedAt,
    };
}
