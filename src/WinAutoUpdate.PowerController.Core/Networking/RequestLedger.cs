using System.Collections.Concurrent;
using WinAutoUpdate.PowerController.Core.Models;
using WinAutoUpdate.PowerController.Core.Security;

namespace WinAutoUpdate.PowerController.Core.Networking;

/// <summary>원장 항목을 바인딩하는 요청 문맥. 하나라도 다르면 캐시 응답을 주지 않습니다.</summary>
public sealed record RequestContext(
    string Action,
    string TargetIp,
    string AuthToken,
    string MasterKey,
    string ClientIp);

public sealed class LedgerEntry
{
    public required CommandEnvelope Response { get; init; }
    public required RequestContext Context { get; init; }
    public DateTime Timestamp { get; init; } = DateTime.UtcNow;
}

internal sealed class InFlightMarker
{
    public ManualResetEventSlim Event { get; } = new(false);
    public CommandEnvelope? Response { get; set; }
}

/// <summary>
/// 10·11회 감사에서 확정한 idempotency 원장입니다.
/// 조회→실행→기록을 하나의 임계영역에서 예약해 동일 ID의 동시 실행을 막고,
/// 응답을 (action, target, 인증값, 송신지)에 바인딩해 무인증 재전송을 차단합니다.
/// </summary>
public sealed class RequestLedger
{
    private readonly object _gate = new();
    private readonly Dictionary<string, LedgerEntry> _ledger = new();
    private readonly Dictionary<string, InFlightMarker> _inFlight = new();

    public static string MakeRequestId(string clientIp, object payload)
        => "req-" + ProtocolSigner.ComputeSha256($"{clientIp}|{ProtocolSigner.CanonicalJson(payload)}")[..24];

    public CommandEnvelope? GetCached(string requestId, RequestContext context)
    {
        if (string.IsNullOrWhiteSpace(requestId)) return null;
        lock (_gate)
        {
            Prune();
            if (!_ledger.TryGetValue(requestId, out var entry)) return null;
            if (entry.Context != context) return Mismatch();
            var copy = entry.Response.Clone();
            copy.Duplicate = true;
            copy.RequestId = requestId;
            copy.ReplyTo = entry.Context.Action;
            copy.TargetIp = entry.Context.TargetIp;
            return copy;
        }
    }

    /// <summary>
    /// TCP 전송은 성공했지만 ACK를 못 받은 경우에도 같은 request_id의 재호출이 네트워크를
    /// 다시 두드리지 않도록 미확인 응답을 원장에 기록한다(파이썬 _ledger_put(confirmed=False)).
    /// </summary>
    public void RememberUnconfirmed(string requestId, RequestContext context, string message, int latencyMs)
    {
        if (string.IsNullOrWhiteSpace(requestId)) return;
        var response = new CommandEnvelope
        {
            Success = true,
            AckConfirmed = false,
            Message = message,
            LatencyMs = latencyMs,
            RequestId = requestId,
            ReplyTo = context.Action,
            TargetIp = context.TargetIp
        };
        lock (_gate)
        {
            Prune();
            _ledger[requestId] = new LedgerEntry
            {
                Response = response,
                Context = context,
                Timestamp = DateTime.UtcNow
            };
        }
    }

    public CommandEnvelope Execute(string requestId, RequestContext context, Func<CommandEnvelope> action)
    {
        if (string.IsNullOrWhiteSpace(requestId)) return action();

        InFlightMarker marker;
        bool owner;
        lock (_gate)
        {
            Prune();
            if (_ledger.TryGetValue(requestId, out var cached))
            {
                if (cached.Context != context) return Mismatch();
                var copy = cached.Response.Clone();
                copy.Duplicate = true;
                copy.RequestId = requestId;
                copy.ReplyTo = cached.Context.Action;
                copy.TargetIp = cached.Context.TargetIp;
                return copy;
            }

            if (_inFlight.TryGetValue(requestId, out var existing))
            {
                marker = existing;
                owner = false;
            }
            else
            {
                marker = new InFlightMarker();
                _inFlight[requestId] = marker;
                owner = true;
            }
        }

        if (!owner)
        {
            marker.Event.Wait(TimeSpan.FromSeconds(PowerControllerConstants.InFlightWaitSeconds));
            lock (_gate)
            {
                if (_ledger.TryGetValue(requestId, out var completed) && completed.Context == context)
                {
                    var copy = completed.Response.Clone();
                    copy.Duplicate = true;
                    copy.RequestId = requestId;
                    copy.ReplyTo = completed.Context.Action;
                    copy.TargetIp = completed.Context.TargetIp;
                    return copy;
                }
            }
            return Failure("Duplicate request is still in progress or did not succeed");
        }

        try
        {
            var result = action();
            if (result.Success)
            {
                lock (_gate)
                {
                    Prune();
                    _ledger[requestId] = new LedgerEntry
                    {
                        Response = result.Clone(),
                        Context = context,
                        Timestamp = DateTime.UtcNow
                    };
                }
            }
            return result;
        }
        catch (Exception ex)
        {
            return Failure($"Internal error: {ex.Message}");
        }
        finally
        {
            lock (_gate) { _inFlight.Remove(requestId); }
            marker.Event.Set();
        }
    }

    private void Prune()
    {
        var cutoff = DateTime.UtcNow.AddSeconds(-PowerControllerConstants.RequestLedgerTtlSeconds);
        foreach (var key in _ledger.Where(kv => kv.Value.Timestamp < cutoff).Select(kv => kv.Key).ToList())
            _ledger.Remove(key);
    }

    private static CommandEnvelope Mismatch() => Failure("Request ID context mismatch (action/target/credentials differ)");

    private static CommandEnvelope Failure(string message) => new() { Success = false, Message = message };
}
