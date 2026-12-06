using UpdateAgent.Shared.Models;

namespace UpdateAgent.Core.Windows.Update;

/// <summary>
/// 설치된 업데이트의 제거 가능 여부를 가르는 순수 규칙.
/// Windows의 IsUninstallable만으로 정하지 않는다. 드라이버와 기능 업데이트(OS 업그레이드)는
/// 이 도구의 제거 대상으로 삼지 않으며, 조회에 실패한 항목도 제거 가능으로 단정하지 않는다.
/// WUA가 제거를 막아도 설치 완료 CBS 패키지가 있으면 DISM 제거 대상으로 본다.
/// </summary>
public static class InstalledUpdateClassifier
{
    public const string DriverBlockedReason = "드라이버는 이 기능으로 제거하지 않습니다.";
    public const string FeatureBlockedReason = "기능 업데이트(OS 업그레이드)는 이 기능으로 제거하지 않습니다.";
    public const string ServicingStackBlockedReason = "서비스 스택 업데이트는 제거할 수 없습니다.";
    public const string UnknownBlockedReason = "제거 가능 여부를 확인하지 못했습니다.";
    public const string NotAllowedBlockedReason = "Windows가 제거를 허용하지 않은 업데이트입니다.";
    public const string WrongTypeBlockedReason = "제거 대상이 아닌 업데이트 형식입니다.";

    public const string WuaMethod = "wua";
    public const string DismMethod = "dism";

    public sealed record Decision(bool IsRemovable, string? BlockedReason, string? Method, string? PackageName);

    public static Decision Decide(
        string? updateType,
        bool isDriver,
        bool isFeatureUpdate,
        bool? isUninstallable,
        CbsUpdatePackage? cbsPackage = null)
    {
        if (isDriver || string.Equals(updateType, "Driver", StringComparison.OrdinalIgnoreCase))
            return new Decision(false, DriverBlockedReason, null, null);
        if (isFeatureUpdate)
            return new Decision(false, FeatureBlockedReason, null, null);
        if (!string.Equals(updateType, "Software", StringComparison.OrdinalIgnoreCase))
            return new Decision(false, WrongTypeBlockedReason, null, null);

        if (isUninstallable == true)
            return new Decision(true, null, WuaMethod, cbsPackage?.PackageName);

        if (cbsPackage is { IsServicingStack: true })
            return new Decision(false, ServicingStackBlockedReason, null, null);
        if (cbsPackage is not null)
            return new Decision(true, null, DismMethod, cbsPackage.PackageName);

        return isUninstallable is null
            ? new Decision(false, UnknownBlockedReason, null, null)
            : new Decision(false, NotAllowedBlockedReason, null, null);
    }

    /// <summary>WUA 플래그만으로 판정하는 간이 규칙(하위 호환용).</summary>
    public static (bool IsRemovable, string? BlockedReason) Classify(
        string? updateType,
        bool isDriver,
        bool isFeatureUpdate,
        bool? isUninstallable)
    {
        var decision = Decide(updateType, isDriver, isFeatureUpdate, isUninstallable);
        return (decision.IsRemovable, decision.BlockedReason);
    }

    public static InstalledUpdateInfo FromUpdateInfo(
        UpdateItemInfo info,
        string? updateType,
        bool? isUninstallable,
        DateTimeOffset? installedAt,
        CbsUpdatePackage? cbsPackage = null)
    {
        var type = string.IsNullOrWhiteSpace(updateType) ? "" : updateType.Trim();
        var decision = Decide(type, info.IsDriver, info.IsFeatureUpdate, isUninstallable, cbsPackage);
        return new InstalledUpdateInfo
        {
            UpdateId = info.UpdateId,
            RevisionNumber = info.RevisionNumber,
            Title = info.Title,
            UpdateType = type,
            Category = info.Category,
            CategoryName = info.CategoryName,
            KbArticleIds = info.KbArticleIds,
            IsSecurity = info.IsSecurity,
            IsFeatureUpdate = info.IsFeatureUpdate,
            IsDriver = info.IsDriver,
            IsUninstallable = isUninstallable,
            IsRemovable = decision.IsRemovable,
            RemovalBlockedReason = decision.BlockedReason,
            RemovalMethod = decision.Method,
            PackageName = decision.PackageName,
            InstalledAt = installedAt,
        };
    }

    /// <summary>이미 분류된 항목에 CBS 패키지 정보를 반영해 제거 가능 여부를 다시 정한다.</summary>
    public static InstalledUpdateInfo WithCbsPackage(InstalledUpdateInfo item, CbsUpdatePackage? cbsPackage)
    {
        var decision = Decide(
            item.UpdateType, item.IsDriver, item.IsFeatureUpdate, item.IsUninstallable, cbsPackage);
        return item with
        {
            IsRemovable = decision.IsRemovable,
            RemovalBlockedReason = decision.BlockedReason,
            RemovalMethod = decision.Method,
            PackageName = decision.PackageName,
        };
    }
}
