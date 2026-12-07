using UpdateAgent.Core.Windows;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Tests;

public sealed class OsPolicyOptionsTests
{
    [Theory]
    [InlineData("windows-11", "Windows 11 Pro", "Professional", "25H2", 26200, "Client")]
    [InlineData("windows-10", "Windows 10 Pro", "Professional", "22H2", 19045, "Client")]
    [InlineData("ltsc", "Windows 11 IoT Enterprise LTSC", "IoTEnterpriseS", "24H2", 26100, "Client")]
    [InlineData("server", "Windows Server 2019 Standard", "ServerStandard", "1809", 17763, "Server")]
    [InlineData("server-core", "Windows Server 2022 Standard", "ServerStandard", "21H2", 20348, "Server Core")]
    public void OsGroup_ClassifiesWindowsKinds(
        string expectedGroup,
        string productName,
        string editionId,
        string displayVersion,
        int build,
        string installationType)
    {
        var os = WindowsOsInfoProvider.Create(
            productName, editionId, displayVersion, build, installationType: installationType);

        Assert.Equal(expectedGroup, os.GroupId);
        Assert.False(string.IsNullOrWhiteSpace(os.GroupLabel));
    }

    [Fact]
    public void ServerShortName_UsesBuildBasedRelease()
    {
        var os = WindowsOsInfoProvider.Create(
            "Windows Server 2022 Standard", "ServerStandard", "21H2", 20348,
            installationType: "Server");

        Assert.Equal("2022", os.ReleaseLabel);
        Assert.Equal("Windows Server 2022", os.ShortName);
    }

    [Fact]
    public void SanitizeFor_KeepsFeatureUpdatesOnAllOs()
    {
        var windows10 = WindowsOsInfoProvider.Create("Windows 10 Pro", "Professional", "22H2", 19045);
        var server = WindowsOsInfoProvider.Create(
            "Windows Server 2025 Standard", "ServerStandard", "24H2", 26100,
            installationType: "Server");
        var policy = UpdatePolicy.Default with
        {
            IncludeFeatureUpdates = true,
        };

        var windows10Policy = policy.SanitizeFor(windows10);
        var serverPolicy = policy.SanitizeFor(server);

        Assert.True(windows10Policy.IncludeFeatureUpdates);
        Assert.True(serverPolicy.IncludeFeatureUpdates);
        Assert.Empty(policy.SanitizationNotes(windows10));
    }

    [Theory]
    [InlineData(35, "Windows 11 Pro", "Professional", "25H2", 26200, "Client")]
    [InlineData(35, "Windows 10 Pro", "Professional", "22H2", 19045, "Client")]
    [InlineData(30, "Windows 11 Enterprise LTSC", "EnterpriseS", "24H2", 26100, "Client")]
    [InlineData(30, "Windows Server 2025 Standard", "ServerStandard", "24H2", 26100, "Server")]
    [InlineData(30, "Windows Server 2025 Standard", "ServerStandard", "24H2", 26100, "Server Core")]
    public void OsMaxPauseDays_MapsWindowsVersions(
        int expectedDays,
        string productName,
        string editionId,
        string displayVersion,
        int build,
        string installationType)
    {
        var os = WindowsOsInfoProvider.Create(
            productName, editionId, displayVersion, build, installationType: installationType);

        Assert.Equal(expectedDays, os.MaxPauseDays);
        Assert.Equal(expectedDays * 24, os.MaxPauseHours);
    }

    [Fact]
    public void SanitizeFor_UsesOsMaxPauseWhenUnsetAndClampsExcess()
    {
        var windows11 = WindowsOsInfoProvider.Create("Windows 11 Pro", "Professional", "25H2", 26200);

        Assert.Equal(35 * 24, UpdatePolicy.Default.SanitizeFor(windows11).MaxPauseHours);
        Assert.Equal(12, (UpdatePolicy.Default with { MaxPauseHours = 12 }).SanitizeFor(windows11).MaxPauseHours);

        var excessive = UpdatePolicy.Default with { MaxPauseHours = 9999 };
        Assert.Equal(35 * 24, excessive.SanitizeFor(windows11).MaxPauseHours);
        Assert.Contains("최대 기간(35일)", excessive.SanitizationNotes(windows11).Single());
    }

    [Fact]
    public void SanitizeFor_DisablesOverlayOnServerCore()
    {
        var core = WindowsOsInfoProvider.Create(
            "Windows Server 2025 Standard", "ServerStandard", "24H2", 26100,
            installationType: "Server Core");
        var windows11 = WindowsOsInfoProvider.Create("Windows 11 Pro", "Professional", "25H2", 26200);
        var policy = UpdatePolicy.Default with { OverlayEnabled = true };

        Assert.False(policy.SanitizeFor(core).OverlayEnabled);
        Assert.True(policy.SanitizeFor(windows11).OverlayEnabled);
        Assert.Contains("오버레이", policy.SanitizationNotes(core).Single());
    }

    [Fact]
    public void SanitizeFor_KeepsSupportedOptionsOnWindows11()
    {
        var windows11 = WindowsOsInfoProvider.Create("Windows 11 Pro", "Professional", "25H2", 26200);
        var policy = UpdatePolicy.Default with
        {
            IncludeOptional = true,
            IncludeDefinitionUpdates = true,
            OverlayEnabled = true,
            MaxPauseHours = 12,
        };

        Assert.Equal(policy, policy.SanitizeFor(windows11));
        Assert.Empty(policy.SanitizationNotes(windows11));
    }

    [Fact]
    public void Presets_ExposeDistinctOptionSets()
    {
        var standard = UpdatePolicyPresets.Get(UpdatePolicyPresets.Standard);
        var securityOnly = UpdatePolicyPresets.Get(UpdatePolicyPresets.SecurityOnly);
        var serverSafe = UpdatePolicyPresets.Get(UpdatePolicyPresets.ServerSafe);
        var full = UpdatePolicyPresets.Get(UpdatePolicyPresets.Full);

        Assert.NotNull(standard);
        Assert.NotNull(securityOnly);
        Assert.NotNull(serverSafe);
        Assert.NotNull(full);
        Assert.True(standard!.IncludeImportant);
        Assert.False(securityOnly!.IncludeImportant);
        Assert.True(serverSafe!.IncludeDefinitionUpdates);
        Assert.True(serverSafe.RebootPolicy == RebootPolicy.Never);
        Assert.False(serverSafe.OverlayEnabled);
        Assert.True(full!.IncludeOptional);
        Assert.True(full.IncludeDrivers);
        Assert.All([standard!, securityOnly!, serverSafe!, full!], p => Assert.False(p.IncludeFeatureUpdates));
    }

    [Fact]
    public void Presets_MatchDashboardOptionDefaults()
    {
        var standard = UpdatePolicyPresets.Get(UpdatePolicyPresets.Standard);
        var securityOnly = UpdatePolicyPresets.Get(UpdatePolicyPresets.SecurityOnly);
        var serverSafe = UpdatePolicyPresets.Get(UpdatePolicyPresets.ServerSafe);
        var full = UpdatePolicyPresets.Get(UpdatePolicyPresets.Full);

        // 50대 랩에서는 로그온 시 일시중지가 켜지면 교사가 50대를 모두 재개해야 한다.
        Assert.All([standard!, securityOnly!, serverSafe!, full!],
            p => Assert.False(p.PauseOnUserLogon));
        Assert.Equal(5, standard!.MaxRebootCount);
        Assert.Equal(3, securityOnly!.MaxRebootCount);
    }

    [Fact]
    public void Presets_AreSanitizedForSelectedOs()
    {
        var core = WindowsOsInfoProvider.Create(
            "Windows Server 2025 Standard", "ServerStandard", "24H2", 26100,
            installationType: "Server Core");

        var preset = UpdatePolicyPresets.Get(UpdatePolicyPresets.Full, core);

        Assert.NotNull(preset);
        Assert.False(preset!.OverlayEnabled);
        Assert.False(preset.IncludeFeatureUpdates);
    }

    [Fact]
    public void FullPreset_IsClampedOnlyAtStart()
    {
        var full = ManualUpdateOptions.FromPreset(UpdatePolicyPresets.Full);

        // 옵션 화면에서는 프리셋 값을 그대로 보여준다.
        Assert.True(full.IncludeOptional);
        Assert.True(full.IncludeDrivers);
        Assert.True(full.IncludeDefinitionUpdates);

        // 기본 교사 정책(선택/드라이버/정의 제외)은 실제 시작 단계에서만 적용된다.
        var limited = full.LimitTo(UpdatePolicy.Default);
        Assert.False(limited.IncludeOptional);
        Assert.False(limited.IncludeDrivers);
        Assert.False(limited.IncludeDefinitionUpdates);
        Assert.True(limited.HasAnyUpdateCategory);
    }
}
