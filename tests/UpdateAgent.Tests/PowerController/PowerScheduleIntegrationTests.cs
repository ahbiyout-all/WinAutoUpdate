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

        var many = Enumerable.Range(0, PowerScheduleRules.MaxRules + 1).Select(_ => Rule("reboot"));
        Assert.Empty(PowerScheduleRules.Validate(many, out var countError));
        Assert.Contains("최대", countError);
    }

    [Fact]
    public void Store_Appends_Without_Duplicates_And_Clears()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ua-power-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new PowerScheduleStore(Path.Combine(directory, "power-schedule.json"));
            var first = Rule("shutdown");
            first.Id = "rule-a";

            Assert.True(store.Apply([first], true));
            Assert.Single(store.Rules);

            Assert.True(store.Apply([first], false));
            Assert.Single(store.Rules);

            var second = Rule("reboot");
            second.Id = "rule-b";
            Assert.True(store.Apply([second], false));
            Assert.Equal(2, store.Rules.Count);

            Assert.True(store.Clear());
            Assert.Empty(store.Rules);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void Store_Rolls_Back_When_Persist_Path_Is_Unavailable()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ua-power-rollback-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var blockingFile = Path.Combine(directory, "not-a-directory");
        File.WriteAllText(blockingFile, "x");
        try
        {
            var store = new PowerScheduleStore(Path.Combine(blockingFile, "power-schedule.json"));
            Assert.False(store.Apply([Rule("shutdown")], true));
            Assert.Empty(store.Rules);
        }
        finally
        {
            Directory.Delete(directory, true);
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
    public void Worker_Matches_Weekly_Daily_And_Interval_Rules()
    {
        var now = new DateTime(2026, 11, 30, 18, 30, 0);
        var weekly = Rule("reboot");
        weekly.Type = "weekly";
        weekly.Time = "18:30";
        weekly.Days = [1];
        Assert.True(PowerScheduleWorker.ShouldExecute(weekly, now, false, false, false));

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
            PolicyId = "lab",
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
