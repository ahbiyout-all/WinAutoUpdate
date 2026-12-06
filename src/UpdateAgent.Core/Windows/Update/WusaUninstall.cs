using System.ComponentModel;
using System.Diagnostics;

namespace UpdateAgent.Core.Windows.Update;

/// <summary>
/// WUA 제거가 거부되는 업데이트를 wusa.exe로 제거하는 보조 경로.
/// WUA Uninstall은 WSUS 경유가 아닌 업데이트에서 WU_E_UNINSTALL_NOT_ALLOWED를 반환할 수 있어
/// 그 경우에만 KB 단위 제거를 시도한다.
/// </summary>
public static class WusaUninstall
{
    /// <summary>WU_E_UNINSTALL_NOT_ALLOWED(0x80240028). 부호 있는 표현이다.</summary>
    public const int UninstallNotAllowedHResult = unchecked((int)0x80240028u);

    public static async Task<int> RunAsync(string kbDigits, CancellationToken cancellationToken = default)
    {
        var wusaPath = Path.Combine(Environment.SystemDirectory, "wusa.exe");
        var startInfo = new ProcessStartInfo
        {
            FileName = wusaPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("/uninstall");
        startInfo.ArgumentList.Add($"/KB:{kbDigits}");
        startInfo.ArgumentList.Add("/quiet");
        startInfo.ArgumentList.Add("/norestart");

        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException($"wusa.exe를 실행하지 못했습니다: {ex.Message}", ex);
        }

        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: false); } catch { /* 종료 경합은 무시한다. */ }
            throw;
        }

        return process.ExitCode;
    }

    /// <summary>wusa 종료 코드를 제거 성공 여부로 바꾼다. HRESULT 형태 코드도 함께 처리한다.</summary>
    public static (bool Success, bool RebootRequired, string Message) ClassifyExitCode(int exitCode)
    {
        var code = unchecked((uint)exitCode);
        return code switch
        {
            0u => (true, false, "제거 완료(wusa)"),
            3010u => (true, true, "제거 완료(wusa). 재부팅이 필요합니다."),
            0x800F0905u => (false, false, "이미 제거되었거나 설치되어 있지 않습니다 (CBS_E_NOT_INSTALLED)."),
            0x80070005u => (false, false, "액세스가 거부되었습니다 (wusa)."),
            1168u or 0x80070002u => (false, false, "제거할 업데이트를 찾을 수 없습니다 (wusa)."),
            1603u => (false, false, "제거가 실패했습니다 (wusa, 설치 오류)."),
            3011u => (false, false, "재부팅이 먼저 필요합니다 (wusa)."),
            _ => (false, false, $"wusa 제거 실패 (종료 코드 0x{code:X8})."),
        };
    }

    /// <summary>KB 문자열에서 숫자만 남긴다. 숫자가 아니면 빈 문자열이다.</summary>
    public static string ToKbDigits(string? kbArticleId)
    {
        if (string.IsNullOrWhiteSpace(kbArticleId)) return "";
        var digits = new string(kbArticleId.Where(char.IsAsciiDigit).ToArray());
        return digits.Length is >= 4 and <= 8 ? digits : "";
    }
}
