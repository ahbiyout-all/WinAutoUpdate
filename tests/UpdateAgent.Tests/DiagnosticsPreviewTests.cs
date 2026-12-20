using System.IO.Compression;
using System.Text;
using UpdateAgent.LabManager.Services;

namespace UpdateAgent.Tests;

/// <summary>
/// 진단 ZIP 미리보기가 요약·로그를 읽되, 손상 ZIP·비텍스트·과대 항목·압축 폭탄을
/// 안전하게 생략하고 상한을 지키는지 검증한다.
/// </summary>
public sealed class DiagnosticsPreviewTests
{
    [Fact]
    public void ReadsSummaryAndLogs()
    {
        using var zip = new TempZip(
            ("summary.txt", Encoding.UTF8.GetBytes("요약 내용")),
            ("logs/service-20261221.log", Encoding.UTF8.GetBytes("line-1\nline-2")));

        var ok = DiagnosticsPreview.TryRead(
            zip.Path, "diag-test.zip", DateTimeOffset.UnixEpoch, out var result, out var error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.NotNull(result);
        Assert.Equal("diag-test.zip", result!.FileName);
        Assert.Equal(2, result.Entries.Count);
        Assert.Equal("요약 내용", result.Entries[0].Text);
        Assert.Equal("line-1\nline-2", result.Entries[1].Text);
        Assert.All(result.Entries, entry => Assert.False(entry.Truncated));
        Assert.False(result.EntriesTruncated);
    }

    [Fact]
    public void NonTextEntry_IsListedWithoutText()
    {
        using var zip = new TempZip(
            ("summary.txt", Encoding.UTF8.GetBytes("ok")),
            ("image.png", [1, 2, 3, 4]));

        Assert.True(DiagnosticsPreview.TryRead(
            zip.Path, "diag-test.zip", DateTimeOffset.UnixEpoch, out var result, out _));

        var image = Assert.Single(result!.Entries, entry => entry.Name == "image.png");
        Assert.Null(image.Text);
        Assert.Contains("텍스트 파일이 아니", image.Note);
    }

    [Fact]
    public void CorruptZip_ReturnsFalseWithError()
    {
        using var zip = new TempZip();
        File.WriteAllBytes(zip.Path, Encoding.UTF8.GetBytes("not a zip"));

        var ok = DiagnosticsPreview.TryRead(
            zip.Path, "diag-test.zip", DateTimeOffset.UnixEpoch, out var result, out var error);

        Assert.False(ok);
        Assert.Null(result);
        Assert.Contains("읽을 수 없습니다", error);
    }

    [Fact]
    public void LongLog_ShowsTailOnly()
    {
        // 앞부분에는 BEGIN, 끝부분에는 END 마커를 둔다. 로그는 최신 끝부분이 중요하다.
        var text = "BEGIN-MARKER\n" + new string('x', 200 * 1024) + "\nEND-MARKER";
        using var zip = new TempZip(("logs/service-big.log", Encoding.UTF8.GetBytes(text)));

        Assert.True(DiagnosticsPreview.TryRead(
            zip.Path, "diag-test.zip", DateTimeOffset.UnixEpoch, out var result, out _));

        var entry = Assert.Single(result!.Entries);
        Assert.True(entry.Truncated);
        Assert.NotNull(entry.Text);
        Assert.True(Encoding.UTF8.GetByteCount(entry.Text!) <= DiagnosticsPreview.MaxEntryPreviewBytes);
        Assert.Contains("END-MARKER", entry.Text);
        Assert.DoesNotContain("BEGIN-MARKER", entry.Text);
        Assert.Contains("끝부분", entry.Note);
    }

    [Fact]
    public void LongSummary_ShowsHeadOnly()
    {
        var text = "HEAD-MARKER\n" + new string('y', 200 * 1024) + "\nTAIL-MARKER";
        using var zip = new TempZip(("summary.txt", Encoding.UTF8.GetBytes(text)));

        Assert.True(DiagnosticsPreview.TryRead(
            zip.Path, "diag-test.zip", DateTimeOffset.UnixEpoch, out var result, out _));

        var entry = Assert.Single(result!.Entries);
        Assert.True(entry.Truncated);
        Assert.Contains("HEAD-MARKER", entry.Text);
        Assert.DoesNotContain("TAIL-MARKER", entry.Text);
    }

    [Fact]
    public void OversizedEntry_IsSkipped()
    {
        var huge = new byte[DiagnosticsPreview.MaxEntryBytes + 1024];
        using var zip = new TempZip(("logs/huge.log", huge));

        Assert.True(DiagnosticsPreview.TryRead(
            zip.Path, "diag-test.zip", DateTimeOffset.UnixEpoch, out var result, out _));

        var entry = Assert.Single(result!.Entries);
        Assert.Null(entry.Text);
        Assert.Contains("생략", entry.Note);
    }

    [Fact]
    public void EntryCount_IsCapped()
    {
        var entries = Enumerable.Range(0, DiagnosticsPreview.MaxEntries + 5)
            .Select(index => ($"log-{index}.txt", Encoding.UTF8.GetBytes("x")))
            .ToArray();
        using var zip = new TempZip(entries);

        Assert.True(DiagnosticsPreview.TryRead(
            zip.Path, "diag-test.zip", DateTimeOffset.UnixEpoch, out var result, out _));

        Assert.Equal(DiagnosticsPreview.MaxEntries, result!.Entries.Count);
        Assert.True(result.EntriesTruncated);
    }

    [Fact]
    public void TotalPreviewBudget_IsEnforced()
    {
        // 120KB 항목 4개 = 480KB, 5번째는 남은 32KB만, 6번째는 생략된다(전체 512KB 상한).
        var chunk = new string('z', 120 * 1024);
        var entries = Enumerable.Range(0, 6)
            .Select(index => ($"logs/part-{index}.log", Encoding.UTF8.GetBytes(chunk)))
            .ToArray();
        using var zip = new TempZip(entries);

        Assert.True(DiagnosticsPreview.TryRead(
            zip.Path, "diag-test.zip", DateTimeOffset.UnixEpoch, out var result, out _));

        Assert.Equal(6, result!.Entries.Count);
        Assert.False(result.Entries[0].Truncated);
        Assert.True(result.Entries[4].Truncated);
        Assert.Null(result.Entries[5].Text);
        Assert.Contains("한도", result.Entries[5].Note);
        var total = result.Entries
            .Where(entry => entry.Text is not null)
            .Sum(entry => (long)Encoding.UTF8.GetByteCount(entry.Text!));
        Assert.True(total <= DiagnosticsPreview.MaxTotalPreviewBytes);
    }

    // ---------------- helpers ----------------

    private sealed class TempZip : IDisposable
    {
        private readonly string _directory;

        public string Path { get; }

        public TempZip(params (string Name, byte[] Content)[] entries)
        {
            _directory = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "updateagent-diagtest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            Path = System.IO.Path.Combine(_directory, "diag-test.zip");
            using var zip = ZipFile.Open(Path, ZipArchiveMode.Create);
            foreach (var (name, content) in entries)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
                using var stream = entry.Open();
                stream.Write(content);
            }
        }

        public void Dispose()
        {
            try { Directory.Delete(_directory, recursive: true); } catch { }
        }
    }
}
