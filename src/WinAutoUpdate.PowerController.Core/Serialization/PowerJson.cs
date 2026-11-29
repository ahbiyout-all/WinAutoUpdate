using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinAutoUpdate.PowerController.Core;

/// <summary>전원 제어 모듈 공통 JSON 설정(와이어 필드명은 snake_case 유지).</summary>
public static class PowerJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    /// <summary>서명 정규화용: python json.dumps처럼 null 필드도 유지합니다.</summary>
    public static readonly JsonSerializerOptions CanonicalOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string json)
    {
        try { return JsonSerializer.Deserialize<T>(json, Options); }
        catch (JsonException) { return default; }
    }

    /// <summary>증분 파싱: 청크가 쪼개져 와도 완전한 JSON 객체가 되는 순간 반환합니다.</summary>
    public static bool TryParseComplete(string buffer, out JsonDocument? document)
    {
        document = null;
        var trimmed = buffer.TrimStart();
        if (!trimmed.StartsWith('{')) return false;
        try
        {
            document = JsonDocument.Parse(trimmed);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
