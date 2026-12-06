using System.Reflection;

namespace UpdateAgent.Shared;

/// <summary>서비스/세션 헬퍼/대시보드가 공유하는 상수.</summary>
public static class UpdateAgentConstants
{
    public const string ProductName = "UpdateAgent";
    public const string ServiceName = "UpdateAgentService";
    public const string ServiceDisplayName = "UpdateAgent Service";

    /// <summary>교사 PC LabManager Windows 서비스.</summary>
    public const string LabManagerServiceName = "UpdateAgentLabManager";
    public const string LabManagerServiceDisplayName = "UpdateAgent LabManager Service";

    /// <summary>에이전트 버전. Directory.Build.props의 Version에서 생성된다.</summary>
    public static string AgentVersion { get; } = ResolveAgentVersion();

    /// <summary>LabManager도 에이전트와 동일한 단일 버전을 사용한다.</summary>
    public static string LabManagerVersion => AgentVersion;

    /// <summary>서비스 ↔ SessionHelper 명명된 파이프.</summary>
    public const string OverlayPipeName = "UpdateAgent.Overlay.v1";

    /// <summary>학생용 상태 앱 ↔ 서비스 로컬 제어 명명된 파이프.</summary>
    public const string LocalControlPipeName = "UpdateAgent.LocalControl.v1";

    /// <summary>LabManager 서버 → 교사 PC 트레이의 모니터 열기 요청 파이프.</summary>
    public const string LabManagerTrayPipeName = "UpdateAgent.LabManagerTray.v1";

    /// <summary>트레이 파이프로 모니터 열기를 요청하는 명령어.</summary>
    public const string MonitorOpenCommand = "open-monitor";

    /// <summary>트레이 파이프 응답: 모니터 창을 열었다.</summary>
    public const string MonitorOpenOk = "ok";

    /// <summary>트레이 파이프 응답: 모니터 창을 열지 못했다.</summary>
    public const string MonitorOpenFail = "fail";

    /// <summary>에이전트 로컬 DB에 캐시된 교사 정책 설정 키.</summary>
    public const string ServerPolicySettingKey = "server-policy";

    /// <summary>교사 PC LabManager 기본 주소.</summary>
    public const string DefaultLabManagerUrl = "http://localhost:5080";

    /// <summary>%ProgramData%\UpdateAgent</summary>
    public static string DataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), ProductName);

    public static string DatabasePath => Path.Combine(DataDirectory, "agent.db");

    public static string MarkerPath => Path.Combine(DataDirectory, "resume-marker.json");

    public static string LogDirectory => Path.Combine(DataDirectory, "logs");

    /// <summary>%ProgramData%\UpdateAgent\agent.json (MSI 배포용 머신 설정)</summary>
    public static string ConfigFilePath => Path.Combine(DataDirectory, "agent.json");

    /// <summary>복원이 일어나도 살아남는 경로를 지정할 때 사용하는 환경 변수.</summary>
    public const string UnprotectedStatePathVariable = "UPDATEAGENT_STATE_PATH";

    // ---------------- 공식 채널 ----------------

    /// <summary>GitHub 계정(조직/사용자). 실제 원격과 일치해야 한다.</summary>
    public const string GitHubOwner = "ahbiyout-all";

    /// <summary>GitHub 저장소 이름. 실제 원격과 일치해야 한다.</summary>
    public const string GitHubRepositoryName = "WinAutoUpdate";

    public static string GitHubRepositoryUrl => $"https://github.com/{GitHubOwner}/{GitHubRepositoryName}";

    public static string GitHubReleasesUrl => $"{GitHubRepositoryUrl}/releases";

    /// <summary>자동 업데이트 확인에 사용하는 GitHub Releases 최신 릴리스 API.</summary>
    public static string LatestReleaseApiUrl =>
        $"https://api.github.com/repos/{GitHubOwner}/{GitHubRepositoryName}/releases/latest";

    public static string ResolveDataDirectory()
    {
        var overridePath = Environment.GetEnvironmentVariable(UnprotectedStatePathVariable);
        return string.IsNullOrWhiteSpace(overridePath) ? DataDirectory : overridePath;
    }

    private static string ResolveAgentVersion()
    {
        var assembly = typeof(UpdateAgentConstants).Assembly;
        var informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (!string.IsNullOrWhiteSpace(informational))
        {
            // SourceLink가 붙이는 +<commit> 접미사를 제거한다.
            var plus = informational.IndexOf('+');
            return plus >= 0 ? informational[..plus] : informational;
        }

        return assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }
}
