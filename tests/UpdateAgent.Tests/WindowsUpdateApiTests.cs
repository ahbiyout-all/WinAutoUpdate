using System.Collections;
using System.Runtime.InteropServices;
using UpdateAgent.Core.Windows.Update;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Tests;

/// <summary>
/// Windows Update Agent API 참고 사항 적용분을 고정한다.
/// 검색 결과 없음(WU_E_NO_UPDATE)은 실패가 아니라 빈 결과로 취급하고,
/// 컬렉션 접근이 깨져도 열거 우회로 부분 결과를 돌려준다.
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

    [Fact]
    public void Collect_BrokenCollectionCount_FallsBackToEnumeration()
    {
        // KB5039302 계열 버그: Count 접근이 0x8002802B로 실패해도 항목은 열거로 읽는다.
        var searcher = new FakeSearcher(new FakeCollection(countError: true, itemCount: 2));
        var updates = new List<WuaUpdate>();

        WuaClient.Collect(searcher, "IsInstalled=0", updates, new HashSet<string>());

        Assert.Equal(2, updates.Count);
    }

    [Fact]
    public void Collect_EnumerationAlsoFails_DoesNotFailWholeScan()
    {
        // 우회 열거마저 실패하면(COM 오류가 아닌 예외 포함) 이번 검색만 빈 결과로 끝낸다.
        var searcher = new FakeSearcher(new FakeCollection(countError: true, enumerationError: true));
        var updates = new List<WuaUpdate>();

        WuaClient.Collect(searcher, "IsInstalled=0", updates, new HashSet<string>());

        Assert.Empty(updates);
    }

    [Fact]
    public void Collect_NormalCollection_ReadsAllItems()
    {
        var searcher = new FakeSearcher(new FakeCollection(itemCount: 3));
        var updates = new List<WuaUpdate>();
        var seen = new HashSet<string>();

        WuaClient.Collect(searcher, "IsInstalled=0", updates, seen);
        WuaClient.Collect(searcher, "IsInstalled=0", updates, seen); // 중복은 다시 담지 않는다.

        Assert.Equal(3, updates.Count);
    }

    [Fact]
    public void CollectInstalled_BrokenCollectionCount_FallsBackToEnumeration()
    {
        var searcher = new FakeSearcher(new FakeCollection(countError: true, itemCount: 2));
        var results = new List<InstalledUpdateInfo>();

        WuaClient.CollectInstalled(searcher, "IsInstalled=1 and Type='Software'", "Software", results);

        Assert.Equal(2, results.Count);
    }

    [Fact]
    public void CollectInstalled_EnumerationAlsoFails_KeepsPartialResults()
    {
        var searcher = new FakeSearcher(new FakeCollection(countError: true, enumerationError: true));
        var results = new List<InstalledUpdateInfo>();

        WuaClient.CollectInstalled(searcher, "IsInstalled=1 and Type='Software'", "Software", results);

        Assert.Empty(results);
    }

    public sealed class FakeSearcher(object updates)
    {
        public object Search(string criteria) => new FakeSearchResult(updates);
    }

    public sealed class FakeSearchResult(object updates)
    {
        public object Updates { get; } = updates;
    }

    /// <summary>Count가 알려진 버그 오류를 내는 컬렉션. 필요하면 열거도 실패시킨다.</summary>
    public sealed class FakeCollection(bool countError = false, bool enumerationError = false, int itemCount = 2)
        : IEnumerable<object>
    {
        public int Count =>
            countError
                ? throw new COMException("known WUA bug", unchecked((int)0x8002802Bu))
                : itemCount;

        public object Item(int index) => new FakeUpdate(index);

        public IEnumerator<object> GetEnumerator()
        {
            if (enumerationError) throw new InvalidOperationException("enumeration broken");
            for (var i = 0; i < itemCount; i++) yield return new FakeUpdate(i);
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public sealed class FakeUpdate(int index)
    {
        public string Title => $"테스트 업데이트 {index}";
        public FakeIdentity Identity { get; } = new(index);
    }

    public sealed class FakeIdentity(int index)
    {
        public string UpdateID => $"00000000-0000-0000-0000-{index:D12}";
        public int RevisionNumber => 1;
    }
}
