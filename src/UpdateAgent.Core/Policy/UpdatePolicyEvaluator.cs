using UpdateAgent.Core.Windows.Update;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Core.Policy;

public sealed record PolicyEvaluationResult
{
    public IReadOnlyList<UpdateItemInfo> Selected { get; init; } = [];
    public IReadOnlyList<UpdateItemInfo> Excluded { get; init; } = [];
}

/// <summary>옵션/중요도에 따라 업데이트를 선택한다. 기능 업데이트는 명시적 선택만으로 허용된다.</summary>
public static class UpdatePolicyEvaluator
{
    public static PolicyEvaluationResult Evaluate(
        IEnumerable<UpdateItemInfo> updates,
        UpdatePolicy policy)
    {
        var selected = new List<UpdateItemInfo>();
        var excluded = new List<UpdateItemInfo>();

        foreach (var update in updates)
        {
            var (isSelected, reason) = IsSelected(update, policy);
            var item = update with { Selected = isSelected };
            if (isSelected) selected.Add(item);
            else excluded.Add(item with { Description = reason });
        }

        return new PolicyEvaluationResult
        {
            Selected = selected.OrderBy(SelectionOrder).ThenBy(u => u.Title).ToList(),
            Excluded = excluded,
        };
    }

    public static (bool Selected, string Reason) IsSelected(UpdateItemInfo update, UpdatePolicy policy)
    {
        if (update.IsDriver)
        {
            return policy.IncludeDrivers
                ? (true, "드라이버 포함 정책")
                : (false, "드라이버 업데이트 제외 정책");
        }

        // Feature Pack도 OS 업그레이드와 같은 기능 업데이트로 취급한다(선택 옵션에 흡수되지 않게).
        if (update.IsFeatureUpdate ||
            update.Category is UpdateCategory.Upgrade or UpdateCategory.FeaturePack)
        {
            return policy.IncludeFeatureUpdates
                ? (true, "기능 업데이트 선택됨")
                : (false, "기능 업데이트 제외 정책");
        }

        if (update.Category == UpdateCategory.Definition)
        {
            return policy.IncludeDefinitionUpdates
                ? (true, "정의 업데이트 포함 정책")
                : (false, "정의 업데이트 제외 정책");
        }

        // 선택적 업데이트는 "최신 업데이트 제공 즉시 받기"를 켠 경우에만 설치 대상으로 삼는다.
        if (update.IsOptional)
        {
            return policy.GetLatestUpdatesImmediately
                ? (true, "최신 업데이트 즉시 받기 선택됨")
                : (false, "선택적 업데이트 제외 정책");
        }

        // 교사가 모든 범주를 껐으면 WUA의 필수 플래그도 설치를 강행하지 못한다.
        if (!policy.HasAnyUpdateCategory)
            return (false, "모든 업데이트 범주가 비활성화되었습니다");

        var selected = update.Category switch
        {
            UpdateCategory.Security => policy.IncludeSecurity,
            UpdateCategory.Critical => policy.IncludeCritical,
            UpdateCategory.Important => policy.IncludeImportant,
            UpdateCategory.Moderate => policy.IncludeOptional,
            UpdateCategory.Low => policy.IncludeOptional,
            UpdateCategory.Unspecified => policy.IncludeOptional,
            UpdateCategory.ServicePack => policy.IncludeImportant,
            _ => policy.IncludeOptional,
        };

        if (!selected && update.IsMandatory) selected = true;

        return selected
            ? (true, "정책에 포함")
            : (false, $"{update.Category} 등급 제외 정책");
    }

    private static int SelectionOrder(UpdateItemInfo update) => update.Category switch
    {
        UpdateCategory.Security => 0,
        UpdateCategory.Critical => 1,
        UpdateCategory.Important => 2,
        UpdateCategory.ServicePack => 3,
        UpdateCategory.FeaturePack => 4,
        UpdateCategory.Moderate => 5,
        UpdateCategory.Low => 6,
        UpdateCategory.Unspecified => 7,
        UpdateCategory.Other => 8,
        UpdateCategory.Upgrade => 9,
        UpdateCategory.Definition => 10,
        UpdateCategory.Driver => 11,
        _ => 12,
    };

    /// <summary>WUA 검색 결과를 정책에 맞게 필터링한다.</summary>
    public static (IReadOnlyList<WuaUpdate> Selected, IReadOnlyList<UpdateItemInfo> Excluded) Filter(
        IReadOnlyList<WuaUpdate> updates,
        UpdatePolicy policy)
    {
        var selected = new List<WuaUpdate>();
        var excluded = new List<UpdateItemInfo>();

        foreach (var update in updates)
        {
            var (isSelected, reason) = IsSelected(update.Info, policy);
            if (isSelected)
            {
                selected.Add(new WuaUpdate
                {
                    Info = update.Info with { Selected = true },
                    Native = update.Native,
                });
            }
            else
            {
                excluded.Add(update.Info with { Selected = false, Description = reason });
            }
        }

        return (selected, excluded);
    }
}
