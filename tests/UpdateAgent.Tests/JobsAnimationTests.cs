using System.IO;

namespace UpdateAgent.Tests;

/// <summary>
/// 진행 중 작업 애니메이션이 CSS에 정의되고 대시보드/모니터가 활성 작업에 적용하는지 고정한다.
/// 접근성(prefers-reduced-motion) 대체 규칙도 함께 확인한다.
/// </summary>
public sealed class JobsAnimationTests
{
    [Fact]
    public void Styles_DefineWorkingAnimationsWithReducedMotionFallback()
    {
        var css = Read("src/UpdateAgent.LabManager/wwwroot/styles.css");

        Assert.Contains("@keyframes work-pulse", css);
        Assert.Contains("@keyframes progress-flow", css);
        Assert.Contains(".work-dot", css);
        Assert.Contains(".progress.working > div", css);
        Assert.Contains("prefers-reduced-motion", css);
    }

    [Fact]
    public void Dashboard_UsesWorkingAnimationOnlyWhenNotPaused()
    {
        var app = Read("src/UpdateAgent.LabManager/wwwroot/app.js");

        // 활성(비종료) 작업 중에서도 일시중지는 진행 중이 아니므로 애니메이션을 끈다.
        Assert.Contains("const working = isActiveJobState(job.state) &&", app);
        Assert.Contains("String(job.state || '').toLowerCase() !== 'paused'", app);
        Assert.Contains("work-dot", app);
        Assert.Contains("working ? ' working' : ''", app);
    }

    [Fact]
    public void Monitor_UsesWorkingAnimationOnlyWhenNotPaused()
    {
        var monitor = Read("src/UpdateAgent.LabManager/wwwroot/monitor.js");

        Assert.Contains("const working = !paused;", monitor);
        Assert.Contains("work-dot", monitor);
        Assert.Contains("function progressBar(percent, working = false)", monitor);
        Assert.Contains("progressBar(job.progressPercent, working)", monitor);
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
