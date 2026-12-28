namespace UpdateAgent.LabManager.Configuration;

/// <summary>
/// 선택적 HTTPS 바인딩 설정. Enabled=true이면 Urls의 HTTP 대신 같은 포트(또는 Port)를
/// TLS로 열고, PFX 인증서 파일을 사용한다. 기본값은 꺼짐(평문 HTTP 유지)이다.
/// </summary>
public sealed class HttpsOptions
{
    public const int DefaultPort = 5080;

    public bool Enabled { get; set; }

    /// <summary>비우면 Urls의 첫 번째 포트를 사용하고, 그것도 없으면 5080을 쓴다.</summary>
    public int? Port { get; set; }

    public string? CertificatePath { get; set; }

    /// <summary>PFX 암호. 환경 변수(LabManager__Https__CertificatePassword)나 ACL로 보호된 설정에만 둔다.</summary>
    public string? CertificatePassword { get; set; }

    public int ResolvePort(string? configuredUrls)
    {
        if (Port is { } port)
        {
            if (port < 1025 || port > 65535)
            {
                throw new InvalidOperationException(
                    $"LabManager:Https:Port must be between 1025 and 65535 (got {port}).");
            }
            return port;
        }

        if (!string.IsNullOrWhiteSpace(configuredUrls))
        {
            foreach (var raw in configuredUrls.Split(
                         ';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (Uri.TryCreate(raw, UriKind.Absolute, out var uri) &&
                    (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) &&
                    uri.Port >= 1025 && uri.Port <= 65535)
                {
                    return uri.Port;
                }
            }
        }

        return DefaultPort;
    }

    public string ResolveCertificatePath(string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(CertificatePath))
        {
            throw new InvalidOperationException(
                "LabManager:Https:CertificatePath is required when LabManager:Https:Enabled is true.");
        }

        var path = CertificatePath.Trim();
        if (!Path.IsPathRooted(path))
        {
            if (string.IsNullOrWhiteSpace(baseDirectory))
            {
                throw new InvalidOperationException(
                    "A base directory is required to resolve a relative HTTPS certificate path.");
            }
            path = Path.Combine(baseDirectory, path);
        }
        return Path.GetFullPath(path);
    }

    public void ValidateForStartup(string? configuredUrls, string baseDirectory)
    {
        if (!Enabled) return;

        _ = ResolvePort(configuredUrls);
        var path = ResolveCertificatePath(baseDirectory);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"HTTPS certificate file not found: {path}", path);
        }
    }
}
