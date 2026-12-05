using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using UpdateAgent.Shared;
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;

namespace UpdateAgent.Core.Comms;

/// <summary>서비스가 호스팅하는 오버레이 파이프 서버. 연결된 모든 SessionHelper로 메시지를 보낸다.</summary>
public sealed class OverlayPipeServer : IAsyncDisposable
{
    // 정체된 helper 한 곳이 Hide/긴급 중단이나 진행 상태 저장을 막지 않도록
    // 클라이언트별 쓰기에 짧은 상한을 둔다.
    private static readonly TimeSpan ClientWriteTimeout = TimeSpan.FromMilliseconds(400);

    private readonly string _pipeName;
    private readonly ConcurrentDictionary<Guid, ClientConnection> _clients = new();
    private readonly HashSet<Task> _broadcastTasks = [];
    private readonly object _broadcastTasksGate = new();
    private readonly CancellationTokenSource _cts = new();
    private Task? _acceptLoop;

    public OverlayPipeServer(string? pipeName = null)
    {
        _pipeName = pipeName ?? UpdateAgentConstants.OverlayPipeName;
    }

    public int ConnectedClients => _clients.Count;

    /// <summary>새 헬퍼가 연결되면 현재 진행 상태로 화면을 다시 맞추기 위한 알림.</summary>
    public event Action? ClientConnected;

    public void Start()
    {
        _acceptLoop ??= Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    private static PipeSecurity CreatePipeSecurity()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.ReadWrite,
            AccessControlType.Allow));
        // 학생 계정은 로컬 관리자로 배포된다. UAC 필터링으로 관리자 그룹이
        // 비활성화된 토큰에서도 helper가 연결될 수 있도록 인증 사용자도 허용한다.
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
                // 기본 파이프 DACL은 Everyone에 읽기만 허용하므로 사용자 세션 helper가
                // InOut 클라이언트를 열 수 없다. SYSTEM/관리자/인증 사용자에게 명시적으로
                // 읽기-쓰기를 허용해 오버레이 연결이 실제로 동작하도록 한다.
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

                var id = Guid.NewGuid();
                var connection = new ClientConnection(pipe);
                _clients[id] = connection;
                try
                {
                    ClientConnected?.Invoke();
                }
                catch
                {
                    // 구독자의 실패가 파이프 수용 루프를 중단하지 않게 한다.
                }

                // 이미 취소된 토큰을 Task.Run에 넘기면 대리자가 실행되지 않아 연결 핸들이 새므로
                // 취소 여부는 핸들러가 linked token으로 판단하게 한다.
                _ = Task.Run(() => HandleClientAsync(id, connection, cancellationToken));
            }
            catch (OperationCanceledException)
            {
                pipe?.Dispose();
                break;
            }
            catch
            {
                pipe?.Dispose();
                await Task.Delay(1000, CancellationToken.None);
            }
        }
    }

    private async Task HandleClientAsync(Guid id, ClientConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            // 로컬 제어 파이프와 같은 상한을 적용해 한 줄이 무한정 커지는 것을 막는다.
            while (!cancellationToken.IsCancellationRequested && connection.Pipe.IsConnected)
            {
                var line = await PipeLines.ReadLineAsync(
                    connection.Pipe, LocalControlPipeServer.MaxRequestBytes, cancellationToken);
                if (line is null) break;
            }
        }
        catch
        {
            // 연결 종료/오류는 정상 흐름이다.
        }
        finally
        {
            _clients.TryRemove(id, out _);
            connection.Dispose();
        }
    }

    public async Task BroadcastAsync(OverlayMessage message, CancellationToken cancellationToken = default)
    {
        if (_clients.IsEmpty) return;

        var json = UpdateAgentJson.Serialize(message);
        var broadcast = BroadcastWithTimeoutAsync(
            _clients,
            static (client, line, token) => client.WriteAsync(line, token),
            RemoveClient,
            json,
            ClientWriteTimeout,
            cancellationToken);
        TrackBroadcastTask(broadcast);
        await broadcast.ConfigureAwait(false);
    }

    private void TrackBroadcastTask(Task task)
    {
        lock (_broadcastTasksGate) _broadcastTasks.Add(task);
        _ = task.ContinueWith(
            completed =>
            {
                lock (_broadcastTasksGate) _broadcastTasks.Remove(completed);
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void RemoveClient(Guid id)
    {
        if (_clients.TryRemove(id, out var client)) client.Dispose();
    }

    /// <summary>
    /// 클라이언트 한 곳의 쓰기가 끝나지 않아도 다음 클라이언트로 진행하는 브로드캐스트.
    /// 시간 초과된 연결은 제거해 이후 메시지가 정상 클라이언트에게 계속 전달되게 한다.
    /// </summary>
    internal static async Task BroadcastWithTimeoutAsync<TClient>(
        IEnumerable<KeyValuePair<Guid, TClient>> clients,
        Func<TClient, string, CancellationToken, Task> writeAsync,
        Action<Guid> removeClient,
        string line,
        TimeSpan writeTimeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(writeAsync);
        ArgumentNullException.ThrowIfNull(removeClient);
        if (writeTimeout <= TimeSpan.Zero || writeTimeout == Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(nameof(writeTimeout));
        }

        // 클라이언트별로 병렬 전송한다. 정체된 헬퍼 한 곳이 전체 브로드캐스트를
        // 클라이언트 수 × 제한시간만큼 붙잡지 않는다.
        var tasks = clients.Select(async entry =>
        {
            var (id, client) = entry;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(writeTimeout);

            Task write;
            try
            {
                write = writeAsync(client, line, timeout.Token);
            }
            catch
            {
                removeClient(id);
                return;
            }

            var completed = await Task.WhenAny(write, Task.Delay(writeTimeout, timeout.Token))
                .ConfigureAwait(false);
            timeout.Cancel();

            if (completed != write)
            {
                // 쓰기가 취소를 무시해도 무한정 기다리지 않는다. 연결을 닫아
                // 남은 쓰기를 깨우고 예외는 관측해 미처리 예외로 남지 않게 한다.
                removeClient(id);
                ObserveFault(write);
                return;
            }

            try
            {
                await write.ConfigureAwait(false);
            }
            catch
            {
                removeClient(id);
            }
        }).ToList();

        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private static void ObserveFault(Task task) =>
        _ = task.ContinueWith(
            static t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();

        if (_acceptLoop is not null)
        {
            try
            {
                await _acceptLoop;
            }
            catch
            {
                // ignore
            }
        }

        Task[] broadcasts;
        lock (_broadcastTasksGate) broadcasts = [.. _broadcastTasks];
        if (broadcasts.Length > 0)
        {
            await Task.WhenAny(Task.WhenAll(broadcasts), Task.Delay(TimeSpan.FromSeconds(5)));
        }

        foreach (var client in _clients.Values)
        {
            client.Dispose();
        }
        _clients.Clear();

        _cts.Dispose();
    }

    private sealed class ClientConnection : IDisposable
    {
        private readonly SemaphoreSlim _writeLock = new(1, 1);
        private int _disposed;

        public ClientConnection(NamedPipeServerStream pipe)
        {
            Pipe = pipe;
            Writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true)
            {
                AutoFlush = true,
            };
        }

        public NamedPipeServerStream Pipe { get; }
        public StreamWriter Writer { get; }

        public async Task WriteAsync(string line, CancellationToken cancellationToken)
        {
            await _writeLock.WaitAsync(cancellationToken);
            try
            {
                await Writer.WriteLineAsync(line.AsMemory(), cancellationToken);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        public void Dispose()
        {
            if (System.Threading.Interlocked.Exchange(ref _disposed, 1) == 1) return;
            try { Writer.Dispose(); } catch { }
            try { Pipe.Dispose(); } catch { }
            _writeLock.Dispose();
        }
    }
}

/// <summary>SessionHelper가 사용하는 파이프 클라이언트. 연결이 끊기면 자동 재연결한다.</summary>
public sealed class OverlayPipeClient : IAsyncDisposable
{
    private readonly string _pipeName;
    private readonly CancellationTokenSource _cts = new();

    public OverlayPipeClient(string? pipeName = null)
    {
        _pipeName = pipeName ?? UpdateAgentConstants.OverlayPipeName;
    }

    public event Func<OverlayMessage, Task>? MessageReceived;
    public event Action<bool>? ConnectionChanged;

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cts.Token);

        while (!linked.IsCancellationRequested)
        {
            NamedPipeClientStream? pipe = null;
            try
            {
                pipe = new NamedPipeClientStream(
                    ".",
                    _pipeName,
                    PipeDirection.InOut,
                    PipeOptions.Asynchronous);

                await pipe.ConnectAsync(3000, linked.Token);
                ConnectionChanged?.Invoke(true);

                // 서버와 동일한 상한으로 오버레이 메시지 한 줄을 읽는다.
                while (!linked.IsCancellationRequested && pipe.IsConnected)
                {
                    var line = await PipeLines.ReadLineAsync(
                        pipe, LocalControlPipeServer.MaxRequestBytes, linked.Token);
                    if (line is null) break;

                    OverlayMessage? message;
                    try
                    {
                        message = UpdateAgentJson.Deserialize<OverlayMessage>(line);
                    }
                    catch
                    {
                        continue;
                    }

                    if (message is not null && MessageReceived is not null)
                    {
                        await MessageReceived(message);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // 서비스가 아직 준비되지 않았거나 종료됨 → 재시도
            }
            finally
            {
                ConnectionChanged?.Invoke(false);
                pipe?.Dispose();
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(3), linked.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _cts.Dispose();
        return ValueTask.CompletedTask;
    }
}
