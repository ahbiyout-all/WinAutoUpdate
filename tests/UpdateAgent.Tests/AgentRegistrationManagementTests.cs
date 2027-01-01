using Microsoft.Data.Sqlite;
using UpdateAgent.LabManager.Services;
using UpdateAgent.LabManager.Storage;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Tests;

/// <summary>
/// 대시보드 "에이전트 등록 관리" 창과 등록 해제 감사 기록 회귀 테스트.
/// </summary>
public sealed class AgentRegistrationManagementTests
{
    [Fact]
    public void DashboardAndServer_WireAgentRegistrationManagement()
    {
        var html = Read("src/UpdateAgent.LabManager/wwwroot/index.html");
        Assert.Contains("agent-register-button", html);
        Assert.Contains("agent-register-modal", html);
        Assert.Contains("agent-register-filter", html);
        Assert.Contains("agent-register-list", html);
        Assert.Contains("agent-register-reload", html);
        Assert.Contains("에이전트 등록 관리", html);
        Assert.Contains("다시 등록됩니다", html);

        var app = Read("src/UpdateAgent.LabManager/wwwroot/app.js");
        Assert.Contains("openAgentRegisterDialog", app);
        Assert.Contains("reloadAgentRegisterList", app);
        Assert.Contains("renderAgentRegisterList", app);
        Assert.Contains("unregisterAgent", app);
        Assert.Contains("/api/admin/agents/${encodeURIComponent(agentId)}", app);
        Assert.Contains("method: 'DELETE'", app);
        Assert.Contains("서비스는 제거되지 않으며", app);

        var css = Read("src/UpdateAgent.LabManager/wwwroot/styles.css");
        Assert.Contains(".register-row", css);
        Assert.Contains(".register-list", css);

        var program = Read("src/UpdateAgent.LabManager/Program.cs");
        var deleteStart = program.IndexOf(
            "app.MapDelete(\"/api/admin/agents/{agentId}\"", StringComparison.Ordinal);
        Assert.True(deleteStart >= 0);
        var deleteEnd = program.IndexOf("// 리터럴 경로는", deleteStart, StringComparison.Ordinal);
        Assert.True(deleteEnd > deleteStart);
        var deleteRoute = program[deleteStart..deleteEnd];
        Assert.Contains("DeleteAgentAsync", deleteRoute);
        Assert.Contains("AddAuditAsync", deleteRoute);
        Assert.Contains("\"agent-delete\"", deleteRoute);
        Assert.Contains("PC 등록 해제", deleteRoute);

        var deployment = Read("docs/DEPLOYMENT.md");
        Assert.Contains("### 8-J. 에이전트 등록 관리 창", deployment);
        Assert.Contains("agent-delete", deployment);
    }

    [Fact]
    public async Task DeleteAgent_CleansRegistrationDataAndKeepsJobHistory()
    {
        await WithLabStoreAsync(async store =>
        {
            await store.UpsertAgentAsync(
                new AgentInfo { AgentId = "pc-1", MachineName = "PC-01" },
                new AgentTelemetry { AgentId = "pc-1" });
            await new AgentPolicyService(store).SaveAsync("pc-1", UpdatePolicy.Default);
            await store.SetSettingAsync("agent-integrity:pc-1", "{}");
            await store.SaveInstalledUpdatesSnapshotAsync(
                "pc-1",
                new InstalledUpdatesSnapshot
                {
                    ScannedAt = DateTimeOffset.UtcNow,
                    Items = [],
                });
            await store.AddCommandAsync(Command("pending", CommandStatus.Pending));
            await store.AddCommandAsync(Command("done", CommandStatus.Succeeded));
            var detail = new JobDetail
            {
                Summary = new JobSummary
                {
                    JobId = "job-1",
                    AgentId = "pc-1",
                    AgentName = "PC-01",
                    State = UpdateJobState.Completed,
                },
            };
            await store.SaveJobAsync(detail, "PC-01");
            await store.AddAuditAsync("teacher", "agent-delete", "PC-01/pc-1", "PC 등록 해제");

            Assert.True(await store.DeleteAgentAsync("PC-1"));

            Assert.Null(await store.GetAgentAsync("pc-1"));
            Assert.Null(await store.GetSettingAsync("agent-policy:pc-1"));
            Assert.Null(await store.GetSettingAsync("agent-integrity:pc-1"));
            Assert.Null(await store.GetInstalledUpdatesSnapshotAsync("pc-1"));
            Assert.Null(await store.GetCommandAsync("pending"));
            Assert.NotNull(await store.GetCommandAsync("done"));
            Assert.NotNull(await store.GetJobAsync("job-1"));
            var audit = await store.GetAuditAsync();
            Assert.Contains(audit, entry =>
                entry.Action == "agent-delete" &&
                entry.Target == "PC-01/pc-1" &&
                entry.Detail == "PC 등록 해제");
        });
    }

    private static AgentCommand Command(string commandId, CommandStatus status) => new()
    {
        CommandId = commandId,
        AgentId = "pc-1",
        Type = CommandType.Ping,
        Status = status,
        PayloadJson = "{}",
        CreatedAt = DateTimeOffset.UtcNow,
        ExpiresAt = DateTimeOffset.UtcNow.AddHours(12),
    };

    private static async Task WithLabStoreAsync(Func<LabStore, Task> action)
    {
        var root = Path.Combine(Path.GetTempPath(), "UpdateAgentRegistration", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LabStore(Path.Combine(root, "lab.db"));
            await store.InitializeAsync();
            await action(store);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static string Read(string relativePath)
    {
        var path = Path.Combine(FindRepoRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar));
        return File.ReadAllText(path);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Directory.Build.props")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repository root not found.");
    }
}
