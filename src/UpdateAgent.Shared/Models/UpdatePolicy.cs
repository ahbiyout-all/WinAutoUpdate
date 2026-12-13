using UpdateAgent.Guards;

namespace UpdateAgent.Shared.Models;

/// <summary>
/// 업데이트 선택 정책. LabManager가 배포하고 에이전트가 캐시한다.
/// 기본값은 "보안/중요/선택 업데이트, 드라이버 제외"이다.
/// </summary>
public sealed record UpdatePolicy
{
    public bool IncludeSecurity { get; init; } = true;
    public bool IncludeCritical { get; init; } = true;
    public bool IncludeImportant { get; init; } = true;

    /// <summary>선택적(권장) 업데이트 포함 여부. 기본 제외.</summary>
    public bool IncludeOptional { get; init; }

    /// <summary>드라이버 업데이트 포함 여부. 기본 제외.</summary>
    public bool IncludeDrivers { get; init; }

    /// <summary>정의 업데이트(Defender 등) 포함 여부. 기본 제외.</summary>
    public bool IncludeDefinitionUpdates { get; init; }

    /// <summary>수동 업데이트에서 의미 있는 범위가 하나 이상인지(기능 업데이트 포함).</summary>
    public bool HasAnyUpdateCategory =>
        IncludeSecurity || IncludeCritical || IncludeImportant ||
        IncludeOptional || IncludeDrivers || IncludeDefinitionUpdates ||
        IncludeFeatureUpdates || GetLatestUpdatesImmediately;

    /// <summary>
    /// 기능 업데이트(OS 업그레이드) 포함 여부. 기본은 꺼져 있지만 관리자/학생이 명시적으로 켤 수 있다.
    /// </summary>
    public bool IncludeFeatureUpdates { get; init; }

    /// <summary>
    /// Windows의 "최신 업데이트가 제공되는 즉시 받기"를 켜는 옵션. 에이전트가 시작 시
    /// 기기 설정을 켜고 선택적(미리보기) 업데이트까지 검색해 설치 대상으로 포함한다.
    /// 기본 꺼짐이며, 이 옵션을 끄더라도 사용자가 설정에서 직접 켠 상태는 바꾸지 않는다.
    /// </summary>
    public bool GetLatestUpdatesImmediately { get; init; }

    /// <summary>
    /// 다른 Microsoft 제품(Office 등) 업데이트 받기. 켜면 에이전트가 Microsoft Update 서비스를
    /// 등록해 검색에 포함한다. 기본 꺼짐이며, 끄더라도 사용자가 설정에서 켠 상태는 바꾸지 않는다.
    /// </summary>
    public bool ReceiveOtherMicrosoftProductUpdates { get; init; }

    /// <summary>최대 자동 재부팅 횟수.</summary>
    public int MaxRebootCount { get; init; } = 5;

    /// <summary>
    /// 업데이트가 모두 끝난 뒤 자동 재부팅하고 다시 업데이트를 확인할지 여부.
    /// 기본은 꺼짐이며, 학생용 앱의 설정에서 켜면 이 정책에 반영된다.
    /// </summary>
    public bool RecheckAfterReboot { get; init; }

    /// <summary>
    /// 완료 후 다시 확인할 최대 횟수(0~10). 0이면 허용하지 않는다.
    /// 서버가 상한을 정하고 학생 앱은 그 범위 안에서 반복 횟수를 고른다.
    /// </summary>
    public int MaxRecheckCount { get; init; } = 10;

    /// <summary>작업 전체 제한 시간(시간). 0이면 제한 없음.</summary>
    public int MaxRuntimeHours { get; init; } = 12;

    /// <summary>
    /// 사용자가 로그온하면 일시중지할지 여부. 50대 랩에서는 교사가 일일이 재개하지 않도록
    /// 프리셋/기본값 모두 false로 두고, 필요한 경우에만 교사가 명시적으로 켠다.
    /// </summary>
    public bool PauseOnUserLogon { get; init; } = false;

    /// <summary>
    /// 일시중지가 유지되는 최대 시간(시간). 초과 시 재개.
    /// 0이면 실행 OS별 최대 일시중지 일수(OsInfo.MaxPauseDays)를 사용한다.
    /// </summary>
    public int MaxPauseHours { get; init; }

    /// <summary>재부팅 방식. MVP는 Auto(자동) 또는 Never(수동)만 지원.</summary>
    public RebootPolicy RebootPolicy { get; init; } = RebootPolicy.Auto;

    /// <summary>재부팅 전 대기 시간(초).</summary>
    public int RebootDelaySeconds { get; init; } = 60;

    /// <summary>
    /// Windows가 이미 받아 둔 업데이트를 적용하기 위해 작업 시작 전에 재부팅해야 할 때
    /// 사용자에게 보여줄 안내 시간(초). 기본 30초.
    /// </summary>
    public int PreStartRebootNoticeSeconds { get; init; } = PreStartRebootNotice.DefaultSeconds;

    /// <summary>완료 후 PC 자동 종료 여부 (WoL 환경에서 유용).</summary>
    public bool ShutdownAfterComplete { get; init; }

    /// <summary>전체화면 오버레이 사용 여부.</summary>
    public bool OverlayEnabled { get; init; } = true;

    public OverlayMode OverlayMode { get; init; } = OverlayMode.FullOverlay;

    /// <summary>작업 시작 전 Maestro 수동 확인이 필요한지. MVP는 항상 true.</summary>
    public bool RequireMaestroManualConfirmation { get; init; } = true;

    /// <summary>첫 재부팅 후 복원 마커 검증을 수행할지 여부.</summary>
    public bool VerifyRestoreMarkerAfterReboot { get; init; } = true;

    /// <summary>디스크 여유 공간 최소값(MB).</summary>
    public int MinimumFreeDiskMb { get; init; } = 20 * 1024;

    /// <summary>WU 사용 중일 때 대기할 최대 시간(분). 초과 시 일시중지.</summary>
    public int WuBusyWaitMinutes { get; init; } = 30;

    /// <summary>동일 KB가 이 횟수만큼 실패하면 격리한다.</summary>
    public int MaxItemFailureCount { get; init; } = 2;

    /// <summary>
    /// 한 번에 시작할 PC 수. 0이면 모든 대상을 즉시 시작한다(기본 동작).
    /// 0보다 크면 해당 수만큼 묶어 순차적으로 시작한다.
    /// </summary>
    public int RolloutBatchSize { get; init; }

    /// <summary>
    /// 배치 사이 대기 시간(초). 0이면 추가 대기 없이 예약된 배치를 바로 전송한다.
    /// </summary>
    public int RolloutIntervalSeconds { get; init; }

    /// <summary>
    /// 유지보수 창 시작 시각(로컬 HH:mm). 종료 시각과 반드시 함께 지정한다. null이면 시간 제한 없음.
    /// </summary>
    public string? MaintenanceWindowStart { get; init; }

    /// <summary>
    /// 유지보수 창 종료 시각(로컬 HH:mm). 시작 시각과 반드시 함께 지정한다. null이면 시간 제한 없음.
    /// </summary>
    public string? MaintenanceWindowEnd { get; init; }

    /// <summary>
    /// 시작 전 재부팅 안내 시간을 허용 범위로 정규화하고, OS가 지원하지 않는 옵션을 조정한다.
    /// 헤드리스 오버레이를 끄고, 일시중지 상한은 OS별 최대 일수로 정규화한다(0이면 최대값 사용).
    /// 기능 업데이트는 제한하지 않는다.
    /// </summary>
    public UpdatePolicy SanitizeFor(OsInfo? os)
    {
        var sanitized = this;
        var noticeSeconds = PreStartRebootNotice.Normalize(PreStartRebootNoticeSeconds);
        if (noticeSeconds != PreStartRebootNoticeSeconds)
        {
            sanitized = sanitized with { PreStartRebootNoticeSeconds = noticeSeconds };
        }

        var recheckCount = Math.Clamp(MaxRecheckCount, 0, 10);
        if (recheckCount != MaxRecheckCount)
        {
            sanitized = sanitized with { MaxRecheckCount = recheckCount };
        }

        if (os is null) return sanitized;

        var effectiveMaxPauseHours = EffectiveMaxPauseHoursFor(os);
        if (effectiveMaxPauseHours != MaxPauseHours)
        {
            sanitized = sanitized with { MaxPauseHours = effectiveMaxPauseHours };
        }

        if (!os.SupportsOverlay && OverlayEnabled)
        {
            sanitized = sanitized with { OverlayEnabled = false };
        }

        return sanitized;
    }

    /// <summary>이 정책을 적용할 OS의 최대 일시중지 시간(시간). 양수면 OS 상한으로 제한한다.</summary>
    public int EffectiveMaxPauseHoursFor(OsInfo os) =>
        MaxPauseHours <= 0 ? os.MaxPauseHours : Math.Min(MaxPauseHours, os.MaxPauseHours);

    /// <summary>
    /// 실행/캐시 직전에 적용하는 정규화. 헤드리스 OS의 오버레이만 조정하고,
    /// 기능 업데이트는 사용자가 켠 값을 그대로 유지한다.
    /// </summary>
    public UpdatePolicy ForExecution(OsInfo? os) => SanitizeFor(os);

    /// <summary>SanitizeFor가 변경한 내용을 교사에게 보여줄 설명.</summary>
    public IReadOnlyList<string> SanitizationNotes(OsInfo? os)
    {
        if (os is null) return [];

        var notes = new List<string>();
        if (MaxPauseHours > os.MaxPauseHours)
        {
            notes.Add($"{os.SupportSummary}: 일시중지 상한이 OS별 최대 기간({os.MaxPauseDays}일)을 초과해 조정했습니다.");
        }

        if (!os.SupportsOverlay && OverlayEnabled)
        {
            notes.Add($"{os.SupportSummary}: GUI가 없어 전체화면 오버레이를 비활성화했습니다.");
        }

        var normalizedNotice = PreStartRebootNotice.Normalize(PreStartRebootNoticeSeconds);
        if (normalizedNotice != PreStartRebootNoticeSeconds)
        {
            notes.Add(
                $"시작 전 재부팅 안내 시간을 허용 범위({PreStartRebootNotice.MinimumSeconds}~" +
                $"{PreStartRebootNotice.MaximumSeconds}초)로 조정했습니다.");
        }

        if (Math.Clamp(MaxRecheckCount, 0, 10) != MaxRecheckCount)
        {
            notes.Add("완료 후 다시 확인 횟수를 허용 범위(0~10회)로 조정했습니다.");
        }

        return notes;
    }

    public static UpdatePolicy Default { get; } = new();
}
