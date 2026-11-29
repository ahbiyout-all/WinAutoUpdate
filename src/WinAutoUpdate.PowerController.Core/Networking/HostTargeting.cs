using System.Net;
using System.Net.Sockets;

namespace WinAutoUpdate.PowerController.Core.Networking;

/// <summary>_is_payload_for_this_host의 C# 이식. 와일드카드·루프백·호스트명·NIC IPv4를 허용합니다.</summary>
public static class HostTargeting
{
    private static readonly string[] Wildcards = ["", "*", "all", "255.255.255.255"];

    public static bool IsForThisHost(string? targetIp)
    {
        var value = (targetIp ?? "").Trim();
        if (Wildcards.Contains(value, StringComparer.OrdinalIgnoreCase)) return true;
        if (IPAddress.TryParse(value, out var parsed))
        {
            if (IPAddress.IsLoopback(parsed)) return true;
            return GetLocalAddresses().Any(a => a.Equals(parsed));
        }

        var host = Dns.GetHostEntryAsync(Dns.GetHostName()).GetAwaiter().GetResult();
        if (string.Equals(value, host.HostName, StringComparison.OrdinalIgnoreCase)) return true;
        if (host.Aliases.Any(a => string.Equals(a, value, StringComparison.OrdinalIgnoreCase))) return true;
        return host.AddressList.Any(a => a.AddressFamily == AddressFamily.InterNetwork && a.ToString() == value);
    }

    public static IEnumerable<IPAddress> GetLocalAddresses()
    {
        var host = Dns.GetHostEntryAsync(Dns.GetHostName()).GetAwaiter().GetResult();
        return host.AddressList.Where(a => a.AddressFamily == AddressFamily.InterNetwork);
    }

    public static string GetPrimaryIPv4()
    {
        try
        {
            using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            probe.Connect(new IPEndPoint(IPAddress.Parse("8.8.8.8"), 80));
            return ((IPEndPoint)probe.LocalEndPoint!).Address.ToString();
        }
        catch { return "127.0.0.1"; }
    }

    public static string GetMacAddress()
    {
        foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
        {
            var mac = nic.GetPhysicalAddress().ToString();
            if (nic.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up && mac.Length >= 12)
                return string.Join(":", Enumerable.Range(0, mac.Length / 2).Select(i => mac.Substring(i * 2, 2)));
        }
        return "";
    }
}
