using UpdateAgent.Core.Maestro;
using UpdateAgent.Core.Preflight;
using UpdateAgent.Core.Windows;
using UpdateAgent.Core.Windows.Update;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Tests;

/// <summary>
/// 사전 점검에서 "재부팅 대기"를 "WU 사용 중"보다 먼저 판정하는 순서를 고정한다.
/// 이미 받아 둔 업데이트 때문에 재부팅이 필요한 PC가 TrustedInstaller 실행만으로
/// 작업 시작을 막히지 않아야 한다.
/// </summary>
public sealed class PreflightCheckOrderTests
{
    private static readonly OsInfo Windows11 =
        WindowsOsInfoProvider.Create("Windows 11 Pro", "Professional", "25H2", 26200);

    [Fact]
    public void PendingReboot_IsCheckedBeforeWuaBusy_AndDoesNotBlockAutoPolicy()
    {
        var status = new WuaSystemStatus
        {
            RebootRequired = true,
            IsWuServiceRunning = true,
        };

        var checks = WindowsPreflightChecker.EvaluateWuaChecks(status);

        Assert.Collection(
            checks,
            reboot =>
            {
                Assert.Equal("재부팅 대기", reboot.Name);
                Assert.Equal(PreflightStatus.Warn, reboot.Status);
                Assert.Contains("먼저 재부팅", reboot.Message);
            },
            wua =>
            {
                Assert.Equal("Windows Update 점검", wua.Name);
                Assert.Equal(PreflightStatus.Warn, wua.Status);
                Assert.Contains("자동 재부팅", wua.Message);
            });
    }

    [Fact]
    public void BusyWithoutPendingReboot_StillBlocks()
    {
        var check = WindowsPreflightChecker.EvaluateWuaStatus(
            new WuaSystemStatus { IsWuServiceRunning = true });

        Assert.Equal(PreflightStatus.Block, check.Status);
        Assert.Equal("Windows Update 사용 중", check.Name);
        Assert.Contains("진행 중", check.Message);
    }

    [Fact]
    public void PendingReboot_WithManualPolicy_ExplainsManualReboot()
    {
        var busy = WindowsPreflightChecker.EvaluateWuaChecks(
            new WuaSystemStatus { RebootRequired = true, InstallerBusy = true },
            RebootPolicy.Never);

        Assert.Equal("재부팅 대기", busy[0].Name);
        Assert.Equal(PreflightStatus.Warn, busy[0].Status);
        Assert.Contains("수동 재부팅", busy[0].Message);
        // WU가 실제로 사용 중이면 스캔이 실패할 수 있으므로 재부팅을 먼저 하도록 차단한다.
        Assert.Equal(PreflightStatus.Block, busy[1].Status);
        Assert.Contains("수동 재부팅", busy[1].Message);

        var idle = WindowsPreflightChecker.EvaluateWuaChecks(
            new WuaSystemStatus { RebootRequired = true },
            RebootPolicy.Never);

        Assert.Equal(PreflightStatus.Warn, idle[1].Status);
        Assert.Contains("수동 재부팅", idle[1].Message);
    }

    [Fact]
    public async Task CheckAsync_ReportsRebootBeforeWuaBusy()
    {
        var checker = new WindowsPreflightChecker(
            new FakeWua(new WuaSystemStatus
            {
                RebootRequired = true,
                IsWuServiceRunning = true,
            }),
            dryRun: true);

        var result = await checker.CheckAsync(
            UpdatePolicy.Default with { RequireMaestroManualConfirmation = false },
            Windows11,
            MaestroDetectionResult.NotInstalled,
            maestroConfirmed: false);

        var relevant = result.Checks
            .Where(c => c.Name is "재부팅 대기" or "Windows Update 점검")
            .Select(c => c.Name)
            .ToList();

        Assert.Equal(["재부팅 대기", "Windows Update 점검"], relevant);
    }

    private sealed class FakeWua : IWuaClient
    {
        private readonly WuaSystemStatus _status;

        public FakeWua(WuaSystemStatus status) => _status = status;

        public Task<WuaScanResult> ScanAsync(
            bool includeDrivers, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<WuaOperationResult> DownloadAsync(
            WuaUpdate update, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<WuaInstallResult> InstallAsync(
            WuaUpdate update, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<WuaSystemStatus> GetSystemStatusAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(_status);

        public Task<bool> IsBusyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_status.IsBusy);
    }
}
