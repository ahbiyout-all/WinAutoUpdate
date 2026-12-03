using WinAutoUpdate.PowerController.Core.Models;
using WinAutoUpdate.PowerController.Core.Networking;

namespace UpdateAgent.Tests.PowerController;

public class RequestLedgerTests
{
    [Fact]
    public void CachedResponse_IsContextBound()
    {
        var ledger = new RequestLedger();
        var context = new RequestContext("register_schedule", "192.168.0.10", "token", "master", "commander");
        var first = ledger.Execute("req-context", context, () => Ok("registered"));

        Assert.True(first.Success);

        var cached = ledger.GetCached("req-context", context);
        Assert.NotNull(cached);
        Assert.True(cached.Duplicate);
        Assert.Equal("registered", cached.Message);

        var stranger = ledger.GetCached("req-context", context with { AuthToken = "other" });
        Assert.NotNull(stranger);
        Assert.False(stranger.Success);
        Assert.Contains("context mismatch", stranger.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ConcurrentDuplicate_ExecutesOnce()
    {
        var ledger = new RequestLedger();
        var context = new RequestContext("immediate_power", "192.168.0.11", "token", "", "commander");
        var calls = 0;

        var tasks = Enumerable.Range(0, 10).Select(_ => Task.Run(() =>
            ledger.Execute("req-concurrent", context, () =>
            {
                Interlocked.Increment(ref calls);
                Thread.Sleep(40);
                return Ok("power queued");
            }))).ToArray();

        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, calls);
        Assert.All(results, result => Assert.True(result.Success));
        Assert.Single(results, result => result.Duplicate != true);
    }

    [Fact]
    public void UnconfirmedResponse_IsCachedWithoutConfirmingAck()
    {
        var ledger = new RequestLedger();
        var context = new RequestContext("immediate_power", "192.168.0.20", "token", "", "commander");

        ledger.RememberUnconfirmed("req-unconfirmed", context, "Delivered via TCP (empty ACK); not resent", 12);

        var cached = ledger.GetCached("req-unconfirmed", context);
        Assert.NotNull(cached);
        Assert.True(cached.Duplicate);
        Assert.False(cached.AckConfirmed);
        Assert.Equal(12, cached.LatencyMs);
        Assert.Contains("not resent", cached.Message!, StringComparison.Ordinal);

        var stranger = ledger.GetCached("req-unconfirmed", context with { AuthToken = "other" });
        Assert.NotNull(stranger);
        Assert.False(stranger.Success);
    }

    [Fact]
    public void FailedAction_IsNotCached()
    {
        var ledger = new RequestLedger();
        var context = new RequestContext("set_token", "192.168.0.12", "", "", "commander");
        var calls = 0;

        CommandEnvelope Action()
        {
            calls++;
            return calls == 1
                ? new CommandEnvelope { Success = false, Message = "first failed" }
                : Ok("second succeeded");
        }

        var first = ledger.Execute("req-retry", context, Action);
        var second = ledger.Execute("req-retry", context, Action);

        Assert.Equal(2, calls);
        Assert.True(second.Success);
        Assert.Equal("second succeeded", second.Message);
    }

    private static CommandEnvelope Ok(string message) => new() { Success = true, Message = message };
}
