using BenchBook.Core.Model;
using BenchBook.Core.Store;

namespace BenchBook.Core.Projects;

/// <summary>
/// Adds, edits, ticks, rearranges and deletes a project's checklist items
/// (behaviour.md, "Checklist", #120). Each change saves, and counts as work
/// on the project.
/// </summary>
public static class Checklist
{
    /// <summary>The longest an item's text can be.</summary>
    public const int MaximumLength = 500;

    /// <summary>The checklist in its order: by place, then oldest first, then id.</summary>
    public static List<ChecklistItem> Sorted(IEnumerable<ChecklistItem> items) =>
        items.OrderBy(i => i.SortIndex).ThenBy(i => i.CreatedAt).ThenBy(i => i.Id.ToUpperInvariant(), StringComparer.Ordinal).ToList();

    public static List<ChecklistItem> Of(LibraryStore store, string projectId) => Sorted(store.ChecklistItems(projectId));

    /// <summary>"3 of 7 done".</summary>
    public static string Progress(IReadOnlyCollection<ChecklistItem> items) => $"{items.Count(i => i.Done):N0} of {items.Count:N0} done";

    /// <summary>One line, trimmed and kept to the maximum length; null when blank.</summary>
    public static string? Cleaned(string? text)
    {
        if (text is null) return null;
        var line = string.Join(" ", text.Split(['\r', '\n', '\u2028', '\u2029', '\u0085'])).Trim();
        if (line.Length == 0) return null;
        if (line.Length <= MaximumLength) return line;
        // Don't cut a surrogate pair in half.
        var cut = char.IsHighSurrogate(line[MaximumLength - 1]) ? MaximumLength - 1 : MaximumLength;
        return line[..cut];
    }

    /// <summary>Adds an item at the end of the list. Null for blank text.</summary>
    public static ChecklistItem? Add(LibraryStore store, string projectId, string text)
    {
        if (Cleaned(text) is not { } line) return null;
        var items = store.ChecklistItems(projectId);
        var now = IsoDate.Now();
        var item = new ChecklistItem
        {
            Id = Ids.New(), CreatedAt = now, UpdatedAt = now, ProjectId = projectId, Text = line,
            SortIndex = items.Count == 0 ? 0 : items.Max(i => i.SortIndex) + 1,
        };
        store.InsertChecklistItem(item);
        return item;
    }

    /// <summary>Changes the text. Clearing it deletes the item.</summary>
    public static void SetText(LibraryStore store, ChecklistItem item, string text)
    {
        if (Cleaned(text) is not { } line)
        {
            Delete(store, [item]);
            return;
        }
        if (line == item.Text) return;
        item.Text = line;
        item.UpdatedAt = IsoDate.Now();
        Save(store, [item]);
    }

    public static void SetDone(LibraryStore store, ChecklistItem item, bool done)
    {
        if (item.Done == done) return;
        item.Done = done;
        item.UpdatedAt = IsoDate.Now();
        Save(store, [item]);
    }

    /// <summary>
    /// Moves items to <paramref name="destination"/>, an index into
    /// <paramref name="shown"/> (the items on screen in order: all of them, or
    /// only the unticked ones), where they go before what was there. Items not
    /// shown keep their places around them. Every item is then numbered 0, 1, 2….
    /// </summary>
    public static void Move(LibraryStore store, string projectId, IReadOnlyCollection<int> offsets, int destination, IReadOnlyList<ChecklistItem> shown)
    {
        var moving = offsets.Where(o => o >= 0 && o < shown.Count).Distinct().Order().ToList();
        if (moving.Count == 0) return;
        var moved = moving.Select(o => shown[o]).ToList();
        var visible = shown.Where((_, index) => !moving.Contains(index)).ToList();
        var insertAt = destination - moving.Count(o => o < destination);
        visible.InsertRange(Math.Clamp(insertAt, 0, visible.Count), moved);
        Arrange(store, projectId, shown, visible);
    }

    /// <summary>
    /// Puts the shown items, in their new order, back into the places they held
    /// among all the project's items, then numbers every item.
    /// </summary>
    public static void Arrange(LibraryStore store, string projectId, IReadOnlyList<ChecklistItem> shown, IReadOnlyList<ChecklistItem> newOrder)
    {
        var all = Of(store, projectId);
        var shownIds = shown.Select(i => i.Id).ToHashSet(Ids.Comparer);
        // The store's copies, in the new order, go into the shown items' slots.
        var stored = all.ToDictionary(i => i.Id, Ids.Comparer);
        var queue = new Queue<ChecklistItem>(newOrder.Select(i => stored.GetValueOrDefault(i.Id)).OfType<ChecklistItem>());
        for (var index = 0; index < all.Count; index++)
            if (shownIds.Contains(all[index].Id) && queue.Count > 0) all[index] = queue.Dequeue();
        var changed = new List<ChecklistItem>();
        for (var index = 0; index < all.Count; index++)
        {
            if (all[index].SortIndex == index) continue;
            all[index].SortIndex = index;
            changed.Add(all[index]);
        }
        if (changed.Count > 0) Save(store, changed);
    }

    public static void Delete(LibraryStore store, IReadOnlyCollection<ChecklistItem> items)
    {
        if (items.Count > 0) store.DeleteChecklistItems(items);
    }

    private static void Save(LibraryStore store, IReadOnlyCollection<ChecklistItem> items)
    {
        if (!store.UpdateChecklistItems(items)) throw new ProjectException("This checklist item no longer exists.");
    }
}
