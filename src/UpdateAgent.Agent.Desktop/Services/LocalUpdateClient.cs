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

    /// <summary>Windows 자체 업데이트를 OS별 숨은 최대 일수까지 일시중지한다.</summary>
    public Task<LocalControlResponse> PauseWindowsUpdateAsync(CancellationToken cancellationToken = default) =>
        _pipe.SendAsync(new LocalControlRequest
        {
            Action = LocalControlActions.PauseWindowsUpdate,
        }, cancellationToken);

    /// <summary>Windows 자체 업데이트 일시중지를 해제한다.</summary>
    public Task<LocalControlResponse> ResumeWindowsUpdateAsync(CancellationToken cancellationToken = default) =>
        _pipe.SendAsync(new LocalControlRequest
        {
            Action = LocalControlActions.ResumeWindowsUpdate,
        }, cancellationToken);
}
