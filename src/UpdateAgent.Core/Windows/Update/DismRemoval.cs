using System.ComponentModel;
using System.Diagnostics;

namespace UpdateAgent.Core.Windows.Update;

/// <summary>DISM 패키지 제거 실행 결과.</summary>
public sealed record DismRemovalResult(int ExitCode, string Output);

/// <summary>
/// DISM /Remove-Package로 CBS 업데이트 패키지를 제거한다.
/// 최신 누적 업데이트처럼 WUA 제거가 막힌 항목도 이 경로로는 제거할 수 있다.
/// </summary>
public static class DismRemoval
{
    public static async Task<DismRemovalResult> RunAsync(
        string packageName, CancellationToken cancellationToken = default)
    {
        var dismPath = Path.Combine(Environment.SystemDirectory, "dism.exe");
        var startInfo = new ProcessStartInfo
        {
            FileName = dismPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("/Online");
        startInfo.ArgumentList.Add("/Remove-Package");
        startInfo.ArgumentList.Add($"/PackageName:{packageName}");
        startInfo.ArgumentList.Add("/Quiet");
        startInfo.ArgumentList.Add("/NoRestart");

        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException($"dism.exe를 실행하지 못했습니다: {ex.Message}", ex);
        }

        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: false); } catch { /* 종료 경합은 무시한다. */ }
            throw;
        }

        string output;
        try
        {
            output = (await outputTask + await errorTask).Trim();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        return new DismRemovalResult(process.ExitCode, output);
    }

    public static (bool Success, bool RebootRequired, string Message) ClassifyExitCode(
        int exitCode, string? output)
    {
        var code = unchecked((uint)exitCode);
        var (success, rebootRequired, message) = code switch
        {
            0u => (true, false, "제거 완료(DISM)"),
            3010u => (true, true, "제거 완료(DISM). 재부팅이 필요합니다."),
            0x800F0905u => (false, false, "이미 제거되었거나 설치되어 있지 않습니다 (CBS_E_NOT_INSTALLED)."),
            0x800F0810u => (false, false, "제거할 패키지를 찾을 수 없습니다 (CBS_E_SOURCE_MISSING)."),
            0x80070005u => (false, false, "액세스가 거부되었습니다 (DISM)."),
            3011u => (false, false, "재부팅이 먼저 필요합니다 (DISM)."),
            _ => (false, false, $"DISM 제거 실패 (종료 코드 0x{code:X8})."),
        };
        if (success) return (success, rebootRequired, message);

        var detail = ExtractErrorDetail(output);
        return (success, rebootRequired, string.IsNullOrEmpty(detail) ? message : $"{message} {detail}");
    }

    private static string ExtractErrorDetail(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return "";
        var lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var errorLine = lines.LastOrDefault(line =>
            line.Contains("Error", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("오류", StringComparison.Ordinal));
        var picked = errorLine ?? lines.LastOrDefault() ?? "";
        return picked.Length > 160 ? picked[..160] : picked;
    }
}
