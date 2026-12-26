namespace BenchBook.Core.Model;

// The record types mirror library.json (see library-format.md). Kinds, types,
// statuses and colours are kept as raw text, so a value this version doesn't
// know is written back unchanged.

public abstract class LibraryRecord
{
    public required string Id { get; set; }
    public required DateTimeOffset CreatedAt { get; set; }
    public required DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Optional text is missing when empty, never "".</summary>
    internal static string? Optional(string? text) => string.IsNullOrEmpty(text) ? null : text;

    /// <summary>Puts ids in canonical form and empties optional text to null.</summary>
    internal virtual void Tidy()
    {
        Id = Ids.Normalize(Id) ?? Id;
        CreatedAt = IsoDate.RoundToMilliseconds(CreatedAt);
        UpdatedAt = IsoDate.RoundToMilliseconds(UpdatedAt);
    }

    internal static string? TidyId(string? id) => id is null ? null : Ids.Normalize(id) ?? id;

    internal static DateTimeOffset? TidyDate(DateTimeOffset? date) =>
        date is { } value ? IsoDate.RoundToMilliseconds(value) : null;
}

public static class ProjectStatus
{
    public const string Researching = "researching";
    public const string InProgress = "inProgress";
    public const string Paused = "paused";
    public const string Completed = "completed";

    public static readonly IReadOnlyList<string> All = [Researching, InProgress, Paused, Completed];
}

/// <summary>
/// A build. Since schema 4 its kits are the kits whose projectId is its id; the
/// manufacturer, scale and kit number it used to have went into its notes.
/// </summary>
public sealed class Project : LibraryRecord
{
    public required string Name { get; set; }
    public required string Subject { get; set; }
    public string? MarkingsScheme { get; set; }
    public string? Notes { get; set; }
    /// <summary>Missing means researching.</summary>
    public string? Status { get; set; }
    /// <summary>A build photo shown in the header. One that no longer exists shows none. Schema 2.</summary>
    public string? ProjectPhotoId { get; set; }
    /// <summary>
    /// In the sidebar's Favourites. Schema 9, in backups only: project files
    /// leave it out, as a favourite is personal. Missing means false.
    /// </summary>
    public bool? Favorite { get; set; }
    /// <summary>
    /// How the References tab is sorted (#116, schema 11): <c>name</c>,
    /// <c>dateAdded</c> or <c>custom</c>. Missing, or anything else, means Date Added.
    /// </summary>
    public string? ReferenceSort { get; set; }
    /// <summary>Schema 11. Missing means the sort's own direction. Ignored for Custom Order.</summary>
    public bool? ReferenceSortAscending { get; set; }

    /// <summary>True for a favourite.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsFavorite => Favorite == true;

    internal override void Tidy()
    {
        base.Tidy();
        MarkingsScheme = Optional(MarkingsScheme);
        Notes = Optional(Notes);
        Status = Optional(Status);
        ProjectPhotoId = TidyId(Optional(ProjectPhotoId));
        // Written only when true, as the Mac writes it.
        Favorite = Favorite == true ? true : null;
        ReferenceSort = Optional(ReferenceSort);
    }
}

public static class ReferenceKind
{
    public const string Image = "image";
    public const string Pdf = "pdf";
    public const string Markdown = "markdown";
    public const string Webpage = "webpage";
    public const string VideoLink = "videoLink";
    public const string TextSnippet = "textSnippet";
    public const string Note = "note";

    /// <summary>Kinds whose reference must have a stored file.</summary>
    public static bool HasAsset(string kind) => kind is Image or Pdf or Markdown;
}

public sealed class Reference : LibraryRecord
{
    public required string ProjectId { get; set; }
    public required string Kind { get; set; }
    public string? Title { get; set; }
    public string? Note { get; set; }
    public string? Text { get; set; }
    public string? SourcePageUrl { get; set; }
    public string? OriginalResourceUrl { get; set; }
    public required DateTimeOffset CapturedAt { get; set; }
    public string? AssetId { get; set; }
    public string? VideoChannel { get; set; }
    public string? VideoChannelUrl { get; set; }
    public double? VideoDurationSeconds { get; set; }
    public DateTimeOffset? VideoPublishedAt { get; set; }
    public string? VideoDescription { get; set; }
    public DateTimeOffset? VideoInfoFetchedAt { get; set; }
    public string? LinkSiteName { get; set; }
    public string? LinkDescription { get; set; }
    public DateTimeOffset? LinkPreviewFetchedAt { get; set; }
    /// <summary>
    /// Its place in the project's custom order, from 0 (#116, schema 11). Missing
    /// comes after every reference with one. Cleared when it moves to another project.
    /// </summary>
    public int? SortIndex { get; set; }

    internal override void Tidy()
    {
        base.Tidy();
        ProjectId = TidyId(ProjectId)!;
        AssetId = TidyId(Optional(AssetId));
        Title = Optional(Title);
        Note = Optional(Note);
        Text = Optional(Text);
        SourcePageUrl = Optional(SourcePageUrl);
        OriginalResourceUrl = Optional(OriginalResourceUrl);
        CapturedAt = IsoDate.RoundToMilliseconds(CapturedAt);
        VideoChannel = Optional(VideoChannel);
        VideoChannelUrl = Optional(VideoChannelUrl);
        VideoPublishedAt = TidyDate(VideoPublishedAt);
        VideoDescription = Optional(VideoDescription);
        VideoInfoFetchedAt = TidyDate(VideoInfoFetchedAt);
        LinkSiteName = Optional(LinkSiteName);
        LinkDescription = Optional(LinkDescription);
        LinkPreviewFetchedAt = TidyDate(LinkPreviewFetchedAt);
    }
}

public sealed class Asset : LibraryRecord
{
    /// <summary>Relative to the library root, with "/" separators, e.g. Originals/&lt;id&gt;.jpg.</summary>
    public required string OriginalRelativePath { get; set; }
    public string? OriginalFilename { get; set; }
    public required string MimeType { get; set; }
    public required long ByteCount { get; set; }
    public required string Sha256 { get; set; }
    public int? PixelWidth { get; set; }
    public int? PixelHeight { get; set; }

    internal override void Tidy()
    {
        base.Tidy();
        OriginalFilename = Optional(OriginalFilename);
        Sha256 = Sha256.ToLowerInvariant();
    }
}

public sealed class Tag : LibraryRecord
{
    public required string Name { get; set; }
    public required string NormalizedName { get; set; }
    /// <summary>Missing means the app's accent colour.</summary>
    public string? Color { get; set; }

    internal override void Tidy()
    {
        base.Tidy();
        Color = Optional(Color);
    }
}

public sealed class ReferenceTag : LibraryRecord
{
    public required string ReferenceId { get; set; }
    public required string TagId { get; set; }

    internal override void Tidy()
    {
        base.Tidy();
        ReferenceId = TidyId(ReferenceId)!;
        TagId = TidyId(TagId)!;
    }
}

public sealed class VideoMoment : LibraryRecord
{
    public required string ReferenceId { get; set; }
    public required double OffsetSeconds { get; set; }
    public string? Title { get; set; }
    public string? Note { get; set; }

    internal override void Tidy()
    {
        base.Tidy();
        ReferenceId = TidyId(ReferenceId)!;
        Title = Optional(Title);
        Note = Optional(Note);
    }
}

/// <summary>
/// A note, highlight or arrow on a PDF, or a note box or oval on an image or a
/// build photo. Exactly one of <see cref="ReferenceId"/> and <see cref="BuildPhotoId"/> is set.
/// </summary>
public sealed class Markup : LibraryRecord
{
    public string? ReferenceId { get; set; }
    /// <summary>A build photo's notes are on page 0, placed like an image's: "note" for a box, "ellipse" for an oval (#108). Schema 2.</summary>
    public string? BuildPhotoId { get; set; }
    public required int PageIndex { get; set; }
    public required string Kind { get; set; }
    public required string Color { get; set; }
    public required double X { get; set; }
    public required double Y { get; set; }
    public required double Width { get; set; }
    public required double Height { get; set; }
    /// <summary>Pairs: x1, y1, x2, y2, … Empty for notes.</summary>
    public double[] Points { get; set; } = [];
    public string Text { get; set; } = "";

    internal override void Tidy()
    {
        base.Tidy();
        ReferenceId = TidyId(Optional(ReferenceId));
        BuildPhotoId = TidyId(Optional(BuildPhotoId));
        Points ??= [];
        Text ??= "";
    }
}

public sealed class Paint : LibraryRecord
{
    public required string Brand { get; set; }
    public required string Range { get; set; }
    public required string Code { get; set; }
    public required string Name { get; set; }
    public string? Notes { get; set; }
    public string? SwatchHex { get; set; }
    /// <summary>A standard system's raw value, e.g. "fs595"; empty for none. Schema 5.</summary>
    public string StandardSystem { get; set; } = "";
    /// <summary>The code within the system, e.g. "36270"; for Multiple and Custom, the whole text.</summary>
    public required string StandardCode { get; set; }
    /// <summary>"none", "closest" or "exact"; empty for Not Set, and when there's no system. Schema 5.</summary>
    public string Match { get; set; } = "";
    /// <summary>A paint type's raw value, e.g. "lacquer"; empty for Not Set. Schema 5.</summary>
    public string Type { get; set; } = "";
    /// <summary>A custom mix, made from other paints by its recipe. Its code may be empty. Schema 6.</summary>
    public bool IsMix { get; set; }
    public required string IdentityKey { get; set; }

    /// <summary>The paint's standard, or null for none.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public PaintStandard? Standard => PaintStandard.From(StandardSystem, StandardCode);

    internal override void Tidy()
    {
        base.Tidy();
        Notes = Optional(Notes);
        SwatchHex = Optional(SwatchHex);
        StandardSystem ??= "";
        StandardCode ??= "";
        Match ??= "";
        Type ??= "";
    }
}

/// <summary>One line of a mix's recipe. Schema 6.</summary>
public sealed class PaintMixPart : LibraryRecord
{
    /// <summary>A paint with IsMix set.</summary>
    public required string MixId { get; set; }
    /// <summary>A paint that isn't a mix, once per mix.</summary>
    public required string PaintId { get; set; }
    /// <summary>More than zero, e.g. 3 or 1.5.</summary>
    public required double Parts { get; set; }
    /// <summary>The line's place in the recipe, from 0.</summary>
    public required int Position { get; set; }

    internal override void Tidy()
    {
        base.Tidy();
        MixId = TidyId(MixId)!;
        PaintId = TidyId(PaintId)!;
    }
}

public sealed class OwnedPaint : LibraryRecord
{
    public required string PaintId { get; set; }

    internal override void Tidy()
    {
        base.Tidy();
        PaintId = TidyId(PaintId)!;
    }
}

public sealed class ProjectPaint : LibraryRecord
{
    public required string ProjectId { get; set; }
    public string? PaintId { get; set; }
    /// <summary>The guide colour's standard system, as for paints; empty for none. Schema 5.</summary>
    public string StandardSystem { get; set; } = "";
    /// <summary>The guide colour's code, e.g. "36270". Null when there's no system.</summary>
    public string? Standard { get; set; }
    public string? UsedFor { get; set; }
    public string? Notes { get; set; }

    /// <summary>The guide colour, or null for none.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public PaintStandard? GuideStandard => PaintStandard.From(StandardSystem, Standard);

    internal override void Tidy()
    {
        base.Tidy();
        ProjectId = TidyId(ProjectId)!;
        PaintId = TidyId(Optional(PaintId));
        StandardSystem ??= "";
        Standard = Optional(Standard);
        UsedFor = Optional(UsedFor);
        Notes = Optional(Notes);
    }
}

/// <summary>
/// An aftermarket part in the library's catalogue, one physical item, in one
/// project at most, like a kit (schema 13.0.0, #119).
/// </summary>
public sealed class AftermarketItem : LibraryRecord, IStashEntry
{
    /// <summary>The project using it; missing for none. Optional from 13.0.0.</summary>
    public string? ProjectId { get; set; }
    public required string ProductName { get; set; }
    public required string Manufacturer { get; set; }
    public string? ProductNumber { get; set; }
    /// <summary>What the part is: <c>AftermarketKinds.Types</c>.</summary>
    public required string Type { get; set; }
    /// <summary>What it's made of, if anything: <c>AftermarketKinds.Materials</c>. Schema 7.0.0.</summary>
    public string? Material { get; set; }
    /// <summary>As for kits from 13.0.0: "bnib", "opened", "wip" or "built". Unknown values show as BNIB and are kept.</summary>
    public required string Status { get; set; }
    /// <summary>Before 13.0.0 only: "Scale or Fits". Read from older files and split into Scale and Fits; never written.</summary>
    public string? ScaleCompatibility { get; set; }
    public string? Scale { get; set; }
    /// <summary>The kit or subject, e.g. "Tamiya F-16C".</summary>
    public string? Fits { get; set; }
    /// <summary>False for a part the user wants but hasn't got. Missing reads as true.</summary>
    public bool Owned { get; set; } = true;
    /// <summary>1 to 5. Other values read as no rating.</summary>
    public int? Rating { get; set; }
    public decimal? PricePaid { get; set; }
    public bool ForSale { get; set; }
    /// <summary>Kept when ForSale is false.</summary>
    public decimal? SalePrice { get; set; }
    public string? ProductUrl { get; set; }
    public string? Notes { get; set; }
    public string? ImageAssetId { get; set; }

    internal override void Tidy()
    {
        base.Tidy();
        ProjectId = TidyId(Optional(ProjectId));
        ProductNumber = Optional(ProductNumber);
        ScaleCompatibility = Optional(ScaleCompatibility);
        Scale = Optional(Scale);
        Fits = Optional(Fits);
        Rating = Rating is >= 1 and <= 5 ? Rating : null;
        ProductUrl = Optional(ProductUrl);
        Notes = Optional(Notes);
        Material = Optional(Material);
        ImageAssetId = TidyId(Optional(ImageAssetId));
    }

    string IStashEntry.Brand { get => Manufacturer; set => Manufacturer = value; }
    string IStashEntry.Name { get => ProductName; set => ProductName = value; }
    string? IStashEntry.Number { get => ProductNumber; set => ProductNumber = value; }
    string? IStashEntry.Link { get => ProductUrl; set => ProductUrl = value; }
}

/// <summary>
/// A kit or an aftermarket part, as a stash file and the shared rules see it
/// (#119): one physical thing with a brand, name, scale, number and link,
/// owned or not, with a kit status, rating and prices.
/// </summary>
public interface IStashEntry
{
    string Id { get; }
    DateTimeOffset CreatedAt { get; }
    DateTimeOffset UpdatedAt { get; set; }
    string Brand { get; set; }
    string Name { get; set; }
    string? Scale { get; set; }
    string? Number { get; set; }
    string? Link { get; set; }
    bool Owned { get; set; }
    string Status { get; set; }
    int? Rating { get; set; }
    decimal? PricePaid { get; set; }
    bool ForSale { get; set; }
    decimal? SalePrice { get; set; }
    string? Notes { get; set; }
    string? ProjectId { get; set; }
}

public static class BuildPhotoStage
{
    public const string Wip = "wip";
    public const string Completed = "completed";
}

/// <summary>The user's own photo of a build, kept apart from its references. Schema 2.</summary>
public sealed class BuildPhoto : LibraryRecord
{
    public required string ProjectId { get; set; }
    /// <summary>Always an image.</summary>
    public required string AssetId { get; set; }
    /// <summary>The first line is its caption.</summary>
    public string? Notes { get; set; }
    /// <summary>From EXIF when it was added, else when it was added. The user can change it.</summary>
    public required DateTimeOffset TakenAt { get; set; }
    /// <summary>"wip" or "completed". Unknown values show as WIP and are kept.</summary>
    public required string Stage { get; set; }

    internal override void Tidy()
    {
        base.Tidy();
        ProjectId = TidyId(ProjectId)!;
        AssetId = TidyId(AssetId)!;
        Notes = Optional(Notes);
        TakenAt = IsoDate.RoundToMilliseconds(TakenAt);
    }
}

public sealed class BuildPhotoTag : LibraryRecord
{
    public required string BuildPhotoId { get; set; }
    public required string TagId { get; set; }

    internal override void Tidy()
    {
        base.Tidy();
        BuildPhotoId = TidyId(BuildPhotoId)!;
        TagId = TidyId(TagId)!;
    }
}

public static class KitStatus
{
    public const string Bnib = "bnib";
    public const string Opened = "opened";
    public const string Wip = "wip";
    public const string Built = "built";

    public static readonly IReadOnlyList<string> All = [Bnib, Opened, Wip, Built];
}

/// <summary>One physical model kit in the library's catalogue. Schema 3.</summary>
public sealed class Kit : LibraryRecord, IStashEntry
{
    public required string Brand { get; set; }
    /// <summary>The product's name as on the box.</summary>
    public required string Name { get; set; }
    public string? Scale { get; set; }
    /// <summary>The maker's number, as text so leading zeros and dashes stay.</summary>
    public string? Number { get; set; }
    /// <summary>False for a kit the user wants but hasn't got.</summary>
    public required bool Owned { get; set; }
    /// <summary>"bnib", "opened", "wip" or "built". Unknown values show as BNIB and are kept.</summary>
    public required string Status { get; set; }
    /// <summary>1 to 5. Other values read as no rating.</summary>
    public int? Rating { get; set; }
    public string? Link { get; set; }
    /// <summary>In the library's one currency, which isn't stored.</summary>
    public decimal? PricePaid { get; set; }
    public required bool ForSale { get; set; }
    /// <summary>Kept when ForSale is false.</summary>
    public decimal? SalePrice { get; set; }
    public string? Notes { get; set; }
    /// <summary>Box art. Copies of a kit can share one asset.</summary>
    public string? PictureAssetId { get; set; }
    /// <summary>The project building it; missing for none. Schema 4.</summary>
    public string? ProjectId { get; set; }

    internal override void Tidy()
    {
        base.Tidy();
        Scale = Optional(Scale);
        Number = Optional(Number);
        Rating = Rating is >= 1 and <= 5 ? Rating : null;
        Link = Optional(Link);
        Notes = Optional(Notes);
        PictureAssetId = TidyId(Optional(PictureAssetId));
        ProjectId = TidyId(Optional(ProjectId));
    }
}

public static class EntrySheetClass
{
    public const string Open = "open";
    public const string OutOfBox = "outOfBox";

    public static readonly IReadOnlyList<string> All = [Open, OutOfBox];
}

/// <summary>
/// A project's competition entry sheet: what goes in the PDF handed in with
/// the model at a show. At most one per project. Schema 8.0.0.
/// </summary>
public sealed class EntrySheet : LibraryRecord
{
    public required string ProjectId { get; set; }
    /// <summary>The name on the cover. Missing uses the project's name.</summary>
    public string? ModelName { get; set; }
    /// <summary>"open" or "outOfBox". Unknown values show as Open and are kept.</summary>
    public required string EntryClass { get; set; }
    /// <summary>The show's category code, e.g. "A12".</summary>
    public string? Category { get; set; }
    public string? EntryNumber { get; set; }
    /// <summary>A personal detail: left out of project files without them. Missing prints no name.</summary>
    public string? EntrantName { get; set; }
    /// <summary>"About the model", on the cover.</summary>
    public string? History { get; set; }
    /// <summary>Missing until the user edits the list. Empty is kept: the user cleared it.</summary>
    public string? WorkDone { get; set; }
    public required bool BuiltOutOfBox { get; set; }
    public string? FinishNotes { get; set; }
    public required bool ShowsProjectPhoto { get; set; }
    public required bool MentionsInstructions { get; set; }

    internal override void Tidy()
    {
        base.Tidy();
        ProjectId = TidyId(ProjectId)!;
        ModelName = Optional(ModelName);
        Category = Optional(Category);
        EntryNumber = Optional(EntryNumber);
        EntrantName = Optional(EntrantName);
        History = Optional(History);
        FinishNotes = Optional(FinishNotes);
        // WorkDone isn't tidied: "" means the user emptied the list.
    }
}

/// <summary>A build photo or image reference chosen for an entry sheet. Schema 8.0.0.</summary>
public sealed class EntrySheetItem : LibraryRecord
{
    public required string EntrySheetId { get; set; }
    /// <summary>Exactly one of this and <see cref="ReferenceId"/> is set. Prints under Work Done.</summary>
    public string? BuildPhotoId { get; set; }
    /// <summary>An image reference. Prints under Colour Scheme and Markings.</summary>
    public string? ReferenceId { get; set; }
    /// <summary>Order within its section, from 0. Ties go by createdAt, then id.</summary>
    public required int Position { get; set; }
    public string? Caption { get; set; }

    internal override void Tidy()
    {
        base.Tidy();
        EntrySheetId = TidyId(EntrySheetId)!;
        BuildPhotoId = TidyId(Optional(BuildPhotoId));
        ReferenceId = TidyId(Optional(ReferenceId));
        Caption = Optional(Caption);
    }
}

/// <summary>One line of a project's checklist (#120): something to check or do. Schema 12.0.0.</summary>
public sealed class ChecklistItem : LibraryRecord
{
    public required string ProjectId { get; set; }
    /// <summary>One line, up to 500 characters, not empty.</summary>
    public required string Text { get; set; }
    /// <summary>Ticked off.</summary>
    public bool Done { get; set; }
    /// <summary>Its place in the list, from 0. Ties go by createdAt, then id.</summary>
    public int SortIndex { get; set; }

    internal override void Tidy()
    {
        base.Tidy();
        ProjectId = TidyId(ProjectId)!;
    }
}
