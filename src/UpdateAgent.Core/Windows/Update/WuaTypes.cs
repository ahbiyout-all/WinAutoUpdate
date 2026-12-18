using UpdateAgent.Shared.Models;

namespace UpdateAgent.Core.Windows.Update;

/// <summary>WUA COM 호출에서 발생한 오류.</summary>
public sealed class WuaException : Exception
{
    public WuaException(string message, int hResult = 0, Exception? inner = null)
        : base(message, inner)
    {
        WuaHResult = hResult;
    }

    public int WuaHResult { get; }

    public string HResultHex => $"0x{WuaHResult:X8}";
}

/// <summary>검색된 업데이트 하나. COM 객체는 STA 스레드에서만 사용해야 한다.</summary>
public sealed class WuaUpdate
{
    public required UpdateItemInfo Info { get; init; }
    internal object Native { get; init; } = null!;
}

public sealed record WuaScanResult
{
    public IReadOnlyList<WuaUpdate> Updates { get; init; } = [];
    public WuaSystemStatus Status { get; init; } = new();
    public DateTimeOffset ScannedAt { get; init; } = UpdateAgent.Guards.UtcClock.Now;

    public int TotalCount => Updates.Count;
}

public sealed record WuaSystemStatus
{
    public bool RebootRequired { get; init; }
    public bool InstallerBusy { get; init; }
    public bool IsWuServiceRunning { get; init; }
    public string? LastError { get; init; }

    /// <summary>
    /// Windows Update 서비스(wuauserv) 실행 여부. null은 확인하지 않았음을 뜻한다.
    /// WUA 호출 시 필요하면 자동 시작되므로 실행 중이 아니어도 즉시 차단하지는 않는다.
    /// </summary>
    public bool? WindowsUpdateServiceRunning { get; init; }

    public bool IsBusy => InstallerBusy || IsWuServiceRunning;
}

public record WuaOperationResult
{
    public bool Success { get; init; }
    public int ResultCode { get; init; }
    public int HResult { get; init; }
    public string Message { get; init; } = "";

    public string HResultHex => $"0x{HResult:X8}";

    public static WuaOperationResult Ok(string message = "성공") => new()
    {
        Success = true,
        ResultCode = 2,
        Message = message,
    };

    public static WuaOperationResult Fail(int resultCode, int hResult, string message) => new()
    {
        Success = false,
        ResultCode = resultCode,
        HResult = hResult,
        Message = message,
    };
}

public sealed record WuaInstallResult : WuaOperationResult
{
    public bool RebootRequired { get; init; }

    public static WuaInstallResult Ok(bool rebootRequired, string message = "설치 완료") => new()
    {
        Success = true,
        ResultCode = 2,
        Message = message,
        RebootRequired = rebootRequired,
    };

    public static WuaInstallResult Failed(int resultCode, int hResult, string message) => new()
    {
        Success = false,
        ResultCode = resultCode,
        HResult = hResult,
        Message = message,
    };
}

/// <summary>설치된 업데이트 한 건의 제거 시도 결과. 찾지 못했거나 제거 불가인 경우도 구분한다.</summary>
public sealed record WuaUninstallResult : WuaOperationResult
{
    /// <summary>UpdateID로 현재 업데이트 항목을 찾았는지.</summary>
    public bool Found { get; init; }

    /// <summary>찾은 항목이 현재 설치된 상태인지.</summary>
    public bool IsInstalled { get; init; }

    /// <summary>Windows가 보고한 제거 허용 여부. 조회 실패면 null이다.</summary>
    public bool? IsUninstallable { get; init; }

    public string Title { get; init; } = "";
    public IReadOnlyList<string> KbArticleIds { get; init; } = [];
    public bool IsDriver { get; init; }
    public bool IsFeatureUpdate { get; init; }
    public bool RebootRequired { get; init; }
}

/// <summary>CBS에 등록된 업데이트 래퍼 패키지(Package_for_*) 한 건.</summary>
public sealed record CbsUpdatePackage
{
    /// <summary>DISM 패키지명.</summary>
    public required string PackageName { get; init; }

    /// <summary>패키지에서 추출한 KB 숫자only 문자열. 없으면 빈 문자열이다.</summary>
    public string KbDigits { get; init; } = "";

    /// <summary>서비스 스택(SSU) 패키지인지. SSU는 별도로 제거하지 않는다.</summary>
    public bool IsServicingStack { get; init; }
}
