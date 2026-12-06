using UpdateAgent.Core.Windows.Update;
using UpdateAgent.Guards;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Core.Orchestration;

/// <summary>설치된 업데이트 목록 확인과 선택 제거를 담당한다.</summary>
public interface IInstalledUpdateManager
{
    Task<InstalledUpdatesSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);
    Task<InstalledUpdateRemovalReport> RemoveAsync(
        IReadOnlyList<RemoveInstalledUpdateItem> items,
        CancellationToken cancellationToken = default);
}

public enum InstalledUpdateRemovalStatus
{
    Removed = 0,
    Failed = 1,
    NotFound = 2,
    NotInstalled = 3,
    NotRemovable = 4,
    Busy = 5,
}

public sealed record InstalledUpdateRemovalOutcome
{
    public required string UpdateId { get; init; }
    public string Label { get; init; } = "";
    public string Title { get; init; } = "";
    public InstalledUpdateRemovalStatus Status { get; init; }
    public string Message { get; init; } = "";
    public bool RebootRequired { get; init; }

    public string StatusLabel => Status switch
    {
        InstalledUpdateRemovalStatus.Removed => "제거됨",
        InstalledUpdateRemovalStatus.NotFound => "찾을 수 없음",
        InstalledUpdateRemovalStatus.NotInstalled => "설치되어 있지 않음",
        InstalledUpdateRemovalStatus.NotRemovable => "제거 불가",
        InstalledUpdateRemovalStatus.Busy => "설치기 사용 중",
        _ => "실패",
    };
}

public sealed record InstalledUpdateRemovalReport
{
    public IReadOnlyList<InstalledUpdateRemovalOutcome> Outcomes { get; init; } = [];
    public int RemovedCount => Outcomes.Count(o => o.Status == InstalledUpdateRemovalStatus.Removed);
    public int FailedCount => Outcomes.Count(o => o.Status != InstalledUpdateRemovalStatus.Removed);
    public bool RebootRequired => Outcomes.Any(o => o.RebootRequired);
}

/// <summary>
/// 설치 목록 WUA 조회와 제거를 묶은 서비스. 제거 전에는 항상 서버가 보낸 목록을 믿지 않고
/// WUA에서 현재 항목을 다시 찾아 설치/제거 가능 여부를 재확인한다(IWuaClient 구현 내부).
/// </summary>
public sealed class InstalledUpdateManager : IInstalledUpdateManager
{
    /// <summary>한 명령으로 제거할 수 있는 최대 건수.</summary>
    public const int MaxRemovalItems = InstalledUpdateLimits.MaxRemovalItems;

    private static readonly TimeSpan BusyRetryDelay = TimeSpan.FromSeconds(3);

    private readonly IWuaClient _wua;
    private readonly Func<string, CancellationToken, Task<int>> _wusaRun;
    private readonly Func<string, CancellationToken, Task<DismRemovalResult>> _dismRun;
    private readonly Func<IReadOnlyList<CbsUpdatePackage>> _cbsProbe;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public InstalledUpdateManager(
        IWuaClient wua,
        Func<string, CancellationToken, Task<int>>? wusaRun = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<IReadOnlyList<CbsUpdatePackage>>? cbsProbe = null,
        Func<string, CancellationToken, Task<DismRemovalResult>>? dismRun = null)
    {
        _wua = wua ?? throw new ArgumentNullException(nameof(wua));
        _wusaRun = wusaRun ?? WusaUninstall.RunAsync;
        _delay = delay ?? Task.Delay;
        _cbsProbe = cbsProbe ?? CbsPackageProbe.ReadInstalledWrapperPackages;
        _dismRun = dismRun ?? DismRemoval.RunAsync;
    }

    public async Task<InstalledUpdatesSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var items = await _wua.GetInstalledUpdatesAsync(cancellationToken);

        var deduped = new List<InstalledUpdateInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.UpdateId)) continue;
            var key = item.UpdateId + "|" + (item.RevisionNumber ?? "");
            if (seen.Add(key)) deduped.Add(item);
        }

        var cbsPackages = SafeProbeCbs();
        var classified = deduped
            .Select(item => InstalledUpdateClassifier.WithCbsPackage(item, FindCbsPackage(item, cbsPackages)))
            .ToList();

        var sorted = classified
            .OrderBy(item => item.InstalledAt is null)
            .ThenByDescending(item => item.InstalledAt)
            .ThenBy(item => item.KbLabel, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new InstalledUpdatesSnapshot
        {
            ScannedAt = UtcClock.Now,
            Items = sorted,
        };
    }

    public async Task<InstalledUpdateRemovalReport> RemoveAsync(
        IReadOnlyList<RemoveInstalledUpdateItem> items,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);

        var distinct = new List<RemoveInstalledUpdateItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.UpdateId)) continue;
            if (seen.Add(item.UpdateId)) distinct.Add(item);
        }

        var outcomes = new List<InstalledUpdateRemovalOutcome>();
        foreach (var item in distinct.Take(MaxRemovalItems))
        {
            cancellationToken.ThrowIfCancellationRequested();
            outcomes.Add(await RemoveOneAsync(item, cancellationToken));
        }

        return new InstalledUpdateRemovalReport { Outcomes = outcomes };
    }

    private async Task<InstalledUpdateRemovalOutcome> RemoveOneAsync(
        RemoveInstalledUpdateItem item,
        CancellationToken cancellationToken)
    {
        var label = LabelOf(item.KbArticleIds);
        if (!TextGuard.IsSafeIdentifier(item.UpdateId))
        {
            return Outcome(item, label, "", InstalledUpdateRemovalStatus.Failed,
                "잘못된 업데이트 ID입니다.", false);
        }

        var result = await _wua.UninstallUpdateAsync(
            item.UpdateId, item.RevisionNumber ?? "", cancellationToken);

        // 설치기가 바쁠 때만 짧게 기다려 한 번 더 시도한다.
        if (!result.Success && result.ResultCode == -1)
        {
            await _delay(BusyRetryDelay, cancellationToken);
            result = await _wua.UninstallUpdateAsync(
                item.UpdateId, item.RevisionNumber ?? "", cancellationToken);
            if (!result.Success && result.ResultCode == -1)
            {
                return Outcome(item, label, result.Title, InstalledUpdateRemovalStatus.Busy,
                    string.IsNullOrWhiteSpace(result.Message)
                        ? "다른 Windows Update 작업이 진행 중입니다."
                        : result.Message, result.RebootRequired);
            }
        }

        var title = string.IsNullOrWhiteSpace(result.Title) ? "" : result.Title;
        if (!string.IsNullOrWhiteSpace(label) && label == "KB-")
        {
            label = LabelOf(result.KbArticleIds);
        }

        if (result.Success)
        {
            return Outcome(item, label, title, InstalledUpdateRemovalStatus.Removed,
                string.IsNullOrWhiteSpace(result.Message) ? "제거 완료" : result.Message,
                result.RebootRequired);
        }

        if (!result.Found)
        {
            return Outcome(item, label, title, InstalledUpdateRemovalStatus.NotFound,
                string.IsNullOrWhiteSpace(result.Message)
                    ? "설치된 업데이트를 찾을 수 없습니다."
                    : result.Message, false);
        }

        if (!result.IsInstalled)
        {
            return Outcome(item, label, title, InstalledUpdateRemovalStatus.NotInstalled,
                string.IsNullOrWhiteSpace(result.Message)
                    ? "이미 설치되어 있지 않습니다."
                    : result.Message, false);
        }

        // WUA가 제거를 막는 최신 누적 업데이트는 CBS 패키지(DISM)로 제거할 수 있다.
        if (!result.IsDriver && !result.IsFeatureUpdate &&
            (result.IsUninstallable != true ||
             result.HResult == WusaUninstall.UninstallNotAllowedHResult))
        {
            var wrapper = FindCbsPackageByKb(result.KbArticleIds, SafeProbeCbs());
            if (wrapper is not null)
            {
                try
                {
                    var dism = await _dismRun(wrapper.PackageName, cancellationToken);
                    var (success, rebootRequired, message) =
                        DismRemoval.ClassifyExitCode(dism.ExitCode, dism.Output);
                    return Outcome(item, label, title,
                        success ? InstalledUpdateRemovalStatus.Removed : InstalledUpdateRemovalStatus.Failed,
                        message, rebootRequired);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    return Outcome(item, label, title, InstalledUpdateRemovalStatus.Failed,
                        $"DISM 제거 실패: {ex.Message}", false);
                }
            }
        }

        var updateType = result.IsDriver ? "Driver" : "Software";
        var (removable, reason) = InstalledUpdateClassifier.Classify(
            updateType, result.IsDriver, result.IsFeatureUpdate, result.IsUninstallable);
        if (!removable)
        {
            return Outcome(item, label, title, InstalledUpdateRemovalStatus.NotRemovable,
                reason ?? InstalledUpdateClassifier.NotAllowedBlockedReason, false);
        }

        // WUA가 WSUS 경유 설치가 아니라며 거부한 경우에만 wusa KB 제거로 한 번 더 시도한다.
        var kbDigits = SingleKbDigits(result.KbArticleIds);
        if (result.HResult == WusaUninstall.UninstallNotAllowedHResult && kbDigits.Length > 0)
        {
            try
            {
                var exitCode = await _wusaRun(kbDigits, cancellationToken);
                var (success, rebootRequired, message) = WusaUninstall.ClassifyExitCode(exitCode);
                return Outcome(item, label, title,
                    success ? InstalledUpdateRemovalStatus.Removed : InstalledUpdateRemovalStatus.Failed,
                    message, rebootRequired);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return Outcome(item, label, title, InstalledUpdateRemovalStatus.Failed,
                    $"wusa 제거 실패: {ex.Message}", false);
            }
        }

        return Outcome(item, label, title, InstalledUpdateRemovalStatus.Failed,
            string.IsNullOrWhiteSpace(result.Message) ? "제거에 실패했습니다." : result.Message,
            result.RebootRequired);
    }

    private IReadOnlyList<CbsUpdatePackage> SafeProbeCbs()
    {
        try { return _cbsProbe() ?? []; }
        catch { return []; }
    }

    private static CbsUpdatePackage? FindCbsPackage(
        InstalledUpdateInfo item, IReadOnlyList<CbsUpdatePackage> packages) =>
        item.IsDriver || item.IsFeatureUpdate ? null : FindCbsPackageByKb(item.KbArticleIds, packages);

    private static CbsUpdatePackage? FindCbsPackageByKb(
        IReadOnlyList<string>? kbArticleIds, IReadOnlyList<CbsUpdatePackage> packages)
    {
        if (kbArticleIds is null || kbArticleIds.Count == 0) return null;
        var digits = kbArticleIds
            .Select(WusaUninstall.ToKbDigits)
            .Where(d => d.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (digits.Count == 0) return null;
        return packages.FirstOrDefault(package =>
            !package.IsServicingStack && digits.Contains(package.KbDigits));
    }

    private static string SingleKbDigits(IReadOnlyList<string>? kbArticleIds)
    {
        if (kbArticleIds is null || kbArticleIds.Count != 1) return "";
        return WusaUninstall.ToKbDigits(kbArticleIds[0]);
    }

    private static string LabelOf(IReadOnlyList<string>? kbArticleIds)
    {
        if (kbArticleIds is null || kbArticleIds.Count == 0) return "KB-";
        return string.Join(", ", kbArticleIds.Select(kb => $"KB{kb}"));
    }

    private static InstalledUpdateRemovalOutcome Outcome(
        RemoveInstalledUpdateItem item,
        string label,
        string title,
        InstalledUpdateRemovalStatus status,
        string message,
        bool rebootRequired) => new()
    {
        UpdateId = item.UpdateId,
        Label = label,
        Title = title,
        Status = status,
        Message = message,
        RebootRequired = rebootRequired,
    };
}
