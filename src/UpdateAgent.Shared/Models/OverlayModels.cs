namespace UpdateAgent.Shared.Models;

/// <summary>서비스 → SessionHelper 오버레이 메시지.</summary>
public sealed record OverlayMessage
{
    public OverlayMessageKind Kind { get; init; } = OverlayMessageKind.Update;
    public JobSummary? Summary { get; init; }
    public string? Notice { get; init; }

    public static OverlayMessage Show(JobSummary summary) => new()
    {
        Kind = OverlayMessageKind.Show,
        Summary = summary,
    };

    public static OverlayMessage Update(JobSummary summary) => new()
    {
        Kind = OverlayMessageKind.Update,
        Summary = summary,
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
