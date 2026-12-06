using UpdateAgent.Guards;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.LabManager.Services;

/// <summary>
/// 에이전트가 보고한 설치 업데이트 스냅샷을 저장 전에 정리하는 규칙.
/// 잘못된 ID 항목을 버리고 문자열 길이를 제한해 DB와 대시보드가 비대해지지 않게 한다.
/// </summary>
public static class InstalledUpdatesGuard
{
    /// <summary>스냅샷 한 건에 보관하는 최대 항목 수.</summary>
    public const int MaxItems = InstalledUpdateLimits.MaxSnapshotItems;

    public static InstalledUpdatesSnapshot? Sanitize(
        string canonicalAgentId,
        InstalledUpdatesSnapshot? snapshot)
    {
        if (snapshot is null) return null;

        var items = new List<InstalledUpdateInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in snapshot.Items ?? [])
        {
            if (item is null) continue;
            var updateId = (item.UpdateId ?? "").Trim();
            if (!TextGuard.IsSafeIdentifier(updateId)) continue;

            var revision = TextGuard.Truncate(item.RevisionNumber, 64);
            if (!seen.Add(updateId + "|" + revision)) continue;

            items.Add(item with
            {
                UpdateId = updateId,
                RevisionNumber = revision,
                Title = TextGuard.Truncate(item.Title, 256),
                UpdateType = TextGuard.Truncate(item.UpdateType, 32),
                CategoryName = TextGuard.Truncate(item.CategoryName, TextGuard.MaxLabelLength),
                KbArticleIds = (item.KbArticleIds ?? [])
                    .Where(kb => !string.IsNullOrWhiteSpace(kb))
                    .Take(16)
                    .Select(kb => TextGuard.Truncate(kb.Trim(), 32))
                    .ToList(),
                RemovalBlockedReason = string.IsNullOrWhiteSpace(item.RemovalBlockedReason)
                    ? null
                    : TextGuard.Truncate(item.RemovalBlockedReason, TextGuard.MaxLabelLength),
                RemovalMethod = string.IsNullOrWhiteSpace(item.RemovalMethod)
                    ? null
                    : TextGuard.Truncate(item.RemovalMethod, 16),
                PackageName = string.IsNullOrWhiteSpace(item.PackageName)
                    ? null
                    : TextGuard.Truncate(item.PackageName, 256),
                InstalledAt = item.InstalledAt?.ToUniversalTime(),
            });

            if (items.Count >= MaxItems) break;
        }

        return snapshot with
        {
            AgentId = canonicalAgentId,
            ScannedAt = snapshot.ScannedAt?.ToUniversalTime(),
            Items = items,
        };
    }
}
