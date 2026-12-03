using System.Globalization;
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
        // System.Text.Json은 double 1.0을 "1"로 쓴다. Python은 "1.0"을 쓰므로 HMAC이 달라진다.
        // double/float를 Python 표기 원문을 가진 JsonElement로 바꿔 정규화 전에 보존한다.
        var node = JsonSerializer.SerializeToNode(NormalizeNumbers(payload), PowerJson.CanonicalOptions);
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
                // Python sort_keys=True는 UTF-16 코드 단위가 아닌 유니코드 코드 포인트 순서다.
                foreach (var kv in obj.OrderBy(k => k.Key, CodePointComparer.Instance))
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
            case JsonValueKind.Number:
                var raw = element.GetRawText();
                // 정수는 원문을 그대로 유지한다(Python int는 임의 정밀도).
                if (raw.IndexOfAny(['.', 'e', 'E']) < 0) sb.Append(raw);
                else sb.Append(PythonFloat(raw));
                break;
            default: sb.Append(element.GetRawText()); break;
        }
    }

    private static object? NormalizeNumbers(object? value)
    {
        switch (value)
        {
            case double number:
                return FloatElement(number.ToString("R", CultureInfo.InvariantCulture));
            case float number:
                return FloatElement(number.ToString("R", CultureInfo.InvariantCulture));
            case IDictionary<string, object?> dictionary:
                return dictionary.ToDictionary(kv => kv.Key, kv => NormalizeNumbers(kv.Value));
            case IEnumerable<object?> sequence:
                return sequence.Select(NormalizeNumbers).ToList();
            default:
                return value;
        }
    }

    private static JsonElement FloatElement(string raw)
    {
        using var document = JsonDocument.Parse(PythonFloat(raw));
        return document.RootElement.Clone();
    }

    /// <summary>
    /// Python float.__repr__ 규칙: 소수점이 없는 정수형.float은 ".0"을 붙이고,
    /// 지수는 소문자 e·부호·최소 2자리로 표기한다(json.loads 후 json.dumps와 동일).
    /// </summary>
    private static string PythonFloat(string raw)
    {
        var number = double.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture);
        var text = number.ToString("R", CultureInfo.InvariantCulture).Replace('E', 'e');
        var exponent = text.IndexOf('e');
        if (exponent >= 0)
        {
            var digits = text.AsSpan(exponent + 1);
            if (digits.Length > 0 && (digits[0] == '+' || digits[0] == '-')) digits = digits[1..];
            if (digits.Length == 1) text = text.Insert(exponent + 2, "0");
        }
        else if (text.IndexOf('.') < 0)
        {
            text += ".0";
        }
        return text;
    }

    /// <summary>문자열을 유니코드 스칼라(코드 포인트) 기준으로 비교한다.</summary>
    private sealed class CodePointComparer : IComparer<string>
    {
        public static readonly CodePointComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;

            var left = x.EnumerateRunes().ToArray();
            var right = y.EnumerateRunes().ToArray();
            for (var i = 0; i < Math.Min(left.Length, right.Length); i++)
            {
                var difference = left[i].Value.CompareTo(right[i].Value);
                if (difference != 0) return difference;
            }
            return left.Length.CompareTo(right.Length);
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
