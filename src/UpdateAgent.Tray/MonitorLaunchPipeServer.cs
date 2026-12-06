using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using UpdateAgent.Shared;

namespace UpdateAgent.Tray;

/// <summary>
/// 서버가 대시보드의 모니터 버튼을 받아 트레이에 전달하는 파이프 서버.
/// 한 줄 명령을 읽고 모니터를 열었는지(ok/fail) 답한다.
/// </summary>
internal sealed class MonitorLaunchPipeServer : IAsyncDisposable
{
    private readonly string _pipeName;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;

    public MonitorLaunchPipeServer(string? pipeName = null)
    {
        _pipeName = pipeName ?? UpdateAgentConstants.LabManagerTrayPipeName;
    }

    /// <summary>모니터 열기 요청이 오면 호출된다. true면 창을 열었다.</summary>
    internal event Func<bool>? OpenMonitorRequested;

    public void Start() => _loop ??= Task.Run(() => AcceptLoopAsync(_cts.Token));

    private static PipeSecurity CreatePipeSecurity()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite,
            AccessControlType.Allow));
        return security;
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = NamedPipeServerStreamAcl.Create(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    inBufferSize: 4096,
                    outBufferSize: 4096,
                    pipeSecurity: CreatePipeSecurity());

                await pipe.WaitForConnectionAsync(cancellationToken);
                var connected = pipe;
                pipe = null;
                await HandleClientAsync(connected, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                pipe?.Dispose();
                break;
            }
            catch
            {
                pipe?.Dispose();
                try { await Task.Delay(1000, cancellationToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
    {
        await using (pipe.ConfigureAwait(false))
        {
            string? line;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                try
                {
                    line = await ReadLineAsync(pipe, timeout.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    return;
                }
            }

            var opened = false;
            if (string.Equals(line?.Trim(), UpdateAgentConstants.MonitorOpenCommand, StringComparison.Ordinal))
            {
                try { opened = OpenMonitorRequested?.Invoke() == true; }
                catch { opened = false; }
            }

            var response = Encoding.UTF8.GetBytes(
                (opened ? UpdateAgentConstants.MonitorOpenOk : UpdateAgentConstants.MonitorOpenFail) + "\n");
            try
            {
                await pipe.WriteAsync(response, cancellationToken);
                pipe.WaitForPipeDrain();
            }
            catch
            {
                // 응답 쓰기 실패는 정상 흐름이다(연결 종료 등).
            }
        }
    }

    private static async Task<string?> ReadLineAsync(Stream stream, CancellationToken cancellationToken)
    {
        var bytes = new List<byte>(64);
        var buffer = new byte[1];
        while (bytes.Count < 256)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(), cancellationToken);
            if (read == 0) break;
            if (buffer[0] == (byte)'\n') break;
            bytes.Add(buffer[0]);
        }
        return bytes.Count == 0 ? null : Encoding.UTF8.GetString(bytes.ToArray());
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_loop is not null)
        {
            try { await _loop.ConfigureAwait(false); }
            catch { /* 종료 중 오류는 무시한다. */ }
        }
        _cts.Dispose();
    }
}
