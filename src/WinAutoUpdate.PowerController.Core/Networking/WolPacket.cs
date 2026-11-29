using System.Net;
using System.Net.Sockets;

namespace WinAutoUpdate.PowerController.Core.Networking;

/// <summary>102바이트 WOL 매직 패킷과 다중 목적지 전송(포트 9/7, 지연 250ms).</summary>
public static class WolPacket
{
    public const int PacketSize = 102;

    public static byte[] Build(string macAddress)
    {
        var hex = new string((macAddress ?? "").Where(c => Uri.IsHexDigit(c)).ToArray());
        if (hex.Length != 12) throw new ArgumentException("MAC address must contain 12 hex digits", nameof(macAddress));

        var packet = new byte[PacketSize];
        for (var i = 0; i < 6; i++) packet[i] = 0xFF;
        var mac = Convert.FromHexString(hex);
        for (var i = 0; i < 16; i++)
            Array.Copy(mac, 0, packet, 6 + i * 6, 6);
        return packet;
    }

    public static async Task<int> SendAsync(string macAddress, string targetIp, int staggerMs = 250, CancellationToken ct = default)
    {
        var packet = Build(macAddress);
        var destinations = new List<IPEndPoint>
        {
            new(IPAddress.Broadcast, 9),
            new(IPAddress.Broadcast, 7),
            new(IPAddress.Parse(targetIp), 9)
        };
        var sent = 0;
        using var udp = new UdpClient { EnableBroadcast = true };
        foreach (var destination in destinations)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                await udp.SendAsync(packet, destination, ct);
                sent++;
                if (staggerMs > 0) await Task.Delay(staggerMs, ct);
            }
            catch (SocketException) { /* 네트워크별 브로드캐스트 차단은 무시 */ }
        }
        return sent;
    }
}
