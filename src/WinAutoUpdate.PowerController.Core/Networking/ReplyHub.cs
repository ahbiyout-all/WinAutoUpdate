using System.Collections.Concurrent;
using System.Net;
using WinAutoUpdate.PowerController.Core.Models;

namespace WinAutoUpdate.PowerController.Core.Networking;

internal sealed class PendingReply
{
    public required string Action { get; init; }
    public required TaskCompletionSource<CommandEnvelope> Completion { get; init; }
    public DateTime RegisteredAt { get; init; } = DateTime.UtcNow;
}

/// <summary>
/// UDP 9986 허브가 수집한 비콘과 9985 회신을 상관 슬롯으로 연결합니다.
/// 대기 항목은 송신자가 반드시 해제하며, 키는 (target_ip, request_id)입니다.
/// </summary>
public sealed class ReplyHub
{
    private readonly ConcurrentDictionary<(string Ip, string RequestId), PendingReply> _pending = new();
    private readonly ConcurrentDictionary<string, (IPEndPoint Endpoint, DateTime Seen)> _beacons = new();

    public void RegisterBeacon(string ip, IPEndPoint endpoint)
        => _beacons[ip] = (endpoint, DateTime.UtcNow);

    public IPEndPoint? GetFreshBeacon(string ip)
    {
        if (!_beacons.TryGetValue(ip, out var beacon)) return null;
        if ((DateTime.UtcNow - beacon.Seen).TotalSeconds > PowerControllerConstants.BeaconTtlSeconds)
        {
            _beacons.TryRemove(ip, out _);
            return null;
        }
        return beacon.Endpoint;
    }

    public void PruneBeacons()
    {
        foreach (var pair in _beacons)
            if ((DateTime.UtcNow - pair.Value.Seen).TotalSeconds > PowerControllerConstants.BeaconTtlSeconds)
                _beacons.TryRemove(pair.Key, out _);
    }

    public TaskCompletionSource<CommandEnvelope> Register(string ip, string requestId, string action)
    {
        var completion = new TaskCompletionSource<CommandEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[(ip, requestId)] = new PendingReply { Action = action, Completion = completion };
        return completion;
    }

    public bool Complete(CommandEnvelope response)
    {
        var ip = response.TargetIp ?? "";
        var requestId = response.RequestId ?? "";
        if (!_pending.TryGetValue((ip, requestId), out var pending)) return false;
        if (!ReplyCorrelation.Matches(response, ip, requestId, pending.Action)) return false;
        _pending.TryRemove((ip, requestId), out _);
        pending.Completion.TrySetResult(response);
        return true;
    }

    public void Remove(string ip, string requestId) => _pending.TryRemove((ip, requestId), out _);

    public void PrunePending()
    {
        var cutoff = DateTime.UtcNow.AddSeconds(-PowerControllerConstants.RequestLedgerTtlSeconds);
        foreach (var pair in _pending)
            if (pair.Value.RegisteredAt < cutoff)
                _pending.TryRemove(pair.Key, out _);
    }
}
