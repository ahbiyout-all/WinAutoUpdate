using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using UpdateAgent.Guards;
using UpdateAgent.Shared;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Service.Comms;

/// <summary>
/// 서버가 지시한 에이전트 원격 업데이트의 검증·다운로드·설치 실행.
/// 설치 파일은 GitHub 릴리스의 Setup EXE만 허용하고, 크기/해시가 있으면 다운로드 후 검증한다.
/// </summary>
internal static class AgentUpdateInstaller
{
    internal const long MaxInstallerBytes = 512L * 1024 * 1024;

    internal static bool TryValidate(
        AgentUpdateCommandPayload payload,
        string currentVersion,
        out string error)
    {
        error = "";
        var version = VersionGuard.Normalize(payload.Version);
        if (string.IsNullOrWhiteSpace(version))
        {
            error = "업데이트 버전이 올바르지 않습니다.";
            return false;
        }

        if (!VersionGuard.IsNewer(version, currentVersion))
        {
            error = $"이미 최신 버전입니다 ({currentVersion}).";
            return false;
        }

        if (!Uri.TryCreate(payload.DownloadUrl, UriKind.Absolute, out var uri) ||
            uri is null ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment) ||
            uri.AbsolutePath.Contains('\\'))
        {
            error = "다운로드 주소가 GitHub 릴리스 주소가 아닙니다.";
            return false;
        }

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length != 6 ||
            segments.Any(segment => segment.Contains("%2f", StringComparison.OrdinalIgnoreCase) ||
                                    segment.Contains("%5c", StringComparison.OrdinalIgnoreCase)) ||
            !string.Equals(segments[0], UpdateAgentConstants.GitHubOwner, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(segments[1], UpdateAgentConstants.GitHubRepositoryName, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(segments[2], "releases", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(segments[3], "download", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(segments[4], $"v{version}", StringComparison.Ordinal))
        {
            error = "다운로드 주소가 이 저장소의 릴리스 주소가 아닙니다.";
            return false;
        }

        var fileName = Path.GetFileName(uri.AbsolutePath);
        if (!string.Equals(
                fileName,
                $"UpdateAgent.Agent-Setup-{version}-x64.exe",
                StringComparison.OrdinalIgnoreCase))
        {
            error = "다운로드 파일이 에이전트 Setup 설치 파일이 아닙니다.";
            return false;
        }

        if (payload.SizeBytes is < 0 or > MaxInstallerBytes)
        {
            error = "설치 파일 크기가 올바르지 않습니다.";
            return false;
        }

        if (NormalizeSha256(payload.Sha256) is null)
        {
            error = "설치 파일 해시가 없거나 올바르지 않습니다.";
            return false;
        }

        return true;
    }

    internal static async Task<string> DownloadAndVerifyAsync(
        HttpClient http,
        AgentUpdateCommandPayload payload,
        string destinationDirectory,
        CancellationToken cancellationToken)
    {
        var version = VersionGuard.Normalize(payload.Version);
        var destination = Path.Combine(
            destinationDirectory,
            $"UpdateAgent.Agent-Setup-{version}-x64.exe");
        var temp = destination + ".part";

        try
        {
            using var response = await http
                .GetAsync(payload.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            // 리다이렉트를 따라간 최종 주소가 GitHub가 아니면 본문을 받지 않는다.
            // GitHub 릴리스 자산은 objects*뿐 아니라 release-assets.githubusercontent.com으로도
            // 리다이렉트되므로 githubusercontent.com 하위 호스트를 허용한다(내용은 해시로 고정됨).
            var finalUri = response.RequestMessage?.RequestUri;
            if (finalUri is not null && !IsAllowedFinalHost(finalUri))
            {
                throw new InvalidOperationException("다운로드 리다이렉트 주소가 GitHub 주소가 아닙니다.");
            }
            if (response.Content.Headers.ContentLength > MaxInstallerBytes)
            {
                throw new InvalidOperationException("다운로드 크기가 상한을 초과했습니다.");
            }

            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            var downloadLimit = payload.SizeBytes is > 0 ? payload.SizeBytes.Value : MaxInstallerBytes;
            long totalRead = 0;
            await using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    totalRead += read;
                    if (totalRead > downloadLimit)
                    {
                        throw new InvalidOperationException("다운로드 크기가 상한을 초과했습니다.");
                    }

                    hasher.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }
            }

            var info = new FileInfo(temp);
            if (payload.SizeBytes is > 0 && info.Length != payload.SizeBytes.Value)
            {
                throw new InvalidOperationException(
                    $"다운로드 크기 불일치: 예상 {payload.SizeBytes}바이트, 실제 {info.Length}바이트");
            }

            var expectedHash = NormalizeSha256(payload.Sha256);
            if (expectedHash is not null)
            {
                var actualHash = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
                if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("다운로드한 설치 파일의 해시가 일치하지 않습니다.");
                }
            }

            File.Move(temp, destination, overwrite: true);
            return destination;
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch { /* 정리 실패는 원본 오류를 가리지 않는다. */ }
            throw;
        }
    }

    internal static Process StartInstaller(string installerPath, string? labManagerUrl, string? logPath = null)
    {
        if (!File.Exists(installerPath))
        {
            throw new FileNotFoundException("다운로드한 설치 파일을 찾을 수 없습니다.", installerPath);
        }

        var startInfo = new ProcessStartInfo(installerPath)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(installerPath) ?? AppContext.BaseDirectory,
        };
        startInfo.ArgumentList.Add("/VERYSILENT");
        startInfo.ArgumentList.Add("/SUPPRESSMSGBOXES");
        startInfo.ArgumentList.Add("/NORESTART");
        if (!string.IsNullOrWhiteSpace(logPath))
        {
            // 설치 실패 원인(파일 잠금/디스크/권한)을 남긴다. Inno Setup은 /LOG=경로를 지원한다.
            startInfo.ArgumentList.Add($"/LOG={logPath}");
        }
        if (!string.IsNullOrWhiteSpace(labManagerUrl) &&
            UrlGuard.IsHttpUrl(labManagerUrl, out var uri) &&
            uri is not null &&
            string.IsNullOrEmpty(uri.UserInfo))
        {
            startInfo.ArgumentList.Add($"/LabManagerUrl={uri.AbsoluteUri.TrimEnd('/')}");
        }

        return Process.Start(startInfo)
            ?? throw new InvalidOperationException("설치 프로그램을 시작하지 못했습니다.");
    }

    /// <summary>
    /// 설치 직전에 파일 해시를 다시 확인한다. 다운로드 검증과 실행 사이에 파일이 바뀌는
    /// TOCTOU를 줄이고, 손상된 설치 파일로 서비스를 중지하는 일을 막는다.
    /// </summary>
    internal static void VerifyFileHash(string installerPath, string? expectedSha256)
    {
        var expected = NormalizeSha256(expectedSha256)
            ?? throw new InvalidOperationException("설치 파일 해시가 없습니다.");
        using var stream = File.OpenRead(installerPath);
        var actual = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("설치 직전 해시 검증에 실패했습니다. 파일이 변경되었습니다.");
        }
    }

    /// <summary>
    /// 셀프 업데이트 설치 로그가 무한히 쌓이지 않게 최신 keepNewest개만 남긴다.
    /// Serilog의 service-*.log는 건드리지 않도록 agent-update-*.log만 대상으로 한다.
    /// </summary>
    internal static int PruneUpdateLogs(string logDirectory, int keepNewest = 10)
    {
        if (keepNewest < 0) keepNewest = 0;
        try
        {
            if (!Directory.Exists(logDirectory)) return 0;

            var deleted = 0;
            foreach (var path in Directory.EnumerateFiles(logDirectory, "agent-update-*.log")
                         .OrderByDescending(File.GetLastWriteTimeUtc)
                         .Skip(keepNewest))
            {
                try
                {
                    File.Delete(path);
                    deleted++;
                }
                catch
                {
                    // 설치 프로그램이 쓰는 중인 로그는 다음에 지운다.
                }
            }
            return deleted;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>설치 프로그램이 아직 실행 중인지 확인한다. 조회 실패는 "종료됨"으로 취급한다.</summary>
    internal static bool IsInstallerRunning(string? installerPath)
    {
        if (string.IsNullOrWhiteSpace(installerPath)) return false;
        try
        {
            var name = Path.GetFileNameWithoutExtension(installerPath);
            if (string.IsNullOrWhiteSpace(name)) return false;
            return Process.GetProcessesByName(name).Length > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 업데이트 폴더에 쌓인 이전 설치 파일을 정리한다. 진행 중 설치 파일(keepPath)과
    /// 최신 keepNewest개는 남긴다. 설치 파일은 버전마다 100MB 이상이므로 무한히 쌓이면 안 된다.
    /// 실행 중인 파일은 삭제가 실패할 수 있으므로 무시하고 다음 시작에서 다시 시도한다.
    /// </summary>
    internal static int PruneInstallers(string directory, string? keepPath, int keepNewest = 2)
    {
        if (keepNewest < 0) keepNewest = 0;
        try
        {
            if (!Directory.Exists(directory)) return 0;

            var keepFull = string.IsNullOrWhiteSpace(keepPath)
                ? null
                : Path.GetFullPath(keepPath);
            var candidates = Directory
                .EnumerateFiles(directory, "UpdateAgent.Agent-Setup-*")
                .Where(path =>
                    path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                    path.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
                .Where(path => keepFull is null ||
                    !string.Equals(
                        Path.GetFullPath(path), keepFull, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .ToList();

            var deleted = 0;
            foreach (var path in candidates.Skip(keepNewest))
            {
                try
                {
                    File.Delete(path);
                    deleted++;
                }
                catch
                {
                    // 실행 중인 설치 파일은 다음 시작에서 지운다.
                }
            }
            return deleted;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>다운로드 최종 주소로 허용되는 호스트인지. GitHub 본체와 githubusercontent.com 하위만 허용한다.</summary>
    internal static bool IsAllowedFinalHost(Uri? uri)
    {
        if (uri is null) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        return string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
               uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    private static string? NormalizeSha256(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var hash = value.Trim();
        if (hash.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            hash = hash["sha256:".Length..];
        }

        return hash.Length == 64 && hash.All(Uri.IsHexDigit)
            ? hash.ToLowerInvariant()
            : null;
    }
}
