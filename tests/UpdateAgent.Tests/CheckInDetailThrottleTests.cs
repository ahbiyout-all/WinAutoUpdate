using UpdateAgent.Service.Comms;

namespace UpdateAgent.Tests;

/// <summary>체크인 본문에서 같은 작업 상세를 반복 전송하지 않는 규칙을 고정한다.</summary>
public sealed class CheckInDetailThrottleTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void FirstSend_IsAlwaysSent()
    {
        var throttle = new CheckInDetailThrottle();

        Assert.True(throttle.ShouldSend("a", Now));
    }

    [Fact]
    public void SameContent_IsSkippedOnlyAfterTheServerAcknowledgedIt()
    {
        var throttle = new CheckInDetailThrottle();
        throttle.MarkSent("a", Now);

        // 응답을 받기 전에는 같은 내용도 다시 보낸다.
        Assert.True(throttle.ShouldSend("a", Now.AddSeconds(5)));

        throttle.MarkAcknowledgedIfSent("a");
        Assert.False(throttle.ShouldSend("a", Now.AddSeconds(10)));
    }

    [Fact]
    public void ChangedContent_IsSentAgain()
    {
        var throttle = new CheckInDetailThrottle();
        throttle.MarkSent("a", Now);
        throttle.MarkAcknowledgedIfSent("a");

        Assert.True(throttle.ShouldSend("b", Now.AddSeconds(10)));
    }

    [Fact]
    public void AcknowledgedContent_IsResentAfterTheInterval()
    {
        var throttle = new CheckInDetailThrottle();
        throttle.MarkSent("a", Now);
        throttle.MarkAcknowledgedIfSent("a");

        Assert.False(throttle.ShouldSend(
            "a", Now + CheckInDetailThrottle.ResendInterval - TimeSpan.FromSeconds(1)));
        Assert.True(throttle.ShouldSend("a", Now + CheckInDetailThrottle.ResendInterval));
    }

    [Fact]
    public void ResponseWithoutDetail_DoesNotAcknowledgeAnEarlierSend()
    {
        var throttle = new CheckInDetailThrottle();
        throttle.MarkSent("a", Now);

        // 상세를 보내지 않은 요청의 응답은 이전 전송을 확인한 것으로 치지 않는다.
        throttle.MarkAcknowledgedIfSent("not-sent");
        Assert.True(throttle.ShouldSend("a", Now.AddSeconds(5)));

        // 같은 요청에 보낸 상세의 응답만 확인한다.
        throttle.MarkSent("b", Now.AddSeconds(6));
        throttle.MarkAcknowledgedIfSent("b");
        Assert.True(throttle.ShouldSend("a", Now.AddSeconds(7)));
        Assert.False(throttle.ShouldSend("b", Now.AddSeconds(7)));
    }
}
