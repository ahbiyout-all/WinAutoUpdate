using System.Globalization;
using System.Net;
using WinAutoUpdate.PowerController.Core.Models;

namespace WinAutoUpdate.PowerController.Core.Data;

/// <summary>RFC-4180 CSV 교실 명단 파서(UTF-8 BOM, 열 별칭, 잘못된 IPv4 제외).</summary>
public static class LabRosterParser
{
    /// <summary>관리자 API가 한 번에 받는 명단 상한(서버 자원/응답 크기 보호).</summary>
    public const int MaxCsvLength = 1_000_000;
    public const int MaxRows = 200;

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["seat"] = "seat_no", ["seat_no"] = "seat_no",
        ["ip"] = "ip", ["ip_address"] = "ip", ["host_ip"] = "ip",
        ["mac"] = "mac", ["mac_address"] = "mac",
        ["host"] = "hostname", ["pc_name"] = "hostname", ["hostname"] = "hostname",
        ["group"] = "group", ["row"] = "row", ["col"] = "col",
        ["memo"] = "memo", ["note"] = "memo"
    };

    public static List<LabDevice> Parse(string csv)
    {
        var lines = SplitCsv(csv.TrimStart('\uFEFF'));
        if (lines.Count == 0) return [];
        var headers = lines[0].Select(h => Aliases.TryGetValue(h.Trim(), out var canonical) ? canonical : h.Trim().ToLowerInvariant()).ToList();
        var result = new List<LabDevice>();
        foreach (var line in lines.Skip(1))
        {
            var device = new LabDevice();
            for (var i = 0; i < headers.Count && i < line.Count; i++)
            {
                var value = line[i].Trim();
                switch (headers[i])
                {
                    case "seat_no": device.SeatNo = value; break;
                    case "ip": if (IPAddress.TryParse(value, out _)) device.Ip = value; break;
                    case "mac": device.Mac = value.ToUpperInvariant(); break;
                    case "hostname": device.Hostname = value; break;
                    case "group": device.Group = value; break;
                    case "row": if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var row)) device.Row = row; break;
                    case "col": if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var col)) device.Col = col; break;
                    case "memo": device.Memo = value; break;
                }
            }
            if (string.IsNullOrWhiteSpace(device.Ip)) continue;
            if (string.IsNullOrWhiteSpace(device.Hostname)) device.Hostname = $"LAB-{device.SeatNo}";
            result.Add(device);
        }
        return result;
    }

    private static List<List<string>> SplitCsv(string csv)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new System.Text.StringBuilder();
        var quoted = false;
        for (var i = 0; i < csv.Length; i++)
        {
            var c = csv[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < csv.Length && csv[i + 1] == '"') { field.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else field.Append(c);
                continue;
            }
            switch (c)
            {
                case '"': quoted = true; break;
                case ',': row.Add(field.ToString()); field.Clear(); break;
                case '\r': break;
                case '\n': row.Add(field.ToString()); field.Clear(); rows.Add(row); row = new List<string>(); break;
                default: field.Append(c); break;
            }
        }
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows;
    }
}
