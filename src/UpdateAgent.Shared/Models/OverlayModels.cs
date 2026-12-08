namespace UpdateAgent.Shared.Models;

/// <summary>서비스 → SessionHelper 오버레이 메시지.</summary>
public sealed record OverlayMessage
{
    public OverlayMessageKind Kind { get; init; } = OverlayMessageKind.Update;
    public JobSummary? Summary { get; init; }
    public string? Notice { get; init; }

    /// <summary>표시 방식. 이전 서비스와의 호환을 위해 기본값은 전체화면이다.</summary>
    public OverlayMode Mode { get; init; } = OverlayMode.FullOverlay;

    public static OverlayMessage Show(JobSummary summary, OverlayMode mode = OverlayMode.FullOverlay) => new()
    {
        Kind = OverlayMessageKind.Show,
        Summary = summary,
        Mode = mode,
    };

    public static OverlayMessage Update(JobSummary summary, OverlayMode mode = OverlayMode.FullOverlay) => new()
    {
        Kind = OverlayMessageKind.Update,
        Summary = summary,
        Mode = mode,
    };

    public static OverlayMessage Hide(string? notice = null) => new()
    {
        Kind = OverlayMessageKind.Hide,
        Notice = notice,
    };
}

public enum OverlayMessageKind
{
    Show = 0,
    Update = 1,
    Hide = 2,
    // 3은 사용하지 않던 Ping이다. 기존 숫자 매핑을 바꾸지 않기 위해 남겨 둔다.
}
