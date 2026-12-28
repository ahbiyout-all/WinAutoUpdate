using Microsoft.AspNetCore.Http;

namespace UpdateAgent.LabManager.Auth;

/// <summary>
/// 선택적 관리자 인증 미들웨어. 토큰이 설정된 경우에만 /api/admin(하위 경로 포함)을 보호한다.
/// /api/health, 정적 대시보드 파일, 에이전트 체크인/진단 API는 기존대로 열어 둔다.
/// </summary>
public sealed class AdminAuthMiddleware
{
    private readonly RequestDelegate _next;
    private readonly AdminAuthenticator _authenticator;

    public AdminAuthMiddleware(RequestDelegate next, AdminAuthenticator authenticator)
    {
        _next = next;
        _authenticator = authenticator;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (_authenticator.IsEnabled &&
            IsAdminPath(context.Request.Path) &&
            !_authenticator.IsAuthenticated(context.Request))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.CacheControl = "no-store";
            context.Response.ContentType = "application/json; charset=utf-8";
            await context.Response.WriteAsJsonAsync(new { error = "관리자 인증이 필요합니다." });
            return;
        }

        await _next(context);
    }

    public static bool IsAdminPath(PathString path) =>
        path.StartsWithSegments("/api/admin", StringComparison.OrdinalIgnoreCase);
}
