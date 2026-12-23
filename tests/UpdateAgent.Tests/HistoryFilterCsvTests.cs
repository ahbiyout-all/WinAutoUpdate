using Microsoft.Data.Sqlite;
using UpdateAgent.LabManager.Services;
using UpdateAgent.LabManager.Storage;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Tests;

/// <summary>감사 로그·명령 이력 필터와 CSV 내보내기 회귀 테스트.</summary>
public sealed class HistoryFilterCsvTests
{
    // ---------------- 감사 로그 필터 ----------------

    [Fact]
    public async Task AuditQuery_FiltersByActorActionAndTarget()
    {
        await WithStoreAsync(async store =>
        {
            await store.AddAuditAsync("teacher", "command-issue", "PC-01", "첫 기록");
            await store.AddAuditAsync("system", "job-start", "PC-02", "두 번째 기록");
            await store.AddAuditAsync("Teacher", "command-cancel", "PC-03", "세 번째 기록");

            var all = await store.GetAuditAsync(new AuditQuery { Limit = 10 });
            Assert.Equal(3, all.Count);

            // 행위자·동작·대상 모두 부분 일치이며 ASCII 대소문자를 가리지 않는다.
            var byActor = await store.GetAuditAsync(new AuditQuery { Limit = 10, Actor = "teacher" });
            Assert.Equal(2, byActor.Count);
            Assert.All(byActor, entry => Assert.Equal("teacher", entry.Actor, ignoreCase: true));

            var byAction = await store.GetAuditAsync(new AuditQuery { Limit = 10, Action = "cancel" });
            var cancelled = Assert.Single(byAction);
            Assert.Equal("command-cancel", cancelled.Action);

            var byTarget = await store.GetAuditAsync(new AuditQuery { Limit = 10, Target = "pc-0" });
            Assert.Equal(3, byTarget.Count);

            var combined = await store.GetAuditAsync(
                new AuditQuery { Limit = 10, Actor = "teacher", Action = "command", Target = "PC-01" });
            var entry = Assert.Single(combined);
            Assert.Equal("teacher", entry.Actor);
            Assert.Equal("첫 기록", entry.Detail);

            var limited = await store.GetAuditAsync(new AuditQuery { Limit = 1 });
            Assert.Single(limited);
            // 제한과 무관하게 같은 조건의 전체 건수를 센다.
            Assert.Equal(3, await store.CountAuditAsync(new AuditQuery { Limit = 1 }));
            Assert.Equal(1, await store.CountAuditAsync(new AuditQuery { Action = "cancel" }));
        });
    }

    [Fact]
    public async Task AuditQuery_FiltersByUtcRange()
    {
        await WithStoreAsync(async store =>
        {
            var before = UtcTimestamps.Now.AddSeconds(-1);
            await store.AddAuditAsync("teacher", "note", "PC-01", "기간 안");
            var after = UtcTimestamps.Now.AddSeconds(1);

            var inside = await store.GetAuditAsync(
                new AuditQuery { Limit = 10, FromUtc = before, ToUtc = after });
            Assert.Single(inside);

            var endedBeforeEntry = await store.GetAuditAsync(
                new AuditQuery { Limit = 10, ToUtc = before });
            Assert.Empty(endedBeforeEntry);

            var startsAfterEntry = await store.GetAuditAsync(
                new AuditQuery { Limit = 10, FromUtc = after });
            Assert.Empty(startsAfterEntry);

            // 기존 호출부(정수 제한만)는 그대로 동작해야 한다.
            Assert.Single(await store.GetAuditAsync(10));
        });
    }

    // ---------------- 감사 로그 CSV ----------------

    [Fact]
    public async Task AuditCsv_QuotesFieldsAndBlocksFormulaInjectionAndSecrets()
    {
        await WithStoreAsync(async store =>
        {
            var before = UtcTimestamps.Now.AddSeconds(-1);
            await store.AddAuditAsync(
                "teacher", "note", "PC-01", "=HYPERLINK(\"http://example.invalid\",\"클릭\")");
            await store.AddAuditAsync("teacher", "note", "PC-01", "password=hunter2");
            var entries = await store.GetAuditAsync(new AuditQuery { Limit = 10 });

            var csv = HistoryReportBuilder.ToAuditCsv(entries, 5, before, null, 100, generatedAt: before);

            Assert.StartsWith(
                "timestamp,actor,action,target,detail,correlationId," +
                "generatedAt,from,to,limit,totalCount,returnedCount,truncated,omittedCount\n",
                csv);
            // 선행 '='는 작은따옴표로 무력화하고, 내부 큰따옴표는 두 번 반복한다.
            Assert.Contains("\"'=HYPERLINK(\"\"http://example.invalid\"\",\"\"클릭\"\")\"", csv);
            // 비밀값처럼 보이는 상세는 저장·출력 모두에서 원문을 남기지 않는다.
            Assert.DoesNotContain("hunter2", csv);
            Assert.Contains($"\"{JobReportBuilder.Unknown}\"", csv);
            // 제한으로 잘렸으면 전체 건수·잘린 수를 숨기지 않는다.
            Assert.Contains("\"100\",\"5\",\"2\",\"true\",\"3\"", csv);
        });
    }

    [Fact]
    public void AuditCsv_EmptyResultKeepsRangeAndZeroCount()
    {
        var at = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var csv = HistoryReportBuilder.ToAuditCsv([], 0, at, null, 500, generatedAt: at);

        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Contains($"\"{JobReportBuilder.Absent}\"", csv);
        Assert.Contains("\"500\",\"0\",\"0\",\"false\",\"0\"", csv);
        Assert.Contains(UtcTimestamps.Format(at), csv);
    }

    // ---------------- 명령 상태 필터 ----------------

    [Fact]
    public void StatusFilter_ParsesAllActiveAndStatusNames_AndRejectsUnknown()
    {
        Assert.True(HistoryReportBuilder.TryParseStatuses(null, out var all, out var error));
        Assert.Null(all);
        Assert.Null(error);

        Assert.True(HistoryReportBuilder.TryParseStatuses(" ALL ", out var explicitAll, out _));
        Assert.Null(explicitAll);

        Assert.True(HistoryReportBuilder.TryParseStatuses("active", out var active, out _));
        Assert.Equal(new[] { CommandStatus.Pending, CommandStatus.Delivered }, active);

        Assert.True(HistoryReportBuilder.TryParseStatuses(" Failed ", out var failed, out _));
        Assert.Equal(new[] { CommandStatus.Failed }, failed);

        // 알 수 없는 값은 조용히 전체로 바꾸지 않고 거부한다.
        Assert.False(HistoryReportBuilder.TryParseStatuses("unknown-state", out var invalid, out var invalidError));
        Assert.Null(invalid);
        Assert.Contains("status", invalidError);

        // 숫자·쉼표 목록은 상태 이름이 아니므로 거부한다.
        Assert.False(HistoryReportBuilder.TryParseStatuses("3", out _, out _));
        Assert.False(HistoryReportBuilder.TryParseStatuses("pending,delivered", out _, out _));
    }

    [Fact]
    public async Task CommandQuery_FiltersByStatusAgentAndRange()
    {
        await WithStoreAsync(async store =>
        {
            var before = UtcTimestamps.Now.AddSeconds(-1);
            await store.AddCommandAsync(NewCommand("cmd-1", "pc-1"));
            await store.AddCommandAsync(NewCommand("cmd-2", "pc-1"));
            await store.AddCommandAsync(NewCommand("cmd-3", "pc-2"));

            // pc-1 명령 하나만 전달 상태로 바꾼 뒤 성공 처리한다.
            var delivered = await store.TakePendingCommandsAsync("pc-1", 1);
            var deliveredId = Assert.Single(delivered).CommandId;
            await store.CompleteCommandResultsAsync("pc-1",
            [
                new CommandResult
                {
                    CommandId = deliveredId,
                    AgentId = "pc-1",
                    Success = true,
                    Message = "완료",
                },
            ]);
            var after = UtcTimestamps.Now.AddSeconds(1);

            var all = await store.GetCommandsAsync(new CommandQuery { AgentId = "pc-1", Limit = 10 });
            Assert.Equal(2, all.Count);

            var succeeded = await store.GetCommandsAsync(new CommandQuery
            {
                AgentId = "pc-1",
                Limit = 10,
                Statuses = [CommandStatus.Succeeded],
            });
            var completed = Assert.Single(succeeded);
            Assert.Equal(deliveredId, completed.CommandId);
            Assert.Equal("완료", completed.ResultMessage);

            var pending = await store.GetCommandsAsync(new CommandQuery
            {
                Limit = 10,
                Statuses = [CommandStatus.Pending],
            });
            // pc-1에 남은 대기 1건 + pc-2 대기 1건
            Assert.Equal(2, pending.Count);
            // 제한이 걸려도 전체 건수는 필터 기준으로 따로 센다.
            Assert.Equal(2, await store.CountCommandsAsync(new CommandQuery { Limit = 1, AgentId = "pc-1" }));
            Assert.Equal(1, await store.CountCommandsAsync(new CommandQuery
            {
                Limit = 1,
                AgentId = "pc-1",
                Statuses = [CommandStatus.Succeeded],
            }));

            var inRange = await store.GetCommandsAsync(new CommandQuery
            {
                AgentId = "pc-1",
                Limit = 10,
                FromUtc = before,
                ToUtc = after,
            });
            Assert.Equal(2, inRange.Count);

            var outOfRange = await store.GetCommandsAsync(new CommandQuery
            {
                AgentId = "pc-1",
                Limit = 10,
                ToUtc = before,
            });
            Assert.Empty(outOfRange);

            // 기존 호출부(에이전트·제한만)는 그대로 동작해야 한다.
            Assert.Equal(2, (await store.GetCommandsAsync("pc-1", 10)).Count);
        });
    }

    [Fact]
    public void CommandsCsv_OmitsPayloadAndMasksResultMessage()
    {
        var command = new AgentCommand
        {
            CommandId = "cmd-1",
            AgentId = "pc-1",
            Type = CommandType.CollectDiagnostics,
            Status = CommandStatus.Failed,
            PayloadJson = """{"secret":"plain-secret-token"}""",
            IssuedBy = "teacher",
            ResultMessage = "bearer token=abc123",
        };

        var csv = HistoryReportBuilder.ToCommandsCsv(
            [command], 3, "failed", null, null, 100, generatedAt: command.CreatedAt);

        Assert.StartsWith(
            "commandId,agentId,type,status,issuedBy,createdAt,expiresAt,completedAt,resultMessage," +
            "generatedAt,statusFilter,from,to,limit,totalCount,returnedCount,truncated,omittedCount\n",
            csv);
        Assert.Contains("\"cmd-1\",\"pc-1\",\"CollectDiagnostics\",\"Failed\",\"teacher\"", csv);
        Assert.Contains($"\"{JobReportBuilder.Unknown}\"", csv);
        Assert.Contains("\"failed\",\"없음\",\"없음\",\"100\",\"3\",\"1\",\"true\",\"2\"", csv);
        Assert.DoesNotContain("plain-secret-token", csv);
        Assert.DoesNotContain("abc123", csv);
        Assert.DoesNotContain("payload", csv, StringComparison.OrdinalIgnoreCase);

        var empty = HistoryReportBuilder.ToCommandsCsv(
            [], 0, "active", null, null, 500, generatedAt: command.CreatedAt);
        Assert.Contains("\"active\",\"없음\",\"없음\",\"500\",\"0\",\"0\",\"false\",\"0\"", empty);
    }

    // ---------------- 대시보드/엔드포인트 연결 ----------------

    [Fact]
    public void Dashboard_ExposesHistoryFiltersAndCsvExport()
    {
        var html = Read("src/UpdateAgent.LabManager/wwwroot/index.html");
        var app = Read("src/UpdateAgent.LabManager/wwwroot/app.js");
        var program = Read("src/UpdateAgent.LabManager/Program.cs");

        foreach (var id in new[]
                 {
                     "audit-filter-action", "audit-filter-actor", "audit-filter-target",
                     "audit-filter-from", "audit-filter-to", "audit-filter-reset", "audit-csv-button",
                     "commands-status-filter", "commands-csv",
                 })
        {
            Assert.Contains($"id=\"{id}\"", html);
        }

        Assert.Contains("function readAuditFilters", app);
        Assert.Contains("params.set('format', 'csv')", app);
        Assert.Contains("$('#audit-csv-button')?.addEventListener('click', downloadAuditCsv)", app);
        Assert.Contains("$('#commands-csv')?.addEventListener('click', downloadCommandsCsv)", app);
        Assert.Contains("$('#commands-status-filter')?.addEventListener('change', () => reloadCommands())", app);
        Assert.Contains("HistoryReportBuilder.IsCsv(format)", program);
        Assert.Contains("HistoryReportBuilder.TryParseStatuses(status", program);
        Assert.Contains("labStore.CountAuditAsync(query", program);
        Assert.Contains("labStore.CountCommandsAsync(query", program);
        Assert.Contains("HistoryReportBuilder.ToAuditCsv", program);
        Assert.Contains("HistoryReportBuilder.ToCommandsCsv", program);
    }

    // ---------------- helpers ----------------

    private static AgentCommand NewCommand(string commandId, string agentId) => new()
    {
        CommandId = commandId,
        AgentId = agentId,
        Type = CommandType.Ping,
        ExpiresAt = UtcTimestamps.Now.AddHours(1),
    };

    private static async Task WithStoreAsync(Func<LabStore, Task> action)
    {
        var root = Path.Combine(
            Path.GetTempPath(), "UpdateAgentHistoryFilter", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new LabStore(Path.Combine(root, "lab.db"));
            await store.InitializeAsync();
            await action(store);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch
            {
                // SQLite 풀 때문에 삭제가 실패하면 다음 테스트에 영향을 주지 않는다.
            }
        }
    }

    private static string Read(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Directory.Build.props")))
            {
                return File.ReadAllText(
                    Path.Combine(dir.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Repository root not found.");
    }
}
