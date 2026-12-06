using UpdateAgent.Core.Policy;
using UpdateAgent.Core.Windows;
using UpdateAgent.Core.Windows.Update;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Core.Orchestration;

public sealed record ScanReport
{
    public required OsInfo Os { get; init; }
    public IReadOnlyList<UpdateItemInfo> Selected { get; init; } = [];
    public IReadOnlyList<UpdateItemInfo> Excluded { get; init; } = [];
    public WuaSystemStatus SystemStatus { get; init; } = new();
    public DateTimeOffset ScannedAt { get; init; } = UpdateAgent.Guards.UtcClock.Now;
}

/// <summary>정책을 적용한 WUA 검색.</summary>
public sealed class UpdateScanner
{
    private readonly IWuaClient _wua;
    private readonly OsInfo _os;
    private readonly Action _ensureLatestOptIn;
    private readonly Action _ensureMicrosoftUpdateOptIn;

    public UpdateScanner(
        IWuaClient wua, OsInfo? os = null,
        Action? ensureLatestOptIn = null,
        Action? ensureMicrosoftUpdateOptIn = null)
    {
        _wua = wua;
        _os = os ?? WindowsOsInfoProvider.GetCurrent();
        _ensureLatestOptIn = ensureLatestOptIn ?? (() => LatestUpdatesOptIn.EnsureOptedIn());
        _ensureMicrosoftUpdateOptIn =
            ensureMicrosoftUpdateOptIn ?? (() => MicrosoftUpdateOptIn.EnsureRegistered());
    }

    public OsInfo Os => _os;

    public async Task<ScanReport> ScanAsync(UpdatePolicy policy, CancellationToken cancellationToken = default)
    {
        // CLI/직접 호출에서도 실행 경로와 같은 규칙을 적용하도록 러너와 동일하게 정규화한다.
        var effectivePolicy = policy.ForExecution(_os);
        // 드라이버도 항상 검색해 정책 제외 사유와 함께 보고한다.
        // 검색 자체를 생략하면 설정 화면의 선택적(드라이버) 업데이트가 "없다"로 보인다.
        if (effectivePolicy.GetLatestUpdatesImmediately)
        {
            _ensureLatestOptIn();
        }
        if (effectivePolicy.ReceiveOtherMicrosoftProductUpdates)
        {
            _ensureMicrosoftUpdateOptIn();
        }
        var result = await _wua.ScanAsync(
            includeDrivers: true,
            includeOptional: effectivePolicy.GetLatestUpdatesImmediately,
            cancellationToken);
        var evaluation = UpdatePolicyEvaluator.Evaluate(
            result.Updates.Select(u => u.Info),
            effectivePolicy);

        return new ScanReport
        {
            Os = _os,
            Selected = evaluation.Selected,
            Excluded = evaluation.Excluded,
            SystemStatus = result.Status,
            ScannedAt = result.ScannedAt,
        };
    }
}
