using Microsoft.Extensions.Logging.Abstractions;
using WinAutoUpdate.PowerController.Agent.Commands;
using WinAutoUpdate.PowerController.Agent.Power;
using WinAutoUpdate.PowerController.Core;
using WinAutoUpdate.PowerController.Core.Models;
using WinAutoUpdate.PowerController.Core.Storage;

namespace UpdateAgent.Tests.PowerController;

public class CommandProcessorTests
{
    private const string ClientIp = "127.0.0.1";

    [Fact]
    public void RegisterSchedule_PersistsRulesAndRejectsWrongToken()
    {
        using var temp = new TempDirectory();
        var (processor, _) = CreateProcessor(temp.Path, new PowerTimerSettings
        {
            NetworkReceiveEnabled = true,
            NetworkAuthToken = "lab-token"
        });

        var request = RuleRequest("req-register", "lab-token");
        var response = processor.Process(request, ClientIp);

        Assert.True(response.Success, response.Message);
        Assert.Single(processor.Rules);
        Assert.Equal("하교 종료", Assert.Single(processor.Rules).Label);

        var status = processor.Process(
            Envelope("query_status", "req-status", "lab-token"), ClientIp);
        Assert.True(status.Success);
        Assert.Equal(1, status.Get<int>("count"));

        var unauthorized = processor.Process(RuleRequest("req-unauthorized", "wrong"), ClientIp);
        Assert.False(unauthorized.Success);
        Assert.Contains("token", unauthorized.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MasterKey_CanResetTokenAndQueryIt()
    {
        using var temp = new TempDirectory();
        var (processor, _) = CreateProcessor(temp.Path, new PowerTimerSettings
        {
            NetworkReceiveEnabled = true,
            NetworkAuthToken = "old-token"
        });
        var master = MasterKey();

        var reset = Envelope("emergency_reset_token", "req-reset", "");
        reset.MasterKey = master;
        reset.Set("new_token", "new-token");
        Assert.True(processor.Process(reset, ClientIp).Success);

        var query = Envelope("query_token", "req-query", "");
        query.MasterKey = master;
        var queried = processor.Process(query, ClientIp);
        Assert.True(queried.Success);
        Assert.Equal("new-token", queried.GetString("token"));
    }

    [Fact]
    public void DuplicateRequestId_IsNotExecutedTwice()
    {
        using var temp = new TempDirectory();
        var (processor, _) = CreateProcessor(temp.Path, new PowerTimerSettings
        {
            NetworkReceiveEnabled = true,
            NetworkAuthToken = "lab-token"
        });

        var request = RuleRequest("req-duplicate", "lab-token");
        var first = processor.Process(request, ClientIp);
        var second = processor.Process(request.Clone(), ClientIp);

        Assert.True(first.Success, first.Message);
        Assert.True(second.Success);
        Assert.True(second.Duplicate);
        Assert.Single(processor.Rules);
    }

    [Fact]
    public void SaveFailure_RollsBackRulesAndReturnsFailure()
    {
        using var temp = new TempDirectory();
        var rulesPath = Path.Combine(temp.Path, "rules.json");
        var settingsPath = Path.Combine(temp.Path, "settings.json");
        var settingsStore = new SettingsStore(settingsPath);
        settingsStore.Save(new PowerTimerSettings
        {
            NetworkReceiveEnabled = true,
            NetworkAuthToken = "lab-token"
        });
        Directory.CreateDirectory(rulesPath); // 저장 대상 경로를 디렉터리로 막아 쓰기 실패 유도

        var processor = new CommandProcessor(
            new RuleStore(rulesPath),
            settingsStore,
            new PowerActionExecutor(NullLogger<PowerActionExecutor>.Instance),
            NullLogger<CommandProcessor>.Instance);

        var response = processor.Process(RuleRequest("req-save-fail", "lab-token"), ClientIp);

        Assert.False(response.Success);
        Assert.Contains("저장", response.Message);
        Assert.Empty(processor.Rules);
    }

    [Fact]
    public void ReceiverDisabled_BlocksMutatingActionsButAllowsStatus()
    {
        using var temp = new TempDirectory();
        var (processor, _) = CreateProcessor(temp.Path, new PowerTimerSettings
        {
            NetworkReceiveEnabled = false,
            NetworkAuthToken = "lab-token"
        });

        var schedule = processor.Process(RuleRequest("req-disabled", "lab-token"), ClientIp);
        Assert.False(schedule.Success);
        Assert.Contains("disabled", schedule.Message, StringComparison.OrdinalIgnoreCase);

        var status = processor.Process(
            Envelope("query_status", "req-disabled-status", "lab-token"), ClientIp);
        Assert.True(status.Success);
    }

    private static (CommandProcessor Processor, SettingsStore Settings) CreateProcessor(
        string path, PowerTimerSettings settings)
    {
        var settingsStore = new SettingsStore(Path.Combine(path, "settings.json"));
        settingsStore.Save(settings);
        var processor = new CommandProcessor(
            new RuleStore(Path.Combine(path, "rules.json")),
            settingsStore,
            new PowerActionExecutor(NullLogger<PowerActionExecutor>.Instance),
            NullLogger<CommandProcessor>.Instance);
        return (processor, settingsStore);
    }

    private static CommandEnvelope RuleRequest(string requestId, string token)
    {
        var request = Envelope("register_schedule", requestId, token);
        request.Set("overwrite", true);
        request.Set("rules", new[]
        {
            new ScheduleRule
            {
                Label = "하교 종료",
                Type = "weekly",
                Mode = "shutdown",
                Time = "17:30",
                Days = [1, 2, 3, 4, 5]
            }
        });
        return request;
    }

    private static CommandEnvelope Envelope(string action, string requestId, string token)
        => new() { Action = action, RequestId = requestId, TargetIp = ClientIp, AuthToken = token };

    private static string MasterKey()
        => Environment.GetEnvironmentVariable("WINAUTOUPDATE_POWER_MASTER_KEY")
           ?? Environment.GetEnvironmentVariable("POWER_TIMER_MASTER_KEY")
           ?? PowerControllerConstants.DefaultMasterRecoveryKey;

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wau-pc-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try { Directory.Delete(Path, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
