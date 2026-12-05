namespace UpdateAgent.Guards;

/// <summary>같은 IP 대역에 LabManager 서버가 여러 대 있을 때 구분하는 포트 프리셋 하나.</summary>
public sealed record LabManagerPortPreset(string Id, int Port, string Label)
{
    /// <summary>화면에 표시할 이름(예: "교실 B · 5081").</summary>
    public string DisplayName => $"{Label} · {Port}";
}

/// <summary>
/// LabManager 수신 포트 프리셋. 서버가 여러 교사 PC에 있으면 IP만으로 구분하기 어려우므로
/// 교실별로 포트를 달리 지정해 에이전트 연결 대상을 구분한다. 기본값은 기존 5080이다.
/// </summary>
public static class LabManagerPortPresets
{
    /// <summary>기존 기본 포트(프리셋 class-a).</summary>
    public const int DefaultPort = 5080;

    /// <summary>커스텀 포트로 허용하는 하한. 특권 포트와 시스템 서비스 포트를 피한다.</summary>
    public const int MinimumCustomPort = 1025;

    public static IReadOnlyList<LabManagerPortPreset> All { get; } =
    [
        new("class-a", 5080, "교실 A"),
        new("class-b", 5081, "교실 B"),
        new("class-c", 5082, "교실 C"),
        new("class-d", 5083, "교실 D"),
        new("class-e", 5084, "교실 E"),
    ];

    public static bool TryGetById(string? id, out LabManagerPortPreset preset)
    {
        preset = null!;
        if (string.IsNullOrWhiteSpace(id)) return false;

        var normalized = id.Trim().ToLowerInvariant();
        foreach (var candidate in All)
        {
            if (string.Equals(candidate.Id, normalized, StringComparison.Ordinal))
            {
                preset = candidate;
                return true;
            }
        }

        // "A"~"E" 한 글자 약칭도 허용한다.
        if (normalized.Length == 1)
        {
            var byLetter = "class-" + normalized;
            foreach (var candidate in All)
            {
                if (string.Equals(candidate.Id, byLetter, StringComparison.Ordinal))
                {
                    preset = candidate;
                    return true;
                }
            }
        }

        return false;
    }

    public static bool TryGetByPort(int port, out LabManagerPortPreset preset)
    {
        preset = null!;
        foreach (var candidate in All)
        {
            if (candidate.Port == port)
            {
                preset = candidate;
                return true;
            }
        }

        return false;
    }

    /// <summary>LabManager 수신 포트로 허용되는 범위인지 확인한다.</summary>
    public static bool IsAllowedPort(int port) =>
        port >= MinimumCustomPort && port <= 65535;

    /// <summary>포트 표시 이름. 프리셋이면 이름, 아니면 커스텀 표기.</summary>
    public static string DescribePort(int port) =>
        TryGetByPort(port, out var preset) ? preset.DisplayName : $"커스텀 포트 {port}";
}
