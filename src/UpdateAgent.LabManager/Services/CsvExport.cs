using System.Text;

namespace UpdateAgent.LabManager.Services;

/// <summary>
/// CSV 한 줄을 만드는 공통 규칙. 큰따옴표 이스케이프와 스프레드시트 수식 주입 방지를
/// 모든 CSV 내보내기(작업 보고서·감사 로그·명령 이력)에서 같은 방식으로 적용한다.
/// </summary>
public static class CsvExport
{
    public static void AppendRow(StringBuilder builder, IEnumerable<string> fields)
    {
        var first = true;
        foreach (var field in fields)
        {
            if (!first) builder.Append(',');
            builder.Append('"').Append(EscapeField(field)).Append('"');
            first = false;
        }
        builder.Append('\n');
    }

    /// <summary>수식으로 해석될 수 있는 선행 문자(=, +, -, @)를 앞에 작은따옴표를 붙여 무력화한다.</summary>
    public static string EscapeField(string field)
    {
        var escaped = field.Replace("\"", "\"\"");
        var trimmedStart = field.TrimStart();
        if (trimmedStart.Length > 0 && trimmedStart[0] is '=' or '+' or '-' or '@')
        {
            return "'" + escaped;
        }

        return escaped;
    }
}
