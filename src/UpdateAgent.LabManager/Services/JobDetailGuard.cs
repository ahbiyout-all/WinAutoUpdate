using UpdateAgent.Guards;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.LabManager.Services;

/// <summary>
/// 에이전트가 보고한 작업 상세를 서버 저장 전에 정규화한다.
/// null 원소는 대시보드 렌더링을 중단시키고, 긴 문자열은 DB/SSE 응답을 팽창시키므로
/// 항목 수와 표시 문자열에 상한을 둔다.
/// </summary>
internal static class JobDetailGuard
{
    public const int MaxItems = 500;
    public const int MaxPreflightChecks = 100;

    public static JobDetail Sanitize(JobDetail detail) => detail with
    {
        Policy = detail.Policy is { } policy
            ? policy with
            {
                MaintenanceWindowStart = policy.MaintenanceWindowStart is { } start
                    ? TextGuard.Truncate(start, 16)
                    : null,
                MaintenanceWindowEnd = policy.MaintenanceWindowEnd is { } end
                    ? TextGuard.Truncate(end, 16)
                    : null,
            }
            : UpdatePolicy.Default,
        Items = (detail.Items ?? [])
            .OfType<JobItem>()
            .Take(MaxItems)
            .Select(item => item with
            {
                UpdateId = TextGuard.Truncate(item.UpdateId, TextGuard.MaxIdentifierLength),
                KbArticleIds = TextGuard.Truncate(item.KbArticleIds, TextGuard.MaxLabelLength),
                Title = TextGuard.Truncate(item.Title, TextGuard.MaxAuditTextLength),
                Error = item.Error is null
                    ? null
                    : TextGuard.Truncate(item.Error, TextGuard.MaxAuditTextLength),
            })
            .ToList(),
        PreflightChecks = (detail.PreflightChecks ?? [])
            .OfType<PreflightCheck>()
            .Take(MaxPreflightChecks)
            .Select(check => check with
            {
                Name = TextGuard.Truncate(check.Name, TextGuard.MaxLabelLength),
                Message = TextGuard.Truncate(check.Message, TextGuard.MaxAuditTextLength),
            })
            .ToList(),
        MarkerVerification = SanitizeMarker(detail.MarkerVerification),
    };

    private static MarkerVerificationResult? SanitizeMarker(MarkerVerificationResult? marker)
    {
        if (marker is null) return null;

        return marker with
        {
            Message = TextGuard.Truncate(marker.Message, TextGuard.MaxAuditTextLength),
            Marker = marker.Marker is { } restore
                ? restore with
                {
                    JobId = TextGuard.Truncate(restore.JobId, TextGuard.MaxIdentifierLength),
                    AgentId = TextGuard.Truncate(restore.AgentId, TextGuard.MaxIdentifierLength),
                    Nonce = TextGuard.Truncate(restore.Nonce, TextGuard.MaxLabelLength),
                    Phase = TextGuard.Truncate(restore.Phase, TextGuard.MaxLabelLength),
                }
                : null,
        };
    }
}
