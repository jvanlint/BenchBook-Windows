using BenchBook.Core.BuildPhotos;
using BenchBook.Core.Kits;
using BenchBook.Core.Library;
using BenchBook.Core.Model;
using BenchBook.Core.Paints;
using BenchBook.Core.Store;

namespace BenchBook.Core.EntrySheets;

/// <summary>
/// What an entry sheet starts with and shows, kept apart from the window so
/// it's testable (behaviour.md, "Competition entry sheet"; EntrySheet+Display.swift).
/// </summary>
public static class EntrySheetRules
{
    public const string OutOfBoxText = "Built from the kit with no changes or additions.";
    public const string InstructionsText = "The kit's instructions are enclosed.";

    /// <summary>"Open" or "Out of Box". Unknown values show as Open.</summary>
    public static string ClassName(string entryClass) => entryClass == EntrySheetClass.OutOfBox ? "Out of Box" : "Open";

    /// <summary>The name on the cover: the sheet's own, or the project's.</summary>
    public static string ModelName(EntrySheet sheet, Project project) =>
        string.IsNullOrWhiteSpace(sheet.ModelName) ? project.Name : sheet.ModelName.Trim();

    /// <summary>
    /// One line per aftermarket part fitted or being fitted (owned, WIP or
    /// Built), by name, after one line per kit when it builds from more
    /// than one, e.g. "• Eduard Cockpit set (FE1234) · Cockpit and interior,
    /// Photo-etch". Empty when there's nothing to list.
    /// </summary>
    public static string SuggestedWorkDone(IEnumerable<Kit> kits, IEnumerable<AftermarketItem> items)
    {
        var lines = new List<string>();
        var sortedKits = kits.OrderBy(k => k.CreatedAt).ThenBy(k => k.Id, StringComparer.Ordinal).ToList();
        if (sortedKits.Count > 1) lines.AddRange(sortedKits.Select(k => $"Parts from {KitText.DisplayName(k)}"));
        foreach (var item in AftermarketKinds.SortedInProject(items).Where(AftermarketKinds.IsInUse))
        {
            var line = string.IsNullOrEmpty(item.Manufacturer) ? item.ProductName : $"{item.Manufacturer} {item.ProductName}";
            if (!string.IsNullOrWhiteSpace(item.ProductNumber)) line += $" ({item.ProductNumber.Trim()})";
            var details = new List<string>();
            if (AftermarketKinds.TypeName(item.Type) is var type && type != "Other") details.Add(type);
            if (AftermarketKinds.MaterialName(item.Material) is { } material) details.Add(material);
            if (details.Count > 0) line += " · " + string.Join(", ", details);
            lines.Add(line);
        }
        return string.Join("\n", lines.Select(l => "• " + l));
    }

    /// <summary>The list as printed: as the user wrote it, or, until they edit it, what the project suggests.</summary>
    public static string WorkDoneText(EntrySheet sheet, IEnumerable<Kit> kits, IEnumerable<AftermarketItem> items) =>
        sheet.WorkDone ?? SuggestedWorkDone(kits, items);

    /// <summary>Only image references with a file can be printed.</summary>
    public static bool CanShow(Reference reference) => reference.Kind == ReferenceKind.Image && reference.AssetId is not null;

    /// <summary>A new picture's caption: the first line of a build photo's notes, or a reference's note.</summary>
    public static string? Caption(BuildPhoto photo) => BuildPhotoText.Caption(photo);

    /// <summary>The reference's note without its Markdown marks (#43).</summary>
    public static string? Caption(Reference reference) =>
        MarkdownNotes.PlainText(reference.Note).Trim() is { Length: > 0 } caption ? caption : null;

    /// <summary>By position, then when added, then id.</summary>
    public static List<EntrySheetItem> InOrder(IEnumerable<EntrySheetItem> items) =>
        items.OrderBy(i => i.Position).ThenBy(i => i.CreatedAt).ThenBy(i => i.Id, StringComparer.Ordinal).ToList();

    /// <summary>The <c>&lt;project name&gt; Entry Sheet.pdf</c> name, cleaned as for a project file.</summary>
    public static string SuggestedFileName(string projectName)
    {
        var projectFile = Backup.ProjectExporter.SuggestedFileName(projectName);
        return Path.GetFileNameWithoutExtension(projectFile) + " Entry Sheet.pdf";
    }
}

/// <summary>Starts a project's entry sheet and changes what's on it.</summary>
public static class EntrySheetService
{
    /// <summary>A new sheet's settings, as the Mac starts one: Open, the project photo shown, instructions mentioned.</summary>
    public static EntrySheet NewSheet(string projectId, DateTimeOffset now) => new()
    {
        Id = Ids.New(), CreatedAt = now, UpdatedAt = now, ProjectId = projectId,
        EntryClass = EntrySheetClass.Open, BuiltOutOfBox = false,
        ShowsProjectPhoto = true, MentionsInstructions = true,
    };

    /// <summary>The project's sheet, starting one if it has none.</summary>
    public static EntrySheet Start(LibraryStore store, string projectId)
    {
        if (store.EntrySheet(projectId) is { } existing) return existing;
        if (store.Project(projectId) is null) throw new InvalidOperationException("This project no longer exists.");
        var sheet = NewSheet(projectId, IsoDate.Now());
        store.InsertEntrySheet(sheet, [], projectId);
        return sheet;
    }

    /// <summary>
    /// Adds build photos after those already on the sheet, starting the sheet
    /// if needed. Photos already on it, or from another project, are skipped.
    /// Returns how many were added.
    /// </summary>
    public static int AddBuildPhotos(LibraryStore store, string projectId, IEnumerable<BuildPhoto> photos) =>
        Add(store, projectId, photos.Where(p => Ids.Comparer.Equals(p.ProjectId, projectId))
            .Select(p => (Photo: (string?)p.Id, Reference: (string?)null, Caption: EntrySheetRules.Caption(p))));

    /// <summary>
    /// Adds image references after those already on the sheet, starting the
    /// sheet if needed. Other kinds, references already on it, or from another
    /// project, are skipped. Returns how many were added.
    /// </summary>
    public static int AddReferences(LibraryStore store, string projectId, IEnumerable<Reference> references) =>
        Add(store, projectId, references.Where(r => Ids.Comparer.Equals(r.ProjectId, projectId) && EntrySheetRules.CanShow(r))
            .Select(r => (Photo: (string?)null, Reference: (string?)r.Id, Caption: EntrySheetRules.Caption(r))));

    private static int Add(LibraryStore store, string projectId, IEnumerable<(string? Photo, string? Reference, string? Caption)> pictures)
    {
        var now = IsoDate.Now();
        var existing = store.EntrySheet(projectId);
        var sheet = existing ?? NewSheet(projectId, now);
        var items = existing is null ? [] : store.EntrySheetItems(sheet.Id);
        var onSheet = new HashSet<string>(items.Select(i => i.BuildPhotoId ?? i.ReferenceId!), Ids.Comparer);
        int Next(bool photos) => items.Where(i => (i.BuildPhotoId is not null) == photos).Select(i => i.Position).DefaultIfEmpty(-1).Max() + 1;
        int photoPosition = Next(true), referencePosition = Next(false);

        var added = new List<EntrySheetItem>();
        foreach (var (photo, reference, caption) in pictures)
        {
            if (!onSheet.Add(photo ?? reference!)) continue;
            added.Add(new EntrySheetItem
            {
                Id = Ids.New(), CreatedAt = now, UpdatedAt = now, EntrySheetId = sheet.Id,
                BuildPhotoId = photo, ReferenceId = reference,
                Position = photo is not null ? photoPosition++ : referencePosition++,
                Caption = caption,
            });
        }
        if (existing is null || added.Count > 0) store.InsertEntrySheet(existing is null ? sheet : null, added, projectId);
        return added.Count;
    }

    /// <summary>Puts one section's pictures in this order, renumbering from 0.</summary>
    public static void Reorder(LibraryStore store, EntrySheet sheet, IReadOnlyList<EntrySheetItem> section)
    {
        var now = IsoDate.Now();
        var changed = new List<EntrySheetItem>();
        for (var i = 0; i < section.Count; i++)
        {
            if (section[i].Position == i) continue;
            section[i].Position = i;
            section[i].UpdatedAt = now;
            changed.Add(section[i]);
        }
        if (changed.Count > 0) Save(store, sheet, changed, touchSheet: false);
    }

    public static void Remove(LibraryStore store, EntrySheet sheet, EntrySheetItem item) =>
        store.DeleteEntrySheetItems([item.Id], sheet.ProjectId);

    /// <summary>
    /// Saves the sheet's fields and any changed captions, as typing pauses or
    /// the window closes. Emptied text is stored as missing, except the work
    /// done list, where empty means the user cleared it.
    /// </summary>
    public static bool Save(LibraryStore store, EntrySheet sheet, IReadOnlyCollection<EntrySheetItem> changedItems, bool touchSheet = true)
    {
        var now = IsoDate.Now();
        if (touchSheet) sheet.UpdatedAt = now;
        sheet.Tidy();
        foreach (var item in changedItems)
        {
            item.Caption = string.IsNullOrEmpty(item.Caption) ? null : item.Caption;
            item.UpdatedAt = now;
        }
        return store.UpdateEntrySheet(sheet, changedItems);
    }
}
