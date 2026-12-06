using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Options;
using UpdateAgent.LabManager.Configuration;

namespace UpdateAgent.LabManager.Services;

public sealed record WakeResult
{
    public required string MacAddress { get; init; }
    public bool Sent { get; init; }
    public string Message { get; init; } = "";
}

/// <summary>Wake-on-LAN 매직 패킷 전송. 같은 서브넷의 학생 PC에만 유효하다.</summary>
public sealed class WakeOnLanService
{
    private readonly IOptionsMonitor<LabManagerOptions> _options;
    private readonly ILogger<WakeOnLanService> _logger;

    public WakeOnLanService(IOptionsMonitor<LabManagerOptions> options, ILogger<WakeOnLanService> logger)
    {
        _options = options;
        _logger = logger;
    }

    public async Task<IReadOnlyList<WakeResult>> WakeAsync(
        IEnumerable<string> macAddresses,
        string? ipAddress,
        CancellationToken cancellationToken = default,
        CancellationToken deadlineToken = default)
    {
        var options = _options.CurrentValue;
        var repeatCount = Math.Clamp(options.WakeRepeatCount, 1, 10);
        var results = new List<WakeResult>();

        // 호출 전체에 제한시간을 둔다. 실패 반복이 요청을 오래 붙잡지 않는다.
        // deadlineToken(예: 명단 전체 제한)은 호출자 취소와 구분해 부분 결과를 돌려준다.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadlineToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var sendToken = deadline.Token;

        var wakePorts = (options.WakePorts ?? [])
            .Where(port => port is >= 1 and <= 65535)
            .Distinct()
            .Take(4)
            .ToArray();
        if (wakePorts.Length == 0) wakePorts = [9];

        var targets = wakePorts
            .Select(port => new IPEndPoint(IPAddress.Broadcast, port))
            .ToList();

        // 같은 /24 서브넷의 지향 브로드캐스트도 함께 보낸다.
        if (IPAddress.TryParse(ipAddress, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = ip.GetAddressBytes();
            bytes[3] = 255;
            var directed = new IPAddress(bytes);
            foreach (var port in wakePorts)
            {
                targets.Add(new IPEndPoint(directed, port));
            }
        }

        targets = targets.Distinct().ToList();

        using var client = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };

        foreach (var macText in (macAddresses ?? [])
                     .Where(mac => !string.IsNullOrWhiteSpace(mac))
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .Take(32))
        {
            if (!TryParseMac(macText, out var mac))
            {
                results.Add(new WakeResult
                {
                    MacAddress = macText,
                    Sent = false,
                    Message = "MAC 주소 형식이 올바르지 않습니다.",
                });
                continue;
            }

            var packet = BuildMagicPacket(mac);
            var succeeded = new HashSet<IPEndPoint>();
            string message = "";

            for (var repeat = 0; repeat < repeatCount && succeeded.Count < targets.Count; repeat++)
            {
                if (sendToken.IsCancellationRequested)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    message = "전송 제한 시간을 초과했습니다.";
                    break;
                }

                foreach (var target in targets)
                {
                    if (succeeded.Contains(target)) continue;
                    try
                    {
                        await client.SendAsync(packet, target, sendToken);
                        succeeded.Add(target);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        message = ex.Message;
                    }
                }

                if (succeeded.Count < targets.Count && repeat < repeatCount - 1)
                {
                    try
                    {
                        await Task.Delay(150, sendToken);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (OperationCanceledException)
                    {
                        message = "전송 제한 시간을 초과했습니다.";
                        break;
                    }
                }
            }

            var sent = succeeded.Count > 0;
            if (sent)
            {
                message = succeeded.Count == targets.Count
                    ? $"{targets.Count}개 대상으로 매직 패킷을 전송했습니다."
                    : $"{succeeded.Count}/{targets.Count}개 대상으로 매직 패킷을 전송했습니다. 실패 {targets.Count - succeeded.Count}개: {message}";
                _logger.LogInformation(
                    "WoL 전송: {Mac} ({Succeeded}/{Targets} targets)", macText, succeeded.Count, targets.Count);
            }
            else
            {
                _logger.LogWarning("WoL 실패: {Mac} - {Message}", macText, message);
            }

            results.Add(new WakeResult
            {
                MacAddress = macText,
                Sent = sent,
                Message = message,
            });
        }

        return results;
    }

    private static byte[] BuildMagicPacket(byte[] mac)
    {
        var packet = new byte[6 + 16 * mac.Length];
        for (var i = 0; i < 6; i++) packet[i] = 0xFF;
        for (var i = 1; i <= 16; i++)
        {
            Buffer.BlockCopy(mac, 0, packet, i * mac.Length, mac.Length);
        }

        return packet;
    }

    private static bool TryParseMac(string text, out byte[] mac)
    {
        mac = [];
        if (string.IsNullOrWhiteSpace(text)) return false;

        // 12자리 hex가 들어 있기만 하면 통과시키면 "zz11:22:33:44:55:66xx"도 유효한 MAC으로
        // 취급되어 엉뚱한 대상으로 패킷을 보낸다. 구분자는 콜론/하이픈/점/공백만 허용한다.
        if (text.Any(c => !Uri.IsHexDigit(c) && c is not (':' or '-' or '.' or ' ')))
            return false;

        var cleaned = new string(text.Where(Uri.IsHexDigit).ToArray());
        if (cleaned.Length != 12) return false;

        mac = Convert.FromHexString(cleaned);
        // 00:00:00:00:00:00 같은 가짜 MAC은 제외한다.
        return mac.Any(b => b != 0);
    }
}
