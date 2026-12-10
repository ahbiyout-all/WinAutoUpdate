using UpdateAgent.Shared.Models;

namespace UpdateAgent.LabManager.Services;

/// <summary>
/// 자동 로그온 설정 요청에서 Windows 암호를 새로 받아야 하는지 판단한다.
/// 이미 설정된 PC라도 계정이 다르면 기존 암호를 재사용할 수 없으므로 암호가 필요하다.
/// </summary>
public static class AutoLogonRequestPolicy
{
    /// <summary>암호가 필요하면 사용자에게 보여줄 오류를, 아니면 null을 돌려준다.</summary>
    public static string? GetPasswordError(
        string? password,
        bool skipIfConfigured,
        AutoLogonInfo? current,
        string? userName,
        string? domain,
        string? machineName)
    {
        if (!string.IsNullOrEmpty(password)) return null;
        if (!skipIfConfigured) return "Windows 암호를 1~256자로 입력하세요.";
        if (current is not { Configured: true })
        {
            return "이 PC는 아직 Windows 자동 로그온이 설정되지 않아 Windows 암호가 필요합니다.";
        }
        if (!AutoLogonAccount.MatchesConfigured(current, userName, domain, machineName))
        {
            return "이미 설정된 계정과 다릅니다. 계정을 바꾸려면 Windows 암호를 입력하세요.";
        }
        return null;
    }
}
