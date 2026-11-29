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
