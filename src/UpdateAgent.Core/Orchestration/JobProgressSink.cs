using UpdateAgent.Shared.Models;

namespace UpdateAgent.Core.Orchestration;

/// <summary>작업 진행 상황을 오버레이/원격/CLI로 전달한다.</summary>
public interface IJobProgressSink
{
    Task OnProgressAsync(JobDetail detail, CancellationToken cancellationToken = default);
}

public sealed class NullJobProgressSink : IJobProgressSink
{
    public static NullJobProgressSink Instance { get; } = new();

    public Task OnProgressAsync(JobDetail detail, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}

public sealed class DelegateJobProgressSink : IJobProgressSink
{
    private readonly Func<JobDetail, CancellationToken, Task> _callback;

    public DelegateJobProgressSink(Func<JobDetail, CancellationToken, Task> callback)
    {
        _callback = callback;
    }

    public Task OnProgressAsync(JobDetail detail, CancellationToken cancellationToken = default) =>
        _callback(detail, cancellationToken);
}

