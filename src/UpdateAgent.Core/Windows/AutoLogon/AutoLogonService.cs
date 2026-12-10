using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using UpdateAgent.Guards;
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;

namespace UpdateAgent.Core.Windows.AutoLogon;

/// <summary>
/// 자동 로그온 구현이 의존하는 Windows 접근. 테스트에서는 가짜 구현으로
/// 레지스트리/LSA/DPAPI를 건드리지 않고 규칙만 검증한다.
/// </summary>
public interface IAutoLogonPlatform
{
    /// <summary>로컬 계정의 기본 도메인으로 쓰는 이 PC 이름.</summary>
    string MachineName { get; }

    AutoLogonRegistryState ReadRegistry();

    /// <summary>AutoAdminLogon=1, 계정/도메인을 쓰고 평문 DefaultPassword를 지운다.</summary>
    void ApplyRegistry(string userName, string domain);

    /// <summary>자동 로그온을 끄고 계정/도메인/평문 암호 값을 제거한다.</summary>
    void ClearRegistry();

    /// <summary>Winlogon이 읽는 LSA 비밀(DefaultPassword)에 암호를 저장한다.</summary>
    void StorePassword(string password);

    /// <summary>LSA 비밀(DefaultPassword)을 삭제한다.</summary>
    void ClearPassword();

    /// <summary>DPAPI로 보호된 자격 증명 레코드를 복호화해 돌려준다. 없으면 null이다.</summary>
    string? ReadRecord();

    /// <summary>자격 증명 레코드를 DPAPI로 암호화해 저장한다.</summary>
    void WriteRecord(string json);

    void DeleteRecord();
}

/// <summary>Winlogon 레지스트리에서 읽은 값. 평문 암호 값 존재 여부만 확인한다.</summary>
public sealed record AutoLogonRegistryState(
    bool AutoAdminLogon,
    string? UserName,
    string? Domain,
    bool HasPlaintextPassword)
{
    public static AutoLogonRegistryState Empty { get; } = new(false, null, null, false);
}

/// <summary>자동 로그온 설정/해제 결과. 상태에는 비밀번호를 싣지 않는다.</summary>
public sealed record AutoLogonResult(bool Success, string Message, AutoLogonInfo? Status = null)
{
    public static AutoLogonResult Fail(string message) => new(false, message);
}

/// <summary>
/// Windows 부팅 자동 로그온을 안전하게 구성한다.
/// 암호는 Winlogon LSA 비밀(<c>DefaultPassword</c>)과 DPAPI(LocalMachine) 보호 파일에만 두고,
/// 평문 레지스트리 값은 남기지 않는다. 로컬 계정만 지원한다.
/// </summary>
public sealed class AutoLogonService
{
    public const int MaxUserNameLength = 256;
    public const int MaxPasswordLength = 256;

    private readonly IAutoLogonPlatform _platform;
    private readonly ILogger<AutoLogonService> _logger;

    public AutoLogonService(IAutoLogonPlatform platform, ILogger<AutoLogonService>? logger = null)
    {
        _platform = platform;
        _logger = logger ?? NullLogger<AutoLogonService>.Instance;
    }

    /// <summary>현재 설정 상태. 레지스트리/파일을 읽지 못해도 예외 대신 "미설정"으로 보고한다.</summary>
    public AutoLogonInfo GetStatus()
    {
        AutoLogonRegistryState registry;
        try
        {
            registry = _platform.ReadRegistry();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "자동 로그온 레지스트리 상태를 읽지 못했습니다.");
            registry = AutoLogonRegistryState.Empty;
        }

        AutoLogonRecord? record = null;
        var hasStoredCredential = false;
        try
        {
            var json = _platform.ReadRecord();
            if (!string.IsNullOrWhiteSpace(json))
            {
                // 파일이 있어도 DPAPI/JSON이 손상됐으면 실제 로그온에 쓸 수 없다.
                // "구성됨"으로 잘못 보고하지 않도록 파싱에 성공한 경우만 인정한다.
                record = AutoLogonRecord.TryParse(json);
                hasStoredCredential = record is not null;
            }
        }
        catch (Exception ex)
        {
            // 파일이 손상됐거나 다른 PC의 DPAPI 데이터면 "자격 증명 없음"으로 본다.
            _logger.LogWarning(ex, "자동 로그온 자격 증명을 읽지 못했습니다.");
        }

        var userName = !string.IsNullOrWhiteSpace(registry.UserName)
            ? registry.UserName
            : record?.UserName;
        var domain = !string.IsNullOrWhiteSpace(registry.Domain)
            ? registry.Domain
            : record?.Domain;

        return new AutoLogonInfo
        {
            Enabled = registry.AutoAdminLogon,
            Configured = registry.AutoAdminLogon
                         && !string.IsNullOrWhiteSpace(userName)
                         && hasStoredCredential,
            UserName = userName,
            Domain = domain,
            HasStoredCredential = hasStoredCredential,
            PlaintextPasswordPresent = registry.HasPlaintextPassword,
            UpdatedAt = record?.UpdatedAt,
        };
    }

    /// <summary>계정/암호를 검증하고 자동 로그온을 구성한다.</summary>
    public AutoLogonResult Configure(string? userName, string? domain, string? password)
    {
        if (!TryNormalizeUserName(userName, domain, _platform.MachineName,
                out var normalizedUser, out var normalizedDomain, out var error))
        {
            return AutoLogonResult.Fail(error);
        }

        if (!TryValidatePassword(password, out error))
        {
            return AutoLogonResult.Fail(error);
        }

        var record = new AutoLogonRecord
        {
            UserName = normalizedUser,
            Domain = normalizedDomain,
            Password = password!,
            UpdatedAt = UtcClock.Now,
        };

        var wroteRecord = false;
        var wroteSecret = false;
        try
        {
            _platform.WriteRecord(record.ToJson());
            wroteRecord = true;
            _platform.StorePassword(record.Password);
            wroteSecret = true;
            _platform.ApplyRegistry(normalizedUser, normalizedDomain);
        }
        catch (Exception ex)
        {
            // 일부만 적용된 상태로 남으면 다음 부팅에서 로그온이 실패할 수 있다.
            // 이전 설정을 잃더라도 일관되게 "해제"로 되돌리는 편이 안전하다.
            _logger.LogWarning(ex, "자동 로그온 설정 실패. 이전 설정을 정리합니다.");
            TryRollback(wroteRecord, wroteSecret);
            return AutoLogonResult.Fail(
                "자동 로그온을 설정하지 못했습니다. 서비스 권한과 Windows 보안 정책을 확인하세요.");
        }

        // 사용자 이름만 남기고 암호는 절대 로그에 쓰지 않는다.
        _logger.LogInformation(
            "Windows 자동 로그온을 설정했습니다: {Domain}\\{User}", normalizedDomain, normalizedUser);
        return new AutoLogonResult(
            true,
            $"{normalizedDomain}\\{normalizedUser} 자동 로그온을 설정했습니다.",
            GetStatus());
    }

    /// <summary>자동 로그온 레지스트리, LSA 비밀, 보호된 자격 증명을 모두 해제한다.</summary>
    public AutoLogonResult Clear()
    {
        var failed = false;

        try
        {
            _platform.ClearRegistry();
        }
        catch (Exception ex)
        {
            failed = true;
            _logger.LogWarning(ex, "자동 로그온 레지스트리를 해제하지 못했습니다.");
        }

        try
        {
            _platform.ClearPassword();
        }
        catch (Exception ex)
        {
            failed = true;
            _logger.LogWarning(ex, "자동 로그온 LSA 비밀을 해제하지 못했습니다.");
        }

        try
        {
            _platform.DeleteRecord();
        }
        catch (Exception ex)
        {
            failed = true;
            _logger.LogWarning(ex, "자동 로그온 자격 증명 파일을 삭제하지 못했습니다.");
        }

        if (failed)
        {
            return new AutoLogonResult(
                false,
                "자동 로그온을 완전히 해제하지 못했습니다. 일부 설정이 남아 있을 수 있습니다.",
                GetStatus());
        }

        _logger.LogInformation("Windows 자동 로그온을 해제했습니다.");
        return new AutoLogonResult(true, "Windows 자동 로그온을 해제했습니다.", GetStatus());
    }

    private void TryRollback(bool wroteRecord, bool wroteSecret)
    {
        try { _platform.ClearRegistry(); }
        catch (Exception ex) { _logger.LogDebug(ex, "자동 로그온 롤백: 레지스트리 정리 실패"); }

        if (wroteSecret)
        {
            try { _platform.ClearPassword(); }
            catch (Exception ex) { _logger.LogDebug(ex, "자동 로그온 롤백: LSA 비밀 정리 실패"); }
        }

        if (wroteRecord)
        {
            try { _platform.DeleteRecord(); }
            catch (Exception ex) { _logger.LogDebug(ex, "자동 로그온 롤백: 자격 증명 파일 정리 실패"); }
        }
    }

    /// <summary>
    /// 사용자 이름을 로컬 계정 형식으로 정규화한다.
    /// "PC\user", ".\user", "user"를 모두 받고 도메인은 이 PC 이름으로 고정한다.
    /// </summary>
    public static bool TryNormalizeUserName(
        string? userName,
        string? domain,
        string machineName,
        out string normalizedUser,
        out string normalizedDomain,
        out string error)
    {
        normalizedUser = "";
        normalizedDomain = "";
        error = "";

        var rawUser = (userName ?? "").Trim();
        var rawDomain = (domain ?? "").Trim();
        var machine = (machineName ?? "").Trim();

        if (rawUser.Length == 0)
        {
            error = "자동 로그온에 사용할 Windows 사용자 이름을 입력하세요.";
            return false;
        }
        if (rawUser.Length > MaxUserNameLength)
        {
            error = $"사용자 이름은 {MaxUserNameLength}자 이하여야 합니다.";
            return false;
        }
        if (rawUser.Contains('@'))
        {
            error = "로컬 Windows 계정 이름만 지원합니다. UPN(user@domain) 형식은 사용할 수 없습니다.";
            return false;
        }

        var separator = rawUser.IndexOf('\\');
        if (separator >= 0)
        {
            var embeddedDomain = rawUser[..separator].Trim();
            var embeddedUser = rawUser[(separator + 1)..].Trim();
            if (embeddedUser.Length == 0)
            {
                error = "사용자 이름 형식이 올바르지 않습니다.";
                return false;
            }
            if (rawDomain.Length > 0 && !DomainEquals(rawDomain, embeddedDomain, machine))
            {
                error = "사용자 이름에 적힌 도메인과 입력한 도메인이 다릅니다.";
                return false;
            }

            rawDomain = embeddedDomain;
            rawUser = embeddedUser;
        }

        if (rawUser.Contains('\\') || ContainsControlCharacter(rawUser))
        {
            error = "사용자 이름에 사용할 수 없는 문자가 있습니다.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(machine))
        {
            error = "이 PC의 이름을 확인할 수 없어 로컬 계정을 검증하지 못했습니다.";
            return false;
        }

        if (rawDomain.Length == 0 || rawDomain == ".")
        {
            rawDomain = machine;
        }
        else if (!rawDomain.Equals(machine, StringComparison.OrdinalIgnoreCase))
        {
            error = "로컬 계정만 지원합니다. 도메인은 이 PC 이름과 같아야 합니다.";
            return false;
        }

        if (ContainsControlCharacter(rawDomain))
        {
            error = "도메인 이름에 사용할 수 없는 문자가 있습니다.";
            return false;
        }

        normalizedUser = rawUser;
        normalizedDomain = rawDomain;
        return true;
    }

    private static bool DomainEquals(string left, string right, string machineName)
    {
        var a = string.IsNullOrWhiteSpace(left) || left == "." ? machineName : left.Trim();
        var b = string.IsNullOrWhiteSpace(right) || right == "." ? machineName : right.Trim();
        return a.Equals(b, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryValidatePassword(string? password, out string error)
    {
        error = "";
        if (string.IsNullOrEmpty(password))
        {
            error = "Windows 계정 암호를 입력하세요.";
            return false;
        }
        if (password.Length > MaxPasswordLength)
        {
            error = $"암호는 {MaxPasswordLength}자 이하여야 합니다.";
            return false;
        }
        if (password.IndexOfAny(['\0', '\r', '\n']) >= 0)
        {
            error = "암호에 줄바꿈이나 NUL 문자를 사용할 수 없습니다.";
            return false;
        }

        return true;
    }

    private static bool ContainsControlCharacter(string value) =>
        value.Any(c => char.IsControl(c));

    /// <summary>DPAPI로 보호해 저장하는 자격 증명 레코드. 파일 내용은 평문이 아니다.</summary>
    internal sealed record AutoLogonRecord
    {
        public int Version { get; init; } = 1;
        public required string UserName { get; init; }
        public required string Domain { get; init; }
        public required string Password { get; init; }
        public DateTimeOffset UpdatedAt { get; init; }

        public string ToJson() => UpdateAgentJson.Serialize(this);

        public static AutoLogonRecord? TryParse(string json)
        {
            try
            {
                var record = UpdateAgentJson.Deserialize<AutoLogonRecord>(json);
                return record is not null
                       && !string.IsNullOrEmpty(record.UserName)
                       && !string.IsNullOrEmpty(record.Password)
                    ? record
                    : null;
            }
            catch
            {
                return null;
            }
        }
    }
}
