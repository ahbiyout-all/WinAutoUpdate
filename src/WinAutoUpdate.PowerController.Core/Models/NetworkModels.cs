using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinAutoUpdate.PowerController.Core.Models;

/// <summary>
/// TCP 9988 / UDP 9985·9986에서 주고받는 공통 봉투입니다.
/// 알 수 없는 필드는 JsonExtensionData에 보존해 재서명 시 유실되지 않게 합니다.
/// </summary>
public sealed class CommandEnvelope
{
    [JsonPropertyName("action")] public string Action { get; set; } = "";
    [JsonPropertyName("request_id")] public string? RequestId { get; set; }
    [JsonPropertyName("target_ip")] public string? TargetIp { get; set; }
    [JsonPropertyName("reply_to")] public string? ReplyTo { get; set; }
    [JsonPropertyName("auth_token")] public string? AuthToken { get; set; }
    [JsonPropertyName("master_key")] public string? MasterKey { get; set; }
    [JsonPropertyName("signature")] public string? Signature { get; set; }
    [JsonPropertyName("success")] public bool Success { get; set; }
    [JsonPropertyName("message")] public string? Message { get; set; }
    [JsonPropertyName("ignored")] public bool? Ignored { get; set; }
    [JsonPropertyName("duplicate")] public bool? Duplicate { get; set; }
    [JsonPropertyName("cached")] public bool? Cached { get; set; }
    [JsonPropertyName("ack_confirmed")] public bool? AckConfirmed { get; set; }
    [JsonPropertyName("latency_ms")] public int? LatencyMs { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; } = new();

    public string? GetString(string key)
    {
        if (Extra.TryGetValue(key, out var element))
        {
            return element.ValueKind switch
            {
                JsonValueKind.String => element.GetString(),
                JsonValueKind.Null => null,
                _ => element.GetRawText()
            };
        }
        return null;
    }

    public T? Get<T>(string key)
    {
        if (!Extra.TryGetValue(key, out var element) || element.ValueKind == JsonValueKind.Null)
            return default;
        return element.Deserialize<T>(PowerJson.Options);
    }

    public void Set(string key, object? value)
    {
        if (value is null) { Extra[key] = JsonDocument.Parse("null").RootElement.Clone(); return; }
        var json = JsonSerializer.Serialize(value, PowerJson.Options);
        Extra[key] = JsonDocument.Parse(json).RootElement.Clone();
    }

    public CommandEnvelope Clone() => PowerJson.Deserialize<CommandEnvelope>(PowerJson.Serialize(this)) ?? new();
}

/// <summary>비콘 페이로드. 필드명은 기존 프로토콜과 동일합니다.</summary>
public sealed class BeaconPacket
{
    [JsonPropertyName("type")] public string Type { get; set; } = "client_sync_poll";
    [JsonPropertyName("protocol_version")] public string ProtocolVersion { get; set; } = PowerControllerConstants.ProtocolVersion;
    [JsonPropertyName("client_ip")] public string ClientIp { get; set; } = "";
    [JsonPropertyName("hostname")] public string Hostname { get; set; } = "";
    [JsonPropertyName("mac")] public string Mac { get; set; } = "";
    [JsonPropertyName("bypass_port")] public int BypassPort { get; set; } = PowerControllerConstants.BypassReceivePort;
    [JsonPropertyName("boot_id")] public string BootId { get; set; } = "";
    [JsonPropertyName("seq")] public long Seq { get; set; }
    [JsonPropertyName("has_token")] public bool HasToken { get; set; }
    [JsonPropertyName("receiver_enabled")] public bool ReceiverEnabled { get; set; }
    [JsonPropertyName("rules_count")] public int RulesCount { get; set; }
    [JsonPropertyName("timer_running")] public bool TimerRunning { get; set; }
    [JsonPropertyName("timer_paused")] public bool TimerPaused { get; set; }
    [JsonPropertyName("remaining_seconds")] public int RemainingSeconds { get; set; }
    [JsonPropertyName("active_mode")] public string ActiveMode { get; set; } = "";
    [JsonPropertyName("signature")] public string? Signature { get; set; }
}

/// <summary>전송 결과. 전달됐으나 ACK 미확인인 경우 Success=true, AckConfirmed=false입니다.</summary>
public sealed class SendResult
{
    public bool Success { get; init; }
    public bool AckConfirmed { get; init; }
    public string Message { get; init; } = "";
    public int LatencyMs { get; init; }
    public CommandEnvelope? Response { get; init; }
    public bool Cached { get; init; }
    public bool Duplicate { get; init; }

    public static SendResult Confirmed(CommandEnvelope response, int latencyMs) => new()
    {
        Success = response.Success,
        AckConfirmed = true,
        Message = response.Message ?? "",
        LatencyMs = latencyMs,
        Response = response
    };

    public static SendResult Unconfirmed(string reason, int latencyMs) => new()
    {
        Success = true,
        AckConfirmed = false,
        Message = $"Delivered via TCP 9988 ({reason}); not resent to avoid duplicate execution",
        LatencyMs = latencyMs
    };

    public static SendResult Failed(string message, int latencyMs) => new()
    {
        Success = false,
        AckConfirmed = false,
        Message = message,
        LatencyMs = latencyMs
    };
}
