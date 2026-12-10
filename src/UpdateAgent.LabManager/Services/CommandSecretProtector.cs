using System.Security.Cryptography;
using System.Text;

namespace UpdateAgent.LabManager.Services;

/// <summary>
/// 서버 DB에 배달 전까지만 보관하는 민감한 명령 payload(예: Windows 자동 로그온 암호)를
/// DPAPI(LocalMachine)로 보호한다. DB 파일을 복사해도 평문 암호가 보이지 않게 한다.
/// </summary>
public static class CommandSecretProtector
{
    private static readonly byte[] Entropy =
        Encoding.UTF8.GetBytes("UpdateAgent.LabManager.CommandSecret.v1");

    public static string Protect(string plaintext)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "자동 로그온 자격 증명 보호는 Windows에서만 지원합니다.");
        }

        var bytes = Encoding.UTF8.GetBytes(plaintext);
        var protectedBytes = ProtectedData.Protect(bytes, Entropy, DataProtectionScope.LocalMachine);
        return Convert.ToBase64String(protectedBytes);
    }

    /// <summary>복호화 실패(다른 PC의 DPAPI 데이터, 손상)는 null로 돌려준다.</summary>
    public static string? TryUnprotect(string? protectedText)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(protectedText)) return null;

        try
        {
            var protectedBytes = Convert.FromBase64String(protectedText);
            var bytes = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.LocalMachine);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }
}
