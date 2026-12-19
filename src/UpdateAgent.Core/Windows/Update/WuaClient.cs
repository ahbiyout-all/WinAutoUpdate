using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Core.Windows.Update;

/// <summary>WUA(Windows Update Agent) COM API 래퍼.</summary>
public interface IWuaClient
{
    Task<WuaScanResult> ScanAsync(bool includeDrivers, CancellationToken cancellationToken = default);

    /// <summary>
    /// 선택적(BrowseOnly) 업데이트까지 검색한다. 기본 구현은 선택적 검색 없이 기존 경로를 쓴다.
    /// </summary>
    Task<WuaScanResult> ScanAsync(
        bool includeDrivers, bool includeOptional, CancellationToken cancellationToken = default) =>
        ScanAsync(includeDrivers, cancellationToken);
    Task<WuaOperationResult> DownloadAsync(WuaUpdate update, CancellationToken cancellationToken = default);
    Task<WuaInstallResult> InstallAsync(WuaUpdate update, CancellationToken cancellationToken = default);
    Task<WuaSystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default);
    Task<bool> IsBusyAsync(CancellationToken cancellationToken = default);

    /// <summary>현재 설치된 업데이트 목록(제거 가능 여부 포함). 기본 구현은 빈 목록이다.</summary>
    Task<IReadOnlyList<InstalledUpdateInfo>> GetInstalledUpdatesAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<InstalledUpdateInfo>>([]);

    /// <summary>
    /// UpdateID로 현재 항목을 다시 찾아 제거한다. 기본 구현은 찾지 못한 것으로 응답한다.
    /// </summary>
    Task<WuaUninstallResult> UninstallUpdateAsync(
        string updateId, string revisionNumber, CancellationToken cancellationToken = default) =>
        Task.FromResult(new WuaUninstallResult
        {
            Success = false,
            ResultCode = 4,
            Message = "이 클라이언트는 설치 업데이트 제거를 지원하지 않습니다.",
        });
}

/// <summary>
/// IUpdateSearcher / IUpdateDownloader / IUpdateInstaller를 late binding(dynamic)으로 호출한다.
/// COM interop 어셈블리를 배포하지 않아도 되고, WUA가 있는 모든 Windows에서 동작한다.
/// </summary>
public sealed class WuaClient : IWuaClient, IDisposable
{
    private const string SoftwareSearch = "IsInstalled=0 and IsHidden=0 and Type='Software'";
    private const string DriverSearch = "IsInstalled=0 and IsHidden=0 and Type='Driver'";
    private const string OptionalSoftwareSearch =
        "IsInstalled=0 and IsHidden=0 and Type='Software' and BrowseOnly=1";

    private readonly StaExecutor _sta;
    private readonly bool _ownsExecutor;

    public WuaClient() : this(new StaExecutor(), ownsExecutor: true)
    {
    }

    internal WuaClient(StaExecutor executor, bool ownsExecutor)
    {
        _sta = executor;
        _ownsExecutor = ownsExecutor;
    }

    public Task<WuaScanResult> ScanAsync(bool includeDrivers, CancellationToken cancellationToken = default) =>
        ScanAsync(includeDrivers, includeOptional: false, cancellationToken);

    public Task<WuaScanResult> ScanAsync(
        bool includeDrivers, bool includeOptional, CancellationToken cancellationToken = default)
    {
        return _sta.InvokeAsync(() => ScanCore(includeDrivers, includeOptional), cancellationToken);
    }

    private WuaScanResult ScanCore(bool includeDrivers, bool includeOptional)
    {
        try
        {
            dynamic session = CreateCom("Microsoft.Update.Session");
            TrySet(() => session.ClientApplicationID = "UpdateAgent");

            dynamic searcher = session.CreateUpdateSearcher();
            // 온라인 모드 설정이 실패하면 캐시된 결과로 "업데이트 없음"을 보고하게 되므로 실패로 드러낸다.
            try
            {
                searcher.Online = true;
            }
            catch (COMException ex)
            {
                throw new WuaException(
                    $"Windows Update 온라인 검색을 설정하지 못했습니다: {DescribeHResult(ex.ErrorCode)}",
                    ex.ErrorCode, ex);
            }
            TrySet(() => searcher.SearchScope = 1); // ssMachine

            var updates = new List<WuaUpdate>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Collect(searcher, SoftwareSearch, updates, seen);

            if (includeOptional)
            {
                try
                {
                    Collect(searcher, OptionalSoftwareSearch, updates, seen, isOptional: true);
                }
                catch (Exception ex) when (ex is COMException or InvalidCastException)
                {
                    // 선택적 업데이트 검색 실패는 일반 검색 결과를 실패로 만들지 않는다.
                }
            }

            if (includeDrivers)
            {
                try
                {
                    Collect(searcher, DriverSearch, updates, seen);
                }
                catch (Exception ex) when (ex is COMException or InvalidCastException)
                {
                    // 드라이버 검색 실패는 전체 검색을 실패로 만들지 않는다.
                }
            }

            return new WuaScanResult
            {
                Updates = updates,
                Status = GetSystemStatusCore(),
                ScannedAt = UpdateAgent.Guards.UtcClock.Now,
            };
        }
        catch (WuaException)
        {
            throw;
        }
        catch (COMException ex)
        {
            throw new WuaException(DescribeHResult(ex.ErrorCode), ex.ErrorCode, ex);
        }
        catch (Exception ex)
        {
            throw new WuaException($"Windows Update 검색 실패: {ex.Message}", 0, ex);
        }
    }

    /// <summary>검색 결과가 없을 때 환경에 따라 COM 오류(WU_E_NO_UPDATE)로 오는 것을 판별한다.</summary>
    internal static bool IsNoUpdateError(int hResult) => (uint)hResult == 0x80240024u;

    /// <summary>
    /// KB5039302 계열 버그로 IUpdateCollection 접근이 TYPE_E_ELEMENTNOTFOUND로 실패하는 경우.
    /// 컬렉션을 읽을 수 없을 때 전체 검색을 실패시키지 않기 위해 구분한다.
    /// </summary>
    internal static bool IsElementNotFoundError(int hResult) => (uint)hResult == 0x8002802Bu;

    internal static void Collect(
        dynamic searcher, string criteria, List<WuaUpdate> updates,
        HashSet<string> seen, bool isOptional = false)
    {
        dynamic result;
        try
        {
            result = searcher.Search(criteria);
        }
        catch (COMException ex) when (IsNoUpdateError(ex.ErrorCode) || IsElementNotFoundError(ex.ErrorCode))
        {
            // 적용 가능한 업데이트가 없거나(WU_E_NO_UPDATE), 알려진 API 버그로
            // 컬렉션을 읽을 수 없으면 빈 결과로 취급한다(검색 실패로 보고하지 않는다).
            return;
        }

        dynamic collection = result.Updates;
        int count;
        try
        {
            count = collection.Count;
        }
        catch (COMException ex) when (IsElementNotFoundError(ex.ErrorCode))
        {
            CollectByEnumeration(collection, updates, seen, isOptional);
            return;
        }

        for (var i = 0; i < count; i++)
        {
            dynamic update;
            try
            {
                update = collection.Item(i);
            }
            catch (COMException ex) when (IsElementNotFoundError(ex.ErrorCode))
            {
                // 읽을 수 없는 항목 하나가 전체 검색을 막지 않게 건너뛴다.
                continue;
            }

            AddMapped(update, updates, seen, isOptional);
        }
    }

    /// <summary>컬렉션 속성 접근이 깨진 환경에서 열거로 우회한다. 실패하면 이번 검색만 건너뛴다.</summary>
    private static void CollectByEnumeration(
        dynamic collection, List<WuaUpdate> updates, HashSet<string> seen, bool isOptional)
    {
        try
        {
            foreach (dynamic update in collection)
            {
                AddMapped(update, updates, seen, isOptional);
            }
        }
        catch
        {
            // 열거도 실패하면 이번 검색은 결과 없이 끝낸다. 이 우회는 최선 노력 경로이므로
            // COM 오류뿐 아니라 바인더 등 어떤 예외도 전체 검색 실패로 키우지 않는다.
        }
    }

    private static void AddMapped(
        dynamic update, List<WuaUpdate> updates, HashSet<string> seen, bool isOptional)
    {
        UpdateItemInfo info = MapUpdate(update);
        if (isOptional && !info.IsOptional) info = info with { IsOptional = true };
        if (!seen.Add(info.UpdateId + "|" + info.RevisionNumber)) return;
        updates.Add(new WuaUpdate { Info = info, Native = update });
    }

    public Task<WuaOperationResult> DownloadAsync(WuaUpdate update, CancellationToken cancellationToken = default)
    {
        return _sta.InvokeAsync(() => DownloadCore(update), cancellationToken);
    }

    private WuaOperationResult DownloadCore(WuaUpdate update)
    {
        try
        {
            if (update.Info.IsDownloaded)
            {
                return WuaOperationResult.Ok("이미 다운로드됨");
            }

            dynamic session = CreateCom("Microsoft.Update.Session");
            dynamic downloader = session.CreateUpdateDownloader();
            dynamic coll = CreateCom("Microsoft.Update.UpdateColl");
            coll.Add(update.Native);
            downloader.Updates = coll;

            dynamic result = downloader.Download();
            int resultCode = result.ResultCode;
            int hResult = result.HResult;

            if (resultCode is 2 or 3)
            {
                return WuaOperationResult.Ok();
            }

            return WuaOperationResult.Fail(
                resultCode,
                hResult,
                $"다운로드 실패: {DescribeHResult(hResult)} (code {resultCode})");
        }
        catch (COMException ex)
        {
            return WuaOperationResult.Fail(4, ex.ErrorCode, $"다운로드 오류: {DescribeHResult(ex.ErrorCode)}");
        }
        catch (Exception ex)
        {
            return WuaOperationResult.Fail(4, 0, $"다운로드 오류: {ex.Message}");
        }
    }

    public Task<WuaInstallResult> InstallAsync(WuaUpdate update, CancellationToken cancellationToken = default)
    {
        return _sta.InvokeAsync(() => InstallCore(update), cancellationToken);
    }

    private WuaInstallResult InstallCore(WuaUpdate update)
    {
        try
        {
            dynamic native = update.Native;
            TrySet(() =>
            {
                if (!native.EulaAccepted) native.AcceptEula();
            });

            dynamic session = CreateCom("Microsoft.Update.Session");
            dynamic installer = session.CreateUpdateInstaller();
            TrySet(() => installer.ForceQuiet = true);

            if (installer.IsBusy)
            {
                // 자체 busy 신호는 COM 결과 코드(5=Aborted)와 충돌하지 않는 -1을 쓴다.
                return WuaInstallResult.Failed(-1, 0, "다른 Windows Update 설치가 진행 중입니다. 잠시 후 재시도합니다.");
            }

            dynamic coll = CreateCom("Microsoft.Update.UpdateColl");
            coll.Add(update.Native);
            installer.Updates = coll;

            dynamic result = installer.Install();
            int resultCode = result.ResultCode;
            bool rebootRequired = false;
            TrySet(() => rebootRequired = installer.RebootRequired || result.RebootRequired);

            int hResult = 0;
            int updateResultCode = resultCode;
            try
            {
                dynamic itemResult = result.GetUpdateResult(0);
                updateResultCode = itemResult.ResultCode;
                hResult = itemResult.HResult;
                TrySet(() => rebootRequired = rebootRequired || itemResult.RebootRequired);
            }
            catch
            {
                hResult = SafeHResult(result);
            }

            if (updateResultCode is 2 or 3)
            {
                return WuaInstallResult.Ok(rebootRequired);
            }

            return WuaInstallResult.Failed(
                updateResultCode,
                hResult,
                $"설치 실패: {DescribeHResult(hResult)} (code {updateResultCode})");
        }
        catch (COMException ex)
        {
            return WuaInstallResult.Failed(4, ex.ErrorCode, $"설치 오류: {DescribeHResult(ex.ErrorCode)}");
        }
        catch (Exception ex)
        {
            return WuaInstallResult.Failed(4, 0, $"설치 오류: {ex.Message}");
        }
    }

    public Task<IReadOnlyList<InstalledUpdateInfo>> GetInstalledUpdatesAsync(
        CancellationToken cancellationToken = default)
    {
        return _sta.InvokeAsync(GetInstalledUpdatesCore, cancellationToken);
    }

    private IReadOnlyList<InstalledUpdateInfo> GetInstalledUpdatesCore()
    {
        try
        {
            dynamic session = CreateCom("Microsoft.Update.Session");
            dynamic searcher = session.CreateUpdateSearcher();
            // 설치 목록은 로컬 데이터스토어에서 찾는다. 온라인 검색으로 바꾸지 않는다.
            TrySet(() => searcher.Online = false);
            TrySet(() => searcher.SearchScope = 1); // ssMachine

            var results = new List<InstalledUpdateInfo>();
            CollectInstalled(searcher, "IsInstalled=1 and Type='Software'", "Software", results);

            try
            {
                CollectInstalled(searcher, "IsInstalled=1 and Type='Driver'", "Driver", results);
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException)
            {
                // 드라이버 목록 실패는 소프트웨어 목록을 실패로 만들지 않는다.
            }

            // 설치 시각은 이력에서 찾는다. 찾지 못한 항목은 null로 두어 "확인 불가"로 표시한다.
            var installedAtById = ReadInstalledAtByUpdateId(
                searcher, results.Select(r => r.UpdateId).ToList());
            for (var i = 0; i < results.Count; i++)
            {
                var hasInstalledAt = installedAtById.TryGetValue(
                    results[i].UpdateId, out DateTimeOffset installedAt);
                if (hasInstalledAt) results[i] = results[i] with { InstalledAt = installedAt };
            }

            return results;
        }
        catch (WuaException)
        {
            throw;
        }
        catch (COMException ex)
        {
            throw new WuaException(DescribeHResult(ex.ErrorCode), ex.ErrorCode, ex);
        }
        catch (Exception ex)
        {
            throw new WuaException($"설치된 업데이트 목록 확인 실패: {ex.Message}", 0, ex);
        }
    }

    internal static void CollectInstalled(
        dynamic searcher,
        string criteria,
        string fallbackType,
        List<InstalledUpdateInfo> results)
    {
        dynamic result;
        try
        {
            result = searcher.Search(criteria);
        }
        catch (COMException ex) when (IsNoUpdateError(ex.ErrorCode) || IsElementNotFoundError(ex.ErrorCode))
        {
            return;
        }

        dynamic collection = result.Updates;
        try
        {
            int count = collection.Count;
            for (var i = 0; i < count; i++)
            {
                AddInstalled(collection.Item(i), fallbackType, results);
            }
        }
        catch (COMException ex) when (IsElementNotFoundError(ex.ErrorCode))
        {
            // 알려진 API 버그: 컬렉션 속성 접근 대신 열거로 우회한다.
            try
            {
                foreach (dynamic update in collection)
                {
                    AddInstalled(update, fallbackType, results);
                }
            }
            catch
            {
                // 열거도 실패하면 설치 목록은 찾은 만큼만 남긴다. 표시용 목록이므로
                // COM 오류뿐 아니라 바인더 등 어떤 예외도 전체 조회 실패로 키우지 않는다.
            }
        }
    }

    private static void AddInstalled(dynamic update, string fallbackType, List<InstalledUpdateInfo> results)
    {
        var info = MapUpdate(update);
        var type = TryGet<string>(() => update.Type);
        if (string.IsNullOrWhiteSpace(type)) type = fallbackType;
        results.Add(InstalledUpdateClassifier.FromUpdateInfo(
            info, type, TryGetBool(() => update.IsUninstallable), null));
    }

    /// <summary>
    /// 설치 이력(QueryHistory)에서 원하는 업데이트별 마지막 설치 성공 시각을 모은다.
    /// 이력은 최신순이며 한 번에 500건씩 읽는다. 실패하면 찾은 만큼만 돌려준다.
    /// </summary>
    private static Dictionary<string, DateTimeOffset> ReadInstalledAtByUpdateId(
        dynamic searcher, IReadOnlyList<string> wantedIds)
    {
        var map = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        var wanted = new HashSet<string>(
            wantedIds.Where(id => !string.IsNullOrWhiteSpace(id)), StringComparer.OrdinalIgnoreCase);
        if (wanted.Count == 0) return map;

        const int pageSize = 500;
        const int maxEntries = 5000;
        try
        {
            for (var offset = 0; offset < maxEntries; offset += pageSize)
            {
                dynamic entries = searcher.QueryHistory(offset, pageSize);
                var count = TryGetInt(() => entries.Count) ?? 0;
                if (count == 0) break;

                for (var i = 0; i < count; i++)
                {
                    dynamic entry = entries.Item(i);
                    // Operation 1=설치, ResultCode 2=성공, 3=오류 포함 성공.
                    if (TryGetInt(() => entry.Operation) != 1) continue;
                    if (TryGetInt(() => entry.ResultCode) is not (2 or 3)) continue;
                    var id = TryGet<string>(() => entry.UpdateIdentity.UpdateID);
                    if (string.IsNullOrWhiteSpace(id) || !wanted.Contains(id)) continue;
                    var at = TryGetDateTimeOffset(() => entry.Date);
                    if (at is null) continue;
                    if (!map.TryGetValue(id, out var existing) || at.Value > existing)
                        map[id] = at.Value;
                }

                if (map.Count >= wanted.Count || count < pageSize) break;
            }
        }
        catch
        {
            // 이력은 표시용 보조 정보다. 읽지 못해도 현재 설치 목록은 그대로 돌려준다.
        }
        return map;
    }

    public Task<WuaUninstallResult> UninstallUpdateAsync(
        string updateId, string revisionNumber, CancellationToken cancellationToken = default)
    {
        return _sta.InvokeAsync(() => UninstallUpdateCore(updateId, revisionNumber), cancellationToken);
    }

    private WuaUninstallResult UninstallUpdateCore(string updateId, string revisionNumber)
    {
        var title = "";
        var kbIds = new List<string>();
        var isDriver = false;
        var isFeature = false;

        WuaUninstallResult FoundResult(
            bool success, int resultCode, int hResult, string message,
            bool isInstalled, bool? isUninstallable, bool rebootRequired = false) => new()
        {
            Success = success,
            ResultCode = resultCode,
            HResult = hResult,
            Message = message,
            Found = true,
            IsInstalled = isInstalled,
            IsUninstallable = isUninstallable,
            Title = title,
            KbArticleIds = kbIds,
            IsDriver = isDriver,
            IsFeatureUpdate = isFeature,
            RebootRequired = rebootRequired,
        };

        if (string.IsNullOrWhiteSpace(updateId) ||
            updateId.Any(c => !(char.IsLetterOrDigit(c) || c is '-' or '_')))
        {
            return new WuaUninstallResult
            {
                Success = false, ResultCode = 4, Message = "잘못된 업데이트 ID입니다.",
            };
        }

        try
        {
            dynamic session = CreateCom("Microsoft.Update.Session");
            dynamic searcher = session.CreateUpdateSearcher();
            TrySet(() => searcher.Online = false);
            TrySet(() => searcher.SearchScope = 1); // ssMachine

            dynamic result = searcher.Search($"UpdateID='{updateId}'");
            dynamic? native = null;
            UpdateItemInfo? info = null;
            var count = (int)result.Updates.Count;
            for (var i = 0; i < count; i++)
            {
                dynamic candidate = result.Updates.Item(i);
                var candidateInfo = MapUpdate(candidate);
                if (!string.Equals(candidateInfo.UpdateId, updateId, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!string.IsNullOrWhiteSpace(revisionNumber) &&
                    !string.Equals(candidateInfo.RevisionNumber, revisionNumber, StringComparison.OrdinalIgnoreCase))
                    continue;
                native = candidate;
                info = candidateInfo;
                break;
            }

            if (native is null || info is null)
            {
                return new WuaUninstallResult
                {
                    Success = false,
                    ResultCode = 4,
                    Message = "설치된 업데이트를 찾을 수 없습니다.",
                };
            }

            title = info.Title;
            kbIds = info.KbArticleIds.ToList();
            isDriver = info.IsDriver;
            isFeature = info.IsFeatureUpdate;

            var isUninstallable = TryGetBool(() => native.IsUninstallable);
            if (TryGetBool(() => native.IsInstalled) != true)
            {
                return FoundResult(false, 4, 0, "이미 설치되어 있지 않습니다.", false, isUninstallable);
            }

            var type = TryGet<string>(() => native.Type) ?? (isDriver ? "Driver" : "Software");
            // WUA 제거를 허용하지 않는 항목은 여기서 막지 않고 매니저가 DISM 경로를 시도하게 한다.
            if (isUninstallable != true)
            {
                var decision = InstalledUpdateClassifier.Decide(
                    type, isDriver, isFeature, isUninstallable);
                return FoundResult(false, 4, 0,
                    decision.BlockedReason ?? InstalledUpdateClassifier.NotAllowedBlockedReason,
                    true, isUninstallable);
            }

            dynamic installer = session.CreateUpdateInstaller();
            TrySet(() => installer.ForceQuiet = true);
            TrySet(() => installer.ClientApplicationID = "WinAutoUpdate.UpdateAgent");
            if (installer.IsBusy)
            {
                return FoundResult(false, -1, 0,
                    "다른 Windows Update 설치가 진행 중입니다. 잠시 후 재시도합니다.", true, isUninstallable);
            }

            dynamic coll = CreateCom("Microsoft.Update.UpdateColl");
            coll.Add(native);
            installer.Updates = coll;

            dynamic uninstallResult = installer.Uninstall();
            var overallCode = (int)uninstallResult.ResultCode;
            var updateResultCode = overallCode;
            var hResult = 0;
            var rebootRequired = false;
            TrySet(() => rebootRequired = installer.RebootRequired || uninstallResult.RebootRequired);
            try
            {
                dynamic itemResult = uninstallResult.GetUpdateResult(0);
                updateResultCode = itemResult.ResultCode;
                hResult = itemResult.HResult;
                TrySet(() => rebootRequired = rebootRequired || itemResult.RebootRequired);
            }
            catch
            {
                hResult = SafeHResult(uninstallResult);
            }

            if (updateResultCode is 2 or 3)
            {
                return FoundResult(true, updateResultCode, hResult, "제거 완료", true, isUninstallable, rebootRequired);
            }

            return FoundResult(false, updateResultCode, hResult,
                $"제거 실패: {DescribeHResult(hResult)} (code {updateResultCode})",
                true, isUninstallable, rebootRequired);
        }
        catch (COMException ex)
        {
            return FoundResult(false, 4, ex.ErrorCode,
                $"제거 오류: {DescribeHResult(ex.ErrorCode)}", title != "", null);
        }
        catch (Exception ex)
        {
            return FoundResult(false, 4, 0, $"제거 오류: {ex.Message}", title != "", null);
        }
    }

    public Task<WuaSystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default)
    {
        return _sta.InvokeAsync(GetSystemStatusCore, cancellationToken);
    }

    private WuaSystemStatus GetSystemStatusCore()
    {
        var rebootRequired = false;
        var busy = false;
        string? error = null;

        try
        {
            dynamic systemInfo = CreateCom("Microsoft.Update.SystemInfo");
            rebootRequired = systemInfo.RebootRequired;
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        try
        {
            dynamic session = CreateCom("Microsoft.Update.Session");
            dynamic installer = session.CreateUpdateInstaller();
            busy = installer.IsBusy;
        }
        catch (Exception ex)
        {
            error ??= ex.Message;
        }

        return new WuaSystemStatus
        {
            RebootRequired = rebootRequired,
            InstallerBusy = busy,
            IsWuServiceRunning = ServiceProbe.IsTrustedInstallerRunning(),
            // wuauserv는 WUA 호출 시 필요하면 자동 시작되므로 참고 정보로만 싣는다.
            WindowsUpdateServiceRunning = ServiceProbe.IsRunning("wuauserv"),
            LastError = error,
        };
    }

    public Task<bool> IsBusyAsync(CancellationToken cancellationToken = default) =>
        _sta.InvokeAsync(() =>
        {
            try
            {
                dynamic session = CreateCom("Microsoft.Update.Session");
                dynamic installer = session.CreateUpdateInstaller();
                return (bool)installer.IsBusy || ServiceProbe.IsTrustedInstallerRunning();
            }
            catch
            {
                return ServiceProbe.IsTrustedInstallerRunning();
            }
        }, cancellationToken);

    internal static UpdateItemInfo MapUpdate(dynamic update)
    {
        var kbIds = new List<string>();
        var categoryNames = new List<string>();

        TrySet(() =>
        {
            dynamic kbs = update.KBArticleIDs;
            for (var i = 0; i < kbs.Count; i++)
            {
                var kb = Convert.ToString(kbs.Item(i));
                if (!string.IsNullOrWhiteSpace(kb)) kbIds.Add(kb!);
            }
        });

        TrySet(() =>
        {
            dynamic categories = update.Categories;
            for (var i = 0; i < categories.Count; i++)
            {
                dynamic category = categories.Item(i);
                var name = Convert.ToString(category.Name);
                if (!string.IsNullOrWhiteSpace(name)) categoryNames.Add(name!);
            }
        });

        var categoryName = string.Join(", ", categoryNames);
        var title = TryGet<string>(() => update.Title) ?? "";
        var category = ClassifyCategory(categoryName, title);
        var isDriver = category == UpdateCategory.Driver;
        var isFeature = category == UpdateCategory.Upgrade
                        || title.Contains("Feature update", StringComparison.OrdinalIgnoreCase)
                        || title.Contains("기능 업데이트", StringComparison.OrdinalIgnoreCase);

        double size = 0;
        TrySet(() => size = Convert.ToDouble(update.MaxDownloadSize));

        bool downloaded = false;
        TrySet(() => downloaded = update.IsDownloaded);

        bool mandatory = false;
        TrySet(() => mandatory = update.IsMandatory);

        var revisionNumber = TryGet<object>(() => update.Identity.RevisionNumber)?.ToString() ?? "";
        var updateId = TryGet<string>(() => update.Identity.UpdateID);
        if (string.IsNullOrWhiteSpace(updateId))
        {
            // Identity를 읽을 수 없을 때 매 스캔 새 GUID를 주면 이전 항목이 사라진 것으로 오판된다.
            // 제목/KB/리비전/범주의 결정적 해시를 폴백 ID로 사용한다.
            var seed = string.Join("|", title, string.Join(",", kbIds), revisionNumber, categoryName);
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
            updateId = "fallback-" + Convert.ToHexString(hash)[..32].ToLowerInvariant();
        }

        return new UpdateItemInfo
        {
            UpdateId = updateId,
            RevisionNumber = revisionNumber,
            Title = title,
            Description = TryGet<string>(() => update.Description) ?? "",
            Category = category,
            CategoryName = categoryName,
            IsSecurity = category == UpdateCategory.Security,
            IsFeatureUpdate = isFeature,
            IsDriver = isDriver,
            IsDownloaded = downloaded,
            IsMandatory = mandatory,
            MaxDownloadSizeBytes = size,
            KbArticleIds = kbIds,
        };
    }

    internal static UpdateCategory ClassifyCategory(string categoryName, string title)
    {
        var text = $"{categoryName} {title}";

        // 한국어 Windows의 범주 이름도 함께 매칭한다. 영어 이름만 보면 한글 범주가 Other로
        // 떨어져 드라이버/기능 업데이트 정책 판정이 달라진다.
        if (ContainsAny(text, "Driver", "드라이버")) return UpdateCategory.Driver;
        if (ContainsAny(text, "Definition", "정의")) return UpdateCategory.Definition;
        if (ContainsAny(text, "Upgrade", "업그레이드")) return UpdateCategory.Upgrade;
        if (ContainsAny(text, "Feature Pack", "기능 팩")) return UpdateCategory.FeaturePack;
        if (ContainsAny(text, "Service Pack", "서비스 팩")) return UpdateCategory.ServicePack;
        if (ContainsAny(text, "Security", "보안")) return UpdateCategory.Security;
        if (ContainsAny(text, "Critical", "긴급")) return UpdateCategory.Critical;
        if (ContainsAny(text, "Important", "중요")) return UpdateCategory.Important;
        if (ContainsAny(text, "Moderate", "보통")) return UpdateCategory.Moderate;
        if (ContainsAny(text, "Low", "낮음")) return UpdateCategory.Low;
        if (ContainsAny(text, "Unspecified", "지정되지 않음")) return UpdateCategory.Unspecified;
        return UpdateCategory.Other;
    }

    private static bool ContainsAny(string text, params string[] keywords) =>
        keywords.Any(keyword => text.Contains(keyword, StringComparison.OrdinalIgnoreCase));

    private static object CreateCom(string progId)
    {
        var type = Type.GetTypeFromProgID(progId);
        if (type is null)
        {
            throw new WuaException(
                $"COM ProgID '{progId}'를 찾을 수 없습니다. Windows Update 서비스가 비활성화되었을 수 있습니다.");
        }

        return Activator.CreateInstance(type)
               ?? throw new WuaException($"COM 객체 '{progId}'를 생성할 수 없습니다.");
    }

    private static void TrySet(Action action)
    {
        try
        {
            action();
        }
        catch
        {
            // 선택적 속성은 실패해도 무시한다.
        }
    }

    private static T? TryGet<T>(Func<object?> getter)
    {
        try
        {
            var value = getter();
            return value is T typed ? typed : default;
        }
        catch
        {
            return default;
        }
    }

    private static bool? TryGetBool(Func<object?> getter)
    {
        try
        {
            var value = getter();
            return value is bool b ? b : value is null ? null : Convert.ToBoolean(value);
        }
        catch
        {
            return null;
        }
    }

    private static int? TryGetInt(Func<object?> getter)
    {
        try
        {
            var value = getter();
            return value is null ? null : Convert.ToInt32(value);
        }
        catch
        {
            return null;
        }
    }

    private static DateTimeOffset? TryGetDateTimeOffset(Func<object?> getter)
    {
        try
        {
            var value = getter();
            if (value is not DateTime dt) return null;
            return dt.Kind == DateTimeKind.Utc
                ? new DateTimeOffset(dt)
                : new DateTimeOffset(dt).ToUniversalTime();
        }
        catch
        {
            return null;
        }
    }

    private static int SafeHResult(dynamic result)
    {
        try
        {
            return (int)result.HResult;
        }
        catch
        {
            return 0;
        }
    }

    internal static string DescribeHResult(int hresult) => ((uint)hresult) switch
    {
        0u => "정상",
        0x80240001u => "Windows Update 서비스를 사용할 수 없습니다 (WU_E_NO_SERVICE).",
        0x80240009u => "다른 업데이트 작업이 진행 중입니다 (WU_E_OPERATIONINPROGRESS).",
        0x8024000Bu => "작업이 취소되었습니다 (WU_E_CALL_CANCELLED).",
        0x8024000Eu => "업데이트 정보를 읽을 수 없습니다 (WU_E_XML_INVALID).",
        0x80240016u => "다른 설치가 진행 중이거나 재부팅이 필요합니다 (WU_E_INSTALL_NOT_ALLOWED).",
        0x80240017u => "이 업데이트는 이 PC에 적용되지 않습니다 (WU_E_NOT_APPLICABLE).",
        0x8024001Fu => "네트워크 연결이 없어 작업을 완료하지 못했습니다 (WU_E_NO_CONNECTION).",
        0x8024001Eu => "Windows Update 서비스가 중지 중입니다 (WU_E_SERVICE_STOP).",
        0x80240020u => "로그온한 대화형 사용자가 없어 작업을 완료하지 못했습니다 (WU_E_NO_INTERACTIVE_USER).",
        0x80240021u => "작업 시간이 초과되었습니다 (WU_E_TIME_OUT).",
        0x80240022u => "모든 업데이트가 실패했습니다 (WU_E_ALL_UPDATES_FAILED).",
        0x80240024u => "설치할 업데이트가 없습니다 (WU_E_NO_UPDATE).",
        0x80240028u => "WSUS 경유 설치가 아니라 WUA 제거가 허용되지 않습니다 (WU_E_UNINSTALL_NOT_ALLOWED).",
        0x8024002Eu => "Windows Update 서비스가 비활성화되었습니다 (WU_E_WU_DISABLED).",
        0x80240032u => "검색 조건이 올바르지 않습니다 (WU_E_INVALID_CRITERIA).",
        0x80240034u => "다운로드에 실패했습니다 (WU_E_DOWNLOAD_FAILED).",
        0x80240438u => "Windows Update 서버에 연결할 수 없습니다 (WU_E_PT_HTTP_STATUS_NOT_FOUND).",
        0x80244010u => "서버 왕복 횟수 제한을 초과했습니다. 잠시 후 다시 시도하세요 (WU_E_PT_EXCEEDED_MAX_SERVER_TRIPS).",
        0x80244016u => "Windows Update 서버 요청이 잘못되었습니다 (HTTP 400).",
        0x80244017u => "Windows Update 서버 인증이 필요합니다 (HTTP 401).",
        0x80244018u => "Windows Update 서버 접근이 거부되었습니다 (HTTP 403).",
        0x80244019u => "Windows Update 서버에서 요청한 항목을 찾지 못했습니다 (HTTP 404).",
        0x8024401Bu => "프록시 인증이 필요합니다 (HTTP 407).",
        0x8024401Cu => "Windows Update 서버 응답 시간이 초과되었습니다 (HTTP 408).",
        0x8024401Fu => "Windows Update 서버 내부 오류입니다 (HTTP 500).",
        0x80244021u => "게이트웨이/프록시 오류입니다 (HTTP 502).",
        0x80244022u => "Windows Update 서비스가 일시적으로 과부하 상태입니다 (HTTP 503).",
        0x80244023u => "게이트웨이 응답 시간이 초과되었습니다 (HTTP 504).",
        0x8024402Bu => "Windows Update 서버 응답을 처리하지 못했습니다 (HTTP 상태 매핑 실패).",
        0x8024402Cu => "프록시/대상 서버 이름을 확인할 수 없습니다 (WU_E_PT_WINHTTP_NAME_NOT_RESOLVED).",
        0x80248007u => "업데이트 메타데이터를 찾을 수 없습니다 (WU_E_DS_NODATA).",
        0x80248014u => "업데이트 서비스 정보를 찾을 수 없습니다 (WU_E_DS_UNKNOWNSERVICE).",
        0x80070005u => "액세스가 거부되었습니다. 관리자 권한으로 실행하세요.",
        0x80070422u => "Windows Update 서비스가 실행 중이 아닙니다 (service disabled).",
        0x80072EE2u => "네트워크 연결 시간이 초과되었습니다 (WININET_TIMEOUT).",
        0x80072EE7u => "서버 주소를 확인할 수 없습니다 (WININET_NAME_NOT_RESOLVED).",
        0x80072EFEu => "Windows Update 서버에 연결할 수 없습니다 (WININET_CANNOT_CONNECT).",
        0x80072F8Fu => "시스템 시간이 맞지 않아 보안 연결에 실패했습니다 (WININET_SECURE_FAILURE).",
        0x800F0922u => "구성 요소 저장소 오류입니다 (CBS_E_INSTALLERS_FAILED).",
        _ => $"알 수 없는 오류 (0x{hresult:X8})",
    };

    /// <summary>검색 재시도 가치가 있는 일시적 WUA/네트워크 오류인지 판정한다.</summary>
    internal static bool IsTransientScanHResult(int hresult) => ((uint)hresult) switch
    {
        0x80240001u => true, // WU_E_NO_SERVICE
        0x80240009u => true, // WU_E_OPERATIONINPROGRESS
        0x80240016u => true, // WU_E_INSTALL_NOT_ALLOWED
        0x8024001Eu => true, // WU_E_SERVICE_STOP
        0x8024001Fu => true, // WU_E_NO_CONNECTION
        0x80240021u => true, // WU_E_TIME_OUT
        0x80240438u => true, // HTTP 404 from endpoint
        0x80244010u => true, // EXCEEDED_MAX_SERVER_TRIPS
        0x80244017u => true, // HTTP 401
        0x80244018u => true, // HTTP 403 (transient WSUS/proxy)
        0x80244019u => true, // HTTP 404
        0x8024401Bu => true, // HTTP 407
        0x8024401Cu => true, // HTTP 408
        0x8024401Fu => true, // HTTP 500
        0x80244021u => true, // HTTP 502
        0x80244022u => true, // HTTP 503
        0x80244023u => true, // HTTP 504
        0x8024402Bu => true, // not mapped
        0x8024402Cu => true, // name not resolved
        0x80072EE2u => true, // timeout
        0x80072EE7u => true, // DNS
        0x80072EFEu => true, // cannot connect
        0x80072F8Fu => false, // clock - retry won't help quickly, but message is useful
        _ => false,
    };

    public void Dispose()
    {
        if (_ownsExecutor) _sta.Dispose();
    }
}
