using UpdateAgent.LabManager.Services;
using UpdateAgent.LabManager.Storage;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Tests;

/// <summary>
/// "작업 정체 원인" 판정이 확인된 사실만 경고하고, 정상 작업을 오탐하지 않는지 검증한다.
/// </summary>
public sealed class StallDiagnosisTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void OfflineAgentWithActiveJob_IsCritical()
    {
        var agent = NewAgent(online: false, lastSeen: Now.AddMinutes(-10));
        var job = NewJob(Summary(UpdateJobState.Installing, Now));

        var findings = StallDiagnosis.Analyze(agent, job, [], Now);

        var finding = Assert.Single(findings, f => f.Code == "agent-offline");
        Assert.Equal(DiagnosisSeverity.Critical, finding.Severity);
        Assert.Contains("10분", finding.Detail);
    }

    [Fact]
    public void PausedJob_ReportsReasonAndResumeTime()
    {
        var agent = NewAgent();
        var summary = Summary(UpdateJobState.Paused, Now.AddMinutes(-5)) with
        {
            PauseReason = PauseReason.Manual,
            PauseUntil = Now.AddMinutes(30),
        };

        var findings = StallDiagnosis.Analyze(agent, NewJob(summary), [], Now);

        var finding = Assert.Single(findings, f => f.Code == "job-paused");
        Assert.Equal(DiagnosisSeverity.Warning, finding.Severity);
        Assert.Contains("교사가 일시중지", finding.Detail);
    }

    [Fact]
    public void ExhaustedReboots_IsCritical()
    {
        var agent = NewAgent();
        var summary = Summary(UpdateJobState.PendingReboot, Now) with
        {
            RebootCount = 5,
            MaxRebootCount = 5,
            PowerActionScheduled = true,
        };

        var findings = StallDiagnosis.Analyze(agent, NewJob(summary), [], Now);

        var finding = Assert.Single(findings, f => f.Code == "reboot-exhausted");
        Assert.Equal(DiagnosisSeverity.Critical, finding.Severity);
    }

    [Fact]
    public void PendingRebootWithoutScheduledAction_IsWarning()
    {
        var agent = NewAgent();
        var summary = Summary(UpdateJobState.PendingReboot, Now) with
        {
            PowerActionScheduled = false,
            RebootCount = 1,
        };

        var findings = StallDiagnosis.Analyze(agent, NewJob(summary), [], Now);

        Assert.Contains(findings, f => f.Code == "reboot-not-scheduled" &&
            f.Severity == DiagnosisSeverity.Warning);
    }

    [Fact]
    public void StaleInstallingJob_IsWarning()
    {
        var agent = NewAgent();
        var summary = Summary(UpdateJobState.Installing, Now.AddMinutes(-30));

        var findings = StallDiagnosis.Analyze(agent, NewJob(summary), [], Now);

        var finding = Assert.Single(findings, f => f.Code == "job-stale");
        Assert.Equal(DiagnosisSeverity.Warning, finding.Severity);
        Assert.Contains("30분", finding.Detail);
    }

    [Fact]
    public void LowDiskWithActiveJob_IsCritical()
    {
        var agent = NewAgent(freeDiskMb: 1024);
        var job = NewJob(Summary(UpdateJobState.Installing, Now));

        var findings = StallDiagnosis.Analyze(agent, job, [], Now);

        var finding = Assert.Single(findings, f => f.Code == "disk-low");
        Assert.Equal(DiagnosisSeverity.Critical, finding.Severity);
    }

    [Fact]
    public void PausedLongRunningJob_DoesNotReportRuntimeExceeded()
    {
        var agent = NewAgent();
        var summary = Summary(UpdateJobState.Paused, Now.AddMinutes(-5)) with
        {
            StartedAt = Now.AddHours(-13),
            PauseReason = PauseReason.Manual,
        };

        var findings = StallDiagnosis.Analyze(agent, NewJob(summary), [], Now);

        Assert.DoesNotContain(findings, f => f.Code == "runtime-exceeded");
    }

    [Fact]
    public void RuntimeExceeded_IsCritical()
    {
        var agent = NewAgent();
        var summary = Summary(UpdateJobState.Installing, Now) with
        {
            StartedAt = Now.AddHours(-13),
        };

        var findings = StallDiagnosis.Analyze(agent, NewJob(summary), [], Now);

        var finding = Assert.Single(findings, f => f.Code == "runtime-exceeded");
        Assert.Equal(DiagnosisSeverity.Critical, finding.Severity);
    }

    [Fact]
    public void PendingCommandNotDelivered_IsWarning()
    {
        var agent = NewAgent();
        var command = new AgentCommand
        {
            CommandId = "cmd-1",
            AgentId = "pc-1",
            Type = CommandType.ScanNow,
            Status = CommandStatus.Pending,
            CreatedAt = Now.AddMinutes(-10),
            ExpiresAt = Now.AddHours(1),
        };

        var findings = StallDiagnosis.Analyze(agent, null, [command], Now);

        var finding = Assert.Single(findings, f => f.Code == "command-not-delivered");
        Assert.Equal(DiagnosisSeverity.Warning, finding.Severity);
    }

    [Fact]
    public void DeliveredCommandWithoutResult_IsWarning()
    {
        var agent = NewAgent();
        var command = new AgentCommand
        {
            CommandId = "cmd-1",
            AgentId = "pc-1",
            Type = CommandType.RestartAgentService,
            Status = CommandStatus.Delivered,
            CreatedAt = Now.AddMinutes(-45),
            ExpiresAt = Now.AddHours(1),
        };

        var findings = StallDiagnosis.Analyze(agent, null, [command], Now);

        Assert.Contains(findings, f => f.Code == "command-result-missing" &&
            f.Severity == DiagnosisSeverity.Warning);
    }

    [Fact]
    public void HealthyActiveJob_HasNoWarnings()
    {
        var agent = NewAgent();
        var job = NewJob(Summary(UpdateJobState.Installing, Now.AddMinutes(-1)));

        var findings = StallDiagnosis.Analyze(agent, job, [], Now);

        Assert.DoesNotContain(findings, f => f.Severity is DiagnosisSeverity.Warning or DiagnosisSeverity.Critical);
        Assert.Contains(findings, f => f.Code == "no-stall");
    }

    [Fact]
    public void TerminalJob_IsInformationalOnly()
    {
        var agent = NewAgent();
        var summary = Summary(UpdateJobState.Completed, Now.AddMinutes(-5)) with
        {
            CompletedAt = Now.AddMinutes(-5),
        };

        var findings = StallDiagnosis.Analyze(agent, NewJob(summary), [], Now);

        Assert.All(findings, f => Assert.Equal(DiagnosisSeverity.Info, f.Severity));
        Assert.Contains(findings, f => f.Code == "job-finished");
    }

    // ---------------- helpers ----------------

    private static AgentRecord NewAgent(
        bool online = true,
        DateTimeOffset? lastSeen = null,
        int freeDiskMb = 100 * 1024,
        bool wuBusy = false,
        bool rebootPending = false) =>
        new()
        {
            Agent = new AgentInfo { AgentId = "pc-1", MachineName = "PC-01" },
            Telemetry = new AgentTelemetry
            {
                AgentId = "pc-1",
                FreeDiskMb = freeDiskMb,
                WuBusy = wuBusy,
                RebootPending = rebootPending,
            },
            Online = online,
            LastSeen = lastSeen ?? Now,
        };

    private static JobSummary Summary(UpdateJobState state, DateTimeOffset updatedAt) =>
        new()
        {
            JobId = "job-1",
            AgentId = "pc-1",
            AgentName = "PC-01",
            State = state,
            Phase = "설치 중",
            StartedAt = updatedAt.AddMinutes(-10),
            UpdatedAt = updatedAt,
        };

    private static LabJobRecord NewJob(JobSummary summary) =>
        new()
        {
            Summary = summary,
            Detail = new JobDetail
            {
                Summary = summary,
                Policy = UpdatePolicy.Default,
            },
            MachineName = summary.AgentName,
        };
}
