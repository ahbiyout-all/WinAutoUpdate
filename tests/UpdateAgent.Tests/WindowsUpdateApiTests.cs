using UpdateAgent.Core.Windows.Update;

namespace UpdateAgent.Tests;

/// <summary>
/// Windows Update Agent API 참고 사항 적용분을 고정한다.
/// 검색 결과 없음(WU_E_NO_UPDATE)은 실패가 아니라 빈 결과로 취급한다.
/// </summary>
public sealed class WindowsUpdateApiTests
{
    [Theory]
    [InlineData(unchecked((int)0x80240024u), true)]  // WU_E_NO_UPDATE
    [InlineData(unchecked((int)0x80240017u), false)] // WU_E_NOT_APPLICABLE
    [InlineData(0, false)]
    public void IsNoUpdateError_RecognizesWuNoUpdate(int hResult, bool expected)
    {
        Assert.Equal(expected, WuaClient.IsNoUpdateError(hResult));
    }

    [Theory]
    [InlineData(unchecked((int)0x8002802Bu), true)]  // TYPE_E_ELEMENTNOTFOUND (KB5039302 계열)
    [InlineData(unchecked((int)0x80240024u), false)]
    [InlineData(0, false)]
    public void IsElementNotFoundError_RecognizesKnownApiBug(int hResult, bool expected)
    {
        Assert.Equal(expected, WuaClient.IsElementNotFoundError(hResult));
    }
}
