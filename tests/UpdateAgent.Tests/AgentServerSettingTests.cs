using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using UpdateAgent.Service.Comms;
using UpdateAgent.Service.Configuration;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Tests;

/// <summary>
/// 서버 주소 없이 설치한 뒤 트레이에서 서버 주소를 설정/해제하는 경로의 회귀 테스트.
/// </summary>
public sealed class AgentServerSettingTests
{
    [Fact]
    public void Store_SetUrl_PreservesOtherSettingsAndEnablesCheckIn()
    {
        var path = TempConfigPath();
        try
        {
            File.WriteAllText(path,
                """
                {
                  "Agent": {
                    "LabManagerUrl": "",
                    "CheckInEnabled": false,
                    "SessionHelperPath": "C:\\Agent\\SessionHelper.exe",
                    "PollIntervalSeconds": 45
                  },
                  "Other": 1
                }
                """);

            var ok = new AgentServerConfigStore(path).TrySetLabManagerUrl(
                "http://192.168.0.10:5080/", out var error, out var applied);

            Assert.True(ok, error);
            Assert.Equal("http://192.168.0.10:5080", applied);
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var agent = doc.RootElement.GetProperty("Agent");
            Assert.Equal("http://192.168.0.10:5080", agent.GetProperty("LabManagerUrl").GetString());
            Assert.True(agent.GetProperty("CheckInEnabled").GetBoolean());
            Assert.Equal(@"C:\Agent\SessionHelper.exe", agent.GetProperty("SessionHelperPath").GetString());
            Assert.Equal(45, agent.GetProperty("PollIntervalSeconds").GetInt32());
            Assert.Equal(1, doc.RootElement.GetProperty("Other").GetInt32());
        }
        finally
        {
            DeleteTemp(path);
        }
    }

    [Fact]
    public void Store_ClearUrl_DisablesCheckIn()
    {
        var path = TempConfigPath();
        try
        {
            File.WriteAllText(path,
                """{ "Agent": { "LabManagerUrl": "http://192.168.0.10:5080", "CheckInEnabled": true } }""");

            var ok = new AgentServerConfigStore(path).TrySetLabManagerUrl(
                "  ", out var error, out var applied);

            Assert.True(ok, error);
            Assert.Equal("", applied);
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var agent = doc.RootElement.GetProperty("Agent");
            Assert.Equal("", agent.GetProperty("LabManagerUrl").GetString());
            Assert.False(agent.GetProperty("CheckInEnabled").GetBoolean());
        }
        finally
        {
            DeleteTemp(path);
        }
    }

    [Theory]
    [InlineData("http://user:pass@192.168.0.10:5080")]
    [InlineData("ftp://192.168.0.10")]
    [InlineData("not-a-url")]
    public void Store_InvalidUrl_RejectedAndFileUnchanged(string url)
    {
        var path = TempConfigPath();
        try
        {
            var original = """{ "Agent": { "LabManagerUrl": "http://192.168.0.10:5080" } }""";
            File.WriteAllText(path, original);

            var ok = new AgentServerConfigStore(path).TrySetLabManagerUrl(url, out _, out _);

            Assert.False(ok);
            Assert.Equal(original, File.ReadAllText(path));
        }
        finally
        {
            DeleteTemp(path);
        }
    }

    [Fact]
    public void Store_MissingFile_CreatesConfig()
    {
        var path = TempConfigPath();
        try
        {
            var ok = new AgentServerConfigStore(path).TrySetLabManagerUrl(
                "http://192.168.0.10:5080", out var error, out _);

            Assert.True(ok, error);
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var agent = doc.RootElement.GetProperty("Agent");
            Assert.Equal("http://192.168.0.10:5080", agent.GetProperty("LabManagerUrl").GetString());
            Assert.True(agent.GetProperty("CheckInEnabled").GetBoolean());
        }
        finally
        {
            DeleteTemp(path);
        }
    }

    [Fact]
    public void Store_CorruptExistingFile_RejectedAndUnchanged()
    {
        var path = TempConfigPath();
        try
        {
            File.WriteAllText(path, "not json");

            var ok = new AgentServerConfigStore(path).TrySetLabManagerUrl(
                "http://192.168.0.10:5080", out var error, out _);

            Assert.False(ok);
            Assert.Contains("agent.json", error);
            Assert.Equal("not json", File.ReadAllText(path));
        }
        finally
        {
            DeleteTemp(path);
        }
    }

    [Fact]
    public async Task Trigger_SetLabManagerUrl_WritesConfig()
    {
        var path = TempConfigPath();
        try
        {
            var trigger = CreateTrigger(new AgentServerConfigStore(path));

            var response = await trigger.HandleAsync(new LocalControlRequest
            {
                Action = LocalControlActions.SetLabManagerUrl,
                LabManagerUrl = "http://192.168.0.10:5080",
            });

            Assert.True(response.Success, response.Message);
            Assert.Contains("192.168.0.10:5080", response.Message);
            Assert.False(LocalControlActions.IsReadOnly(LocalControlActions.SetLabManagerUrl));
            Assert.Contains("http://192.168.0.10:5080", File.ReadAllText(path));
        }
        finally
        {
            DeleteTemp(path);
        }
    }

    [Fact]
    public async Task Trigger_SetLabManagerUrl_WithoutStore_Fails()
    {
        var trigger = CreateTrigger(null);

        var response = await trigger.HandleAsync(new LocalControlRequest
        {
            Action = LocalControlActions.SetLabManagerUrl,
            LabManagerUrl = "http://192.168.0.10:5080",
        });

        Assert.False(response.Success);
        Assert.Contains("서버 주소 설정", response.Message);
    }

    private static LocalUpdateTrigger CreateTrigger(AgentServerConfigStore? store)
    {
        var policies = new ServerPolicyProvider((_, _) => Task.FromResult<string?>(null));
        return new LocalUpdateTrigger(
            (_, _, _, _) => throw new NotImplementedException(),
            policies,
            NullLogger<LocalUpdateTrigger>.Instance,
            serverConfig: store);
    }

    private static string TempConfigPath()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ua-agent-{Guid.NewGuid():N}", "agent.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    private static void DeleteTemp(string path)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
            // 테스트 정리 실패는 결과를 가리지 않는다.
        }
    }
}
