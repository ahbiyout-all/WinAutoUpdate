namespace UpdateAgent.LabManager.Configuration;

/// <summary>교사 PC LabManager 설정. appsettings.json의 "LabManager" 섹션.</summary>
public sealed class LabManagerOptions
{
    public const string SectionName = "LabManager";

    /// <summary>
    /// 데이터/로그 루트. Windows 서비스는 사용자 프로필이 아닌
    /// %PROGRAMDATA%를 사용하므로 설치 프로그램이 공유 경로를 지정한다.
    /// 비어 있으면 %LOCALAPPDATA% 아래를 사용한다(개발용 기본).
    /// </summary>
    public string? DataDirectory { get; set; }

    /// <summary>SQLite 데이터베이스 경로. 비어 있으면 <see cref="DataDirectory"/> 아래에 만든다.</summary>
    public string? DatabasePath { get; set; }

    /// <summary>에이전트가 이 시간(초) 안에 체크인하면 온라인으로 표시한다.</summary>
    public int OnlineThresholdSeconds { get; set; } = 90;

    /// <summary>
    /// 선택적 기대 에이전트 버전. 비어 있으면 버전 일치를 가정하지 않고 화면에 확인 불가로 표시한다.
    /// </summary>
    public string? ExpectedAgentVersion { get; set; }

    /// <summary>WoL 매직 패킷을 보낼 포트 목록.</summary>
    public int[] WakePorts { get; set; } = [9, 7];

    /// <summary>WoL 패킷 반복 횟수.</summary>
    public int WakeRepeatCount { get; set; } = 3;

    /// <summary>선택적 관리자 인증. Token이 비어 있으면 비활성화된다.</summary>
    public AdminAuthOptions AdminAuth { get; set; } = new();

    /// <summary>선택적 HTTPS 바인딩. 기본값은 평문 HTTP다.</summary>
    public HttpsOptions Https { get; set; } = new();

    public string ResolveDataDirectory()
    {
        if (!string.IsNullOrWhiteSpace(DataDirectory))
        {
            return Path.GetFullPath(DataDirectory);
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "UpdateAgent",
            "LabManager");
    }

    public string ResolveDatabasePath()
    {
        if (!string.IsNullOrWhiteSpace(DatabasePath))
        {
            return Path.GetFullPath(DatabasePath);
        }

        return Path.Combine(ResolveDataDirectory(), "labmanager.db");
    }
}
