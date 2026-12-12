namespace UpdateAgent.Tests;

/// <summary>교사 대시보드의 서버 전체 일괄 명령 UI/대상 해석 회귀 테스트.</summary>
public sealed class BulkCommandsTests
{
    [Fact]
    public void Dashboard_ExposesServerWideCommandScopeAndCommands()
    {
        var html = Read("src/UpdateAgent.LabManager/wwwroot/index.html");

        Assert.Contains("id=\"bulk-scope\"", html);
        Assert.Contains("value=\"selected\"", html);
        Assert.Contains("value=\"filtered\"", html);
        Assert.Contains("value=\"all\"", html);
        Assert.Contains("id=\"bulk-target-count\"", html);

        foreach (var id in new[]
                 {
                     "bulk-wake", "bulk-refresh", "bulk-scan", "bulk-windows-pause",
                     "bulk-windows-resume", "bulk-start", "bulk-agent-update",
                     "bulk-autologon-clear", "bulk-unlock", "bulk-reboot", "bulk-shutdown",
                     "bulk-job-pause", "bulk-job-resume", "bulk-job-cancel", "bulk-job-force-stop",
                 })
        {
            Assert.Contains($"id=\"{id}\"", html);
        }

        var app = Read("src/UpdateAgent.LabManager/wwwroot/app.js");
        Assert.Contains("const BULK_SCOPE_LABELS", app);
        Assert.Contains("function bulkTargetRecords", app);
        Assert.Contains("function bulkTargetSummary", app);
        Assert.Contains("function activeBulkJobRecords", app);
        Assert.Contains("function bulkJobCommand", app);
        Assert.Contains("refreshInventory", app);
    }

    [Fact]
    public void BulkCommands_UseResolvedTargetsInsteadOfOnlySelection()
    {
        var app = Read("src/UpdateAgent.LabManager/wwwroot/app.js");

        var scope = Slice(app, "function bulkTargetRecords", "function bulkTargetIds");
        Assert.Contains("bulkTargetScope === 'all'", scope);
        Assert.Contains("return agents;", scope);
        Assert.Contains("bulkTargetScope === 'filtered'", scope);
        Assert.Contains("return visibleAgents();", scope);
        Assert.Contains("selected.has(record.agent.agentId)", scope);

        var command = Slice(app, "async function bulkAgentCommand", "async function bulkWake");
        Assert.Contains("const ids = bulkTargetIds();", command);
        Assert.DoesNotContain("[...selected]", command);

        var submit = Slice(app, "async function submitStart", "function updateSavedPolicyUi");
        Assert.Contains("startTargetIds.length > 0", submit);
        Assert.Contains("const agentIds = startTargetIds.length > 0 ? [...startTargetIds] : [...selected];", submit);
    }

    [Fact]
    public void BulkJobCommands_TargetOnlyActiveJobsInScope()
    {
        var app = Read("src/UpdateAgent.LabManager/wwwroot/app.js");

        var selector = Slice(app, "function activeBulkJobRecords", "function setBulkBusy");
        Assert.Contains("isActiveJobState(job.state)", selector);
        Assert.Contains("action === 'pause' && state === 'paused'", selector);
        Assert.Contains("action === 'resume' && state !== 'paused'", selector);

        var command = Slice(app, "async function bulkJobCommand", "async function bulkJobPause");
        Assert.Contains("/api/admin/jobs/${encodeURIComponent(job.jobId)}/${action}", command);

        foreach (var handler in new[]
                 {
                     "bulkJobPause", "bulkJobResume", "bulkJobCancel", "bulkJobForceStop",
                 })
        {
            Assert.Contains($"async function {handler}", app);
        }
    }

    private static string Read(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Directory.Build.props")))
            {
                return File.ReadAllText(Path.Combine(dir.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Repository root not found.");
    }

    private static string Slice(string text, string start, string end)
    {
        var startIndex = text.IndexOf(start, StringComparison.Ordinal);
        Assert.True(startIndex >= 0, $"Missing start marker: {start}");
        var endIndex = text.IndexOf(end, startIndex + start.Length, StringComparison.Ordinal);
        Assert.True(endIndex >= 0, $"Missing end marker: {end}");
        return text[startIndex..endIndex];
    }
}
