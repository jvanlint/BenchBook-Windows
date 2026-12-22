namespace BenchBook.Core.Projects;

/// <summary>
/// The short text shown in the sidebar in place of a project's photo
/// (screens.md, "Sidebar"): "AH" for AH-64E, "F18" for F-18E Super Hornet,
/// "SM" for Spitfire Mk IX, "BI" for Bismarck. A port of the Mac's ProjectMonogram.
/// </summary>
public static class ProjectMonogram
{
    public static string Text(string name)
    {
        var words = name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return "";
        static bool Counts(char c) => char.IsLetter(c) || char.IsNumber(c);
        var characters = new string(words[0].Where(Counts).ToArray());
        var letters = new string(characters.TakeWhile(char.IsLetter).ToArray());
        if (letters.Length == 1)
        {
            // A letter and its number, as in F-18 or P-51.
            var digits = new string(characters.Skip(1).TakeWhile(char.IsNumber).Take(2).ToArray());
            return (letters + digits).ToUpperInvariant();
        }
        if (letters.Length == characters.Length && words.Length > 1 && words[1].FirstOrDefault(Counts) is var next && next != default)
        {
            // A plain word, then another: their first letters.
            return (letters[..Math.Min(1, letters.Length)] + next).ToUpperInvariant();
        }
        var source = letters.Length == 0 ? characters : letters;
        return source[..Math.Min(2, source.Length)].ToUpperInvariant();
    }
}
