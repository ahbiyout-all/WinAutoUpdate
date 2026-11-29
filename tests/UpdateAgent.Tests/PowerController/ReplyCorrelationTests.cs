using System.Text.Json;
using WinAutoUpdate.PowerController.Core.Models;
using WinAutoUpdate.PowerController.Core.Networking;

namespace UpdateAgent.Tests.PowerController;

public class ReplyCorrelationTests
{
    private const string Ip = "192.168.0.20";
    private const string RequestId = "req-correlation";

    [Fact]
    public void AcceptsExactCorrelation()
    {
        var reply = Reply("query_status", RequestId, Ip);
        Assert.True(ReplyCorrelation.Matches(reply, Ip, RequestId, "query_status"));
    }

    [Fact]
    public void RejectsMissingOrMismatchedFields()
    {
        Assert.False(ReplyCorrelation.Matches(null, Ip, RequestId, "query_status"));

        var missingId = Reply("query_status", null, Ip);
        Assert.False(ReplyCorrelation.Matches(missingId, Ip, RequestId, "query_status"));

        var missingTarget = Reply("query_status", RequestId, null);
        Assert.False(ReplyCorrelation.Matches(missingTarget, Ip, RequestId, "query_status"));

        var wrongTarget = Reply("query_status", RequestId, "192.168.0.21");
        Assert.False(ReplyCorrelation.Matches(wrongTarget, Ip, RequestId, "query_status"));

        var wrongAction = Reply("immediate_power", RequestId, Ip);
        Assert.False(ReplyCorrelation.Matches(wrongAction, Ip, RequestId, "query_status"));

        var ignored = Reply("query_status", RequestId, Ip);
        ignored.Ignored = true;
        Assert.False(ReplyCorrelation.Matches(ignored, Ip, RequestId, "query_status"));
    }

    [Fact]
    public void AcceptsSuccessOnlyReplyWhenNoActionWaits()
    {
        var reply = new CommandEnvelope { RequestId = RequestId, TargetIp = Ip };
        reply.Extra["success"] = JsonDocument.Parse("true").RootElement.Clone();

        Assert.True(ReplyCorrelation.Matches(reply, Ip, RequestId, null));
    }

    private static CommandEnvelope Reply(string? action, string? requestId, string? targetIp)
        => new() { Action = action ?? "", ReplyTo = action, RequestId = requestId, TargetIp = targetIp };
}
