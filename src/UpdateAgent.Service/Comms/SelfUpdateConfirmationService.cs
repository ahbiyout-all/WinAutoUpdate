using UpdateAgent.Guards;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Service.Comms;

/// <summary>셀프 업데이트에 대한 사용자 확인 결과.</summary>
public enum SelfUpdateConfirmationOutcome
{
    /// <summary>사용자가 승인했다.</summary>
    Approved = 0,

    /// <summary>사용자가 연기했다.</summary>
    Declined = 1,

    /// <summary>제한 시간 안에 응답이 없었다.</summary>
    TimedOut = 2,

    /// <summary>로그온한 사용자가 없어 확인할 대상이 없었다.</summary>
    NoUser = 3,
}

/// <summary>
/// 셀프 업데이트 설치 전에 로그온한 사용자의 확인을 기다리는 서비스.
/// 확인 요청은 GetStatus 응답으로 트레이에 전달되고, 사용자의 답변은
/// AnswerSelfUpdate 로컬 요청으로 돌아온다. 한 번에 하나의 요청만 대기한다.
/// </summary>
public sealed class SelfUpdateConfirmationService
{
    /// <summary>사용자 응답 대기 기본 제한 시간.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);

    private readonly Func<bool> _hasLoggedOnUser;
    private readonly TimeSpan _timeout;
    private readonly object _gate = new();
    private PendingRequest? _pending;

    public SelfUpdateConfirmationService(Func<bool> hasLoggedOnUser, TimeSpan? timeout = null)
    {
        _hasLoggedOnUser = hasLoggedOnUser ?? throw new ArgumentNullException(nameof(hasLoggedOnUser));
        _timeout = timeout ?? DefaultTimeout;
        if (_timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout), "확인 제한 시간은 양수여야 합니다.");
    }

    /// <summary>현재 대기 중인 확인 요청. 만료됐으면 보류로 확정하고 null을 돌려준다.</summary>
    public SelfUpdateConfirmationInfo? GetPendingInfo()
    {
        lock (_gate)
        {
            var pending = _pending;
            if (pending is null) return null;
            if (UtcClock.Now >= pending.Info.ExpiresAt)
            {
                _pending = null;
                pending.Completion.TrySetResult(SelfUpdateConfirmationOutcome.TimedOut);
                return null;
            }
            return pending.Info;
        }
    }

    /// <summary>
    /// 사용자 확인을 요청하고 답변을 기다린다. 로그온 사용자가 없으면 바로 NoUser를 돌려준다.
    /// </summary>
    public async Task<SelfUpdateConfirmationOutcome> RequestAsync(
        string version,
        CancellationToken cancellationToken = default)
    {
        if (!_hasLoggedOnUser()) return SelfUpdateConfirmationOutcome.NoUser;

        var issuedAt = UtcClock.Now;
        var pending = new PendingRequest
        {
            Info = new SelfUpdateConfirmationInfo
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Version = version ?? "",
                IssuedAt = issuedAt,
                ExpiresAt = issuedAt + _timeout,
            },
            Completion = new TaskCompletionSource<SelfUpdateConfirmationOutcome>(
                TaskCreationOptions.RunContinuationsAsynchronously),
        };

        lock (_gate)
        {
            var previous = _pending;
            _pending = pending;
            previous?.Completion.TrySetResult(SelfUpdateConfirmationOutcome.TimedOut);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);
        try
        {
            return await pending.Completion.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            // 제한 시간과 사용자 응답이 겹치면 응답을 우선한다. TryAnswer가 승인을
            // 반환했는데도 시간 초과로 버리면 사용자는 수락했지만 업데이트가 보류된다.
            if (pending.Completion.Task.IsCompletedSuccessfully)
            {
                return pending.Completion.Task.Result;
            }
            return SelfUpdateConfirmationOutcome.TimedOut;
        }
        finally
        {
            ClearIfSame(pending);
        }
    }

    /// <summary>사용자 답변을 반영한다. 대상 요청이 없거나 만료됐으면 false이다.</summary>
    public bool TryAnswer(string? requestId, bool approved)
    {
        if (string.IsNullOrWhiteSpace(requestId)) return false;
        lock (_gate)
        {
            var pending = _pending;
            if (pending is null) return false;
            if (!string.Equals(pending.Info.RequestId, requestId, StringComparison.OrdinalIgnoreCase))
                return false;
            if (UtcClock.Now >= pending.Info.ExpiresAt)
            {
                _pending = null;
                pending.Completion.TrySetResult(SelfUpdateConfirmationOutcome.TimedOut);
                return false;
            }
            _pending = null;
            return pending.Completion.TrySetResult(
                approved
                    ? SelfUpdateConfirmationOutcome.Approved
                    : SelfUpdateConfirmationOutcome.Declined);
        }
    }

    private void ClearIfSame(PendingRequest pending)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_pending, pending)) _pending = null;
        }
    }

    private sealed class PendingRequest
    {
        public required SelfUpdateConfirmationInfo Info { get; init; }
        public required TaskCompletionSource<SelfUpdateConfirmationOutcome> Completion { get; init; }
    }
}
