using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using UpdateAgent.Core.Windows;
using UpdateAgent.LabManager.Services;
using UpdateAgent.LabManager.Storage;
using UpdateAgent.Service.Configuration;
using UpdateAgent.Shared;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Tests;

/// <summary>자아성찰 20회 반복 감사에서 확인한 결함의 회귀 테스트.</summary>
public sealed class Audit20RoundTests
{
    private static readonly OsInfo Windows11 =
        WindowsOsInfoProvider.Create("Windows 11 Pro", "Professional", "25H2", 26200);

    // 1회차: v0.1.56부터 실행 정규화도 명시한 기능 업데이트를 유지한다.
    [Fact]
    public void ForExecution_PreservesFeatureUpdatesEvenOnWindows11()
    {
        var payload = UpdatePolicy.Default with
        {
            IncludeFeatureUpdates = true,
        };

        Assert.True(payload.SanitizeFor(Windows11).IncludeFeatureUpdates);

        var executed = payload.ForExecution(Windows11);
        Assert.True(executed.IncludeFeatureUpdates);
    }

    // 2회차: unknown OS에서도 기능 업데이트는 허용하되 헤드리스 오버레이는 끈다.
    [Fact]
    public void UnknownOs_AllowsFeatureUpdatesButDisablesOverlay()
    {
        var unknown = new OsInfo();

        Assert.Equal("unknown", unknown.GroupId);
        Assert.False(unknown.SupportsOverlay);

        var policy = UpdatePolicy.Default with
        {
            IncludeFeatureUpdates = true,
        };
        var sanitized = policy.ForExecution(unknown);

        Assert.True(sanitized.IncludeFeatureUpdates);
        Assert.False(sanitized.OverlayEnabled);
    }

    // 3회차: 앱에는 토큰 인증이 없으므로 원격 관리에 토큰 없이도 유효한 URL만 있으면 된다.
    [Fact]
    public void AgentValidator_AcceptsRemoteEnabledWithoutToken()
    {
        var options = new AgentOptions
        {
            CheckInEnabled = true,
            LabManagerUrl = "http://192.168.0.10:5080",
        };

        Assert.True(new AgentOptionsValidator().Validate(null, options).Succeeded);
    }

    [Theory]
    [InlineData("not-a-url")]
    [InlineData("ftp://192.168.0.10")]
    public void AgentValidator_RejectsInvalidUrlWhenRemoteEnabled(string url)
    {
        var options = new AgentOptions
        {
            CheckInEnabled = true,
            LabManagerUrl = url,
        };

        Assert.True(new AgentOptionsValidator().Validate(null, options).Failed);
    }

    // 서버 주소 없이 설치한 에이전트는 주소가 비어 있어도 로컬 전용으로 시작할 수 있어야 한다.
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AgentValidator_AllowsEmptyUrlAsLocalOnly(string url)
    {
        var options = new AgentOptions
        {
            CheckInEnabled = true,
            LabManagerUrl = url,
        };

        Assert.True(new AgentOptionsValidator().Validate(null, options).Succeeded);
        Assert.False(options.RemoteEnabled);
    }

    // 로컬 전용 모드에서는 원격 인증이 없으므로 주소 검사를 하지 않는다.
    [Fact]
    public void AgentValidator_AllowsLocalOnlyModeWithoutUrl()
    {
        var options = new AgentOptions
        {
            CheckInEnabled = false,
        };

        Assert.True(new AgentOptionsValidator().Validate(null, options).Succeeded);
    }

    // 4회차: 위조/중복 명령 결과는 감사 로그에 성공으로 남지 않는다.
    [Fact]
    public async Task CommandResults_OnlyAcceptedIdsAreReturned()
    {
        await WithStoreAsync(async store =>
        {
            await store.AddCommandAsync(new AgentCommand
            {
                CommandId = "cmd-real",
                AgentId = "pc-1",
                Type = CommandType.Ping,
            });

            var accepted = await store.CompleteCommandResultsAsync("pc-1",
            [
                new CommandResult { CommandId = "cmd-real", AgentId = "pc-1", Success = true },
                new CommandResult { CommandId = "cmd-forged", AgentId = "pc-1", Success = true },
            ]);

            Assert.Single(accepted);
            Assert.Contains("cmd-real", accepted);
            var command = await store.GetCommandAsync("cmd-real");
            Assert.NotNull(command);
            Assert.Equal(CommandStatus.Succeeded, command.Status);
        });
    }

    // 4회차: API가 maestro 확인을 꺼도 서버가 다시 켠다.
    [Fact]
    public async Task AgentPolicy_ForcesMaestroConfirmationOnServer()
    {
        await WithStoreAsync(async store =>
        {
            var policies = new AgentPolicyService(store);
            var requested = UpdatePolicy.Default with
            {
                RequireMaestroManualConfirmation = false,
                IncludeFeatureUpdates = true,
            };

            var (resolved, _) = await policies.ResolveForStartAsync(
                "pc-1", Windows11, requested, saveAsPolicy: false, machineName: "PC-01");

            Assert.True(resolved.RequireMaestroManualConfirmation);
            Assert.True(resolved.IncludeFeatureUpdates);

            await policies.SaveAsync("pc-1", requested, Windows11);
            var effective = await policies.GetEffectiveAsync("pc-1", Windows11);
            Assert.True(effective.Policy.RequireMaestroManualConfirmation);
            Assert.True(effective.Policy.IncludeFeatureUpdates);
        });
    }

    private static async Task WithStoreAsync(Func<LabStore, Task> action)
    {
        var root = Path.Combine(Path.GetTempPath(), "UpdateAgentAudit20", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LabStore(Path.Combine(root, "lab.db"));
            await store.InitializeAsync();
            await action(store);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
