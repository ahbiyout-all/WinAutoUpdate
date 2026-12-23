using System.Globalization;
using System.Text;
using UpdateAgent.LabManager.Observability;
using UpdateAgent.LabManager.Storage;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.LabManager.Services;

/// <summary>
/// 감사 로그·명령 이력 조회의 제한값, 상태 필터 해석, CSV 내보내기를 한 곳에서 정한다.
/// 기간 해석은 작업 보고서(`JobReportBuilder.TryParseRange`)를 그대로 쓰고, CSV 이스케이프는
/// `CsvExport` 규칙을 따르므로 어느 화면에서 내려받아도 같은 형식이 나온다.
/// </summary>
public static class HistoryReportBuilder
{
    public const int JsonDefaultLimit = 100;
    public const int JsonMaxLimit = 500;

    /// <summary>CSV는 파일로 내려받으므로 화면 조회보다 넓게(최대 5000건) 허용한다.</summary>
    public const int CsvMaxLimit = 5000;

    public static bool IsCsv(string? format) =>
        string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase);

    public static int NormalizeLimit(int? limit, bool csv)
    {
        var max = csv ? CsvMaxLimit : JsonMaxLimit;
        var fallback = csv ? CsvMaxLimit : JsonDefaultLimit;
        return Math.Clamp(limit ?? fallback, 1, max);
    }

    /// <summary>
    /// 명령 상태 필터를 해석한다. `all`(또는 비어 있음)은 전체, `active`는 대기+전달,
    /// 그 외에는 상태 이름 하나만 허용한다. 알 수 없는 값을 조용히 전체로 바꾸지 않고 거부한다.
    /// </summary>
    public static bool TryParseStatuses(
        string? value,
        out IReadOnlyList<CommandStatus>? statuses,
        out string? error)
    {
        statuses = null;
        error = null;
        var normalized = value?.Trim();
        if (string.IsNullOrEmpty(normalized) ||
            string.Equals(normalized, "all", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(normalized, "active", StringComparison.OrdinalIgnoreCase))
        {
            statuses = [CommandStatus.Pending, CommandStatus.Delivered];
            return true;
        }

        foreach (var status in Enum.GetValues<CommandStatus>())
        {
            if (string.Equals(status.ToString(), normalized, StringComparison.OrdinalIgnoreCase))
            {
                statuses = [status];
                return true;
            }
        }

        error = "status는 all/active/pending/delivered/succeeded/failed/expired/rejected 중 하나여야 합니다.";
        return false;
    }

    /// <summary>
    /// 감사 로그 CSV. 필터 조건(기간·제한)과 전체 건수를 함께 남겨 잘린 목록을 전체로
    /// 오인하지 않게 한다(작업 보고서 CSV와 같은 규칙).
    /// </summary>
    public static string ToAuditCsv(
        IReadOnlyList<AuditEntry> entries,
        int totalCount,
        DateTimeOffset? from,
        DateTimeOffset? to,
        int limit,
        DateTimeOffset? generatedAt = null)
    {
        var builder = new StringBuilder();
        builder.Append(
            "timestamp,actor,action,target,detail,correlationId," +
            "generatedAt,from,to,limit,totalCount,returnedCount,truncated,omittedCount\n");

        var total = Math.Max(0, totalCount);
        var omitted = Math.Max(0, total - entries.Count);
        var metadata = new[]
        {
            Stamp(generatedAt ?? UtcTimestamps.Now),
            Stamp(from),
            Stamp(to),
            limit.ToString(CultureInfo.InvariantCulture),
            total.ToString(CultureInfo.InvariantCulture),
            entries.Count.ToString(CultureInfo.InvariantCulture),
            omitted > 0 ? "true" : "false",
            omitted.ToString(CultureInfo.InvariantCulture),
        };

        if (entries.Count == 0)
        {
            // 빈 결과도 파일로 남기므로 조건(기간·제한)과 0건임을 함께 적는다.
            CsvExport.AppendRow(builder, Enumerable.Repeat(Absent, 6).Concat(metadata));
            return builder.ToString();
        }

        foreach (var entry in entries)
        {
            CsvExport.AppendRow(builder, new[]
            {
                Stamp(entry.Timestamp),
                Text(entry.Actor),
                Text(entry.Action),
                Text(entry.Target),
                Text(entry.Detail),
                Text(entry.CorrelationId),
            }.Concat(metadata));
        }

        return builder.ToString();
    }

    /// <summary>
    /// 명령 이력 CSV. payload는 토큰·비밀값을 담을 수 있으므로 열로 만들지 않고,
    /// 에이전트가 돌려준 결과 메시지만 마스킹해서 남긴다. 전체 건수로 잘림 여부를 밝힌다.
    /// </summary>
    public static string ToCommandsCsv(
        IReadOnlyList<AgentCommand> commands,
        int totalCount,
        string? statusFilter,
        DateTimeOffset? from,
        DateTimeOffset? to,
        int limit,
        DateTimeOffset? generatedAt = null)
    {
        var builder = new StringBuilder();
        builder.Append(
            "commandId,agentId,type,status,issuedBy,createdAt,expiresAt,completedAt,resultMessage," +
            "generatedAt,statusFilter,from,to,limit,totalCount,returnedCount,truncated,omittedCount\n");

        var total = Math.Max(0, totalCount);
        var omitted = Math.Max(0, total - commands.Count);
        var metadata = new[]
        {
            Stamp(generatedAt ?? UtcTimestamps.Now),
            string.IsNullOrWhiteSpace(statusFilter) ? "all" : statusFilter.Trim(),
            Stamp(from),
            Stamp(to),
            limit.ToString(CultureInfo.InvariantCulture),
            total.ToString(CultureInfo.InvariantCulture),
            commands.Count.ToString(CultureInfo.InvariantCulture),
            omitted > 0 ? "true" : "false",
            omitted.ToString(CultureInfo.InvariantCulture),
        };

        if (commands.Count == 0)
        {
            CsvExport.AppendRow(builder, Enumerable.Repeat(Absent, 9).Concat(metadata));
            return builder.ToString();
        }

        foreach (var command in commands)
        {
            CsvExport.AppendRow(builder, new[]
            {
                Text(command.CommandId),
                Text(command.AgentId),
                command.Type.ToString(),
                command.Status.ToString(),
                Text(command.IssuedBy),
                Stamp(command.CreatedAt),
                Stamp(command.ExpiresAt),
                Stamp(command.CompletedAt),
                Text(command.ResultMessage),
            }.Concat(metadata));
        }

        return builder.ToString();
    }

    private static string Absent => JobReportBuilder.Absent;

    private static string Text(string? value) =>
        ObservabilityEvent.MaskSecrets(value) ?? Absent;

    private static string Stamp(DateTimeOffset? value) =>
        value is null ? Absent : UtcTimestamps.Format(value.Value);
}
