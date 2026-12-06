using UpdateAgent.Guards;
using UpdateAgent.LabManager.Services;
using UpdateAgent.LabManager.Storage;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.LabManager.Live;

/// <summary>실시간 모니터가 표시하는 에이전트 요약.</summary>
public sealed record LiveAgentView(
    string AgentId,
    string MachineName,
    string State,
    string? Phase,
    int ProgressPercent,
    bool Online,
    bool MaestroInstalled,
    bool MaestroDetectionFailed,
    bool RebootPending,
    bool HasActiveJob,
    DateTimeOffset LastSeen,
    /// <summary>구성 지문을 확인할 수 없어 무결성을 단정할 수 없는 경우.</summary>
    bool IntegrityUnavailable = true,
    /// <summary>최초 기준선과 현재 구성 지문이 달라진 경우.</summary>
    bool ConfigChanged = false,
    /// <summary>설정된 기대 버전과 보고 버전이 다른 경우.</summary>
    bool VersionMismatch = false,
    /// <summary>기대 버전이나 보고 버전이 없어 비교할 수 없는 경우.</summary>
    bool VersionUnknown = true,
    /// <summary>오래된 체크인으로 이탈이 의심되는 경우.</summary>
    bool Departed = false,
    /// <summary>이탈 사유. 이탈이 아니면 null이다.</summary>
    string? DepartureReason = null,
    /// <summary>에이전트가 보고한 버전 문자열. 없으면 빈 문자열이다.</summary>
    string AgentVersion = "",
    /// <summary>기대 에이전트 버전이 설정돼 있는지.</summary>
    bool VersionExpected = false,
    /// <summary>현재 작업이 찾은 전체 업데이트 수. 작업이 없으면 null이다.</summary>
    int? TotalItems = null,
    /// <summary>현재 작업에서 완료된 업데이트 수. 작업이 없으면 null이다.</summary>
    int? CompletedItems = null,
    /// <summary>현재 작업에서 설치 완료된 업데이트 수. 작업이 없으면 null이다.</summary>
    int? InstalledItems = null,
    /// <summary>현재 작업에서 실패한 업데이트 수. 작업이 없으면 null이다.</summary>
    int? FailedItems = null);

/// <summary>실시간 모니터가 표시하는 작업 요약.</summary>
public sealed record LiveJobView(
    string JobId,
    string AgentId,
    string MachineName,
    string State,
    string Phase,
    int ProgressPercent,
    int CompletedItems,
    int TotalItems,
    int RebootCount,
    int MaxRebootCount,
    bool RequiresMaestroAttention,
    bool IsDryRun,
    DateTimeOffset UpdatedAt,
    string Message);

/// <summary>모니터 초기 스냅샷 및 변경 시 재전송되는 전체 상태.</summary>
public sealed record LiveSnapshot(
    DateTimeOffset ServerTime,
    int AgentCount,
    int OnlineCount,
    int BusyCount,
    int ActiveJobCount,
    int AttentionCount,
    IReadOnlyList<LiveAgentView> Agents,
    IReadOnlyList<LiveJobView> Jobs,
    /// <summary>마지막 체크인이 기준 시각보다 오래됨 기준 간격 이상 오래된 에이전트 수.</summary>
    int StaleCount = 0,
    /// <summary>오래됨 판정과 표시에 사용한 스냅샷 기준 시각(UTC). 구 버전 호환을 위해 null 허용.</summary>
    DateTimeOffset? SnapshotAt = null,
    /// <summary>활성 작업 상한 때문에 스냅샷에 포함하지 못한 작업 수. 0이면 누락 없음.</summary>
    int HiddenActiveJobCount = 0,
    /// <summary>진행 중인 작업들이 찾은 전체 업데이트 수 합계.</summary>
    int ActiveTotalUpdates = 0,
    /// <summary>진행 중인 작업들에서 완료된 업데이트 수 합계.</summary>
    int ActiveCompletedUpdates = 0)
{
    /// <summary>서버 설정의 기본 오래됨 기준(초). 실제 판정값은 OnlineThresholdSeconds를 사용한다.</summary>
    public const int StaleThresholdSeconds = 90;

    /// <summary>이 스냅샷의 오래됨 판정에 사용한 기준 간격(초). 서버 설정이 단일 출처다.</summary>
    public int OnlineThresholdSeconds { get; init; } = StaleThresholdSeconds;

    /// <summary>순수 판정 함수. 미래 시각(시계 차이)은 오래됨으로 처리하지 않는다.</summary>
    public static bool IsStale(DateTimeOffset lastSeen, DateTimeOffset now) =>
        IsStale(lastSeen, now, StaleThresholdSeconds);

    /// <summary>지정한 기준 간격으로 오래됨을 판정한다. 경계값에서는 온라인 조건(age &lt; 기준)과 반대로 본다.</summary>
    public static bool IsStale(DateTimeOffset lastSeen, DateTimeOffset now, int thresholdSeconds) =>
        now - lastSeen >= TimeSpan.FromSeconds(Math.Max(1, thresholdSeconds));
}

public static class LiveSnapshotBuilder
{
    private const int MaxJobs = 100;
    private static readonly TimeSpan SharedCacheLifetime = TimeSpan.FromSeconds(2);

    private static readonly object CacheGate = new();
    private static LabStore? _cachedStore;
    private static long _cachedVersion;
    private static DateTimeOffset _cachedBuiltAt;
    private static Task<LiveSnapshot>? _cachedTask;

    public static async Task<LiveSnapshot> BuildAsync(
        LabStore store,
        AgentIntegrityService integrity,
        CancellationToken cancellationToken = default,
        long? busVersion = null)
    {
        if (busVersion is null)
        {
            return await BuildCoreAsync(store, integrity, cancellationToken).ConfigureAwait(false);
        }

        Task<LiveSnapshot> task;
        lock (CacheGate)
        {
            if (ReferenceEquals(_cachedStore, store) &&
                _cachedVersion == busVersion.Value &&
                _cachedTask is not null &&
                UtcTimestamps.Now - _cachedBuiltAt < SharedCacheLifetime)
            {
                task = _cachedTask;
            }
            else
            {
                task = BuildCoreAsync(store, integrity, CancellationToken.None);
                _cachedStore = store;
                _cachedVersion = busVersion.Value;
                _cachedBuiltAt = UtcTimestamps.Now;
                _cachedTask = task;
            }
        }

        return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<LiveSnapshot> BuildCoreAsync(
        LabStore store,
        AgentIntegrityService integrity,
        CancellationToken cancellationToken)
    {
        // 기준 시각을 읽기 전에 잡아 모든 오래됨 판정의 일관성을 보장한다.
        var snapshotAt = UtcTimestamps.Now;
        var agents = await store.GetAgentsAsync(cancellationToken).ConfigureAwait(false);
        var recentJobs = await store.GetJobsAsync(MaxJobs, cancellationToken, includeDetails: false).ConfigureAwait(false);
        // 최근 목록에 밀려난 활성 작업도 모니터에 표시해야 한다.
        var activeJobs = await store.GetActiveJobsAsync(cancellationToken, includeDetails: false).ConfigureAwait(false);
        var recentIds = recentJobs
            .Select(job => job.Summary.JobId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        // 텔레메트리의 현재 작업이 비어 있어도 DB에 활성 작업이 있으면 모니터는 작업 중으로 표시해야 한다.
        var activeAgentIds = activeJobs
            .Select(job => job.Summary.AgentId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var jobs = recentJobs
            .Concat(activeJobs.Where(job => !recentIds.Contains(job.Summary.JobId)))
            .OrderByDescending(job => job.Summary.UpdatedAt)
            .ToList();
        // 상위 100건만 보는 목록으로 활성 작업 수를 세면 누락된다. DB에서 전체 수를 얻는다.
        var activeJobCount = await store.CountActiveJobsAsync(cancellationToken).ConfigureAwait(false);
        var attentionCount = await store.CountAttentionJobsAsync(cancellationToken).ConfigureAwait(false);

        var staleThresholdSeconds = store.OnlineThresholdSeconds;
        var integrityStates = await integrity.GetManyAsync(
            agents.Select(agent => agent.Agent.AgentId).ToList(), cancellationToken).ConfigureAwait(false);
        var agentViews = new List<LiveAgentView>(agents.Count);
        foreach (var agent in agents)
        {
            var state = integrityStates.TryGetValue(agent.Agent.AgentId, out var integrityState)
                ? integrityState
                : null;
            var flags = integrity.Evaluate(state, agent.Agent, snapshotAt, agent.LastSeen);
            var current = agent.Telemetry.CurrentJob;
            // 텔레메트리 요약이 비어 있어도 DB의 활성 작업 수치를 우선해 표시한다.
            var countedJob = jobs
                .FirstOrDefault(job => !job.Summary.IsTerminal &&
                                       string.Equals(job.Summary.AgentId, agent.Agent.AgentId, StringComparison.OrdinalIgnoreCase))
                ?.Summary ?? current;
            agentViews.Add(new LiveAgentView(
                agent.Agent.AgentId,
                agent.Agent.MachineName,
                agent.Telemetry.State.ToString(),
                current?.Phase ?? agent.Telemetry.CurrentPhase,
                current?.ProgressPercent ?? 0,
                !LiveSnapshot.IsStale(agent.LastSeen, snapshotAt, staleThresholdSeconds),
                agent.Agent.MaestroInstalled,
                agent.Agent.MaestroDetectionFailed ||
                    agent.Telemetry.Maestro?.DetectionFailed == true,
                agent.Telemetry.RebootPending,
                (current is not null && JobStateRules.IsActive(current.State.ToString())) ||
                    activeAgentIds.Contains(agent.Agent.AgentId),
                agent.LastSeen,
                flags.IntegrityUnavailable,
                flags.ConfigChanged,
                flags.VersionMismatch,
                flags.VersionUnknown,
                flags.Departed,
                flags.DepartureReason,
                agent.Agent.AgentVersion ?? "",
                flags.VersionExpected,
                countedJob?.TotalItems,
                countedJob?.CompletedItems,
                countedJob?.InstalledItems,
                countedJob?.FailedItems));
        }
        agentViews = agentViews
            .OrderBy(a => a.MachineName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var jobViews = jobs
            .Select(job => new LiveJobView(
                job.Summary.JobId,
                job.Summary.AgentId,
                job.MachineName,
                job.Summary.State.ToString(),
                job.Summary.Phase,
                job.Summary.ProgressPercent,
                job.Summary.CompletedItems,
                job.Summary.TotalItems,
                job.Summary.RebootCount,
                job.Summary.MaxRebootCount,
                job.Summary.RequiresMaestroAttention &&
                JobStateRules.IsActive(job.Summary.State.ToString()),
                job.Summary.IsDryRun,
                job.Summary.UpdatedAt,
                job.Summary.Message))
            .ToList();

        return new LiveSnapshot(
            snapshotAt,
            agentViews.Count,
            agentViews.Count(a => a.Online),
            agentViews.Count(a => JobStateRules.IsBusy(a.State)),
            activeJobCount,
            attentionCount,
            agentViews,
            jobViews,
            agentViews.Count(a => LiveSnapshot.IsStale(a.LastSeen, snapshotAt, staleThresholdSeconds)),
            snapshotAt,
            Math.Max(0, activeJobCount - activeJobs.Count),
            jobs.Where(job => !job.Summary.IsTerminal).Sum(job => job.Summary.TotalItems),
            jobs.Where(job => !job.Summary.IsTerminal).Sum(job => job.Summary.CompletedItems))
        {
            OnlineThresholdSeconds = staleThresholdSeconds,
        };
    }
}
