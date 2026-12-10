namespace UpdateAgent.Shared.Models;

/// <summary>
/// Windows 자동 로그온(Winlogon AutoAdminLogon) 설정 상태.
/// 비밀번호는 절대 포함하지 않는다. 서버/상태 앱에는 이 정보만 보고한다.
/// </summary>
public sealed record AutoLogonInfo
{
    /// <summary>레지스트리와 암호화된 자격 증명이 모두 준비되어 자동 로그온이 동작하는 상태.</summary>
    public bool Configured { get; init; }

    /// <summary>Winlogon의 AutoAdminLogon 값이 켜져 있는지.</summary>
    public bool Enabled { get; init; }

    public string? UserName { get; init; }
    public string? Domain { get; init; }

    /// <summary>DPAPI로 보호된 자격 증명 파일이 존재하는지.</summary>
    public bool HasStoredCredential { get; init; }

    /// <summary>제거해야 할 평문 DefaultPassword 레지스트리 값이 남아 있는지.</summary>
    public bool PlaintextPasswordPresent { get; init; }

    public DateTimeOffset? UpdatedAt { get; init; }
}

/// <summary>
/// 원격/로컬에서 자동 로그온 자격 증명을 설정할 때 쓰는 요청.
/// 비밀번호는 에이전트로 전달되는 동안에만 존재하며 서버가 보관하지 않는다.
/// </summary>
public sealed record AutoLogonCommandPayload
{
    public required string UserName { get; init; }

    /// <summary>로컬 계정의 도메인. 비우거나 "."이면 이 PC 이름을 쓴다.</summary>
    public string? Domain { get; init; }

    public required string Password { get; init; }
}
