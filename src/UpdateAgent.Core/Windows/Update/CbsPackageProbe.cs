using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace UpdateAgent.Core.Windows.Update;

/// <summary>
/// DISM/CBS가 실제로 제거할 수 있는 업데이트 래퍼 패키지를 레지스트리에서 찾는다.
/// 최신 누적 업데이트는 WUA의 IsUninstallable이 false여도 CBS 패키지로는 제거할 수 있으므로
/// 제거 가능 여부를 WUA 플래그만으로 정하면 안 된다.
/// </summary>
public static partial class CbsPackageProbe
{
    private const string PackagesKeyPath =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages";

    // CurrentState 112(0x70)는 설치 완료 상태다. 최신 래퍼만 이 값을 갖고
    // 대체된(superseded) 이전 래퍼는 다른 값을 갖는다.
    private const int InstalledState = 112;

    /// <summary>설치 완료 상태인 Package_for_* 래퍼 패키지 목록.</summary>
    public static IReadOnlyList<CbsUpdatePackage> ReadInstalledWrapperPackages()
    {
        var results = new List<CbsUpdatePackage>();
        try
        {
            using var baseKey = Registry.LocalMachine.OpenSubKey(PackagesKeyPath);
            if (baseKey is null) return results;

            foreach (var name in baseKey.GetSubKeyNames())
            {
                if (!name.StartsWith("Package_for_", StringComparison.OrdinalIgnoreCase)) continue;

                using var key = baseKey.OpenSubKey(name);
                if (key is null) continue;
                if (key.GetValue("CurrentState") is not int state || state != InstalledState) continue;

                var location = key.GetValue("InstallLocation") as string;
                results.Add(new CbsUpdatePackage
                {
                    PackageName = name,
                    KbDigits = ExtractKbDigits(name) ?? ExtractKbDigits(location) ?? "",
                    IsServicingStack = name.Contains("_ServicingStack_", StringComparison.OrdinalIgnoreCase),
                });
            }
        }
        catch
        {
            // 레지스트리를 읽지 못하면 CBS 경로는 없는 것으로 둔다. WUA 판정은 그대로 동작한다.
        }
        return results;
    }

    /// <summary>문자열에서 KB 번호 숫자만 추출한다. 없으면 null이다.</summary>
    public static string? ExtractKbDigits(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var match = KbRegex().Match(text);
        return match.Success ? match.Groups[1].Value : null;
    }

    [GeneratedRegex(@"KB(\d{4,8})", RegexOptions.IgnoreCase)]
    private static partial Regex KbRegex();
}
