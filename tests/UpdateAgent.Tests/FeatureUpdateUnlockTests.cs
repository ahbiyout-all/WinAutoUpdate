using UpdateAgent.Core.Policy;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Tests;

/// <summary>v0.1.56: 기능 업데이트 제한 해제의 회귀 테스트.</summary>
public sealed class FeatureUpdateUnlockTests
{
    private static UpdateItemInfo FeatureItem(UpdateCategory category) => new()
    {
        UpdateId = "feature",
        Title = "Windows feature update",
        Category = category,
        CategoryName = category.ToString(),
        IsFeatureUpdate = category == UpdateCategory.Upgrade,
    };

    [Theory]
    [InlineData(UpdateCategory.Upgrade)]
    [InlineData(UpdateCategory.FeaturePack)]
    public void FeatureUpdates_AreSelected_WhenExplicitlyEnabled(UpdateCategory category)
    {
        var policy = UpdatePolicy.Default with { IncludeFeatureUpdates = true };

        Assert.True(UpdatePolicyEvaluator.IsSelected(FeatureItem(category), policy).Selected);
    }

    [Theory]
    [InlineData(UpdateCategory.Upgrade)]
    [InlineData(UpdateCategory.FeaturePack)]
    public void FeatureUpdates_RemainExcludedByDefault(UpdateCategory category)
    {
        Assert.False(UpdatePolicyEvaluator.IsSelected(
            FeatureItem(category), UpdatePolicy.Default).Selected);
    }

    [Fact]
    public void FeaturePack_DoesNotFollowOptionalPolicy()
    {
        var optionalPolicy = UpdatePolicy.Default with
        {
            IncludeOptional = true,
            IncludeFeatureUpdates = false,
        };

        Assert.False(UpdatePolicyEvaluator.IsSelected(
            FeatureItem(UpdateCategory.FeaturePack), optionalPolicy).Selected);
    }

    [Fact]
    public void ManualOptions_FeatureOnlySelectionCountsAsCategory()
    {
        var options = new ManualUpdateOptions
        {
            IncludeSecurity = false,
            IncludeCritical = false,
            IncludeImportant = false,
            IncludeFeatureUpdates = true,
        };

        Assert.True(options.HasAnyUpdateCategory);
    }

    [Fact]
    public void ManualOptions_StudentCanEnableFeatureUpdatesOverTeacherDefault()
    {
        var teacherPolicy = UpdatePolicy.Default with { IncludeFeatureUpdates = false };
        var options = new ManualUpdateOptions { IncludeFeatureUpdates = true };

        Assert.True(options.LimitTo(teacherPolicy).IncludeFeatureUpdates);
        Assert.True(options.ApplyTo(teacherPolicy).IncludeFeatureUpdates);
    }

    [Fact]
    public void ManualOptions_StudentCanNarrowFeatureUpdatesOff()
    {
        var teacherPolicy = UpdatePolicy.Default with { IncludeFeatureUpdates = true };
        var options = new ManualUpdateOptions { IncludeFeatureUpdates = false };

        Assert.False(options.ApplyTo(teacherPolicy).IncludeFeatureUpdates);
    }

    [Fact]
    public void Policy_ForExecution_PreservesFeatureUpdatesOnUnknownOs()
    {
        var policy = UpdatePolicy.Default with { IncludeFeatureUpdates = true };

        Assert.True(policy.ForExecution(new OsInfo()).IncludeFeatureUpdates);
    }
}
