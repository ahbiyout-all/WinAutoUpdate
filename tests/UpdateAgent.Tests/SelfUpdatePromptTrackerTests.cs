using UpdateAgent.Core.Comms;

namespace UpdateAgent.Tests;

/// <summary>
/// 셀프 업데이트 확인 창의 재표시 규칙. 응답 전달에 실패한 요청은 다시 물어야 하고,
/// 이미 물은 요청은 반복해서 띄우지 않아야 한다.
/// </summary>
public sealed class SelfUpdatePromptTrackerTests
{
    [Fact]
    public void SameRequest_IsPromptedOnlyOnce()
    {
        var tracker = new SelfUpdatePromptTracker();

        Assert.True(tracker.TryBeginPrompt("req-1"));
        Assert.False(tracker.TryBeginPrompt("req-1"));
        Assert.True(tracker.WasPrompted("req-1"));
    }

    [Fact]
    public void ReleasedRequest_CanBePromptedAgain()
    {
        // 응답이 서비스에 전달되지 못한 경우: 다음 주기에 다시 물을 수 있어야 한다.
        var tracker = new SelfUpdatePromptTracker();
        Assert.True(tracker.TryBeginPrompt("req-1"));

        tracker.Release("req-1");

        Assert.False(tracker.WasPrompted("req-1"));
        Assert.True(tracker.TryBeginPrompt("req-1"));
    }

    [Fact]
    public void EmptyRequestId_IsNeverPrompted()
    {
        var tracker = new SelfUpdatePromptTracker();

        Assert.False(tracker.TryBeginPrompt(null));
        Assert.False(tracker.TryBeginPrompt(""));
        Assert.False(tracker.WasPrompted(" "));
        tracker.Release(null); // 예외 없이 무시된다.
    }

    [Fact]
    public void OverLimit_DropsOldestMemory()
    {
        var tracker = new SelfUpdatePromptTracker();
        for (var i = 0; i < SelfUpdatePromptTracker.MaxRemembered + 5; i++)
        {
            Assert.True(tracker.TryBeginPrompt($"req-{i}"));
        }

        // 상한을 넘으면 가장 오래된 기억이 버려져 다시 물을 수 있다.
        Assert.False(tracker.WasPrompted("req-0"));
        Assert.True(tracker.WasPrompted($"req-{SelfUpdatePromptTracker.MaxRemembered + 4}"));
        Assert.True(tracker.TryBeginPrompt("req-0"));
    }
}
