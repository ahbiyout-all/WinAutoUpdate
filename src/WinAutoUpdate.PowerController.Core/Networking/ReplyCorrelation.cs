using WinAutoUpdate.PowerController.Core.Models;

namespace WinAutoUpdate.PowerController.Core.Networking;

/// <summary>
/// UDP 회신 검증. 송신기가 항상 주입하는 request_id/target_ip는 누락도 거부하고,
/// 대기 요청에 action이 있으면 reply_to까지 정확히 일치해야 합니다(11회 감사).
/// </summary>
public static class ReplyCorrelation
{
    public static bool Matches(CommandEnvelope? response, string ip, string requestId, string? action)
    {
        if (response is null || response.Ignored == true) return false;
        if (string.IsNullOrWhiteSpace(response.RequestId) || response.RequestId != requestId) return false;
        if (string.IsNullOrWhiteSpace(response.TargetIp) || !string.Equals(response.TargetIp, ip, StringComparison.Ordinal)) return false;
        if (!string.IsNullOrWhiteSpace(action) && response.ReplyTo != action) return false;
        return response.Extra.ContainsKey("success") || !string.IsNullOrWhiteSpace(response.ReplyTo);
    }
}
