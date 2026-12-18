using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using UpdateAgent.Core.Windows;
using UpdateAgent.Core.Windows.Update;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Core.Preflight;

public interface IPreflightChecker
{
    Task<PreflightResult> CheckAsync(
        UpdatePolicy policy,
        OsInfo os,
        MaestroDetectionResult maestro,
        bool maestroConfirmed,
        CancellationToken cancellationToken = default);
}

/// <summary>작업 시작 전 환경/안전 점검.</summary>
public sealed class WindowsPreflightChecker : IPreflightChecker
{
    private readonly IWuaClient _wua;
    private readonly bool _dryRun;

    public WindowsPreflightChecker(IWuaClient wua, bool dryRun = false)
    {
        _wua = wua;
        _dryRun = dryRun;
    }

    public async Task<PreflightResult> CheckAsync(
        UpdatePolicy policy,
        OsInfo os,
        MaestroDetectionResult maestro,
        bool maestroConfirmed,
        CancellationToken cancellationToken = default)
    {
        var checks = new List<PreflightCheck>
        {
            CheckAdministrator(_dryRun),
            CheckOs(os),
            CheckDisk(policy),
            CheckPower(),
            CheckNetwork(),
            CheckWsus(),
            EvaluateMaestro(maestro, maestroConfirmed, policy),
            CheckBitLocker(),
            CheckSecureBootState(),
        };

        try
        {
            var status = await _wua.GetSystemStatusAsync(cancellationToken);
            // 재부팅 대기를 먼저 표시하고, WU 사용 중 판정이 그 대기를 가리지 않게 한다.
            checks.AddRange(EvaluateWuaChecks(status, policy.RebootPolicy));
        }
        catch (Exception ex)
        {
            checks.Add(PreflightCheck.Warn("Windows Update 상태", $"WUA 상태를 확인할 수 없습니다: {ex.Message}"));
        }

        return new PreflightResult { Checks = checks };
    }

    /// <summary>
    /// WUA 상태 점검을 재부팅 대기 → 사용 중 순서로 만든다. 이미 받아 둔 업데이트로
    /// 재부팅이 필요한 PC는 TrustedInstaller가 실행 중이어도 자동 정책에서 먼저 재부팅해
    /// 작업을 이어갈 수 있으므로, "사용 중"만으로 시작을 막지 않는다.
    /// </summary>
    public static IReadOnlyList<PreflightCheck> EvaluateWuaChecks(
        WuaSystemStatus status,
        RebootPolicy rebootPolicy = RebootPolicy.Auto) =>
    [
        EvaluateRebootStatus(status, rebootPolicy),
        EvaluateWuaStatus(status, rebootPolicy),
    ];

    /// <summary>
    /// WUA 상태를 점검한다. LastError가 있으면 WU 서비스/설치 상태를 신뢰할 수 없으므로
    /// "다른 설치 작업이 없습니다"라고 단정하지 않는다.
    /// </summary>
    public static PreflightCheck EvaluateWuaStatus(
        WuaSystemStatus status,
        RebootPolicy rebootPolicy = RebootPolicy.Auto)
    {
        if (!string.IsNullOrWhiteSpace(status.LastError))
        {
            return PreflightCheck.Block(
                "Windows Update 상태",
                $"다른 설치 작업 여부를 확인할 수 없습니다: {status.LastError}. 완료 후 다시 시도하세요.");
        }

        if (status.RebootRequired)
        {
            // 재부팅 대기가 있으면 실제 설치가 이미 끝난 상태일 수 있고,
            // 자동 정책은 검색 전에 재부팅하므로 WU/TrustedInstaller 실행만으로 막지 않는다.
            if (rebootPolicy == RebootPolicy.Auto)
            {
                return PreflightCheck.Warn(
                    "Windows Update 점검",
                    "이미 받아 둔 업데이트를 적용하기 위해 재부팅이 필요합니다. 자동 재부팅이 허용되면 검색 전에 재부팅한 뒤 계속합니다.");
            }

            var manualMessage =
                "이미 받아 둔 업데이트를 적용하기 위해 재부팅이 필요합니다. " +
                "수동 재부팅 정책이므로 Windows를 재부팅한 뒤 작업을 시작하세요.";
            return status.IsBusy
                ? PreflightCheck.Block("Windows Update 점검", manualMessage)
                : PreflightCheck.Warn("Windows Update 점검", manualMessage);
        }

        if (status.IsBusy)
        {
            return PreflightCheck.Block(
                "Windows Update 사용 중",
                "다른 Windows Update/Maestro 업데이트 설치가 진행 중입니다. 완료 후 다시 시도하세요.");
        }

        // wuauserv는 필요할 때 자동 시작되므로 차단하지 않는다. 다만 꺼져 있으면
        // 검색/설치 첫 호출이 느려지거나 실패할 수 있어 안내만 남긴다.
        if (status.WindowsUpdateServiceRunning == false)
        {
            return PreflightCheck.Warn(
                "Windows Update 서비스",
                "Windows Update 서비스(wuauserv)가 실행 중이 아닙니다. " +
                "검색/설치 시 자동으로 시작되지만 실패하면 서비스 상태를 확인하세요.");
        }

        return PreflightCheck.Pass("Windows Update 상태", "다른 설치 작업이 없습니다.");
    }

    public static PreflightCheck EvaluateRebootStatus(
        WuaSystemStatus status,
        RebootPolicy rebootPolicy = RebootPolicy.Auto)
    {
        if (!string.IsNullOrWhiteSpace(status.LastError))
        {
            return PreflightCheck.Warn(
                "재부팅 상태",
                $"재부팅 대기 여부를 확인할 수 없습니다: {status.LastError}");
        }

        if (!status.RebootRequired)
            return PreflightCheck.Pass("재부팅 상태", "대기 중인 재부팅이 없습니다.");

        return rebootPolicy == RebootPolicy.Auto
            ? PreflightCheck.Warn(
                "재부팅 대기",
                "이전 업데이트 설치로 재부팅이 필요합니다. 자동 재부팅이 허용되면 작업 시작 시 먼저 재부팅한 뒤 계속합니다.")
            : PreflightCheck.Warn(
                "재부팅 대기",
                "이전 업데이트 설치로 재부팅이 필요합니다. 수동 재부팅 정책이므로 Windows를 재부팅한 뒤 작업을 시작하세요.");
    }

    private static PreflightCheck CheckAdministrator(bool dryRun)
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        var principal = new System.Security.Principal.WindowsPrincipal(identity);
        var isAdmin = principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);

        if (isAdmin)
            return PreflightCheck.Pass("관리자 권한", "관리자 권한으로 실행 중입니다.");

        // DRY RUN은 실제 설치를 하지 않으므로 관리자 권한 없이도 흐름을 검증할 수 있다.
        return dryRun
            ? PreflightCheck.Warn("관리자 권한", "DRY RUN: 관리자 권한 없이 흐름만 검증합니다.")
            : PreflightCheck.Block("관리자 권한", "Windows Update 설치에는 관리자 권한이 필요합니다.");
    }

    private static PreflightCheck CheckOs(OsInfo os)
    {
        if (os.Build == 0)
            return PreflightCheck.Warn("운영체제", "OS 버전을 확인할 수 없습니다.");

        if (os.IsServer && os.Build < 14393)
            return PreflightCheck.Block("운영체제", $"지원되지 않는 서버 버전입니다: {os.SupportSummary}");

        if (!os.IsServer && os.Build < 10240)
            return PreflightCheck.Block("운영체제", $"지원되지 않는 Windows 버전입니다: {os.SupportSummary}");

        if (os.IsServerCore)
            return PreflightCheck.Pass("운영체제", $"{os.SupportSummary} — 헤드리스 모드로 진행합니다.");

        if (os.IsWindows10)
            return PreflightCheck.Warn("운영체제",
                $"{os.SupportSummary}. Windows 10은 ESU 라이선스가 필요합니다.");

        if (os.IsLtsc)
            return PreflightCheck.Warn("운영체제",
                $"{os.SupportSummary}. Windows Update가 제공하는 LTSC 업데이트만 설치됩니다.");

        return PreflightCheck.Pass("운영체제", os.SupportSummary);
    }

    private static PreflightCheck CheckDisk(UpdatePolicy policy)
    {
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            var drive = new DriveInfo(root);
            var freeMb = drive.AvailableFreeSpace / 1024 / 1024;
            return freeMb >= policy.MinimumFreeDiskMb
                ? PreflightCheck.Pass("디스크 공간", $"시스템 드라이브 여유 공간 {freeMb:N0} MB")
                : PreflightCheck.Block("디스크 공간",
                    $"여유 공간이 부족합니다. {freeMb:N0} MB / 최소 {policy.MinimumFreeDiskMb:N0} MB");
        }
        catch (Exception ex)
        {
            return PreflightCheck.Warn("디스크 공간", $"디스크 공간을 확인할 수 없습니다: {ex.Message}");
        }
    }

    private static PreflightCheck CheckPower()
    {
        try
        {
            if (!GetSystemPowerStatus(out var status)) return PreflightCheck.Warn("전원", "전원 상태를 확인할 수 없습니다.");

            const byte noSystemBattery = 128;
            if ((status.BatteryFlag & noSystemBattery) != 0)
                return PreflightCheck.Pass("전원", "AC 전원 (배터리 없음)");

            if (status.ACLineStatus == 1)
                return PreflightCheck.Pass("전원", $"AC 전원 연결됨 (배터리 {status.BatteryLifePercent}%)");

            return PreflightCheck.Block("전원", "배터리 전원입니다. 업데이트/재부팅 중 전원이 꺼질 수 있어 AC 전원 연결이 필요합니다.");
        }
        catch (Exception ex)
        {
            return PreflightCheck.Warn("전원", ex.Message);
        }
    }

    private static PreflightCheck CheckNetwork()
    {
        return System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable()
            ? PreflightCheck.Pass("네트워크", "네트워크에 연결되어 있습니다.")
            : PreflightCheck.Block("네트워크", "네트워크 연결이 없습니다. Windows Update를 받을 수 없습니다.");
    }

    private static PreflightCheck CheckWsus()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU");
            var useWuServer = key?.GetValue("UseWUServer");
            if (useWuServer is int i && i == 1)
            {
                return PreflightCheck.Warn("WSUS/정책",
                    "WSUS 또는 중앙 정책이 적용된 PC입니다. 승인된 업데이트만 설치되며 정책을 우회할 수 없습니다.");
            }

            using var wuKey = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate");
            if (wuKey?.GetValue("TargetReleaseVersion") is int target && target == 1)
            {
                return PreflightCheck.Warn("WSUS/정책",
                    "TargetReleaseVersion 정책이 설정되어 있습니다. 기능 업데이트 대상이 제한됩니다.");
            }

            return PreflightCheck.Pass("WSUS/정책", "중앙 Windows Update 정책이 감지되지 않았습니다.");
        }
        catch
        {
            return PreflightCheck.Warn("WSUS/정책", "Windows Update 정책을 확인할 수 없습니다.");
        }
    }

    /// <summary>마에스트로 감지 결과를 사전 점검 항목으로 변환한다.</summary>
    public static PreflightCheck EvaluateMaestro(
        MaestroDetectionResult maestro,
        bool maestroConfirmed,
        UpdatePolicy policy)
    {
        // 감지 자체가 실패했으면 "미설치"라고 단정하지 않는다. 설치되어 있을 수 있으므로
        // 교사가 복원 설정을 직접 확인하도록 경고한다.
        if (maestro.DetectionFailed && !maestro.Installed)
            return PreflightCheck.Warn("Maestro 복원",
                "Maestro 설치 여부를 확인할 수 없습니다. 설치된 경우 복원 보호를 수동 모드로 전환했는지 확인하세요.");

        if (!maestro.Installed)
            return PreflightCheck.Pass("Maestro 복원", "Maestro Network 7이 감지되지 않았습니다.");

        if (!policy.RequireMaestroManualConfirmation || maestroConfirmed)
        {
            return PreflightCheck.Pass("Maestro 복원",
                "교사가 복원 보호 해제를 확인했습니다. (수동 확인)");
        }

        return PreflightCheck.Block("Maestro 복원",
            "Maestro 복원을 '매 부팅 자동 복구'에서 '수동 복구/해제'로 전환한 뒤 확인란을 체크해야 합니다.");
    }

    private static PreflightCheck CheckBitLocker()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\cimv2\security\microsoftvolumeencryption",
                "SELECT DriveLetter, ProtectionStatus, ConversionStatus FROM Win32_EncryptableVolume");
            foreach (var item in searcher.Get())
            {
                using (item)
                {
                    var drive = item["DriveLetter"]?.ToString();
                    var protection = Convert.ToInt32(item["ProtectionStatus"] ?? 0);
                    if (protection is 1 or 2)
                    {
                        return PreflightCheck.Warn("BitLocker",
                            $"{drive} 드라이브에 BitLocker가 켜져 있습니다. PIN/복구 키 입력이 필요하면 재부팅 후 자동 재개가 불가능합니다.");
                    }
                }
            }

            return PreflightCheck.Pass("BitLocker", "BitLocker 보호가 감지되지 않았습니다.");
        }
        catch
        {
            return PreflightCheck.Warn("BitLocker", "BitLocker 상태를 확인할 수 없습니다.");
        }
    }

    private static PreflightCheck CheckSecureBootState()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
            var enabled = key?.GetValue("UEFISecureBootEnabled");
            return enabled is int i && i == 1
                ? PreflightCheck.Pass("보안 부팅", "UEFI 보안 부팅이 활성화되어 있습니다.")
                : PreflightCheck.Warn("보안 부팅", "보안 부팅이 비활성화되어 있거나 확인할 수 없습니다.");
        }
        catch
        {
            return PreflightCheck.Warn("보안 부팅", "보안 부팅 상태를 확인할 수 없습니다.");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
}
