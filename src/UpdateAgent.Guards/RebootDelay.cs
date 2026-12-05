namespace UpdateAgent.Guards;

/// <summary>shutdown.exe /t 허용 범위(10~315360000초)로 지연을 정규화한다.</summary>
public static class RebootDelay
{
    public const int MinimumSeconds = 10;
    public const int MaximumSeconds = 315360000;

    public static int Normalize(int delaySeconds) =>
        Math.Clamp(delaySeconds, MinimumSeconds, MaximumSeconds);
}
