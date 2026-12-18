using System.IO;
using System.Text.Json.Nodes;
using UpdateAgent.Service.Commands;
using UpdateAgent.Service.Configuration;

namespace UpdateAgent.Tests;

/// <summary>
/// 앱(에이전트) 자동 업데이트 승인 옵션을 검증한다. 기본값은 승인이며,
/// 트레이에서 끄면 서버가 확인을 요구할 때 사용자에게 묻는다.
/// </summary>
public sealed class AgentUpdateApprovalTests
{
    [Fact]
    public void AgentOptions_DefaultAutoApproveIsTrue()
    {
        Assert.True(new AgentOptions().AutoApproveAppUpdate);
    }

    [Theory]
    [InlineData(true, true, false)]   // 서버 요구 + 자동 승인 → 묻지 않음
    [InlineData(true, false, true)]   // 서버 요구 + 자동 승인 꺼짐 → 물음
    [InlineData(false, true, false)]  // 서버 미요구 → 묻지 않음
    [InlineData(false, false, false)] // 서버 미요구 → 묻지 않음
    public void ShouldAskUserForAppUpdate_Matrix(
        bool requireUserConfirmation, bool autoApprove, bool expected)
    {
        Assert.Equal(
            expected,
            CommandExecutor.ShouldAskUserForAppUpdate(requireUserConfirmation, autoApprove));
    }

    [Fact]
    public void ConfigStore_SetsAutoApproveAndPreservesServerUrl()
    {
        var directory = Path.Combine(
            Path.GetTempPath(), "UpdateAgentApprovalTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var configPath = Path.Combine(directory, "agent.json");
        try
        {
            var store = new AgentServerConfigStore(configPath);

            // 서버 주소를 먼저 저장한 뒤 승인 옵션을 바꿔도 주소가 유지되어야 한다.
            Assert.True(store.TrySetLabManagerUrl("http://192.168.0.10:5080", out _, out _));
            Assert.True(store.TrySetAutoApproveAppUpdate(false, out var error), error);

            var agent = JsonNode.Parse(File.ReadAllText(configPath))!["Agent"]!;
            Assert.False((bool)agent["AutoApproveAppUpdate"]!);
            Assert.Equal("http://192.168.0.10:5080", (string)agent["LabManagerUrl"]!);
            Assert.True((bool)agent["CheckInEnabled"]!);

            Assert.True(store.TrySetAutoApproveAppUpdate(true, out error), error);
            agent = JsonNode.Parse(File.ReadAllText(configPath))!["Agent"]!;
            Assert.True((bool)agent["AutoApproveAppUpdate"]!);
            Assert.Equal("http://192.168.0.10:5080", (string)agent["LabManagerUrl"]!);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Tray_ExposesAutoApproveMenuItemDefaultChecked()
    {
        var tray = Read("src/UpdateAgent.Tray/TrayApplication.cs");
        var models = Read("src/UpdateAgent.Shared/Models/LocalControlModels.cs");

        Assert.Contains("\"앱 자동 업데이트 승인\"", tray);
        Assert.Contains("CheckOnClick = true", tray);
        Assert.Contains("Checked = true", tray);
        Assert.Contains("LocalControlActions.SetAutoApproveAppUpdate", tray);
        Assert.Contains("SetAutoApproveAppUpdate", models);
    }

    private static string Read(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Directory.Build.props")))
            {
                return File.ReadAllText(Path.Combine(
                    dir.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Repository root not found.");
    }
}
