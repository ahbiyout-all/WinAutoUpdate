using System.Text;

namespace UpdateAgent.Tests;

/// <summary>역할별 아이콘 자산이 올바른 다중 해상도 ICO이며 각 앱에 연결되는지 검증한다.</summary>
public sealed class IconAssetTests
{
    [Theory]
    [InlineData("assets/icons/UpdateAgent.Agent.ico")]
    [InlineData("assets/icons/UpdateAgent.LabManager.ico")]
    [InlineData("src/UpdateAgent.LabManager/wwwroot/favicon.ico")]
    public void RoleIcons_AreMultiResolutionIcoFiles(string relativePath)
    {
        var bytes = ReadBytes(relativePath);

        Assert.True(bytes.Length > 10_000);
        Assert.Equal(0, BitConverter.ToUInt16(bytes, 0));
        Assert.Equal(1, BitConverter.ToUInt16(bytes, 2));
        var count = BitConverter.ToUInt16(bytes, 4);
        Assert.True(count >= 8);

        var widths = new HashSet<int>();
        for (var i = 0; i < count; i++)
        {
            widths.Add(bytes[6 + i * 16]);
        }

        Assert.Contains(16, widths);
        Assert.Contains(32, widths);
        Assert.Contains(48, widths);
        Assert.Contains(0, widths); // 256px entry
    }

    [Fact]
    public void RoleIcons_AreDistinctAndFaviconMatchesLabManagerIcon()
    {
        var agent = ReadBytes("assets/icons/UpdateAgent.Agent.ico");
        var labManager = ReadBytes("assets/icons/UpdateAgent.LabManager.ico");
        var favicon = ReadBytes("src/UpdateAgent.LabManager/wwwroot/favicon.ico");

        Assert.NotEqual(agent, labManager);
        Assert.Equal(labManager, favicon);
    }

    [Fact]
    public void RoleIcons_AreAppliedToDesktopsInstallersAndWebApps()
    {
        Assert.Contains(
            "<ApplicationIcon>..\\..\\assets\\icons\\UpdateAgent.Agent.ico</ApplicationIcon>",
            Read("src/UpdateAgent.Agent.Desktop/UpdateAgent.Agent.Desktop.csproj"));
        Assert.Contains(
            "<ApplicationIcon>..\\..\\assets\\icons\\UpdateAgent.LabManager.ico</ApplicationIcon>",
            Read("src/UpdateAgent.LabManager.Desktop/UpdateAgent.LabManager.Desktop.csproj"));
        Assert.Contains(
            "SetupIconFile=..\\..\\assets\\icons\\UpdateAgent.Agent.ico",
            Read("installer/InnoSetup/UpdateAgent.Agent.iss"));
        Assert.Contains(
            "SetupIconFile=..\\..\\assets\\icons\\UpdateAgent.LabManager.ico",
            Read("installer/InnoSetup/UpdateAgent.LabManager.iss"));
        Assert.Contains(
            "SourceFile=\"..\\..\\assets\\icons\\UpdateAgent.Agent.ico\"",
            Read("installer/UpdateAgent.Agent.Installer/Package.wxs"));
        Assert.Contains("href=\"favicon.ico\"", Read("src/UpdateAgent.LabManager/wwwroot/index.html"));
        Assert.Contains("href=\"favicon.ico\"", Read("src/UpdateAgent.LabManager/wwwroot/monitor.html"));
    }

    private static byte[] ReadBytes(string relativePath)
    {
        var path = Path.Combine(FindRepoRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(path), $"Missing repository file: {relativePath}");
        return File.ReadAllBytes(path);
    }

    private static string Read(string relativePath) =>
        Encoding.UTF8.GetString(ReadBytes(relativePath)).Replace("\r\n", "\n");

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Directory.Build.props")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Repository root not found.");
    }
}
