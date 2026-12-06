using System.Globalization;
using System.Text;

namespace Codex.SpeedMetrics;

/// <summary>
/// Tool results are over half of a session log by size and carry no usage, timing or model output.
/// Readers recognise a long one from its first bytes and skip it, instead of turning megabytes of
/// command output into a string and parsing it only to ignore it.
/// </summary>
public static class RolloutLines
{
    public const int SkipMinLength = 4096;
    private const int HeadLength = 192;
    private const string Marker = "\"type\":\"response_item\",\"payload\":{\"type\":\"";
    private const string TimestampKey = "{\"timestamp\":\"";

    public static bool IsBulkyToolOutput(ReadOnlySpan<char> line, out long timestampMs)
    {
        timestampMs = 0;
        if (line.Length < SkipMinLength) return false;
        return IsToolOutputHead(line[..HeadLength], out timestampMs);
    }

    public static bool IsBulkyToolOutput(StringBuilder line, out long timestampMs)
    {
        timestampMs = 0;
        if (line.Length < SkipMinLength) return false;
        Span<char> head = stackalloc char[HeadLength];
        line.CopyTo(0, head, HeadLength);
        return IsToolOutputHead(head, out timestampMs);
    }

    public static bool IsBulkyToolOutput(ReadOnlySpan<byte> utf8Line)
    {
        if (utf8Line.Length < SkipMinLength) return false;
        Span<char> head = stackalloc char[HeadLength];
        // The first bytes of a record are its ASCII envelope; anything else is not a match.
        for (var index = 0; index < HeadLength; index++)
        {
            var value = utf8Line[index];
            if (value >= 0x80) return false;
            head[index] = (char)value;
        }
        return IsToolOutputHead(head, out _);
    }

    private static bool IsToolOutputHead(ReadOnlySpan<char> head, out long timestampMs)
    {
        timestampMs = 0;
        var at = head.IndexOf(Marker, StringComparison.Ordinal);
        if (at < 0) return false;
        var kind = head[(at + Marker.Length)..];
        if (!kind.StartsWith("function_call_output\"", StringComparison.Ordinal)
            && !kind.StartsWith("custom_tool_call_output\"", StringComparison.Ordinal)
            && !kind.StartsWith("tool_search_output\"", StringComparison.Ordinal)) return false;
        timestampMs = Timestamp(head);
        return true;
    }

    private static long Timestamp(ReadOnlySpan<char> head)
    {
        if (!head.StartsWith(TimestampKey, StringComparison.Ordinal)) return 0;
        var value = head[TimestampKey.Length..];
        var end = value.IndexOf('"');
        return end > 0 && DateTimeOffset.TryParse(value[..end], CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var parsed) ? parsed.ToUnixTimeMilliseconds() : 0;
    }
}
