using BenchBook.Core.Capture;
using BenchBook.Core.Model;
using BenchBook.Core.Store;

namespace BenchBook.Core.Projects;

/// <summary>How a project's References tab is sorted (#116), stored on the project as <c>referenceSort</c>.</summary>
public static class ReferenceSort
{
    public const string Name = "name", DateAdded = "dateAdded", Custom = "custom";

    public static readonly IReadOnlyList<string> All = [Name, DateAdded, Custom];

    /// <summary>The project's sort. Missing, or anything else, is Date Added.</summary>
    public static string Of(Project project) => project.ReferenceSort is Name or Custom ? project.ReferenceSort : DateAdded;

    /// <summary>Whether the tab runs A to Z or oldest first. Ignored by Custom Order.</summary>
    public static bool IsAscending(Project project) => project.ReferenceSortAscending ?? DefaultAscending(Of(project));

    /// <summary>The direction a sort starts in: names A to Z, dates newest first.</summary>
    public static bool DefaultAscending(string sort) => sort == Name;

    public static bool HasDirection(string sort) => sort != Custom;

    public static string DisplayName(string sort) => sort switch { Name => "Name", Custom => "Custom Order", _ => "Date Added" };
}

/// <summary>
/// Puts references in a project's order (behaviour.md, "Sorting references").
/// Pure, so the grid, tests and anything else that lists references agree.
/// </summary>
public static class ReferenceOrder
{
    /// <summary>
    /// The project's references in the order its References tab shows them, by
    /// the sort saved with the project, so the viewers step through them the same way.
    /// </summary>
    public static List<ReferenceEntry> InProject(LibraryStore store, string projectId)
    {
        var entries = store.ProjectReferences(projectId);
        return store.Project(projectId) is { } project ? Sorted(entries, ReferenceSort.Of(project), ReferenceSort.IsAscending(project)) : entries;
    }

    /// <summary>
    /// The entries in the order the sort shows them. Ties, and references
    /// without a place in the custom order, go by date added, then id.
    /// </summary>
    public static List<ReferenceEntry> Sorted(IEnumerable<ReferenceEntry> entries, string sort, bool ascending)
    {
        var list = entries.ToList();
        switch (sort)
        {
            case ReferenceSort.Name:
                var titles = list.ToDictionary(e => e, ReferenceText.FallbackTitle);
                list.Sort((a, b) => NaturalComparer.CompareLoosely(titles[a], titles[b]) is var c && c != 0 ? c : ByDate(a, b));
                if (!ascending) list.Reverse();
                return list;
            case ReferenceSort.Custom:
                list.Sort((a, b) => (a.Reference.SortIndex, b.Reference.SortIndex) switch
                {
                    ({ } x, { } y) when x != y => x.CompareTo(y),
                    ({ }, null) => -1,
                    (null, { }) => 1,
                    _ => ByDate(a, b),
                });
                return list;
            default:
                list.Sort(ByDate);
                if (!ascending) list.Reverse();
                return list;
        }
    }

    private static int ByDate(ReferenceEntry a, ReferenceEntry b)
    {
        var date = a.Reference.CapturedAt.CompareTo(b.Reference.CapturedAt);
        return date != 0 ? date : string.CompareOrdinal(a.Reference.Id.ToUpperInvariant(), b.Reference.Id.ToUpperInvariant());
    }

    /// <summary>
    /// The order with <paramref name="moving"/> taken out and put back, in their
    /// current order, next to the target: before it, or after it. Hidden
    /// references keep their places around it. Null when nothing would change,
    /// or the target is one being moved.
    /// </summary>
    public static List<string>? Moving(IEnumerable<string> moving, string target, bool after, IReadOnlyList<string> order)
    {
        var moved = new HashSet<string>(moving, Ids.Comparer);
        if (moved.Contains(target) || !order.Contains(target, Ids.Comparer)) return null;
        var block = order.Where(moved.Contains).ToList();
        if (block.Count == 0) return null;
        var rest = order.Where(id => !moved.Contains(id)).ToList();
        var index = rest.FindIndex(id => Ids.Comparer.Equals(id, target));
        rest.InsertRange(after ? index + 1 : index, block);
        return rest.SequenceEqual(order, Ids.Comparer) ? null : rest;
    }

    /// <summary>Move to Start or Move to End: before the first, or after the last, of the visible ones that aren't moving.</summary>
    public static List<string>? Moving(IEnumerable<string> moving, bool toEnd, IReadOnlyList<string> visible, IReadOnlyList<string> order)
    {
        var moved = new HashSet<string>(moving, Ids.Comparer);
        var others = visible.Where(id => !moved.Contains(id)).ToList();
        if (others.Count == 0) return null;
        return Moving(moved, toEnd ? others[^1] : others[0], toEnd, order);
    }
}
