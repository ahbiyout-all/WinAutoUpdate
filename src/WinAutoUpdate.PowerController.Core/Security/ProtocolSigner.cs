using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WinAutoUpdate.PowerController.Core.Security;

/// <summary>
/// ScheduleCrypto의 파이썬 폴백과 바이트 단위로 동일한 HMAC·봉투 암호 구현입니다.
/// 정규화는 json.dumps(sort_keys=True, ensure_ascii=False)와 동일하게 구분자에 공백을 사용합니다.
/// </summary>
public static class ProtocolSigner
{
    public static string CanonicalJson(object payload)
    {
        var node = JsonSerializer.SerializeToNode(payload, PowerJson.CanonicalOptions);
        var sb = new StringBuilder();
        WriteCanonical(node, sb);
        return sb.ToString();
    }

    public static string ComputeSha256(string data)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(data)));

    public static string GenerateHmac(string data, string? key = null)
    {
        var bytes = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(key ?? PowerControllerConstants.ProtocolSigningKey),
            Encoding.UTF8.GetBytes(data));
        return Convert.ToHexStringLower(bytes);
    }

    public static bool Verify(string data, string signature, string? key = null)
    {
        if (string.IsNullOrWhiteSpace(signature) || signature.Length != 64) return false;
        var expected = GenerateHmac(data, key);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(signature.ToLowerInvariant()));
    }

    public static string SignEnvelope(IDictionary<string, object?> envelope, string? key = null)
    {
        var copy = envelope.Where(kv => kv.Key != "signature")
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        return GenerateHmac(CanonicalJson(copy), key);
    }

    /// <summary>[16B salt][32B HMAC][XOR cipher] 봉투를 Base64로 인코딩합니다.</summary>
    public static string Seal(string plaintext, string? key = null)
    {
        var keyBytes = Encoding.UTF8.GetBytes(key ?? PowerControllerConstants.ProtocolSigningKey);
        var plain = Encoding.UTF8.GetBytes(plaintext);
        var salt = RandomNumberGenerator.GetBytes(16);
        var tag = HMACSHA256.HashData(keyBytes, plain);
        var encrypted = new byte[plain.Length];
        uint counter = 1;
        var offset = 0;
        while (offset < plain.Length)
        {
            var input = new byte[keyBytes.Length + 16 + 4];
            keyBytes.CopyTo(input, 0);
            salt.CopyTo(input, keyBytes.Length);
            BitConverter.GetBytes(counter++).CopyTo(input, keyBytes.Length + 16); // little-endian on Windows/x64
            var stream = SHA256.HashData(input);
            for (var i = 0; i < stream.Length && offset < plain.Length; i++, offset++)
                encrypted[offset] = (byte)(plain[offset] ^ stream[i]);
        }
        return Convert.ToBase64String([.. salt, .. tag, .. encrypted]);
    }

    public static string? Unseal(string envelopeBase64, string? key = null)
    {
        try
        {
            var raw = Convert.FromBase64String(envelopeBase64);
            if (raw.Length < 48) return null;
            var keyBytes = Encoding.UTF8.GetBytes(key ?? PowerControllerConstants.ProtocolSigningKey);
            var salt = raw.AsSpan(0, 16).ToArray();
            var tag = raw.AsSpan(16, 32).ToArray();
            var cipher = raw.AsSpan(48).ToArray();
            var plain = new byte[cipher.Length];
            uint counter = 1;
            var offset = 0;
            while (offset < cipher.Length)
            {
                var input = new byte[keyBytes.Length + 16 + 4];
                keyBytes.CopyTo(input, 0);
                salt.CopyTo(input, keyBytes.Length);
                BitConverter.GetBytes(counter++).CopyTo(input, keyBytes.Length + 16);
                var stream = SHA256.HashData(input);
                for (var i = 0; i < stream.Length && offset < cipher.Length; i++, offset++)
                    plain[offset] = (byte)(cipher[offset] ^ stream[i]);
            }
            if (!CryptographicOperations.FixedTimeEquals(tag, HMACSHA256.HashData(keyBytes, plain))) return null;
            return Encoding.UTF8.GetString(plain);
        }
        catch (FormatException) { return null; }
    }

    private static void WriteCanonical(JsonNode? node, StringBuilder sb)
    {
        switch (node)
        {
            case null:
                sb.Append("null");
                break;
            case JsonObject obj:
                sb.Append('{');
                var first = true;
                foreach (var kv in obj.OrderBy(k => k.Key, StringComparer.Ordinal))
                {
                    if (!first) sb.Append(", ");
                    first = false;
                    WriteString(kv.Key, sb);
                    sb.Append(": ");
                    WriteCanonical(kv.Value?.DeepClone(), sb);
                }
                sb.Append('}');
                break;
            case JsonArray array:
                sb.Append('[');
                for (var i = 0; i < array.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    WriteCanonical(array[i]?.DeepClone(), sb);
                }
                sb.Append(']');
                break;
            case JsonValue value:
                WriteValue(value, sb);
                break;
            default:
                sb.Append("null");
                break;
        }
    }

    private static void WriteValue(JsonValue value, StringBuilder sb)
    {
        var element = value.GetValue<JsonElement>();
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                WriteString(element.GetString() ?? "", sb);
                break;
            case JsonValueKind.True: sb.Append("true"); break;
            case JsonValueKind.False: sb.Append("false"); break;
            case JsonValueKind.Null: sb.Append("null"); break;
            default: sb.Append(element.GetRawText()); break;
        }
    }

    private static void WriteString(string text, StringBuilder sb)
    {
        sb.Append('"');
        foreach (var c in text)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }
}
