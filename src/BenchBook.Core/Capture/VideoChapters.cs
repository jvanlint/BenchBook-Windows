using System.Globalization;

namespace BenchBook.Core.Capture;

/// <summary>
/// Finds the chapters a video's description lists, one per line
/// (behaviour.md, "Video links", Chapters; the Mac's VideoChapters):
/// <code>
/// 0:00 Intro
/// 3:12 - Cockpit
/// • 1:02:03 Painting
/// </code>
/// Follows YouTube's own rule, so ordinary times in the text aren't taken for
/// chapters: the list starts at 0:00, has at least three chapters, and each
/// starts after the one before. The list ends at the first line that breaks
/// the order.
/// </summary>
public static class VideoChapters
{
    public sealed record Chapter(double Seconds, string Title);

    public const int MinimumCount = 3;
    public const int MaxTitleLength = 200;

    private const string Bullets = "-–—•*·▶►▸>";
    private const string Separators = "-–—:|";

    public static List<Chapter> Parse(string? description)
    {
        var lines = (description ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(Line).OfType<Chapter>().ToList();
        var start = lines.FindIndex(c => c.Seconds == 0);
        if (start < 0) return [];
        var chapters = new List<Chapter> { lines[start] };
        foreach (var line in lines.Skip(start + 1))
        {
            if (line.Seconds <= chapters[^1].Seconds) break;
            chapters.Add(line);
        }
        return chapters.Count >= MinimumCount ? chapters : [];
    }

    /// <summary>A line that starts with a time, after an optional bullet or bracket, followed by a title.</summary>
    internal static Chapter? Line(string line)
    {
        var rest = line.TrimStart();
        if (rest.Length > 0 && Bullets.Contains(rest[0])) rest = rest[1..].TrimStart();
        if (rest.Length > 0 && rest[0] is '(' or '[') rest = rest[1..];

        var length = 0;
        while (length < rest.Length && (char.IsAsciiDigit(rest[length]) || rest[length] == ':')) length++;
        var time = rest[..length];
        // "1:15:00: Title": the colon after the time separates the title.
        if (time.EndsWith(':')) time = time[..^1];
        if (Seconds(time) is not { } seconds) return null;
        rest = rest[time.Length..];
        if (rest.Length > 0 && rest[0] is ')' or ']') rest = rest[1..];
        // A time with no space after it is part of something else, like 1:48.5.
        if (rest.Length == 0 || !(char.IsWhiteSpace(rest[0]) || Separators.Contains(rest[0]))) return null;

        rest = rest.TrimStart();
        if (rest.Length > 0 && Separators.Contains(rest[0])) rest = rest[1..];
        var title = rest.Trim();
        if (title.Length == 0) return null;
        var info = new StringInfo(title);
        if (info.LengthInTextElements > MaxTitleLength) title = info.SubstringByTextElements(0, MaxTitleLength);
        return new Chapter(seconds, title);
    }

    /// <summary>"3:12" or "1:02:03": minutes and seconds, with hours optional. The last two parts have two digits.</summary>
    private static double? Seconds(string time)
    {
        var parts = time.Split(':');
        if (parts.Length is < 2 or > 3 || parts[0].Length is < 1 or > 2 || parts.Skip(1).Any(p => p.Length != 2)) return null;
        var values = new List<int>();
        foreach (var part in parts)
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var value)) return null;
            values.Add(value);
        }
        if (values.Skip(1).Any(v => v >= 60)) return null;
        return values.Aggregate(0, (total, value) => total * 60 + value);
    }
}
