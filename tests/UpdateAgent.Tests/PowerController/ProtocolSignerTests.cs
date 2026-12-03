using System.Text.Json;
using WinAutoUpdate.PowerController.Core;
using WinAutoUpdate.PowerController.Core.Security;

namespace UpdateAgent.Tests.PowerController;

public class ProtocolSignerTests
{
    [Fact]
    public void CanonicalJsonAndHmac_MatchPythonFallback()
    {
        var payload = new Dictionary<string, object?>
        {
            ["b"] = 1,
            ["가"] = "한글",
            ["a"] = new[] { 1, 2 }
        };

        var canonical = ProtocolSigner.CanonicalJson(payload);

        Assert.Equal("{\"a\": [1, 2], \"b\": 1, \"가\": \"한글\"}", canonical);
        Assert.Equal("6274b63917757566bd770fcafdcda13d15885dd2a8e31cdcea3acfc6f83a356d",
            ProtocolSigner.GenerateHmac(canonical));
        Assert.True(ProtocolSigner.Verify(canonical, ProtocolSigner.GenerateHmac(canonical)));
        Assert.False(ProtocolSigner.Verify(canonical + " ", ProtocolSigner.GenerateHmac(canonical)));
    }

    [Fact]
    public void CanonicalJson_MatchesPythonFloatReprAndCodePointOrder()
    {
        // Python json.dumps(sort_keys=True, ensure_ascii=False) 계산값(3차 감사).
        var cases = new (Dictionary<string, object?> Payload, string Canonical, string Hmac)[]
        {
            (new() { ["v"] = 1.0 }, "{\"v\": 1.0}",
                "76172524122c6c46ecfd21e3b341cfe6bc16d2b745280b3326a72e212597f13f"),
            (new() { ["v"] = 1e-7 }, "{\"v\": 1e-07}",
                "be22a987cc09bdef6ea50c787396f053748b133f758e25f89f7fd9958d265a2e"),
            (new() { ["v"] = 1e20 }, "{\"v\": 1e+20}",
                "b6415261a44a52f347a57d0ac76f832080a618f77aa31707b85c8b22ebcb6edb"),
            (new() { ["v"] = -0.0 }, "{\"v\": -0.0}",
                "48fdf982c19c885e93b28273cb1722d5386e73ec7b4902a0e33dc7a108338b08"),
            (new() { ["😀"] = 1, ["유"] = 2, ["\uE000"] = 3 }, "{\"유\": 2, \"\uE000\": 3, \"😀\": 1}",
                "61f0cc35421aee729608da4e49aedb73b27cef6fa0bc6bb3100734d70ce8e552")
        };

        foreach (var (payload, canonical, hmac) in cases)
        {
            var actual = ProtocolSigner.CanonicalJson(payload);
            Assert.Equal(canonical, actual);
            Assert.Equal(hmac, ProtocolSigner.GenerateHmac(actual));
        }
    }

    [Fact]
    public void Seal_RejectsTamperingAndRoundTrips()
    {
        const string plain = "{\"action\":\"register_schedule\",\"label\":\"하교 종료\"}";
        var sealedText = ProtocolSigner.Seal(plain);

        Assert.NotEqual(plain, sealedText);
        Assert.Equal(plain, ProtocolSigner.Unseal(sealedText));

        var bytes = Convert.FromBase64String(sealedText);
        bytes[^1] ^= 0x01;
        Assert.Null(ProtocolSigner.Unseal(Convert.ToBase64String(bytes)));
    }

    [Fact]
    public void TryParseComplete_WaitsForWholeObject()
    {
        const string json = "{\"action\":\"query_status\",\"request_id\":\"req-1\"}";
        Assert.False(PowerJson.TryParseComplete(json[..20], out _));

        Assert.True(PowerJson.TryParseComplete(json, out var document));
        using (document)
        {
            Assert.Equal("query_status", document!.RootElement.GetProperty("action").GetString());
        }

        Assert.False(PowerJson.TryParseComplete("[1,2,3]", out _));
    }
}
