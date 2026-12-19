namespace UpdateAgent.Core.Comms;

/// <summary>
/// 셀프 업데이트 확인 창을 한 요청에 한 번만 띄우되, 응답을 서비스에 전달하지 못하면
/// 다음 주기에 다시 물을 수 있도록 기억을 해제한다.
/// 전달 실패를 조용히 삼키면 사용자는 수락했다고 믿지만 서비스는 제한 시간까지 기다린 뒤
/// 보류로 실패한다(실제 운영 로그에서 확인된 문제).
/// </summary>
public sealed class SelfUpdatePromptTracker
{
    // 오래 켜 둔 PC에서도 무한히 쌓이지 않게 상한을 둔다. 넘으면 가장 오래된 기억을 버린다.
    internal const int MaxRemembered = 50;

    private readonly HashSet<string> _prompted = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _order = [];

    /// <summary>이 요청에 대해 확인 창을 띄울 차례인지 등록한다. 이미 물었으면 false.</summary>
    public bool TryBeginPrompt(string? requestId)
    {
        if (string.IsNullOrWhiteSpace(requestId)) return false;
        if (!_prompted.Add(requestId)) return false;

        _order.Add(requestId);
        while (_order.Count > MaxRemembered)
        {
            // _order에는 기억 중인 ID만 남으므로 가장 오래된 것을 함께 버린다.
            _prompted.Remove(_order[0]);
            _order.RemoveAt(0);
        }

        return true;
    }

    /// <summary>응답이 서비스에 닿지 못했을 때 다시 물을 수 있게 기억을 지운다.</summary>
    public void Release(string? requestId)
    {
        if (string.IsNullOrWhiteSpace(requestId)) return;
        if (!_prompted.Remove(requestId)) return;
        // 같은 ID가 다시 등록될 때 이전 항목이 남아 조기 망각되지 않도록 순서 목록에서도 지운다.
        _order.RemoveAll(id => string.Equals(id, requestId, StringComparison.OrdinalIgnoreCase));
    }

    public bool WasPrompted(string? requestId) =>
        !string.IsNullOrWhiteSpace(requestId) && _prompted.Contains(requestId);
}
