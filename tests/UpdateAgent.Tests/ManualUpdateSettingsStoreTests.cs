using System.Reflection;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Tests;

/// <summary>
/// 업데이트 설정 파일 저장소의 왕복/손상 처리 회귀 테스트.
/// 학생용 Desktop은 참조 출력 없이 빌드되므로 리플렉션으로 로드한다.
/// </summary>
public sealed class ManualUpdateSettingsStoreTests
{
    [Fact]
    public void SaveAndLoad_RoundTripsScopeAndRecoverySettings()
    {
        var path = TempPath();
        try
        {
            var store = CreateStore(path);
            var options = new ManualUpdateOptions
            {
                PresetId = UpdatePolicyPresets.Custom,
                IncludeSecurity = true,
                IncludeCritical = false,
                IncludeImportant = false,
                IncludeOptional = true,
                IncludeDrivers = false,
                IncludeDefinitionUpdates = false,
                IncludeFeatureUpdates = false,
                GetLatestUpdatesImmediately = true,
                ReceiveOtherMicrosoftProductUpdates = true,
                OverlayEnabled = false,
                OverlayMode = OverlayMode.Hidden,
                PreventAutomaticReboot = true,
                MaxRebootCount = 3,
                CheckRecoveryProgram = false,
            };

            Assert.True(TrySave(store, options, out var error), error);
            var loaded = Load(store);

            Assert.NotNull(loaded);
            Assert.Equal(UpdatePolicyPresets.Custom, loaded!.PresetId);
            Assert.True(loaded.IncludeSecurity);
            Assert.False(loaded.IncludeCritical);
            Assert.True(loaded.IncludeOptional);
            Assert.True(loaded.GetLatestUpdatesImmediately);
            Assert.True(loaded.ReceiveOtherMicrosoftProductUpdates);
            Assert.False(loaded.OverlayEnabled);
            Assert.True(loaded.PreventAutomaticReboot);
            Assert.Equal(3, loaded.MaxRebootCount);
            Assert.False(loaded.CheckRecoveryProgram);
            Assert.True(loaded.HasAnyUpdateCategory);
        }
        finally
        {
            DeleteTemp(path);
        }
    }

    [Fact]
    public void Load_MissingOrCorruptFile_ReturnsNull()
    {
        var path = TempPath();
        try
        {
            var store = CreateStore(path);
            Assert.Null(Load(store));

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "not json");
            Assert.Null(Load(store));
        }
        finally
        {
            DeleteTemp(path);
        }
    }

    [Fact]
    public void Save_ClampsRebootCountIntoWindowRange()
    {
        var path = TempPath();
        try
        {
            var store = CreateStore(path);
            Assert.True(TrySave(store, new ManualUpdateOptions { MaxRebootCount = 99 }, out var error), error);

            Assert.Equal(10, Load(store)!.MaxRebootCount);
        }
        finally
        {
            DeleteTemp(path);
        }
    }

    private static object CreateStore(string path)
    {
        var type = LoadStoreType();
        var ctor = type.GetConstructor([typeof(string)]);
        Assert.NotNull(ctor);
        return ctor!.Invoke([path]);
    }

    private static bool TrySave(object store, ManualUpdateOptions options, out string error)
    {
        var args = new object?[] { options, null };
        var ok = (bool)store.GetType().GetMethod("TrySave")!.Invoke(store, args)!;
        error = args[1] as string ?? "";
        return ok;
    }

    private static ManualUpdateOptions? Load(object store) =>
        store.GetType().GetMethod("Load")!.Invoke(store, null) as ManualUpdateOptions;

    private static Type LoadStoreType()
    {
        var root = FindRepositoryRoot();
        var currentConfiguration = AppContext.BaseDirectory.Contains(
            Path.DirectorySeparatorChar + "Release" + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase)
            ? "Release"
            : "Debug";
        foreach (var configuration in new[]
                 {
                     currentConfiguration,
                     currentConfiguration == "Release" ? "Debug" : "Release",
                 })
        {
            var path = Path.Combine(
                root, "src", "UpdateAgent.Agent.Desktop", "bin", configuration,
                "net10.0-windows", "UpdateAgent.Agent.Desktop.dll");
            if (!File.Exists(path)) continue;

            var assembly = Assembly.LoadFile(path);
            return assembly.GetType(
                "UpdateAgent.Agent.Desktop.Services.ManualUpdateSettingsStore", throwOnError: true)!;
        }

        throw new FileNotFoundException("빌드된 UpdateAgent.Agent.Desktop.dll을 찾을 수 없습니다.");
    }

    private static string TempPath() =>
        Path.Combine(Path.GetTempPath(), $"ua-manual-settings-{Guid.NewGuid():N}", "manual-update-settings.json");

    private static void DeleteTemp(string path)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
            // 테스트 정리 실패는 결과를 가리지 않는다.
        }
    }

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Directory.Build.props")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("저장소 루트를 찾지 못했습니다.");
    }
}
