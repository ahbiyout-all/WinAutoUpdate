namespace WinAutoUpdate.PowerController.Core;

/// <summary>WinAutoUpdate 전원 제어 모듈의 이름·포트·타임아웃 상수.</summary>
public static class PowerControllerConstants
{
    public const string ProductName = "WinAutoUpdate Power Controller";
    public const string ComponentName = "WinAutoUpdatePowerController";
    public const string ProtocolVersion = "2.9.2";

    public const int CommandPort = 9988;
    public const int BypassReceivePort = 9985;
    public const int BeaconHubPort = 9986;
    public const int MaxAckBytes = 65536;

    public const int RequestLedgerTtlSeconds = 600;
    public const double BeaconTtlSeconds = 90;
    public const double HubFallbackWaitSeconds = 0.35;
    public const double DefaultTcpTimeoutSeconds = 1.1;
    public const double StatusTcpTimeoutSeconds = 0.9;
    public const double DefaultUdpTimeoutSeconds = 2.0;
    public const double InFlightWaitSeconds = 5.0;

    // 와이어 호환을 유지하는 프로토콜 키/값입니다. 제품명만 WinAutoUpdate로 브랜딩했습니다.
    public const string ProtocolSigningKey = "PowerController_v2.9.1_Enterprise_SecKey_2026";
    public const string DefaultMasterRecoveryKey = "PowerRescue#2026!Admin";

    public const string RulesFileName = "winautoupdate.power.rules.json";
    public const string SettingsFileName = "winautoupdate.power.settings.json";
    public const string PresetsFileName = "winautoupdate.power.presets.json";
    public const string HistoryFileName = "winautoupdate.power.history.log";
    public const string GroupsFileName = "winautoupdate.network.groups.json";

    public static readonly string[] MutatingActions =
    [
        "register_schedule", "immediate_power", "clear_schedules",
        "set_token", "emergency_reset_token"
    ];

    public static readonly string[] KnownActions =
    [
        .. MutatingActions,
        "query_status", "verify_token", "query_token"
    ];

    public static bool IsMutating(string action) => MutatingActions.Contains(action);
}
