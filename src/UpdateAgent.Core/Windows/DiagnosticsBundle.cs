using System.IO.Compression;
using System.Text;

namespace UpdateAgent.Core.Windows;

/// <summary>
/// 원격 진단 수집용 ZIP 생성. 요약 텍스트와 최근 로그 파일(끝부분)만 담아
/// 크기를 제한하고, 로그가 커도 마지막 구간만 보낸다.
/// </summary>
public static class DiagnosticsBundle
{
    /// <summary>로그 파일 하나에서 담는 최대 바이트(끝부분).</summary>
    public const long MaxLogBytesPerFile = 2L * 1024 * 1024;

    /// <summary>함께 담는 로그 파일 수(오늘 서비스 로그 + 최근 에이전트 업데이트 로그).</summary>
    public const int MaxLogFiles = 3;

    /// <summary>요약 텍스트와 최근 로그로 진단 ZIP 바이트를 만든다.</summary>
    public static byte[] Create(string summaryText, string logDirectory)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(zip, "summary.txt", Encoding.UTF8.GetBytes(summaryText ?? ""));
            foreach (var path in SelectLogFiles(logDirectory))
            {
                var bytes = ReadTail(path, MaxLogBytesPerFile);
                if (bytes.Length == 0) continue;
                WriteEntry(zip, "logs/" + Path.GetFileName(path), bytes);
            }
        }
        return buffer.ToArray();
    }

    private static void WriteEntry(ZipArchive zip, string name, byte[] content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        stream.Write(content);
    }

    /// <summary>
    /// 오늘의 서비스 로그와 최근 에이전트 업데이트 로그를 최신순으로 고른다.
    /// 로그 폴더가 없으면 빈 목록이다.
    /// </summary>
    public static IReadOnlyList<string> SelectLogFiles(string logDirectory)
    {
        try
        {
            if (!Directory.Exists(logDirectory)) return [];

            var files = new List<string>();
            var serviceLog = Directory
                .EnumerateFiles(logDirectory, "service-*.log")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (serviceLog is not null) files.Add(serviceLog);

            files.AddRange(Directory
                .EnumerateFiles(logDirectory, "agent-update-*.log")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .Take(MaxLogFiles - files.Count));

            return files;
        }
        catch
        {
            return [];
        }
    }

    /// <summary>파일의 마지막 maxBytes만 읽는다. 읽을 수 없으면 빈 배열.</summary>
    public static byte[] ReadTail(string path, long maxBytes)
    {
        try
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = stream.Length;
            var start = Math.Max(0, length - Math.Max(0, maxBytes));
            stream.Seek(start, SeekOrigin.Begin);

            var buffer = new byte[length - start];
            var read = 0;
            while (read < buffer.Length)
            {
                var count = stream.Read(buffer, read, buffer.Length - read);
                if (count == 0) break;
                read += count;
            }
            return read == buffer.Length ? buffer : buffer[..read];
        }
        catch
        {
            return [];
        }
    }
}
