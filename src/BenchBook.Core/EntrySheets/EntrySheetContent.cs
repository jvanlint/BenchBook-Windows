using BenchBook.Core.Markups;
using BenchBook.Core.Model;
using BenchBook.Core.Store;

namespace BenchBook.Core.EntrySheets;

/// <summary>
/// What an entry sheet prints, copied out of the store so the PDF can be drawn
/// away from it (behaviour.md, "Entry sheet PDF"; EntrySheetPDF.swift).
/// </summary>
public sealed record EntrySheetContent
{
    /// <summary>A box note on a picture: fractions of the image from its top-left corner.</summary>
    public sealed record Note(double X, double Y, double Width, double Height, int Number, string Text);

    /// <summary>A photo or reference image, with its caption and note boxes.</summary>
    public sealed record Picture(string FilePath, string Caption, IReadOnlyList<Note> Notes);

    /// <summary>A kit's details as the project's Kits tab has them.</summary>
    public sealed record KitDetails(string Manufacturer, string Name, string Scale, string Number);

    public required string ModelName { get; init; }
    public IReadOnlyList<KitDetails> Kits { get; init; } = [];
    /// <summary>"Open" or "Out of Box".</summary>
    public required string EntryClass { get; init; }
    public string Category { get; init; } = "";
    public string EntryNumber { get; init; } = "";
    public string EntrantName { get; init; } = "";
    public string History { get; init; } = "";
    public bool MentionsInstructions { get; init; } = true;
    public Picture? CoverPhoto { get; init; }
    public bool BuiltOutOfBox { get; init; }
    public string WorkDone { get; init; } = "";
    public IReadOnlyList<Picture> BuildPhotos { get; init; } = [];
    public string FinishNotes { get; init; } = "";
    public IReadOnlyList<Picture> References { get; init; } = [];

    /// <summary>The project's sheet as it prints now, or null if the project has none.</summary>
    public static EntrySheetContent? Make(LibraryStore store, LibraryLocation location, string projectId)
    {
        if (store.Project(projectId) is not { } project || store.EntrySheet(projectId) is not { } sheet) return null;
        return Make(store, location, project, sheet, store.EntrySheetItems(sheet.Id));
    }

    /// <summary>A sheet being edited, with its pictures, as it would print.</summary>
    public static EntrySheetContent Make(LibraryStore store, LibraryLocation location, Project project, EntrySheet sheet, IEnumerable<EntrySheetItem> items)
    {
        var kits = store.ProjectKits(project.Id);
        var aftermarket = store.AftermarketItems(project.Id);

        Picture? Make(string? assetId, string? caption, IEnumerable<Markup> notes)
        {
            if (assetId is null || store.Asset(assetId) is not { } asset || location.FullPath(asset.OriginalRelativePath) is not { } path) return null;
            return new Picture(path, (caption ?? "").Trim(), ImageNotes.Sorted(notes.Where(n => n.Kind == MarkupKinds.Note))
                .Select((n, i) => new Note(n.X, n.Y, n.Width, n.Height, i + 1, n.Text.Trim())).ToList());
        }

        var ordered = EntrySheetRules.InOrder(items);
        var photos = new List<Picture>();
        foreach (var item in ordered.Where(i => i.BuildPhotoId is not null))
            if (store.BuildPhoto(item.BuildPhotoId!) is { } photo && Make(photo.AssetId, item.Caption, store.BuildPhotoMarkups(photo.Id)) is { } picture)
                photos.Add(picture);
        var references = new List<Picture>();
        foreach (var item in ordered.Where(i => i.ReferenceId is not null))
            if (store.Reference(item.ReferenceId!) is { } reference && Make(reference.AssetId, item.Caption, store.Markups(reference.Id)) is { } picture)
                references.Add(picture);

        Picture? cover = null;
        if (sheet.ShowsProjectPhoto && project.ProjectPhotoId is { } coverId && store.BuildPhoto(coverId) is { } coverPhoto)
            cover = Make(coverPhoto.AssetId, null, []); // The cover shows the model itself; its notes are for the build pages.

        static string Trimmed(string? text) => (text ?? "").Trim();
        return new EntrySheetContent
        {
            ModelName = EntrySheetRules.ModelName(sheet, project),
            Kits = kits.OrderBy(k => k.CreatedAt).ThenBy(k => k.Id, StringComparer.Ordinal)
                .Select(k => new KitDetails(Trimmed(k.Brand), Trimmed(k.Name), Trimmed(k.Scale), Trimmed(k.Number))).ToList(),
            EntryClass = EntrySheetRules.ClassName(sheet.EntryClass),
            Category = Trimmed(sheet.Category),
            EntryNumber = Trimmed(sheet.EntryNumber),
            EntrantName = Trimmed(sheet.EntrantName),
            History = Trimmed(sheet.History),
            MentionsInstructions = sheet.MentionsInstructions,
            CoverPhoto = cover,
            BuiltOutOfBox = sheet.BuiltOutOfBox,
            WorkDone = EntrySheetRules.WorkDoneText(sheet, kits, aftermarket).Trim(),
            BuildPhotos = photos,
            FinishNotes = Trimmed(sheet.FinishNotes),
            References = references,
        };
    }

    /// <summary>The footer's first part, e.g. "Mosquito FB Mk.VI · A12 · 345".</summary>
    public string FooterName => string.Join(" · ", new[] { ModelName, Category, EntryNumber }.Where(s => s.Length > 0));
}
