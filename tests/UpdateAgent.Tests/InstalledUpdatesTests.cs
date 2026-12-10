using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using UpdateAgent.Core.Orchestration;
using UpdateAgent.Core.Policy;
using UpdateAgent.Core.Storage;
using UpdateAgent.Core.Windows.Update;
using UpdateAgent.LabManager.Live;
using UpdateAgent.LabManager.Services;
using UpdateAgent.LabManager.Storage;
using UpdateAgent.Service.Commands;
using UpdateAgent.Service.Configuration;
using UpdateAgent.Shared.Compatibility;
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;

namespace UpdateAgent.Tests;

/// <summary>설치된 업데이트 목록 확인과 제거 가능/불가 구분의 회귀 테스트.</summary>
public sealed class InstalledUpdatesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T1 = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    // ---------------- 분류 규칙 ----------------

    [Fact]
    public void Classifier_WuaUninstallableSoftware_IsRemovableViaWua()
    {
        var decision = InstalledUpdateClassifier.Decide("Software", false, false, true);
        Assert.True(decision.IsRemovable);
        Assert.Equal(InstalledUpdateClassifier.WuaMethod, decision.Method);
        Assert.Null(decision.BlockedReason);
    }

    [Fact]
    public void Classifier_WuaForbiddenWithoutCbs_IsBlocked()
    {
        var decision = InstalledUpdateClassifier.Decide("Software", false, false, false);
        Assert.False(decision.IsRemovable);
        Assert.Equal(InstalledUpdateClassifier.NotAllowedBlockedReason, decision.BlockedReason);
    }

    [Fact]
    public void Classifier_WuaUnknownWithoutCbs_IsBlockedAsUnknown()
    {
        var decision = InstalledUpdateClassifier.Decide("Software", false, false, null);
        Assert.False(decision.IsRemovable);
        Assert.Equal(InstalledUpdateClassifier.UnknownBlockedReason, decision.BlockedReason);
    }

    [Fact]
    public void Classifier_WithCbsPackage_IsRemovableViaDism()
    {
        var cbs = new CbsUpdatePackage
        {
            PackageName = "Package_for_RollupFix~31bf3856ad364e35~amd64~~26100.9711.1.30",
            KbDigits = "5127648",
        };
        var decision = InstalledUpdateClassifier.Decide("Software", false, false, false, cbs);
        Assert.True(decision.IsRemovable);
        Assert.Equal(InstalledUpdateClassifier.DismMethod, decision.Method);
        Assert.Equal(cbs.PackageName, decision.PackageName);
    }

    [Fact]
    public void Classifier_DriverAndFeature_AreBlockedEvenWithCbs()
    {
        var cbs = new CbsUpdatePackage
        {
            PackageName = "Package_for_Something~x",
            KbDigits = "5127648",
        };
        Assert.False(InstalledUpdateClassifier.Decide("Driver", true, false, true, cbs).IsRemovable);
        Assert.Equal(InstalledUpdateClassifier.DriverBlockedReason,
            InstalledUpdateClassifier.Decide("Software", true, false, true, cbs).BlockedReason);
        Assert.Equal(InstalledUpdateClassifier.FeatureBlockedReason,
            InstalledUpdateClassifier.Decide("Software", false, true, true, cbs).BlockedReason);
    }

    [Theory]
    [InlineData("Package_for_KB5054156~31bf3856ad364e35~amd64~~26100.6717.1.4", "5054156")]
    [InlineData(@"C:\Windows\SoftwareDistribution\Download\abc\metadata\Windows11.0-KB5127648-x64\", "5127648")]
    [InlineData("SSU-26100.9703-x64.cab", null)]
    [InlineData(null, null)]
    public void CbsProbe_ExtractsKbDigits(string? text, string? expected)
    {
        Assert.Equal(expected, CbsPackageProbe.ExtractKbDigits(text));
    }

    [Fact]
    public void DismExitCode_SuccessRebootAndFailureWithDetail()
    {
        Assert.True(DismRemoval.ClassifyExitCode(0, "").Success);
        var reboot = DismRemoval.ClassifyExitCode(3010, "");
        Assert.True(reboot.Success);
        Assert.True(reboot.RebootRequired);

        var notInstalled = DismRemoval.ClassifyExitCode(
            unchecked((int)0x800F0905u), "Error: 0x800f0905");
        Assert.False(notInstalled.Success);
        Assert.Contains("CBS_E_NOT_INSTALLED", notInstalled.Message);
    }

    [Fact]
    public void WusaExitCode_AndKbDigits()
    {
        Assert.True(WusaUninstall.ClassifyExitCode(0).Success);
        Assert.True(WusaUninstall.ClassifyExitCode(3010).RebootRequired);
        Assert.Equal("5127648", WusaUninstall.ToKbDigits("KB5127648"));
        Assert.Equal("", WusaUninstall.ToKbDigits("KB12"));
        Assert.Equal("", WusaUninstall.ToKbDigits(null));
    }

    // ---------------- 매니저 ----------------

    private static InstalledUpdateInfo Item(
        string id, string kb, bool? uninstallable, bool removable,
        string type = "Software", bool driver = false, bool feature = false,
        DateTimeOffset? installedAt = null) => new()
    {
        UpdateId = id,
        RevisionNumber = "1",
        Title = $"Update {kb}",
        UpdateType = type,
        KbArticleIds = [kb],
        IsDriver = driver,
        IsFeatureUpdate = feature,
        IsUninstallable = uninstallable,
        IsRemovable = removable,
        InstalledAt = installedAt,
    };

    [Fact]
    public async Task Manager_GetSnapshot_ReclassifiesWithCbsAndSortsByInstallDate()
    {
        var wua = new FakeWua
        {
            Installed =
            [
                Item("id-cbs", "5127648", false, false),
                Item("id-wua", "1111111", true, true, installedAt: T1),
                Item("id-driver", "2222222", true, true, type: "Driver", driver: true, installedAt: T0),
            ],
        };
        var cbs = new List<CbsUpdatePackage>
        {
            new() { PackageName = "Package_for_RollupFix~x", KbDigits = "5127648" },
        };
        var manager = new InstalledUpdateManager(
            wua, wusaRun: (_, _) => Task.FromResult(0), delay: (_, _) => Task.CompletedTask,
            cbsProbe: () => cbs, dismRun: (_, _) => Task.FromResult(new DismRemovalResult(0, "")));

        var snapshot = await manager.GetSnapshotAsync();

        Assert.Equal(3, snapshot.TotalCount);
        Assert.Equal(2, snapshot.RemovableCount);
        var cbsItem = snapshot.Items.Single(i => i.UpdateId == "id-cbs");
        Assert.True(cbsItem.IsRemovable);
        Assert.Equal(InstalledUpdateClassifier.DismMethod, cbsItem.RemovalMethod);
        var driverItem = snapshot.Items.Single(i => i.UpdateId == "id-driver");
        Assert.False(driverItem.IsRemovable);
        // 설치일 있는 최신 항목이 먼저 온다.
        Assert.Equal("id-wua", snapshot.Items[0].UpdateId);
    }

    [Fact]
    public async Task Manager_Remove_UsesDismWhenWuaForbids()
    {
        var wua = new FakeWua
        {
            UninstallImpl = (_, _) => Result(uninstallable: false, kbs: ["5127648"]),
        };
        var dismCalls = new List<string>();
        var manager = new InstalledUpdateManager(
            wua,
            wusaRun: (_, _) => Task.FromResult(0),
            delay: (_, _) => Task.CompletedTask,
            cbsProbe: () => [new CbsUpdatePackage { PackageName = "Package_for_RollupFix~x", KbDigits = "5127648" }],
            dismRun: (pkg, _) =>
            {
                dismCalls.Add(pkg);
                return Task.FromResult(new DismRemovalResult(0, ""));
            });

        var report = await manager.RemoveAsync([Req("id-cbs", "5127648")]);

        var outcome = Assert.Single(report.Outcomes);
        Assert.Equal(InstalledUpdateRemovalStatus.Removed, outcome.Status);
        Assert.Single(dismCalls);
    }

    [Fact]
    public async Task Manager_Remove_BusyRetriesOnce()
    {
        var attempts = 0;
        var wua = new FakeWua
        {
            UninstallImpl = (_, _) =>
            {
                attempts++;
                return attempts == 1
                    ? Result(false, code: -1, msg: "busy")
                    : Result(true, kbs: ["5127648"]);
            },
        };
        var delays = 0;
        var manager = Manager(wua, delay: (_, _) =>
        {
            delays++;
            return Task.CompletedTask;
        });

        var report = await manager.RemoveAsync([Req("id-busy", "5127648")]);

        Assert.Equal(2, attempts);
        Assert.Equal(1, delays);
        Assert.Equal(InstalledUpdateRemovalStatus.Removed, report.Outcomes[0].Status);
    }

    [Fact]
    public async Task Manager_Remove_WusaFallbackOnUninstallNotAllowed()
    {
        var wua = new FakeWua
        {
            UninstallImpl = (_, _) => Result(
                uninstallable: true, hr: WusaUninstall.UninstallNotAllowedHResult, kbs: ["1234567"]),
        };
        var wusaKbs = new List<string>();
        var manager = Manager(wua, wusaRun: (kb, _) =>
        {
            wusaKbs.Add(kb);
            return Task.FromResult(0);
        });

        var report = await manager.RemoveAsync([Req("id-wusa", "1234567")]);

        Assert.Equal(InstalledUpdateRemovalStatus.Removed, report.Outcomes[0].Status);
        Assert.Equal(["1234567"], wusaKbs);
    }

    [Fact]
    public async Task Manager_Remove_NotRemovable_DoesNotCallFallbacks()
    {
        var wua = new FakeWua
        {
            UninstallImpl = (_, _) => Result(uninstallable: false, kbs: ["9999999"]),
        };
        var fallbackCalls = 0;
        var manager = Manager(wua,
            wusaRun: (_, _) => { fallbackCalls++; return Task.FromResult(0); },
            dismRun: (_, _) =>
            {
                fallbackCalls++;
                return Task.FromResult(new DismRemovalResult(0, ""));
            });

        var report = await manager.RemoveAsync([Req("id-blocked", "9999999")]);

        Assert.Equal(InstalledUpdateRemovalStatus.NotRemovable, report.Outcomes[0].Status);
        Assert.Equal(0, fallbackCalls);
    }

    [Fact]
    public async Task Manager_Remove_DeduplicatesIds()
    {
        var wua = new FakeWua
        {
            UninstallImpl = (_, _) => Result(kbs: ["5127648"]),
        };
        var manager = Manager(wua);

        var report = await manager.RemoveAsync(
            [Req("id-dup", "5127648"), Req("ID-DUP", "5127648")]);

        Assert.Single(report.Outcomes);
        Assert.Single(wua.UninstallCalls);
    }

    private static InstalledUpdateManager Manager(
        FakeWua wua,
        Func<string, CancellationToken, Task<int>>? wusaRun = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<IReadOnlyList<CbsUpdatePackage>>? cbsProbe = null,
        Func<string, CancellationToken, Task<DismRemovalResult>>? dismRun = null) => new(
            wua,
            wusaRun ?? ((_, _) => Task.FromResult(0)),
            delay ?? ((_, _) => Task.CompletedTask),
            cbsProbe ?? (() => []),
            dismRun ?? ((_, _) => Task.FromResult(new DismRemovalResult(0, ""))));

    private static RemoveInstalledUpdateItem Req(string id, string kb) => new()
    {
        UpdateId = id,
        RevisionNumber = "1",
        KbArticleIds = [kb],
    };

    private static WuaUninstallResult Result(
        bool success = false,
        int code = 4,
        int hr = 0,
        string msg = "실패",
        bool? uninstallable = true,
        string[]? kbs = null,
        bool found = true,
        bool installed = true) => new()
    {
        Success = success,
        ResultCode = code,
        HResult = hr,
        Message = msg,
        Found = found,
        IsInstalled = installed,
        IsUninstallable = uninstallable,
        Title = "업데이트",
        KbArticleIds = kbs ?? [],
    };

    // ---------------- 명령/게이트 ----------------

    [Fact]
    public async Task Scanner_AlwaysSearchesDrivers_ExcludedByDefaultPolicy()
    {
        var wua = new FakeWua
        {
            ScanToReturn = new WuaScanResult
            {
                Updates =
                [
                    new WuaUpdate
                    {
                        Info = new UpdateItemInfo
                        {
                            UpdateId = "drv-1",
                            Title = "Intel Driver Update",
                            Category = UpdateCategory.Driver,
                            IsDriver = true,
                        },
                    },
                    new WuaUpdate
                    {
                        Info = new UpdateItemInfo
                        {
                            UpdateId = "sec-1",
                            Title = "Security Update",
                            Category = UpdateCategory.Security,
                            IsSecurity = true,
                        },
                    },
                ],
            },
        };
        var scanner = new UpdateScanner(wua, new OsInfo
        {
            ProductName = "Windows 11 Pro",
            EditionId = "Professional",
            DisplayVersion = "23H2",
            Build = 22631,
        });

        var report = await scanner.ScanAsync(UpdatePolicy.Default);

        // 정책이 꺼져 있어도 드라이버 검색은 수행하고, 제외 사유와 함께 보고한다.
        Assert.True(wua.LastIncludeDrivers);
        Assert.Contains(report.Selected, u => u.UpdateId == "sec-1");
        var excluded = Assert.Single(report.Excluded);
        Assert.Equal("drv-1", excluded.UpdateId);
        Assert.Contains("드라이버", excluded.Description);

        var runnerSource = Read("src/UpdateAgent.Core/Orchestration/UpdateJobRunner.cs");
        Assert.Contains("includeDrivers: true", runnerSource);
    }

    [Fact]
    public async Task Scanner_LatestOptIn_EnsuresEnrollmentAndSearchesOptional()
    {
        var wua = new FakeWua
        {
            ScanToReturn = new WuaScanResult
            {
                Updates =
                [
                    new WuaUpdate
                    {
                        Info = new UpdateItemInfo
                        {
                            UpdateId = "opt-1",
                            Title = "Preview Cumulative Update",
                            Category = UpdateCategory.Security,
                            IsSecurity = true,
                            IsOptional = true,
                        },
                    },
                ],
            },
        };
        var ensured = 0;
        var scanner = new UpdateScanner(wua, new OsInfo
        {
            ProductName = "Windows 11 Pro",
            EditionId = "Professional",
            DisplayVersion = "23H2",
            Build = 22631,
        }, ensureLatestOptIn: () => ensured++);
        var policy = UpdatePolicy.Default with { GetLatestUpdatesImmediately = true };

        var report = await scanner.ScanAsync(policy);

        Assert.Equal(1, ensured);
        Assert.True(wua.LastIncludeOptional);
        Assert.Contains(report.Selected, u => u.UpdateId == "opt-1");
        Assert.Empty(report.Excluded);
    }

    [Fact]
    public void Evaluator_OptionalUpdate_SelectedOnlyWhenLatestOptedIn()
    {
        var optional = new UpdateItemInfo
        {
            UpdateId = "opt-1",
            Title = "Preview Cumulative Update",
            Category = UpdateCategory.Security,
            IsSecurity = true,
            IsOptional = true,
        };

        var off = UpdatePolicyEvaluator.IsSelected(optional, UpdatePolicy.Default);
        Assert.False(off.Selected);
        Assert.Contains("선택적", off.Reason);

        var on = UpdatePolicyEvaluator.IsSelected(
            optional, UpdatePolicy.Default with { GetLatestUpdatesImmediately = true });
        Assert.True(on.Selected);

        // 학생이 명시적으로 켠 즉시 받기는 교사 기본값과 무관하게 적용된다(기능 업데이트와 같은 규칙).
        var manual = new ManualUpdateOptions { GetLatestUpdatesImmediately = true };
        Assert.True(manual.LimitTo(UpdatePolicy.Default).GetLatestUpdatesImmediately);
        Assert.True(manual.ApplyTo(UpdatePolicy.Default).GetLatestUpdatesImmediately);
        Assert.True(ManualUpdateOptions.FromPolicy(
            UpdatePolicy.Default with { GetLatestUpdatesImmediately = true }).GetLatestUpdatesImmediately);
    }

    [Fact]
    public async Task Scanner_MicrosoftProductsOptIn_EnsuresRegistrationBeforeScan()
    {
        var wua = new FakeWua { ScanToReturn = new WuaScanResult() };
        var ensured = 0;
        var scanner = new UpdateScanner(wua, new OsInfo
        {
            ProductName = "Windows 11 Pro",
            EditionId = "Professional",
            DisplayVersion = "23H2",
            Build = 22631,
        }, ensureMicrosoftUpdateOptIn: () => ensured++);

        var policy = UpdatePolicy.Default with { ReceiveOtherMicrosoftProductUpdates = true };
        await scanner.ScanAsync(policy);

        Assert.Equal(1, ensured);
        // 학생이 명시적으로 켠 선택은 교사 기본값과 무관하게 적용된다.
        var manual = new ManualUpdateOptions { ReceiveOtherMicrosoftProductUpdates = true };
        Assert.True(manual.LimitTo(UpdatePolicy.Default).ReceiveOtherMicrosoftProductUpdates);
        Assert.True(manual.ApplyTo(UpdatePolicy.Default).ReceiveOtherMicrosoftProductUpdates);
    }

    [Fact]
    public void WuaClient_UsesDocumentedSearchOptionsAndDiagnostics()
    {
        var source = Read("src/UpdateAgent.Core/Windows/Update/WuaClient.cs");

        // MS 문서의 WUA 검색 권장 사항: Online=true, ssMachine, ClientApplicationID.
        Assert.Contains("searcher.Online = true", source);
        Assert.Contains("searcher.SearchScope = 1", source);
        Assert.Contains("session.ClientApplicationID = \"UpdateAgent\"", source);
        Assert.Contains("IsInstalled=0 and IsHidden=0 and Type='Software'", source);

        // 일반/선택적/드라이버 검색 오류가 전체 결과를 망치지 않도록 격리한다.
        Assert.Contains("catch (Exception ex) when (ex is COMException or InvalidCastException)", source);
    }

    [Theory]
    [InlineData(unchecked((int)0x80244022), true)]   // HTTP 503 - 일시 과부하
    [InlineData(unchecked((int)0x8024402C), true)]   // DNS/프록시 이름 확인 실패
    [InlineData(unchecked((int)0x80072EE2), true)]   // 네트워크 시간 초과
    [InlineData(unchecked((int)0x8024001F), true)]   // 네트워크 연결 없음
    [InlineData(unchecked((int)0x80240009), true)]   // WU 작업 진행 중
    [InlineData(unchecked((int)0x80240032), false)]  // 잘못된 검색 조건 - 재시도해도 동일 실패
    [InlineData(unchecked((int)0x80070005), false)]  // 권한 오류 - 재시도해도 동일 실패
    public void WuaClient_ClassifiesTransientScanErrors(int hresult, bool expected)
    {
        Assert.Equal(expected, WuaClient.IsTransientScanHResult(hresult));
    }

    [Theory]
    [InlineData(unchecked((int)0x80240032), "검색 조건")]
    [InlineData(unchecked((int)0x80244022), "503")]
    [InlineData(unchecked((int)0x8024402C), "이름")]
    [InlineData(unchecked((int)0x80072EE7), "주소")]
    [InlineData(unchecked((int)0x8024001F), "네트워크")]
    [InlineData(unchecked((int)0x80240020), "대화형 사용자")]
    public void WuaClient_DescribesCommonScanErrors(int hresult, string expectedFragment)
    {
        Assert.Contains(expectedFragment, WuaClient.DescribeHResult(hresult));
    }

    [Fact]
    public void JobRunner_RetriesOnlyTransientScanErrors()
    {
        var source = Read("src/UpdateAgent.Core/Orchestration/UpdateJobRunner.cs");

        Assert.Contains("scanAttempt < 2 && IsRetryableScanError(ex)", source);
        Assert.Contains("WuaClient.IsTransientScanHResult(ex.WuaHResult)", source);
        Assert.Contains("ex.HResultHex", source);
    }

    [Fact]
    public void NewCommands_AreAppendedAndCapabilityGated()
    {
        Assert.Equal(15, (int)CommandType.ListInstalledUpdates);
        Assert.Equal(16, (int)CommandType.RemoveInstalledUpdates);
        Assert.Contains(CommandType.ListInstalledUpdates, CommandCapabilities.Gated);
        Assert.Contains(CommandType.RemoveInstalledUpdates, CommandCapabilities.Gated);

        var legacy = new AgentInfo { AgentId = "pc-1" };
        Assert.False(CommandCapabilities.Supports(legacy, CommandType.ListInstalledUpdates));
        Assert.False(CommandCapabilities.Supports(legacy, CommandType.RemoveInstalledUpdates));

        var current = new AgentInfo
        {
            AgentId = "pc-1",
            SupportedCommandTypes = [CommandType.ListInstalledUpdates, CommandType.RemoveInstalledUpdates],
        };
        Assert.True(CommandCapabilities.Supports(current, CommandType.ListInstalledUpdates));
        Assert.True(CommandCapabilities.Supports(current, CommandType.RemoveInstalledUpdates));
    }

    [Fact]
    public void CommandPolicy_InstalledRemovalHasBoundedTtl()
    {
        var now = T1;
        Assert.Equal(now.AddMinutes(30), CommandPolicy.ExpiresAt(CommandType.ListInstalledUpdates, now));
        Assert.Equal(now.AddHours(2), CommandPolicy.ExpiresAt(CommandType.RemoveInstalledUpdates, now));
    }

    [Fact]
    public async Task Executor_List_PersistsSnapshotForNextCheckIn()
    {
        var root = NewTempDirectory();
        var store = new SqliteJobStore(Path.Combine(root, "agent.db"));
        await store.InitializeAsync();
        var snapshot = new InstalledUpdatesSnapshot
        {
            ScannedAt = T1,
            Items =
            [
                Item("id-1", "5127648", false, true),
                Item("id-2", "1111111", false, false),
            ],
        };
        var manager = new FakeInstalledManager(snapshot);
        var executor = Executor(store, manager);

        await executor.ExecuteAsync([Command(CommandType.ListInstalledUpdates)]);

        var result = Assert.Single(executor.SnapshotResults());
        Assert.True(result.Success);
        Assert.Contains("제거 가능 1건", result.Message);
        var saved = await store.GetSettingAsync(CommandExecutor.InstalledUpdatesSettingKey);
        Assert.Contains("id-1", saved);
        Assert.DoesNotContain("id-3", saved);
    }

    [Fact]
    public async Task Executor_RemoveDryRun_DoesNotCallManager()
    {
        var root = NewTempDirectory();
        var store = new SqliteJobStore(Path.Combine(root, "agent.db"));
        await store.InitializeAsync();
        var manager = new FakeInstalledManager(new InstalledUpdatesSnapshot());
        var executor = Executor(store, manager, dryRun: true);
        var payload = UpdateAgentJson.Serialize(new RemoveInstalledUpdatesCommandPayload
        {
            Items = [Req("id-1", "5127648")],
        });

        await executor.ExecuteAsync([Command(CommandType.RemoveInstalledUpdates, payload)]);

        var result = Assert.Single(executor.SnapshotResults());
        Assert.True(result.Success);
        Assert.Contains("DRY RUN", result.Message);
        Assert.Equal(0, manager.RemoveCalls);
    }

    [Fact]
    public async Task Executor_ListWithoutManager_Fails()
    {
        var root = NewTempDirectory();
        var store = new SqliteJobStore(Path.Combine(root, "agent.db"));
        await store.InitializeAsync();
        var executor = Executor(store, manager: null);

        await executor.ExecuteAsync([Command(CommandType.ListInstalledUpdates)]);

        var result = Assert.Single(executor.SnapshotResults());
        Assert.False(result.Success);
    }

    private static CommandExecutor Executor(
        SqliteJobStore store, FakeInstalledManager? manager, bool dryRun = false) => new(
            null!,
            null!,
            null!,
            store,
            new ServerPolicyProvider(store),
            NullLogger<CommandExecutor>.Instance,
            schedules: null,
            options: new StubOptionsMonitor(new AgentOptions { DryRun = dryRun }),
            installedUpdates: manager);

    private static AgentCommand Command(CommandType type, string payload = "{}") => new()
    {
        CommandId = Guid.NewGuid().ToString("N"),
        AgentId = "pc-1",
        Type = type,
        PayloadJson = payload,
        IssuedBy = "teacher",
        CreatedAt = DateTimeOffset.UtcNow,
        ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
    };

    // ---------------- 서버 저장/체크인 ----------------

    [Fact]
    public async Task LabStore_Snapshot_KeepsOnlyNewerAndDeleteAgentClearsIt()
    {
        await WithStoreAsync(async (store, _) =>
        {
            await store.SaveInstalledUpdatesSnapshotAsync("pc-1", SnapshotAt(T0, "id-old"), CancellationToken.None);
            var ack = await store.SaveInstalledUpdatesSnapshotAsync(
                "pc-1", SnapshotAt(T1, "id-new"), CancellationToken.None);
            Assert.Equal(T1, ack);

            var stored = await store.GetInstalledUpdatesSnapshotAsync("pc-1", CancellationToken.None);
            Assert.Equal(T1, stored!.ScannedAt);
            Assert.Equal("id-new", stored.Items[0].UpdateId);

            // 오래된 스냅샷은 최신 목록을 덮지 않는다.
            var olderAck = await store.SaveInstalledUpdatesSnapshotAsync(
                "pc-1", SnapshotAt(T0, "id-old"), CancellationToken.None);
            Assert.Equal(T1, olderAck);
            stored = await store.GetInstalledUpdatesSnapshotAsync("pc-1", CancellationToken.None);
            Assert.Equal("id-new", stored!.Items[0].UpdateId);

            await store.UpsertAgentAsync(
                new AgentInfo { AgentId = "pc-1", MachineName = "PC-01" },
                new AgentTelemetry { AgentId = "pc-1" },
                CancellationToken.None);
            Assert.True(await store.DeleteAgentAsync("pc-1", CancellationToken.None));
            Assert.Null(await store.GetInstalledUpdatesSnapshotAsync("pc-1", CancellationToken.None));
        });
    }

    [Fact]
    public async Task CheckIn_SavesSnapshotAcknowledgesAndStripsFromAgentRow()
    {
        await WithStoreAsync(async (store, _) =>
        {
            var snapshot = new InstalledUpdatesSnapshot
            {
                ScannedAt = T1,
                Items =
                [
                    Item("id-1", "5127648", false, true),
                    Item("bad id!", "1111111", true, true),
                ],
            };
            var request = new AgentCheckInRequest
            {
                Agent = new AgentInfo { AgentId = "pc-1", MachineName = "PC-01" },
                Telemetry = new AgentTelemetry { AgentId = "pc-1", InstalledUpdates = snapshot },
            };

            var result = await AgentCheckInHandler.ProcessAsync(
                request, store, new AgentPolicyService(store), new LiveEventBus(),
                new CheckinGateRegistry(), CancellationToken.None, null);

            Assert.Equal(200, result.StatusCode);
            Assert.Equal(T1, result.Response!.InstalledUpdatesSnapshotScannedAt);

            var stored = await store.GetInstalledUpdatesSnapshotAsync("pc-1", CancellationToken.None);
            Assert.Single(stored!.Items);
            Assert.Equal("id-1", stored.Items[0].UpdateId);

            // 대시보드 에이전트 목록 행에는 스냅샷 본문을 싣지 않는다.
            var agent = await store.GetAgentAsync("pc-1", CancellationToken.None);
            Assert.Null(agent!.Telemetry.InstalledUpdates);
        });
    }

    [Fact]
    public void Guard_DropsInvalidIdsDuplicatesAndTruncates()
    {
        var longTitle = new string('가', 300);
        var snapshot = InstalledUpdatesGuard.Sanitize("pc-1", new InstalledUpdatesSnapshot
        {
            ScannedAt = T1,
            Items =
            [
                Item("id-1", "5127648", false, true) with { Title = longTitle },
                Item("ID-1", "5127648", false, true),
                Item("bad id!", "1111111", true, true),
            ],
        });

        var item = Assert.Single(snapshot!.Items);
        Assert.Equal(256, item.Title.Length);
        Assert.Equal("pc-1", snapshot.AgentId);
    }

    [Fact]
    public void DashboardAndServer_ExposeInstalledEndpoints()
    {
        var app = Read("src/UpdateAgent.LabManager/wwwroot/app.js");
        Assert.Contains("installed-updates/scan", app);
        Assert.Contains("installed-updates/remove", app);
        Assert.Contains("제거 가능", app);
        Assert.Contains("제거 불가", app);

        var html = Read("src/UpdateAgent.LabManager/wwwroot/index.html");
        Assert.Contains("installed-modal", html);
        Assert.Contains("installed-remove", html);
        // 선택한 PC에 적용하는 일괄 원격 명령 버튼이 있어야 한다.
        Assert.Contains("bulk-actions", html);
        Assert.Contains("bulk-wake", html);
        Assert.Contains("bulk-scan", html);
        Assert.Contains("bulk-unlock", html);
        Assert.Contains("bulk-reboot", html);
        Assert.Contains("bulk-shutdown", html);
        Assert.Contains("bulkAgentCommand", app);
        Assert.Contains("data-bulk-action", app);
        Assert.Contains("p-latest-updates", html);
        Assert.Contains("ap-latest-updates", html);
        Assert.Contains("p-microsoft-products", html);
        Assert.Contains("ap-microsoft-products", html);
        Assert.Contains("receiveOtherMicrosoftProductUpdates", app);
        Assert.Contains("getLatestUpdatesImmediately", app);

        var program = Read("src/UpdateAgent.LabManager/Program.cs");
        Assert.Contains("/installed-updates\"", program);
        Assert.Contains("/installed-updates/scan", program);
        Assert.Contains("/installed-updates/remove", program);
    }

    // ---------------- helpers ----------------

    private static InstalledUpdatesSnapshot SnapshotAt(DateTimeOffset at, string id) => new()
    {
        ScannedAt = at,
        Items = [Item(id, "5127648", false, true)],
    };

    private static async Task WithStoreAsync(Func<LabStore, string, Task> action)
    {
        var root = Path.Combine(Path.GetTempPath(), "UpdateAgentInstalled", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new LabStore(Path.Combine(root, "lab.db"));
            await store.InitializeAsync();
            await action(store, root);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(root, recursive: true); } catch { /* 정리 실패 무시 */ }
        }
    }

    private static string NewTempDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "UpdateAgentInstalledAgent", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static string Read(string relativePath)
    {
        var path = Path.Combine(FindRepoRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar));
        return File.ReadAllText(path);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Directory.Build.props")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repository root not found.");
    }

    private sealed class FakeWua : IWuaClient
    {
        public IReadOnlyList<InstalledUpdateInfo> Installed { get; init; } = [];
        public WuaScanResult? ScanToReturn { get; init; }
        public bool LastIncludeDrivers { get; private set; }
        public bool LastIncludeOptional { get; private set; }
        public Func<string, string, WuaUninstallResult>? UninstallImpl { get; init; }
        public List<(string UpdateId, string Revision)> UninstallCalls { get; } = [];

        public Task<IReadOnlyList<InstalledUpdateInfo>> GetInstalledUpdatesAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Installed);

        public Task<WuaUninstallResult> UninstallUpdateAsync(
            string updateId, string revisionNumber, CancellationToken cancellationToken = default)
        {
            UninstallCalls.Add((updateId, revisionNumber));
            return Task.FromResult(UninstallImpl!(updateId, revisionNumber));
        }

        public Task<WuaScanResult> ScanAsync(bool includeDrivers, CancellationToken cancellationToken = default)
        {
            LastIncludeDrivers = includeDrivers;
            return Task.FromResult(ScanToReturn ?? new WuaScanResult());
        }

        public Task<WuaScanResult> ScanAsync(
            bool includeDrivers, bool includeOptional, CancellationToken cancellationToken = default)
        {
            LastIncludeDrivers = includeDrivers;
            LastIncludeOptional = includeOptional;
            return Task.FromResult(ScanToReturn ?? new WuaScanResult());
        }

        public Task<WuaOperationResult> DownloadAsync(WuaUpdate update, CancellationToken cancellationToken = default) =>
            Task.FromResult(WuaOperationResult.Ok());

        public Task<WuaInstallResult> InstallAsync(WuaUpdate update, CancellationToken cancellationToken = default) =>
            Task.FromResult(WuaInstallResult.Ok(false));

        public Task<WuaSystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new WuaSystemStatus());

        public Task<bool> IsBusyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }

    private sealed class FakeInstalledManager(InstalledUpdatesSnapshot snapshot) : IInstalledUpdateManager
    {
        public int RemoveCalls { get; private set; }

        public Task<InstalledUpdatesSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(snapshot);

        public Task<InstalledUpdateRemovalReport> RemoveAsync(
            IReadOnlyList<RemoveInstalledUpdateItem> items, CancellationToken cancellationToken = default)
        {
            RemoveCalls++;
            return Task.FromResult(new InstalledUpdateRemovalReport
            {
                Outcomes = items.Select(item => new InstalledUpdateRemovalOutcome
                {
                    UpdateId = item.UpdateId,
                    Status = InstalledUpdateRemovalStatus.Removed,
                    Message = "제거 완료",
                }).ToList(),
            });
        }
    }

    private sealed class StubOptionsMonitor(AgentOptions value) : IOptionsMonitor<AgentOptions>
    {
        public AgentOptions CurrentValue => value;

        public AgentOptions Get(string? name) => value;

        public IDisposable OnChange(Action<AgentOptions, string?> listener) => new NoopDisposable();

        private sealed class NoopDisposable : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
