namespace UpdateAgent.Guards;

/// <summary>
/// 작업 시작 전 재부팅 안내 시간의 허용 범위. shutdown.exe의 최소 지연(10초)을 지키고,
/// 실수로 너무 긴 값이 저장되어 작업이 오래 멈추지 않도록 상한을 둔다.
/// </summary>
public static class PreStartRebootNotice
{
    public const int DefaultSeconds = 30;
    public const int MinimumSeconds = 10;
    public const int MaximumSeconds = 600;

    public static int Normalize(int seconds) =>
        Math.Clamp(seconds, MinimumSeconds, MaximumSeconds);
}
