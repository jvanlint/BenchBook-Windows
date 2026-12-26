namespace BenchBook.Core.Kits;

/// <summary>
/// How a typed scale is stored (behaviour.md, "Scales", #117): "1:n". A bare
/// number is the second half of the ratio, so typing 72 means 1:72, and
/// "1/72" or "1 : 72" are tidied to the same. Anything else, such as "HO" or
/// "1:72 &amp; 1:48", is kept as typed, trimmed.
/// </summary>
public static class ScaleText
{
    /// <summary>"72", "1/72" and "1 : 72" become "1:72"; other text is trimmed.</summary>
    public static string Normalized(string? text)
    {
        var trimmed = (text ?? "").Trim();
        return Ratio(trimmed) ?? trimmed;
    }

    /// <summary>
    /// For text that may go on after the scale, such as an aftermarket part's
    /// "Scale or Fits": a scale at the start, before a comma, is tidied and the
    /// rest kept. "48, Tamiya F-16C" becomes "1:48, Tamiya F-16C".
    /// </summary>
    public static string NormalizedLeading(string? text)
    {
        var trimmed = (text ?? "").Trim();
        var comma = trimmed.IndexOf(',');
        if (comma < 0) return Normalized(trimmed);
        return Ratio(trimmed[..comma].Trim()) is { } scale ? scale + trimmed[comma..] : trimmed;
    }

    /// <summary>
    /// Splits an old "Scale or Fits" (#119) into a scale and the rest: "1:48,
    /// Tamiya F-16C" or "1/48 Tamiya F-16C" give "1:48" and "Tamiya F-16C";
    /// "48" gives "1:48" alone. Text that doesn't start with a scale is all
    /// rest. A bare number only counts before a comma or alone, so "2 sets"
    /// stays as it is.
    /// </summary>
    public static (string? Scale, string? Remainder) Split(string? text)
    {
        var trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0) return (null, null);
        if (Ratio(trimmed) is { } whole) return (whole, null);
        static string? Rest(string text) => text.Trim(',', ';', '-', '–', '—', ' ', '\t') is { Length: > 0 } kept ? kept.Trim() : null;
        var comma = trimmed.IndexOf(',');
        if (comma >= 0 && Ratio(trimmed[..comma].Trim()) is { } scale) return (scale, Rest(trimmed[(comma + 1)..]));
        if (trimmed.Any(char.IsWhiteSpace))
        {
            var space = Array.FindIndex(trimmed.ToCharArray(), char.IsWhiteSpace);
            var first = trimmed[..space];
            if (first.Any(c => c is ':' or '/') && Ratio(first) is { } leading) return (leading, Rest(trimmed[space..]));
        }
        return (null, trimmed);
    }

    /// <summary>
    /// "1:n" for a bare whole number n, or "1/n" or "1:n" with any spaces; null
    /// for anything else. Zero and leading zeros aren't scales.
    /// </summary>
    private static string? Ratio(string text)
    {
        string denominator;
        if (text.All(char.IsAsciiDigit))
        {
            denominator = text;
        }
        else
        {
            if (text.Count(c => c is ':' or '/') != 1) return null;
            var parts = text.Split(':', '/');
            if (parts[0].Trim() != "1") return null;
            denominator = parts[1].Trim();
        }
        if (denominator.Length is 0 or > 4 || !denominator.All(char.IsAsciiDigit) || denominator[0] == '0') return null;
        return "1:" + denominator;
    }
}
