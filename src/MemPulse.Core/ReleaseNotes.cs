using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MemPulse.Core;

/// <summary>Только отображение описания из проверенного ответа GitHub Release.</summary>
public static class ReleaseNotes
{
    // Та же граница, что у release-notes/<version>.md в CI.
    public const int MaxUtf8Bytes = 16 * 1024;
    public const string Unavailable = "Описание изменений недоступно. Его можно проверить на странице релиза GitHub.";

    public static string? ReadBody(JsonElement release)
    {
        if (release.ValueKind != JsonValueKind.Object || !release.TryGetProperty("body", out var body) || body.ValueKind != JsonValueKind.String)
            return null;
        var text = body.GetString();
        return IsSafe(text) ? text : null;
    }

    private static bool IsSafe(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxUtf8Bytes ||
            Encoding.UTF8.GetByteCount(text) > MaxUtf8Bytes)
            return false;
        // Не исполняем HTML, Markdown или ссылки. Управляющие символы не
        // позволяют скрывать/подменять текст окна подтверждения установки.
        return !text.Replace("\r\n", "\n").Any(ch => (char.IsControl(ch) && ch != '\n') ||
                char.GetUnicodeCategory(ch) == UnicodeCategory.Format);
    }

    /// <summary>Сохраняет содержание, превращая только маркеры нашего Markdown в читаемый текст.</summary>
    public static string ForDisplay(string? body)
    {
        if (!IsSafe(body)) return Unavailable;
        return string.Join("\n", body!.Replace("\r\n", "\n").Split('\n').Select(line =>
            line.StartsWith("## ", StringComparison.Ordinal) ? line[3..] :
            line.StartsWith("# ", StringComparison.Ordinal) ? line[2..] :
            line.StartsWith("- ", StringComparison.Ordinal) ? "• " + line[2..] : line));
    }
}
