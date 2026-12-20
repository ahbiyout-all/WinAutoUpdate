using System.IO.Compression;
using System.Text;
using UpdateAgent.Core.Windows;
using UpdateAgent.Shared.Compatibility;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Tests;

/// <summary>
/// 서버→에이전트 제어 고도화(서비스 재시작·진단 수집)의 회귀 테스트.
/// </summary>
public sealed class AgentControlTests
{
    [Fact]
    public void NewControlCommands_AreCapabilityGated()
    {
        Assert.True(CommandCapabilities.RequiresCapability(CommandType.RestartAgentService));
        Assert.True(CommandCapabilities.RequiresCapability(CommandType.CollectDiagnostics));
        // 구버전 에이전트(지원 목록 없음)에는 발급하지 않는다.
        Assert.False(CommandCapabilities.Supports(new AgentInfo { AgentId = "pc-1" }, CommandType.RestartAgentService));
        Assert.False(CommandCapabilities.Supports(new AgentInfo { AgentId = "pc-1" }, CommandType.CollectDiagnostics));
    }

    [Fact]
    public void RestartArguments_StopThenStartTwiceAfterDelay()
    {
        var arguments = AgentServiceRestart.BuildArguments("UpdateAgentService", delaySeconds: 5);

        Assert.StartsWith("/c ping -n 6 127.0.0.1 >nul", arguments);
        Assert.Contains("sc.exe stop UpdateAgentService", arguments);
        // sc stop은 비동기 요청이므로 기다린 뒤 시작하고, 일시 실패에 대비해 두 번 시도한다.
        Assert.Equal(2, CountOf(arguments, "sc.exe start UpdateAgentService"));
        // 중지는 한 번만 요청한다.
        Assert.Equal(1, CountOf(arguments, "sc.exe stop UpdateAgentService"));
    }

    [Theory]
    [InlineData("UpdateAgentService", "UpdateAgentService")]
    [InlineData("Update Agent; rm -rf", "UpdateAgentrm-rf")]
    [InlineData(null, "UpdateAgentService")]
    [InlineData("", "UpdateAgentService")]
    public void RestartArguments_SanitizesServiceName(string? input, string expected)
    {
        Assert.Equal(expected, AgentServiceRestart.NormalizeServiceName(input));
    }

    [Fact]
    public void RestartArguments_DelayIsClamped()
    {
        // ping -n은 (지연+1)번: 최소 1초, 최대 60초로 제한한다.
        Assert.StartsWith("/c ping -n 2 127.0.0.1 >nul", AgentServiceRestart.BuildArguments("S", delaySeconds: 0));
        Assert.StartsWith("/c ping -n 61 127.0.0.1 >nul", AgentServiceRestart.BuildArguments("S", delaySeconds: 999));
    }

    [Fact]
    public void DiagnosticsBundle_ContainsSummaryAndLogs()
    {
        var directory = NewTempDirectory();
        try
        {
            File.WriteAllText(Path.Combine(directory, "service-20261220.log"), "service log line");
            File.WriteAllText(Path.Combine(directory, "agent-update-0.1.10.log"), "update log line");

            var bytes = DiagnosticsBundle.Create("요약", directory);

            using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            Assert.NotNull(zip.GetEntry("summary.txt"));
            Assert.Contains(
                zip.Entries.Select(e => e.FullName),
                name => name.StartsWith("logs/service-", StringComparison.Ordinal));
            Assert.Contains(
                zip.Entries.Select(e => e.FullName),
                name => name.StartsWith("logs/agent-update-", StringComparison.Ordinal));
            using var reader = new StreamReader(zip.GetEntry("summary.txt")!.Open(), Encoding.UTF8);
            Assert.Equal("요약", reader.ReadToEnd());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void DiagnosticsBundle_SelectsAtMostThreeLogs_NewestFirst()
    {
        var directory = NewTempDirectory();
        try
        {
            foreach (var name in new[]
                     {
                         "service-20261219.log", "service-20261220.log",
                         "agent-update-1.log", "agent-update-2.log", "agent-update-3.log", "agent-update-4.log",
                     })
            {
                var path = Path.Combine(directory, name);
                File.WriteAllText(path, name);
                File.SetLastWriteTimeUtc(path, new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc)
                    .AddMinutes(Array.IndexOf(new[]
                    {
                        "service-20261219.log", "service-20261220.log",
                        "agent-update-1.log", "agent-update-2.log", "agent-update-3.log", "agent-update-4.log",
                    }, name)));
            }

            var files = DiagnosticsBundle.SelectLogFiles(directory);

            Assert.Equal(DiagnosticsBundle.MaxLogFiles, files.Count);
            // 가장 최근 서비스 로그가 먼저, 업데이트 로그는 최신순으로 채운다.
            Assert.Equal("service-20261220.log", Path.GetFileName(files[0]));
            Assert.Equal("agent-update-4.log", Path.GetFileName(files[1]));
            Assert.Equal("agent-update-3.log", Path.GetFileName(files[2]));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void DiagnosticsBundle_MissingDirectory_IsEmpty()
    {
        Assert.Empty(DiagnosticsBundle.SelectLogFiles(Path.Combine(NewTempDirectory(), "없는폴더")));
        Assert.Empty(DiagnosticsBundle.ReadTail(Path.Combine(NewTempDirectory(), "없음.log"), 1024));
    }

    [Fact]
    public void DiagnosticsBundle_ReadTailKeepsLastBytes()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "service-today.log");
            File.WriteAllText(path, "0123456789");

            Assert.Equal("789", Encoding.UTF8.GetString(DiagnosticsBundle.ReadTail(path, 3)));
            // 파일이 상한보다 짧으면 전체를 읽는다.
            Assert.Equal("0123456789", Encoding.UTF8.GetString(DiagnosticsBundle.ReadTail(path, 1024)));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void DashboardAndServer_WireNewControls()
    {
        var program = Read("src/UpdateAgent.LabManager/Program.cs");
        Assert.Contains("/api/admin/agents/{agentId}/restart-service", program);
        Assert.Contains("/api/agents/diagnostics", program);
        Assert.Contains("/diagnostics/{fileName}", program);
        Assert.Contains("/commands/{commandId}/cancel", program);

        var appJs = Read("src/UpdateAgent.LabManager/wwwroot/app.js");
        Assert.Contains("bulkRestartService", appJs);
        Assert.Contains("bulkCollectDiagnostics", appJs);
        Assert.Contains("openLatestDiagnostics", appJs);
        Assert.Contains("openCommandsDialog", appJs);
        Assert.Contains("cancelCommand", appJs);

        var indexHtml = Read("src/UpdateAgent.LabManager/wwwroot/index.html");
        Assert.Contains("bulk-restart-service", indexHtml);
        Assert.Contains("bulk-diagnostics", indexHtml);
        Assert.Contains("commands-modal", indexHtml);
    }

    private static int CountOf(string text, string value)
    {
        var count = 0;
        for (var index = text.IndexOf(value, StringComparison.Ordinal);
             index >= 0;
             index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
        {
            count++;
        }
        return count;
    }

    private static string NewTempDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "UpdateAgentControl", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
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
