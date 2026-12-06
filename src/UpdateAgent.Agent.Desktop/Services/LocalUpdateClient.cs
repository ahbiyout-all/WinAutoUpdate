using UpdateAgent.Core.Comms;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Agent.Desktop.Services;

/// <summary>학생용 상태 앱에서 실행 중인 서비스에 작업 시작/취소/일시중지/재개를 요청한다.</summary>
public sealed class LocalUpdateClient
{
    private readonly LocalControlPipeClient _pipe = new();

    public Task<LocalControlResponse> StartAsync(
        bool maestroConfirmed,
        ManualUpdateOptions? options = null,
        CancellationToken cancellationToken = default) =>
        _pipe.SendAsync(new LocalControlRequest
        {
            Action = LocalControlActions.StartUpdate,
            MaestroConfirmed = maestroConfirmed,
            Options = options,
        }, cancellationToken);

    /// <summary>서버가 시작한 작업을 포함해 현재 작업을 협력적으로 취소한다.</summary>
    public Task<LocalControlResponse> CancelAsync(CancellationToken cancellationToken = default) =>
        _pipe.SendAsync(new LocalControlRequest
        {
            Action = LocalControlActions.RequestCancel,
        }, cancellationToken);

    public Task<LocalControlResponse> PauseAsync(CancellationToken cancellationToken = default) =>
        _pipe.SendAsync(new LocalControlRequest
        {
            Action = LocalControlActions.PauseUpdate,
        }, cancellationToken);

    public Task<LocalControlResponse> ResumeAsync(CancellationToken cancellationToken = default) =>
        _pipe.SendAsync(new LocalControlRequest
        {
            Action = LocalControlActions.ResumeUpdate,
        }, cancellationToken);
}
