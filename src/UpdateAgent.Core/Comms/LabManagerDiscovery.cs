using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using UpdateAgent.Guards;
using UpdateAgent.Shared;

namespace UpdateAgent.Core.Comms;

/// <summary>같은 교실 네트워크에서 찾은 LabManager 서버 한 대.</summary>
public sealed record LabManagerDiscoveryCandidate(
    string BaseUrl,
    IPAddress Address,
    int Port,
    string Version,
    string? PortLabel)
{
    /// <summary>목록에 표시할 이름. 포트 프리셋이 있으면 교실 이름도 함께 보여 준다.</summary>
    public string DisplayName => PortLabel is null
        ? $"{BaseUrl} (v{Version})"
        : $"{BaseUrl} ({PortLabel}, v{Version})";
}

/// <summary>자동 검색 결과와 검색 범위 정보.</summary>
public sealed record LabManagerDiscoveryResult(
    IReadOnlyList<LabManagerDiscoveryCandidate> Candidates,
    int ScannedAddressCount,
    IReadOnlyList<string> SkippedNetworks)
{
    public static LabManagerDiscoveryResult Empty { get; } = new([], 0, []);
}

/// <summary>
/// 에이전트가 같은 서브넷(교실)의 LabManager를 자동으로 찾는다.
/// 배포 스크립트(deploy-agents.ps1 -DiscoverLabManager)와 같은 방식으로
/// 5080-5084 포트의 TCP 연결과 /api/health 응답을 확인한다.
/// </summary>
public static class LabManagerDiscovery
{
    /// <summary>TCP 연결 하나를 기다리는 시간. 응답 없는 PC에서 오래 머물지 않는다.</summary>
    public const int ConnectTimeoutMilliseconds = 400;

    /// <summary>/api/health 응답을 기다리는 시간.</summary>
    public const int HealthTimeoutMilliseconds = 3000;

    /// <summary>한 서브넷에서 검색할 최대 주소 수. /22까지 검색하고 더 큰 망은 건너뛴다.</summary>
    public const int MaxHostsPerSubnet = 1022;

    /// <summary>여러 어댑터를 합쳐 검색할 최대 주소 수.</summary>
    public const int MaxTotalHosts = 1022;

    /// <summary>동시에 시도할 TCP 연결 수.</summary>
    public const int Parallelism = 128;

    private const int MinimumPrefixLength = 16;
    private const int MaximumPrefixLength = 30;

    /// <summary>검색에 사용하는 포트. 명시한 현재 포트가 있으면 가장 먼저 확인한다.</summary>
    public static IReadOnlyList<int> DefaultPorts { get; } =
        LabManagerPortPresets.All.Select(preset => preset.Port).ToArray();

    /// <summary>
    /// 로컬 IPv4 서브넷을 검색해 LabManager 후보를 반환한다.
    /// 기본값은 설치된 컴퓨터가 실제로 통신하는 인터페이스(기본 게이트웨이 보유)만 검색하며,
    /// includeVirtualAdapters=true면 게이트웨이 없는 가상 어댑터 서브넷도 함께 검색한다.
    /// </summary>
    public static async Task<LabManagerDiscoveryResult> DiscoverAsync(
        int? preferredPort = null,
        CancellationToken cancellationToken = default,
        bool includeVirtualAdapters = false)
    {
        var subnets = GetLocalSubnets(includeVirtualAdapters);
        var addresses = BuildScanAddresses(
            subnets,
            MaxHostsPerSubnet,
            MaxTotalHosts,
            out var skipped);
        var ports = BuildPorts(preferredPort);
        var candidates = await ProbeAsync(addresses, ports, cancellationToken).ConfigureAwait(false);
        return new LabManagerDiscoveryResult(candidates, addresses.Count, skipped);
    }

    /// <summary>테스트와 진단용. 주소/포트를 직접 지정해 검색한다.</summary>
    internal static async Task<IReadOnlyList<LabManagerDiscoveryCandidate>> ProbeAsync(
        IReadOnlyCollection<IPAddress> addresses,
        IReadOnlyCollection<int> ports,
        CancellationToken cancellationToken)
    {
        if (addresses.Count == 0 || ports.Count == 0) return [];

        var open = new ConcurrentBag<(IPAddress Address, int Port)>();
        foreach (var port in ports.Distinct())
        {
            await Parallel.ForEachAsync(
                addresses,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = Parallelism,
                    CancellationToken = cancellationToken,
                },
                async (address, token) =>
                {
                    if (await IsPortOpenAsync(address, port, token).ConfigureAwait(false))
                    {
                        open.Add((address, port));
                    }
                }).ConfigureAwait(false);
        }

        var candidates = new ConcurrentBag<LabManagerDiscoveryCandidate>();
        using var httpClient = CreateHttpClient();
        await Parallel.ForEachAsync(
            open,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = 16,
                CancellationToken = cancellationToken,
            },
            async (endpoint, token) =>
            {
                var candidate = await ProbeHealthAsync(
                    httpClient, endpoint.Address, endpoint.Port, token).ConfigureAwait(false);
                if (candidate is not null)
                {
                    candidates.Add(candidate);
                }
            }).ConfigureAwait(false);

        return candidates
            .GroupBy(candidate => candidate.BaseUrl, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderBy(candidate => candidate.Address, IpAddressComparer.Instance)
            .ThenBy(candidate => candidate.Port)
            .ToArray();
    }

    /// <summary>health 응답이 이 제품의 LabManager인지 확인한다.</summary>
    internal static bool IsHealthyPayload(
        string json,
        int expectedPort,
        out string version,
        out string? portLabel)
    {
        version = "";
        portLabel = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;

            if (!TryReadString(root, "status", out var status) ||
                !string.Equals(status, "ok", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!TryReadString(root, "product", out var product) ||
                !string.Equals(product, UpdateAgentConstants.ProductName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!TryReadString(root, "version", out var parsedVersion) ||
                string.IsNullOrWhiteSpace(parsedVersion))
            {
                return false;
            }

            if (root.TryGetProperty("port", out var portElement) &&
                portElement.ValueKind == JsonValueKind.Number &&
                portElement.TryGetInt32(out var payloadPort) &&
                payloadPort != expectedPort)
            {
                return false;
            }

            version = parsedVersion.Trim();
            if (TryReadString(root, "portPreset", out var preset) && !string.IsNullOrWhiteSpace(preset))
            {
                portLabel = preset.Trim();
            }
            else if (LabManagerPortPresets.TryGetByPort(expectedPort, out var knownPreset))
            {
                portLabel = knownPreset.DisplayName;
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static IReadOnlyList<int> BuildPorts(int? preferredPort)
    {
        var ports = new List<int>();
        if (preferredPort is >= 1 and <= 65535)
        {
            ports.Add(preferredPort.Value);
        }

        foreach (var port in DefaultPorts)
        {
            if (!ports.Contains(port))
            {
                ports.Add(port);
            }
        }

        return ports;
    }

    /// <summary>
    /// 로컬 IPv4 서브넷 목록. 기본적으로 기본 게이트웨이가 있는 실제 랜 어댑터만 포함해
    /// 가상 어댑터(VMware/Hyper-V/VirtualBox 등)의 서브넷이 스캔 범위를 부풀리지 않게 한다.
    /// includeVirtualAdapters=true면 게이트웨이 없는 서브넷도 포함한다(격리 교실망·가상 랩 등).
    /// 루프백/터널/APIPA/너무 큰 서브넷은 항상 제외한다.
    /// </summary>
    internal static IReadOnlyList<DiscoverySubnet> GetLocalSubnets(bool includeVirtualAdapters = false)
    {
        var subnets = new List<(DiscoverySubnet Subnet, bool HasGateway)>();
        try
        {
            foreach (var networkInterface in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (networkInterface.OperationalStatus != OperationalStatus.Up) continue;
                if (networkInterface.NetworkInterfaceType is
                    NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                IPInterfaceProperties properties;
                try
                {
                    properties = networkInterface.GetIPProperties();
                }
                catch (NetworkInformationException)
                {
                    continue;
                }

                var hasGateway = properties.GatewayAddresses.Any(gateway =>
                    gateway.Address is { } address &&
                    address.AddressFamily == AddressFamily.InterNetwork &&
                    !address.Equals(IPAddress.Any));

                // 기본값: 실제 통신 인터페이스(게이트웨이 보유)만. 가상 어댑터는 옵션으로만 포함한다.
                if (!ShouldIncludeSubnet(hasGateway, includeVirtualAdapters)) continue;

                foreach (var unicast in properties.UnicastAddresses)
                {
                    var address = unicast.Address;
                    if (address.AddressFamily != AddressFamily.InterNetwork) continue;

                    if (!IsPrivateIPv4(address)) continue;
                    if (unicast.PrefixLength is < MinimumPrefixLength or > MaximumPrefixLength) continue;

                    subnets.Add((new DiscoverySubnet(address, unicast.PrefixLength), hasGateway));
                }
            }
        }
        catch (NetworkInformationException)
        {
            return [];
        }

        // 실제 랜 어댑터를 먼저 검색하고, 같은 서브넷은 한 번만 대상으로 한다.
        return subnets
            .OrderByDescending(entry => entry.HasGateway)
            .ThenBy(entry => entry.Subnet.PrefixLength)
            .ThenBy(entry => entry.Subnet.Address, IpAddressComparer.Instance)
            .Select(entry => entry.Subnet with { HasGateway = entry.HasGateway })
            .DistinctBy(subnet => (subnet.Address, subnet.PrefixLength))
            .ToArray();
    }

    /// <summary>
    /// 스캔 대상 서브넷 포함 규칙. 기본(옵션 꺼짐)은 기본 게이트웨이가 있는 실제 인터페이스만
    /// 포함하고, 가상 어댑터 서브넷은 사용자가 옵션을 켰을 때만 포함한다.
    /// </summary>
    internal static bool ShouldIncludeSubnet(bool hasGateway, bool includeVirtualAdapters) =>
        hasGateway || includeVirtualAdapters;

    /// <summary>자동 검색은 사설 IPv4 대역만 확인한다(공용 인터넷 스캔 방지).</summary>
    internal static bool IsPrivateIPv4(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var bytes = address.GetAddressBytes();
        return bytes[0] == 10 ||
               (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) ||
               (bytes[0] == 192 && bytes[1] == 168);
    }

    /// <summary>
    /// 서브넷의 네트워크/브로드캐스트 주소와 자기 주소를 뺀 검색 대상 목록을 만든다.
    /// 상한을 넘는 서브넷은 검색하지 않고 skipped에 기록한다(fail-safe).
    /// </summary>
    internal static IReadOnlyList<IPAddress> BuildScanAddresses(
        IReadOnlyCollection<DiscoverySubnet> subnets,
        int maxHostsPerSubnet,
        int maxTotalHosts,
        out IReadOnlyList<string> skippedNetworks)
    {
        var skipped = new List<string>();
        var ownAddresses = subnets.Select(subnet => subnet.Address).ToHashSet();
        var seen = new HashSet<IPAddress>();
        var result = new List<IPAddress>();

        foreach (var subnet in subnets)
        {
            var hostBits = 32 - subnet.PrefixLength;
            if (hostBits is < 2 or > 30)
            {
                skipped.Add(subnet.ToString());
                continue;
            }

            var hostCount = 1u << hostBits;
            var usable = hostCount - 2;
            if (usable > maxHostsPerSubnet)
            {
                skipped.Add(subnet.ToString());
                continue;
            }

            var network = ToUInt32(subnet.Address) & (uint.MaxValue << hostBits);
            for (var offset = 1u; offset < hostCount - 1 && result.Count < maxTotalHosts; offset++)
            {
                var address = FromUInt32(network + offset);
                if (ownAddresses.Contains(address)) continue;
                if (seen.Add(address)) result.Add(address);
            }
        }

        skippedNetworks = skipped;
        return result;
    }

    internal static HttpClient CreateHttpClient() =>
        new(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromMilliseconds(HealthTimeoutMilliseconds),
        })
        {
            // 요청별 CTS로 제한한다. HttpClient 기본 제한은 큰 서브넷 검색에 부적합하다.
            Timeout = Timeout.InfiniteTimeSpan,
        };

    internal static async Task<LabManagerDiscoveryCandidate?> ProbeHealthAsync(
        HttpClient httpClient,
        IPAddress address,
        int port,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(HealthTimeoutMilliseconds);
        var host = address.ToString();
        try
        {
            using var response = await httpClient.GetAsync(
                $"http://{host}:{port}/api/health",
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;

            var json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (!IsHealthyPayload(json, port, out var version, out var portLabel)) return null;

            return new LabManagerDiscoveryCandidate(
                $"http://{host}:{port}",
                address,
                port,
                version,
                portLabel);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static async Task<bool> IsPortOpenAsync(
        IPAddress address,
        int port,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ConnectTimeoutMilliseconds);
        using var client = new TcpClient(address.AddressFamily);
        try
        {
            await client.ConnectAsync(
                new IPEndPoint(address, port),
                timeout.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (SocketException)
        {
            return false;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    private static bool TryReadString(JsonElement root, string name, out string value)
    {
        value = "";
        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = element.GetString() ?? "";
        return true;
    }

    private static uint ToUInt32(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return ((uint)bytes[0] << 24) |
               ((uint)bytes[1] << 16) |
               ((uint)bytes[2] << 8) |
               bytes[3];
    }

    private static IPAddress FromUInt32(uint value) =>
        new(new[]
        {
            (byte)(value >> 24),
            (byte)(value >> 16),
            (byte)(value >> 8),
            (byte)value,
        });

    /// <summary>같은 교실 네트워크를 나타내는 IPv4 서브넷.</summary>
    internal sealed record DiscoverySubnet(IPAddress Address, int PrefixLength)
    {
        /// <summary>이 서브넷의 어댑터에 IPv4 게이트웨이가 있는지.</summary>
        public bool HasGateway { get; init; }

        public override string ToString() => $"{Address}/{PrefixLength}";
    }

    private sealed class IpAddressComparer : IComparer<IPAddress>
    {
        public static IpAddressComparer Instance { get; } = new();

        public int Compare(IPAddress? x, IPAddress? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;

            var left = x.GetAddressBytes();
            var right = y.GetAddressBytes();
            var length = Math.Min(left.Length, right.Length);
            for (var i = 0; i < length; i++)
            {
                var comparison = left[i].CompareTo(right[i]);
                if (comparison != 0) return comparison;
            }
            return left.Length.CompareTo(right.Length);
        }
    }
}
