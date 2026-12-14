namespace UpdateAgent.Service.Comms;

/// <summary>
/// 매 체크인마다 같은 작업 상세(항목 전체·정책·사전 점검)를 다시 보내지 않도록
/// 마지막으로 서버가 확인한 내용을 기억한다. 응답을 못 받으면 다음 체크인에 다시 보낸다.
/// 체크인 루프 한 곳에서만 사용한다.
/// </summary>
public sealed class CheckInDetailThrottle
{
    /// <summary>
    /// 서버 DB가 초기화된 경우를 스스로 회복하기 위해 같은 내용도 주기적으로 다시 보낸다.
    /// </summary>
    public static readonly TimeSpan ResendInterval = TimeSpan.FromMinutes(5);

    private string? _lastAcknowledged;
    private string? _lastSent;
    private DateTimeOffset _lastSentAt;

    /// <summary>이 내용을 지금 보내야 하는지. 바뀌었거나, 한 번도 확인되지 않았거나, 재전송 주기가 지났으면 true.</summary>
    public bool ShouldSend(string fingerprint, DateTimeOffset now)
    {
        if (_lastAcknowledged is null) return true;
        if (!string.Equals(_lastAcknowledged, fingerprint, StringComparison.Ordinal)) return true;
        return now - _lastSentAt >= ResendInterval;
    }

    /// <summary>요청을 만들었다고 기록한다. 서버 응답을 받기 전에는 확인된 것으로 치지 않는다.</summary>
    public void MarkSent(string fingerprint, DateTimeOffset now)
    {
        _lastSent = fingerprint;
        _lastSentAt = now;
    }

    /// <summary>체크인 응답을 받은 뒤 호출한다. 마지막으로 보낸 내용이 서버에 도달했음을 확정한다.</summary>
    public void MarkAcknowledged()
    {
        if (_lastSent is not null) _lastAcknowledged = _lastSent;
    }
}
