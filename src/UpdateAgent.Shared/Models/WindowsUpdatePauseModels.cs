namespace UpdateAgent.Shared.Models;

/// <summary>
/// Windows 자체 업데이트 일시중지 명령의 페이로드.
/// Days가 0 이하이면 에이전트가 감지한 OS별 숨은 최대 일수(FlightSettingsMaxPauseDays)를 쓴다.
/// </summary>
public sealed record PauseWindowsUpdateCommandPayload
{
    public int Days { get; init; }
}
