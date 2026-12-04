using BenchBook.Core.Settings;

namespace BenchBook.Core;

/// <summary>What the welcome and the starting points need to know: whether the library has anything in it yet.</summary>
/// <param name="Paints">Paints, not counting mixes.</param>
/// <param name="OwnedPaints">Of those, the ones owned.</param>
public readonly record struct LibraryHoldings(long Projects, long Kits, long Paints, long Mixes, long OwnedPaints)
{
    /// <summary>No projects, kits or paints. Tags only exist on other things, so they don't count.</summary>
    public bool IsEmpty => Projects == 0 && Kits == 0 && Paints == 0 && Mixes == 0;
}

/// <summary>
/// What a new user sees: the welcome once, starting points while the library
/// is empty, and tips as features become useful (behaviour.md, "Getting started").
/// </summary>
public static class Onboarding
{
    /// <summary>
    /// Decides once, the first time it's asked: a new, empty library is welcomed;
    /// a library that already has anything in it never is, even if it's emptied
    /// later. Saves nothing: the caller saves the settings.
    /// </summary>
    public static bool TakeWelcome(AppSettings settings, bool libraryIsEmpty)
    {
        if (settings.WelcomeOffered) return false;
        settings.WelcomeOffered = true;
        return libraryIsEmpty;
    }

    /// <summary>The welcome's last step: "1,021 paints, 14 owned" and "37 kits", leaving out what's zero.</summary>
    public static List<string> ReadyLines(LibraryHoldings holdings)
    {
        static string Count(long n, string one, string many) => $"{n:N0} {(n == 1 ? one : many)}";
        var lines = new List<string>();
        if (holdings.Paints > 0)
        {
            var paints = Count(holdings.Paints, "paint", "paints");
            lines.Add(holdings.OwnedPaints > 0 ? $"{paints}, {holdings.OwnedPaints:N0} owned" : paints);
        }
        if (holdings.Kits > 0) lines.Add(Count(holdings.Kits, "kit", "kits"));
        return lines;
    }

    /// <summary>The tips, each shown once. Their ids are kept in the settings once closed.</summary>
    public static class Tips
    {
        public const string AddResearch = "addResearch";
        public const string TagReferences = "tagReferences";
        public const string DrawBox = "drawBox";
        public const string PaintsToBuy = "paintsToBuy";
        /// <summary>Also counts as seen once the welcome's paint step has been shown.</summary>
        public const string PaintLists = "paintLists";
    }

    /// <summary>
    /// The References tip to show for a project with this many references, or
    /// null. They come one at a time: each waits until the one before it is
    /// closed. (The Mac's Safari tip waits for the Edge and Chrome extension.)
    /// </summary>
    public static string? ReferencesTip(IReadOnlyCollection<string> seen, long referenceCount)
    {
        if (referenceCount < 1) return null;
        if (!seen.Contains(Tips.AddResearch)) return Tips.AddResearch;
        if (referenceCount >= 3 && !seen.Contains(Tips.TagReferences)) return Tips.TagReferences;
        return null;
    }
}
