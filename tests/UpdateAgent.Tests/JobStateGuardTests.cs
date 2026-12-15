using UpdateAgent.LabManager.Services;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Tests;

public sealed class JobStateGuardTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 11, 18, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("terminal-to-nonterminal", false)]
    [InlineData("older-timestamp", false)]
    [InlineData("agent-id-mismatch", false)]
    [InlineData("new-terminal-job", false)]
    [InlineData("detail-summary-job-mismatch", false)]
    [InlineData("detail-summary-state-mismatch", false)]
    [InlineData("normal-transition", true)]
    public void CanAccept_ValidatesTheWholeJobStateUpdate(string scenario, bool expected)
    {
        var stored = new JobSummary
        {
            JobId = "job-1",
            AgentId = "agent-1",
            State = UpdateJobState.Installing,
            UpdatedAt = BaseTime,
        };
        var incoming = new JobSummary
        {
            JobId = "job-1",
            AgentId = "agent-1",
            State = UpdateJobState.Completed,
            UpdatedAt = BaseTime.AddSeconds(10),
        };
        var detailSummary = incoming;
        var receivedAt = BaseTime.AddSeconds(11);

        switch (scenario)
        {
            case "terminal-to-nonterminal":
                stored = stored with { State = UpdateJobState.Completed };
                incoming = incoming with { State = UpdateJobState.Installing };
                detailSummary = incoming;
                break;
            case "older-timestamp":
                incoming = incoming with
                {
                    State = UpdateJobState.Installing,
                    UpdatedAt = BaseTime.AddSeconds(-1),
                };
                detailSummary = incoming;
                break;
            case "agent-id-mismatch":
                incoming = incoming with { AgentId = "agent-2" };
                detailSummary = incoming;
                break;
            case "new-terminal-job":
                stored = null;
                break;
            case "detail-summary-job-mismatch":
                detailSummary = incoming with { JobId = "job-2" };
                break;
            case "detail-summary-state-mismatch":
                detailSummary = incoming with { State = UpdateJobState.Failed };
                break;
        }

        var accepted = JobStateGuard.CanAccept(stored, incoming, "agent-1", receivedAt);
        var detailMatches = JobStateGuard.DetailSummaryMatches(incoming, detailSummary);

        Assert.Equal(expected, accepted && detailMatches);
    }

    [Theory]
    [InlineData("agent-1", "agent-1", true)]
    [InlineData("agent-1", "AGENT-1", true)]
    [InlineData("agent-1", "agent-2", false)]
    public void AgentIdsMatch_IgnoresCaseButNotIdentity(string agentId, string telemetryAgentId, bool expected)
    {
        Assert.Equal(expected, JobStateGuard.AgentIdsMatch(agentId, telemetryAgentId));
    }

    [Fact]
    public void Normalize_UsesTheServerReceiptTime()
    {
        var incoming = new JobSummary
        {
            JobId = "job-1",
            AgentId = "agent-1",
            UpdatedAt = BaseTime.AddDays(30),
        };
        var receivedAt = BaseTime.AddSeconds(11);

        var normalized = JobStateGuard.Normalize(incoming, receivedAt);

        Assert.Equal(receivedAt, normalized.UpdatedAt);
        Assert.Equal(incoming.JobId, normalized.JobId);
    }

    [Fact]
    public void CanAccept_UsesReportedClientClockWhenAgentClockIsSkewed()
    {
        var stored = new JobSummary
        {
            JobId = "job-1",
            AgentId = "agent-1",
            State = UpdateJobState.Installing,
            ReportedAt = BaseTime,
            UpdatedAt = BaseTime.AddMinutes(5),
        };
        var incoming = new JobSummary
        {
            JobId = "job-1",
            AgentId = "agent-1",
            State = UpdateJobState.Completed,
            UpdatedAt = BaseTime.AddMinutes(5).AddSeconds(10),
        };
        var receivedAt = BaseTime.AddMinutes(5).AddSeconds(11);

        Assert.True(JobStateGuard.CanAccept(stored, incoming, "agent-1", receivedAt));

        var normalized = JobStateGuard.Normalize(incoming, receivedAt);
        Assert.Equal(incoming.UpdatedAt, normalized.ReportedAt);
        Assert.Equal(receivedAt, normalized.UpdatedAt);
    }

    [Fact]
    public void CanAccept_FutureClientClockIsClampedInsteadOfBlockingLaterReports()
    {
        var receivedAt = BaseTime.AddMinutes(5);
        var stored = new JobSummary
        {
            JobId = "job-1",
            AgentId = "agent-1",
            State = UpdateJobState.Installing,
            ReportedAt = BaseTime,
            UpdatedAt = BaseTime.AddMinutes(1),
        };
        var future = new JobSummary
        {
            JobId = "job-1",
            AgentId = "agent-1",
            State = UpdateJobState.Scanning,
            ReportedAt = BaseTime.AddDays(365),
            UpdatedAt = BaseTime.AddDays(365),
        };

        Assert.True(JobStateGuard.CanAccept(stored, future, "agent-1", receivedAt));

        var normalized = JobStateGuard.Normalize(future, receivedAt);
        Assert.Equal(receivedAt, normalized.ReportedAt);

        var next = new JobSummary
        {
            JobId = "job-1",
            AgentId = "agent-1",
            State = UpdateJobState.Installing,
            ReportedAt = receivedAt.AddSeconds(1),
            UpdatedAt = receivedAt.AddSeconds(1),
        };
        Assert.True(JobStateGuard.CanAccept(
            normalized with { State = UpdateJobState.Scanning }, next, "agent-1", receivedAt.AddSeconds(2)));
    }

    [Fact]
    public void CanAccept_RejectsActiveJobRevertingToPending()
    {
        var stored = new JobSummary
        {
            JobId = "job-1",
            AgentId = "agent-1",
            State = UpdateJobState.Installing,
            ReportedAt = BaseTime,
            UpdatedAt = BaseTime,
        };
        var incoming = stored with
        {
            State = UpdateJobState.Pending,
            ReportedAt = BaseTime.AddSeconds(1),
            UpdatedAt = BaseTime.AddSeconds(1),
        };

        Assert.False(JobStateGuard.CanAccept(stored, incoming, "agent-1", BaseTime.AddSeconds(2)));
    }

    [Fact]
    public void CanAccept_AllowsAutoRetryReturnToPendingOnlyWhenRetryCountIncreases()
    {
        var stored = new JobSummary
        {
            JobId = "job-1",
            AgentId = "agent-1",
            State = UpdateJobState.Installing,
            AutoRetryCount = 0,
            ReportedAt = BaseTime,
            UpdatedAt = BaseTime,
        };
        var retrying = stored with
        {
            State = UpdateJobState.Pending,
            Phase = "자동 재시도 대기",
            AutoRetryCount = 1,
            ReportedAt = BaseTime.AddSeconds(1),
            UpdatedAt = BaseTime.AddSeconds(1),
        };

        Assert.True(JobStateGuard.CanAccept(stored, retrying, "agent-1", BaseTime.AddSeconds(2)));

        // 같은 재시도 횟수로 대기 상태로 되돌아가는 일반 역행은 계속 거부한다.
        var stale = retrying with { AutoRetryCount = 0 };
        Assert.False(JobStateGuard.CanAccept(stored, stale, "agent-1", BaseTime.AddSeconds(2)));
    }

    [Fact]
    public void Normalize_DoesNotRollBackAutoRetryCount()
    {
        var stored = new JobSummary
        {
            JobId = "job-1",
            AgentId = "agent-1",
            State = UpdateJobState.Pending,
            AutoRetryCount = 2,
            UpdatedAt = BaseTime,
        };
        var incoming = stored with
        {
            State = UpdateJobState.Scanning,
            AutoRetryCount = 0,
            UpdatedAt = BaseTime.AddSeconds(1),
        };

        var normalized = JobStateGuard.Normalize(incoming, BaseTime.AddSeconds(2), stored);

        Assert.Equal(2, normalized.AutoRetryCount);
    }
}
