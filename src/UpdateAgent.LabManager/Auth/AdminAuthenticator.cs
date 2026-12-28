using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using UpdateAgent.LabManager.Configuration;

namespace UpdateAgent.LabManager.Auth;

/// <summary>
/// 선택적 관리자 토큰 검증기. 설정된 토큰과 요청 토큰을 SHA-256 해시로 바꿔
/// 고정 시간 비교(FixedTimeEquals)하므로 토큰 길이·앞부분 일치 여부를 타이밍으로 노출하지 않는다.
/// 토큰은 X-Admin-Token 헤더 또는 Authorization: Bearer 헤더로만 받는다(쿼리 문자열 거부).
/// </summary>
public sealed class AdminAuthenticator
{
    private readonly byte[]? _expectedTokenHash;

    public AdminAuthenticator(string? configuredToken)
    {
        var token = Normalize(configuredToken);
        if (token is not null)
        {
            _expectedTokenHash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        }
    }

    public bool IsEnabled => _expectedTokenHash is not null;

    public bool IsAuthenticated(HttpRequest request)
    {
        if (!IsEnabled) return true;
        if (request is null) return false;

        var presented = ExtractToken(request);
        if (presented is null) return false;

        var presentedHash = SHA256.HashData(Encoding.UTF8.GetBytes(presented));
        return CryptographicOperations.FixedTimeEquals(presentedHash, _expectedTokenHash!);
    }

    public static string? ExtractToken(HttpRequest request)
    {
        if (request.Headers.TryGetValue(AdminAuthOptions.HeaderName, out var headerValues))
        {
            if (headerValues.Count != 1) return null;
            return Normalize(headerValues[0]);
        }

        if (request.Headers.TryGetValue("Authorization", out var authorizationValues))
        {
            if (authorizationValues.Count != 1) return null;
            var value = authorizationValues[0]?.Trim();
            if (value is null || !value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            return Normalize(value["Bearer ".Length..]);
        }

        return null;
    }

    private static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.Trim();
    }
}
