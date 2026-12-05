using UpdateAgent.Core.Policy;
using UpdateAgent.Core.Windows;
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

    private static IEnumerable<OsInfo> AllOsKinds()
    {
        yield return WindowsOsInfoProvider.Create("Windows 11 Pro", "Professional", "25H2", 26200);
        yield return WindowsOsInfoProvider.Create("Windows 10 Pro", "Professional", "22H2", 19045);
        yield return WindowsOsInfoProvider.Create(
            "Windows 11 Enterprise LTSC", "EnterpriseS", "24H2", 26100);
        yield return WindowsOsInfoProvider.Create(
            "Windows Server 2025 Standard", "ServerStandard", "24H2", 26100,
            installationType: "Server");
        yield return WindowsOsInfoProvider.Create(
            "Windows Server 2025 Standard", "ServerStandard", "24H2", 26100,
            installationType: "Server Core");
        yield return new OsInfo();
    }

    [Theory]
    [InlineData(UpdateCategory.Upgrade)]
    [InlineData(UpdateCategory.FeaturePack)]
    public void FeatureUpdates_AreSelectedOnEveryOs_WhenExplicitlyEnabled(UpdateCategory category)
    {
        var policy = UpdatePolicy.Default with { IncludeFeatureUpdates = true };

        foreach (var os in AllOsKinds())
        {
            Assert.True(
                UpdatePolicyEvaluator.IsSelected(FeatureItem(category), policy, os).Selected,
                $"{os.GroupId}: 명시적으로 켠 기능 업데이트가 선택되어야 합니다.");
        }
    }

    [Theory]
    [InlineData(UpdateCategory.Upgrade)]
    [InlineData(UpdateCategory.FeaturePack)]
    public void FeatureUpdates_RemainExcludedByDefault(UpdateCategory category)
    {
        foreach (var os in AllOsKinds())
        {
            Assert.False(UpdatePolicyEvaluator.IsSelected(
                FeatureItem(category), UpdatePolicy.Default, os).Selected);
        }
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
            FeatureItem(UpdateCategory.FeaturePack), optionalPolicy, AllOsKinds().First()).Selected);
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
