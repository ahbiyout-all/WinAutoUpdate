namespace UpdateAgent.Shared.Models;

/// <summary>설치 업데이트 목록/제거의 공용 상한. 서버·에이전트가 같은 값을 쓴다.</summary>
public static class InstalledUpdateLimits
{
    /// <summary>한 번의 제거 명령으로 처리할 최대 건수.</summary>
    public const int MaxRemovalItems = 50;

    /// <summary>스냅샷 한 건에 보관하는 최대 항목 수.</summary>
    public const int MaxSnapshotItems = 1000;
}

/// <summary>이미 설치된 업데이트 한 건과 제거 가능 여부.</summary>
public sealed record InstalledUpdateInfo
{
    public required string UpdateId { get; init; }
    public string RevisionNumber { get; init; } = "";
    public string Title { get; init; } = "";

    /// <summary>WUA 업데이트 종류(Software/Driver). 알 수 없으면 빈 문자열이다.</summary>
    public string UpdateType { get; init; } = "";

    public UpdateCategory Category { get; init; }
    public string CategoryName { get; init; } = "";
    public IReadOnlyList<string> KbArticleIds { get; init; } = [];
    public bool IsSecurity { get; init; }
    public bool IsFeatureUpdate { get; init; }
    public bool IsDriver { get; init; }

    /// <summary>
    /// Windows가 보고한 제거 허용 여부. 속성 조회에 실패했으면 null이며
    /// 이때는 제거 가능으로 단정하지 않는다.
    /// </summary>
    public bool? IsUninstallable { get; init; }

    /// <summary>이 도구가 제거 대상으로 삼을 수 있는지 여부.</summary>
    public bool IsRemovable { get; init; }

    /// <summary>제거할 수 없는 경우 그 이유(한국어 표시용). 제거 가능하면 null이다.</summary>
    public string? RemovalBlockedReason { get; init; }

    /// <summary>제거 방법. "wua"(Windows Update 제거 허용) 또는 "dism"(CBS 패키지 제거)이다.</summary>
    public string? RemovalMethod { get; init; }

    /// <summary>DISM 패키지명. CBS 패키지로 제거하는 경우에만 채워진다.</summary>
    public string? PackageName { get; init; }

    /// <summary>설치 이력에서 확인한 마지막 설치 성공 시각. 확인하지 못했으면 null이다.</summary>
    public DateTimeOffset? InstalledAt { get; init; }

    public string KbLabel =>
        KbArticleIds.Count == 0 ? "KB-" : string.Join(", ", KbArticleIds.Select(k => $"KB{k}"));
}

/// <summary>한 PC의 설치된 업데이트 목록 스냅샷. 서버가 PC별로 최신 1건을 보관한다.</summary>
public sealed record InstalledUpdatesSnapshot
{
    public string AgentId { get; init; } = "";

    /// <summary>목록을 확인한 시각. 아직 확인한 적이 없으면 null이다.</summary>
    public DateTimeOffset? ScannedAt { get; init; }

    public IReadOnlyList<InstalledUpdateInfo> Items { get; init; } = [];

    public int TotalCount => Items?.Count ?? 0;
    public int RemovableCount => Items?.Count(item => item.IsRemovable) ?? 0;
    public int NonRemovableCount => Math.Max(0, TotalCount - RemovableCount);
}

/// <summary>설치 업데이트 제거 명령의 대상 한 건. 에이전트가 실행 전에 다시 검증한다.</summary>
public sealed record RemoveInstalledUpdateItem
{
    public required string UpdateId { get; init; }
    public string RevisionNumber { get; init; } = "";
    public IReadOnlyList<string> KbArticleIds { get; init; } = [];
}

/// <summary>설치 업데이트 제거 명령 payload.</summary>
public sealed record RemoveInstalledUpdatesCommandPayload
{
    public IReadOnlyList<RemoveInstalledUpdateItem> Items { get; init; } = [];

    /// <summary>작업 추적용 상관관계 ID. 에이전트는 무시해도 된다.</summary>
    public string? CorrelationId { get; init; }
}
