namespace UpdateAgent.Shared.Models;

/// <summary>
/// 학생용 상태 앱의 '업데이트 설정'에서 미리 정해 두는 옵션.
/// 서비스는 이 값 중 허용된 필드만 서버 명령으로 캐시된 정책에 덮어쓴다. v0.1.56부터 기능 업데이트도
/// 학생이 명시적으로 선택할 수 있다(기본 꺼짐). Maestro 확인 요구·로그온 일시중지는 계속 보호한다.
/// </summary>
public sealed record ManualUpdateOptions
{
    /// <summary>화면에서 선택한 프리셋 ID. 기록용이며 정책 결정에는 사용하지 않는다.</summary>
    public string? PresetId { get; init; }

    public bool IncludeSecurity { get; init; } = true;
    public bool IncludeCritical { get; init; } = true;
    public bool IncludeImportant { get; init; } = true;
    public bool IncludeOptional { get; init; }
    public bool IncludeDrivers { get; init; }
    public bool IncludeDefinitionUpdates { get; init; }

    /// <summary>기능 업데이트(OS 업그레이드) 포함 여부. 학생이 명시적으로 켜야 적용된다.</summary>
    public bool IncludeFeatureUpdates { get; init; }

    /// <summary>"최신 업데이트 제공 즉시 받기" 포함 여부. 학생이 명시적으로 켜야 적용된다.</summary>
    public bool GetLatestUpdatesImmediately { get; init; }

    /// <summary>다른 Microsoft 제품 업데이트 받기 포함 여부. 학생이 명시적으로 켜야 적용된다.</summary>
    public bool ReceiveOtherMicrosoftProductUpdates { get; init; }

    /// <summary>전체화면 진행 오버레이 사용 여부. Server Core에서는 강제로 꺼진다.</summary>
    public bool OverlayEnabled { get; init; } = true;

    /// <summary>
    /// 업데이트 중 화면 표시 방식. <see cref="OverlayEnabled"/>가 false거나 캐시된 서버 정책이
    /// 허용하지 않으면 <see cref="OverlayMode.Hidden"/>으로 정규화된다.
    /// </summary>
    public OverlayMode OverlayMode { get; init; } = OverlayMode.FullOverlay;

    /// <summary>true면 자동 재부팅을 하지 않는다.</summary>
    public bool PreventAutomaticReboot { get; init; }

    /// <summary>최대 자동 재부팅 횟수. 0~10으로 제한한다.</summary>
    public int MaxRebootCount { get; init; } = 5;

    /// <summary>
    /// 업데이트가 모두 끝난 뒤 자동 재부팅하고 다시 업데이트를 확인할지 여부.
    /// 새 업데이트가 없으면 반복을 멈춘다.
    /// </summary>
    public bool RecheckAfterReboot { get; init; }

    /// <summary>완료 후 다시 확인할 최대 횟수. 0~10으로 제한한다.</summary>
    public int MaxRecheckCount { get; init; } = DefaultMaxRecheckCount;

    /// <summary>재확인 횟수 기본값.</summary>
    public const int DefaultMaxRecheckCount = 3;

    /// <summary>
    /// 컴퓨터 복구 프로그램(Maestro) 사용 확인 여부. true면 업데이트 시작 시 복원 보호 해제
    /// 확인을 요구하고, false면 이 PC는 복구 프로그램을 사용하지 않는 것으로 보고 확인을 생략한다.
    /// </summary>
    public bool CheckRecoveryProgram { get; init; } = true;

    /// <summary>하나 이상의 업데이트 범위가 선택되었는지. 아무것도 고르지 않은 작업은 시작하지 않는다.</summary>
    public bool HasAnyUpdateCategory =>
        IncludeSecurity || IncludeCritical || IncludeImportant ||
        IncludeOptional || IncludeDrivers || IncludeDefinitionUpdates ||
        IncludeFeatureUpdates || GetLatestUpdatesImmediately;

    /// <summary>프리셋 ID에 해당하는 옵션을 반환한다. 알 수 없는 ID는 표준값을 사용한다.</summary>
    public static ManualUpdateOptions FromPreset(string? presetId, OsInfo? os = null)
    {
        var preset = UpdatePolicyPresets.Get(presetId, os);
        return FromPolicy(
            preset ?? UpdatePolicy.Default,
            preset is null ? UpdatePolicyPresets.Custom : presetId,
            os);
    }

    /// <summary>정책에서 학생이 조정할 수 있는 필드만 옵션으로 만든다.</summary>
    public static ManualUpdateOptions FromPolicy(UpdatePolicy policy, string? presetId = null, OsInfo? os = null)
    {
        var sanitized = policy.SanitizeFor(os);
        return new ManualUpdateOptions
        {
            PresetId = presetId ?? UpdatePolicyPresets.Custom,
            IncludeSecurity = sanitized.IncludeSecurity,
            IncludeCritical = sanitized.IncludeCritical,
            IncludeImportant = sanitized.IncludeImportant,
            IncludeOptional = sanitized.IncludeOptional,
            IncludeDrivers = sanitized.IncludeDrivers,
            IncludeDefinitionUpdates = sanitized.IncludeDefinitionUpdates,
            IncludeFeatureUpdates = sanitized.IncludeFeatureUpdates,
            GetLatestUpdatesImmediately = sanitized.GetLatestUpdatesImmediately,
            ReceiveOtherMicrosoftProductUpdates = sanitized.ReceiveOtherMicrosoftProductUpdates,
            OverlayEnabled = sanitized.OverlayEnabled,
            OverlayMode = sanitized.OverlayEnabled &&
                          sanitized.OverlayMode != global::UpdateAgent.Shared.Models.OverlayMode.Hidden
                ? sanitized.OverlayMode
                : global::UpdateAgent.Shared.Models.OverlayMode.Hidden,
            PreventAutomaticReboot = sanitized.RebootPolicy == RebootPolicy.Never,
            MaxRebootCount = Clamp(sanitized.MaxRebootCount),
            RecheckAfterReboot = sanitized.RecheckAfterReboot,
            MaxRecheckCount = sanitized.RecheckAfterReboot
                ? Clamp(sanitized.MaxRecheckCount)
                : DefaultMaxRecheckCount,
        };
    }

    /// <summary>
    /// 서버 명령으로 캐시된 정책에 학생 선택 옵션을 반영한다. 학생은 서버 정책이 허용한 범위에서
    /// 항목을 줄이거나 자동 재부팅을 꺼 갈 수 있다. 기능 업데이트는 v0.1.56부터 학생이
    /// 명시적으로 선택하면 적용되며, Maestro 확인 요구·오버레이는 계속 보호한다.
    /// </summary>
    public UpdatePolicy ApplyTo(UpdatePolicy basePolicy, OsInfo? os = null)
    {
        var baseline = basePolicy.SanitizeFor(os);
        var limited = LimitTo(baseline, os);
        return baseline with
        {
            IncludeSecurity = limited.IncludeSecurity,
            IncludeCritical = limited.IncludeCritical,
            IncludeImportant = limited.IncludeImportant,
            IncludeOptional = limited.IncludeOptional,
            IncludeDrivers = limited.IncludeDrivers,
            IncludeDefinitionUpdates = limited.IncludeDefinitionUpdates,
            IncludeFeatureUpdates = limited.IncludeFeatureUpdates,
            GetLatestUpdatesImmediately = limited.GetLatestUpdatesImmediately,
            ReceiveOtherMicrosoftProductUpdates = limited.ReceiveOtherMicrosoftProductUpdates,
            RebootPolicy = limited.PreventAutomaticReboot ? RebootPolicy.Never : RebootPolicy.Auto,
            MaxRebootCount = limited.MaxRebootCount,
            RecheckAfterReboot = limited.RecheckAfterReboot,
            MaxRecheckCount = limited.MaxRecheckCount,
            OverlayEnabled = limited.OverlayEnabled,
            OverlayMode = limited.OverlayEnabled
                ? limited.OverlayMode
                : global::UpdateAgent.Shared.Models.OverlayMode.Hidden,
        };
    }

    /// <summary>학생 선택값을 서버 명령으로 캐시된 정책 상한으로 제한한다(서비스 적용 경로).</summary>
    public ManualUpdateOptions LimitTo(UpdatePolicy policy, OsInfo? os = null)
    {
        var allowed = policy.SanitizeFor(os);
        var overlayAllowed = allowed.OverlayEnabled && OverlayEnabled &&
                             allowed.OverlayMode != global::UpdateAgent.Shared.Models.OverlayMode.Hidden;
        // 재확인은 추가 재부팅을 수반하므로 서버가 자동 재부팅을 금지했거나
        // 재부팅 상한이 0이면 허용하지 않는다. 학생이 "자동 재부팅 안 함"을 골라도 마찬가지다.
        var recheckAllowed = allowed.RebootPolicy != RebootPolicy.Never &&
                             allowed.MaxRebootCount > 0 &&
                             !PreventAutomaticReboot;
        var recheckLimit = Clamp(allowed.MaxRecheckCount);
        var recheckRequested = recheckAllowed && RecheckAfterReboot && recheckLimit > 0;
        return new ManualUpdateOptions
        {
            PresetId = PresetId,
            IncludeSecurity = allowed.IncludeSecurity && IncludeSecurity,
            IncludeCritical = allowed.IncludeCritical && IncludeCritical,
            IncludeImportant = allowed.IncludeImportant && IncludeImportant,
            IncludeOptional = allowed.IncludeOptional && IncludeOptional,
            IncludeDrivers = allowed.IncludeDrivers && IncludeDrivers,
            IncludeDefinitionUpdates = allowed.IncludeDefinitionUpdates && IncludeDefinitionUpdates,
            // 기능 업데이트는 교사 정책의 기본값과 무관하게 학생이 이번 작업에서 명시적으로 선택하면 적용한다.
            IncludeFeatureUpdates = IncludeFeatureUpdates,
            // 최신 업데이트 즉시 받기도 기능 업데이트와 같이 학생의 명시적 선택을 적용한다.
            GetLatestUpdatesImmediately = GetLatestUpdatesImmediately,
            // 다른 Microsoft 제품 업데이트 받기도 학생의 명시적 선택을 적용한다.
            ReceiveOtherMicrosoftProductUpdates = ReceiveOtherMicrosoftProductUpdates,
            OverlayEnabled = overlayAllowed,
            OverlayMode = overlayAllowed ? OverlayMode : global::UpdateAgent.Shared.Models.OverlayMode.Hidden,
            PreventAutomaticReboot = allowed.RebootPolicy == RebootPolicy.Never || PreventAutomaticReboot,
            MaxRebootCount = Math.Min(Clamp(allowed.MaxRebootCount), Clamp(MaxRebootCount)),
            RecheckAfterReboot = recheckRequested,
            MaxRecheckCount = recheckRequested
                ? Math.Min(recheckLimit, Clamp(MaxRecheckCount))
                : 0,
            CheckRecoveryProgram = CheckRecoveryProgram,
        };
    }

    internal static int Clamp(int value) => Math.Clamp(value, 0, 10);
}
