namespace UpdateAgent.LabManager.Configuration;

/// <summary>
/// 선택적 관리자 인증 설정. Token이 비어 있으면 기존처럼 /api/admin/*이 열려 있다.
/// 토큰은 관리자 API와 대시보드가 요청 헤더로 보내며 URL·로그에는 남기지 않는다.
/// </summary>
public sealed class AdminAuthOptions
{
    public const string HeaderName = "X-Admin-Token";

    public string? Token { get; set; }

    public bool IsEnabled => !string.IsNullOrWhiteSpace(Token);

    public string? ResolveToken() => IsEnabled ? Token!.Trim() : null;
}
