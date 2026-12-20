using System.IO.Compression;
using System.Text;

namespace UpdateAgent.LabManager.Services;

/// <summary>진단 ZIP 안의 항목 한 건에 대한 읽기 전용 미리보기.</summary>
public sealed record DiagnosticsEntryPreview
{
    public required string Name { get; init; }
    public long SizeBytes { get; init; }

    /// <summary>미리보기 텍스트. 텍스트가 아니거나 한도 초과로 생략하면 null.</summary>
    public string? Text { get; init; }

    /// <summary>원본 항목보다 일부만 보여주는지(용량 상한).</summary>
    public bool Truncated { get; init; }

    /// <summary>생략·축약 사유.</summary>
    public string? Note { get; init; }
}

public sealed record DiagnosticsPreviewResult
{
    public required string FileName { get; init; }
    public long FileSizeBytes { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public IReadOnlyList<DiagnosticsEntryPreview> Entries { get; init; } = [];
    public bool EntriesTruncated { get; init; }
}

/// <summary>
/// 서버에 보관된 진단 ZIP을 압축 해제하지 않고 메모리에서만 읽어 요약·로그를 보여준다.
/// 악성/손상 ZIP을 고려해 항목 수, 항목당 크기, 전체 압축 해제량, 표시 용량에 상한을 둔다.
/// </summary>
public static class DiagnosticsPreview
{
    /// <summary>한 번에 나열하는 최대 항목 수.</summary>
    public const int MaxEntries = 20;

    /// <summary>항목 하나에 표시하는 최대 글자 바이트(로그는 끝부분).</summary>
    public const int MaxEntryPreviewBytes = 128 * 1024;

    /// <summary>한 응답 전체에 표시하는 최대 바이트.</summary>
    public const long MaxTotalPreviewBytes = 512 * 1024;

    /// <summary>항목 하나를 읽는 최대 원본 바이트.</summary>
    public const long MaxEntryBytes = 8L * 1024 * 1024;

    /// <summary>ZIP 하나에서 실제로 압축 해제하는 최대 바이트(압축 폭탄 방지).</summary>
    public const long MaxDecompressedBytes = 32L * 1024 * 1024;

    public static bool TryRead(
        string path,
        string fileName,
        DateTimeOffset updatedAt,
        out DiagnosticsPreviewResult? result,
        out string? error)
    {
        result = null;
        error = null;
        try
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);

            var entries = new List<DiagnosticsEntryPreview>();
            var totalCount = archive.Entries.Count;
            var take = Math.Min(totalCount, MaxEntries);
            var totalBudget = MaxTotalPreviewBytes;
            var decompressBudget = MaxDecompressedBytes;

            for (var index = 0; index < take; index++)
            {
                entries.Add(ReadEntry(archive.Entries[index], ref totalBudget, ref decompressBudget));
            }

            result = new DiagnosticsPreviewResult
            {
                FileName = fileName,
                FileSizeBytes = stream.Length,
                UpdatedAt = updatedAt,
                Entries = entries,
                EntriesTruncated = totalCount > MaxEntries,
            };
            return true;
        }
        catch (Exception exception) when (
            exception is InvalidDataException or IOException or NotSupportedException)
        {
            error = "진단 ZIP을 읽을 수 없습니다. 파일이 손상됐을 수 있습니다.";
            return false;
        }
    }

    private static DiagnosticsEntryPreview ReadEntry(
        ZipArchiveEntry entry,
        ref long totalBudget,
        ref long decompressBudget)
    {
        var name = entry.FullName;
        long size;
        try
        {
            size = entry.Length;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or NotSupportedException)
        {
            return Skipped(name, 0, "항목 정보를 읽지 못했습니다.");
        }

        if (!IsTextEntry(name))
            return Skipped(name, size, "텍스트 파일이 아니어서 미리보기를 생략했습니다.");
        if (size > MaxEntryBytes)
            return Skipped(name, size, $"파일이 {MaxEntryBytes / (1024 * 1024)}MB보다 커서 미리보기를 생략했습니다.");
        if (totalBudget <= 0)
            return Skipped(name, size, "전체 미리보기 한도를 초과해 생략했습니다.");
        if (decompressBudget <= 0)
            return Skipped(name, size, "전체 처리 한도를 초과해 생략했습니다.");

        try
        {
            var keepTail = Path.GetExtension(name).Equals(".log", StringComparison.OrdinalIgnoreCase);
            var cap = (int)Math.Min(MaxEntryPreviewBytes, totalBudget);
            var maxRead = Math.Min(MaxEntryBytes, decompressBudget);

            // 전체를 읽되 상한을 넘으면 로그는 끝부분을, 그 외는 앞부분을 남긴다.
            using var input = entry.Open();
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            long readTotal = 0;
            while (readTotal < maxRead)
            {
                var read = input.Read(chunk, 0, (int)Math.Min(chunk.Length, maxRead - readTotal));
                if (read <= 0) break;
                buffer.Write(chunk, 0, read);
                readTotal += read;
            }

            decompressBudget -= readTotal;
            var all = buffer.ToArray();
            var truncated = all.Length > cap;
            var bytes = truncated
                ? (keepTail ? all[^cap..] : all[..cap])
                : all;
            totalBudget -= bytes.Length;

            var note = truncated
                ? (keepTail
                    ? $"로그 끝부분 최대 {cap / 1024}KB만 표시합니다."
                    : $"앞부분 최대 {cap / 1024}KB만 표시합니다.")
                : null;
            if (readTotal >= maxRead && size > readTotal)
                note = AppendNote(note, "처리 한도까지만 읽었습니다.");

            return new DiagnosticsEntryPreview
            {
                Name = name,
                SizeBytes = size,
                Text = Encoding.UTF8.GetString(bytes),
                Truncated = truncated || size > readTotal,
                Note = note,
            };
        }
        catch (Exception exception) when (
            exception is InvalidDataException or IOException or NotSupportedException)
        {
            return Skipped(name, size, "항목을 읽지 못했습니다.");
        }
    }

    private static DiagnosticsEntryPreview Skipped(string name, long size, string note) =>
        new()
        {
            Name = name,
            SizeBytes = size,
            Note = note,
        };

    private static string AppendNote(string? existing, string extra) =>
        string.IsNullOrEmpty(existing) ? extra : $"{existing} {extra}";

    private static bool IsTextEntry(string name)
    {
        var extension = Path.GetExtension(name);
        return extension.Equals(".txt", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".log", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".json", StringComparison.OrdinalIgnoreCase);
    }
}
