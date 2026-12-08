namespace UpdateAgent.Shared.Models;

/// <summary>
/// 업데이트를 실제로 시작하기 전에 보여주는 안내 카운트다운.
/// 남은 시간을 세고, 사용자가 "지금 시작"을 누르면 즉시 끝낼 수 있다.
/// WPF에 의존하지 않아 단위 테스트로 시간 흐름을 검증할 수 있다.
/// </summary>
public sealed class StartCountdown
{
    public const int DefaultSeconds = 30;

    public StartCountdown(int totalSeconds = DefaultSeconds)
    {
        TotalSeconds = Math.Max(1, totalSeconds);
        RemainingSeconds = TotalSeconds;
    }

    public int TotalSeconds { get; }

    public int RemainingSeconds { get; private set; }

    public int ElapsedSeconds => TotalSeconds - RemainingSeconds;

    public bool IsFinished => RemainingSeconds <= 0;

    /// <summary>1초 경과. true를 반환하면 카운트다운이 끝나 자동으로 시작해야 한다.</summary>
    public bool Tick()
    {
        if (RemainingSeconds > 0)
        {
            RemainingSeconds--;
        }

        return IsFinished;
    }

    /// <summary>"지금 시작": 남은 시간을 0으로 만들어 즉시 시작 상태로 만든다.</summary>
    public void StartNow() => RemainingSeconds = 0;
}
