using BenchBook.Core.Capture;
using BenchBook.Core.Links;
using BenchBook.Core.Model;
using BenchBook.Core.Store;

namespace BenchBook.Core.Paints;

public static class AftermarketKinds
{
    /// <summary>What a part is, stored in <c>type</c> (schema 7.0.0, #2; decals3D and airframe from 13.0.0).</summary>
    public static readonly IReadOnlyList<string> Types =
    [
        "decals", "decals3D", "masks", "wheels", "tracks", "guns", "ordnance", "interior", "seats", "engine", "exhaust",
        "airframe", "undercarriage", "figures", "detailSet", "conversion", "other",
    ];

    /// <summary>What a part is made of, stored in <c>material</c>. A part may have none, e.g. decals.</summary>
    public static readonly IReadOnlyList<string> Materials = ["resin", "photoEtch", "printed3D", "metal", "brass", "plastic", "rubber", "other"];

    /// <summary>The statuses before schema 13.0.0, only read to convert old parts (#119).</summary>
    public static readonly IReadOnlyList<string> OldStatuses = ["considering", "ordered", "inStash", "using", "used", "notUsing"];

    /// <summary>A type this version doesn't know, e.g. from a newer app, shows as Other. These are also the CSV names.</summary>
    public static string TypeName(string type) => type switch
    {
        "decals" => "Decals",
        "decals3D" => "3D decals",
        "masks" => "Masks",
        "wheels" => "Wheels",
        "tracks" => "Tracks",
        "guns" => "Guns and barrels",
        "ordnance" => "Ordnance",
        "interior" => "Cockpit and interior",
        "seats" => "Seats",
        "engine" => "Engine",
        "exhaust" => "Exhaust",
        "airframe" => "Airframe",
        "undercarriage" => "Undercarriage",
        "figures" => "Figures",
        "detailSet" => "Detail set",
        "conversion" => "Conversion",
        _ => "Other",
    };

    /// <summary>Null for none. A material this version doesn't know shows as Other. These are also the CSV names.</summary>
    public static string? MaterialName(string? material) => material switch
    {
        null or "" => null,
        "resin" => "Resin",
        "photoEtch" => "Photo-etch",
        "printed3D" => "3D printed",
        "metal" => "Metal",
        "brass" => "Brass",
        "plastic" => "Plastic",
        "rubber" => "Rubber or vinyl",
        _ => "Other",
    };

    /// <summary>Decals of either kind, which have no material.</summary>
    public static bool IsDecals(string type) => type is "decals" or "decals3D";

    /// <summary>From a CSV file: the English name or the stored value, in any case. Null if it's neither.</summary>
    public static string? TypeFromCsv(string text)
    {
        var key = text.Trim().ToLowerInvariant();
        return Types.FirstOrDefault(t => TypeName(t).ToLowerInvariant() == key || t.ToLowerInvariant() == key);
    }

    /// <summary>From a CSV file: the English name or the stored value, in any case. Null if it's neither.</summary>
    public static string? MaterialFromCsv(string text)
    {
        var key = text.Trim().ToLowerInvariant();
        return Materials.FirstOrDefault(m => MaterialName(m)!.ToLowerInvariant() == key || m.ToLowerInvariant() == key);
    }

    private static readonly (string Type, string[] Words)[] TitleRules =
    [
        ("decals3D", ["3d decal"]),
        ("decals", ["decal", "marking", "stencil"]),
        ("masks", ["mask"]),
        ("seats", ["seat"]),
        ("undercarriage", ["undercarriage", "landing gear", "gear bay", "wheel well"]),
        ("wheels", ["wheel", "tyre", "tire"]),
        ("exhaust", ["exhaust", "nozzle"]),
        ("airframe", ["pitot", "antenna", "probe", "fin cap", "aerial"]),
        ("engine", ["engine"]),
        ("guns", ["gun", "barrel", "cannon"]),
        ("ordnance", ["bomb", "missile", "rocket", "ordnance", "pylon"]),
        ("tracks", ["track"]),
        ("figures", ["figure", "pilot", "crew"]),
        ("interior", ["cockpit", "interior", "instrument panel"]),
        ("conversion", ["conversion"]),
    ];

    /// <summary>A guess from a product's title, for Scalemates rows (behaviour.md, "Aftermarket › Import"): first match wins. Null when nothing fits.</summary>
    public static string? GuessType(string title)
    {
        var text = " " + title.ToLowerInvariant() + " ";
        return TitleRules.FirstOrDefault(r => r.Words.Any(text.Contains)).Type;
    }

    /// <summary>A material guessed from a product's title, or null.</summary>
    public static string? GuessMaterial(string title)
    {
        var text = " " + title.ToLowerInvariant().Replace('-', ' ') + " ";
        var words = System.Text.RegularExpressions.Regex.Split(title, @"[^\p{L}\p{N}]+").Where(w => w.Length > 0).ToHashSet(StringComparer.Ordinal);
        if (text.Contains("resin")) return "resin";
        if (text.Contains("photo etch") || text.Contains("photoetch") || words.Contains("PE")) return "photoEtch";
        if (text.Contains("3d print") || text.Contains(" 3d ")) return "printed3D";
        if (text.Contains("brass")) return "brass";
        if (text.Contains("metal")) return "metal";
        return null;
    }

    /// <summary>e.g. "Wheels · Resin", or "Decals" with no material.</summary>
    public static string Description(AftermarketItem item) =>
        MaterialName(item.Material) is { } material ? $"{TypeName(item.Type)} · {material}" : TypeName(item.Type);

    /// <summary>
    /// A type from before schema 7.0.0 as a part and a material. The old
    /// material types become Other made of that material; the rest are kept
    /// with no material. Unknown types are kept as they are.
    /// </summary>
    public static (string Type, string? Material) FromSchema6(string type) => type switch
    {
        "resin" or "photoEtch" or "printed3D" or "metal" => ("other", type),
        _ => (type, null),
    };

    /// <summary>"BNIB", or "Not Owned" for a part that isn't owned.</summary>
    public static string StatusOrNotOwned(AftermarketItem item) => item.Owned ? Kits.KitText.StatusName(item.Status) : "Not Owned";

    /// <summary>1 to 5, or null.</summary>
    public static int? Stars(AftermarketItem item) => item.Rating is >= 1 and <= 5 ? item.Rating : null;

    /// <summary>BNIB, Opened, WIP, Built, then parts that aren't owned.</summary>
    public static int StatusSortKey(AftermarketItem item) =>
        item.Owned ? KitStatus.All.ToList().IndexOf(Kits.KitText.Shown(item.Status)) : KitStatus.All.Count;

    /// <summary>In the catalogue: by brand, name and number, then the order they were added.</summary>
    public static List<AftermarketItem> Sorted(IEnumerable<AftermarketItem> items) =>
        items.OrderBy(i => i.Manufacturer, NaturalComparer.Instance)
            .ThenBy(i => i.ProductName, NaturalComparer.Instance)
            .ThenBy(i => i.ProductNumber ?? "", NaturalComparer.Instance)
            .ThenBy(i => i.CreatedAt)
            .ToList();

    /// <summary>In a project's Aftermarket tab: by name, then the order they were added.</summary>
    public static List<AftermarketItem> SortedInProject(IEnumerable<AftermarketItem> items) =>
        items.OrderBy(i => i.ProductName, NaturalComparer.Instance).ThenBy(i => i.CreatedAt).ToList();

    /// <summary>e.g. "Galaxy Models · G48-012".</summary>
    public static string SecondaryLine(AftermarketItem item) =>
        string.Join(" · ", new[] { item.Manufacturer, item.ProductNumber ?? "" }.Where(s => s.Length > 0));

    /// <summary>e.g. "Galaxy Models 50th Anniversary 2015".</summary>
    public static string DisplayName(AftermarketItem item) =>
        item.Manufacturer.Length == 0 ? item.ProductName : $"{item.Manufacturer} {item.ProductName}";

    /// <summary>"3 parts", "1 part".</summary>
    public static string Count(int count) => $"{count:N0} {(count == 1 ? "part" : "parts")}";

    /// <summary>Still to buy for a build: not owned, and in a project that isn't Completed.</summary>
    public static bool IsNeeded(AftermarketItem item, IReadOnlyDictionary<string, Project> projects) =>
        !item.Owned && item.ProjectId is { } id && projects.TryGetValue(id, out var project) && project.Status != ProjectStatus.Completed;

    /// <summary>Fitted or being fitted: owned and WIP or Built. An entry sheet lists these.</summary>
    public static bool IsInUse(AftermarketItem item) => item.Owned && item.Status is KitStatus.Wip or KitStatus.Built;
}

/// <summary>
/// Converts parts from before the catalogue (behaviour.md, "Upgrading from
/// schema 12", stored): each old status becomes Owned and a kit status, and
/// "Scale or Fits" becomes a scale and Fits.
/// </summary>
public static class AftermarketUpgrade
{
    /// <param name="LeavesProject">Not using: the part goes back to the catalogue.</param>
    public sealed record Converted(bool Owned, string Status, string? Scale, string? Fits, string? Notes, bool LeavesProject);

    /// <summary>The new values for a part with an old status; null if its status isn't an old one.</summary>
    public static Converted? Convert(string status, string? scaleOrFits, string? notes, string? projectName)
    {
        if (!AftermarketKinds.OldStatuses.Contains(status)) return null;
        var (scale, fits) = Kits.ScaleText.Split(scaleOrFits);
        var lines = new List<string>();
        if (notes?.Trim() is { Length: > 0 } kept) lines.Add(kept);
        if (status == "ordered") lines.Add("Ordered");
        if (status == "notUsing" && projectName is not null) lines.Add($"Not used for {projectName}");
        var (owned, newStatus) = status switch
        {
            "considering" or "ordered" => (false, KitStatus.Bnib),
            "using" => (true, KitStatus.Wip),
            "used" => (true, KitStatus.Built),
            _ => (true, KitStatus.Bnib),
        };
        return new Converted(owned, newStatus, scale, fits, lines.Count == 0 ? null : string.Join("\n", lines), status == "notUsing");
    }

    /// <summary>Converts the part in place if it has an old status. Its dates stay as they were. True if it changed.</summary>
    public static bool Apply(AftermarketItem item, string? projectName)
    {
        if (Convert(item.Status, item.ScaleCompatibility, item.Notes, projectName) is not { } converted)
        {
            // A part from 13.0.0 or later never has the old text.
            if (item.ScaleCompatibility is null) return false;
            item.ScaleCompatibility = null;
            return true;
        }
        item.Owned = converted.Owned;
        item.Status = converted.Status;
        item.Scale ??= converted.Scale;
        item.Fits = converted.Fits;
        item.Notes = converted.Notes;
        item.ScaleCompatibility = null;
        if (converted.LeavesProject) item.ProjectId = null;
        return true;
    }
}

/// <summary>A part being created or edited. Nothing is stored until the user saves.</summary>
public sealed record AftermarketDraft
{
    public string ProductName { get; init; } = "";
    public string Manufacturer { get; init; } = "";
    public string ProductNumber { get; init; } = "";
    public string Type { get; init; } = "decals";
    /// <summary>Null for none, and always for decals.</summary>
    public string? Material { get; init; }
    public string Scale { get; init; } = "";
    public string Fits { get; init; } = "";
    public bool Owned { get; init; } = true;
    /// <summary>The status as shown; an unknown stored status shows as BNIB.</summary>
    public string Status { get; init; } = KitStatus.Bnib;
    public int? Stars { get; init; }
    public string ProductUrl { get; init; } = "";
    public string PricePaid { get; init; } = "";
    public bool ForSale { get; init; }
    public string SalePrice { get; init; } = "";
    public string Notes { get; init; } = "";

    public bool HasValidName => ProductName.Trim().Length > 0;

    /// <summary>The product page, with "https://" added if it was left off. Null when empty or not a web address.</summary>
    public string? ParsedUrl => Kits.WebAddress.Parse(ProductUrl);

    public bool HasValidUrl => ProductUrl.Trim().Length == 0 || ParsedUrl is not null;
    public bool HasValidPricePaid => PricePaid.Trim().Length == 0 || Kits.KitPrice.Parse(PricePaid) is not null;
    public bool HasValidSalePrice => SalePrice.Trim().Length == 0 || Kits.KitPrice.Parse(SalePrice) is not null;
    public bool IsValid => HasValidName && HasValidUrl && HasValidPricePaid && HasValidSalePrice;

    /// <summary>A new part for a project, fitting its first kit: that kit's scale, and its brand and name as Fits.</summary>
    public static AftermarketDraft For(IReadOnlyList<Kit> projectKits) =>
        Kits.KitText.Sorted(projectKits).FirstOrDefault() is { } kit
            ? new AftermarketDraft
            {
                Scale = kit.Scale ?? "",
                Fits = string.Join(" ", new[] { kit.Brand, kit.Name }.Where(s => s.Length > 0)),
            }
            : new AftermarketDraft();

    public static AftermarketDraft From(AftermarketItem item) => new()
    {
        ProductName = item.ProductName, Manufacturer = item.Manufacturer, ProductNumber = item.ProductNumber ?? "",
        Type = item.Type, Material = item.Material, Scale = item.Scale ?? "", Fits = item.Fits ?? "",
        Owned = item.Owned, Status = Kits.KitText.Shown(item.Status), Stars = AftermarketKinds.Stars(item),
        ProductUrl = item.ProductUrl ?? "", PricePaid = item.PricePaid is { } paid ? Kits.KitPrice.Plain(paid) : "",
        ForSale = item.ForSale, SalePrice = item.SalePrice is { } sale ? Kits.KitPrice.Plain(sale) : "", Notes = item.Notes ?? "",
    };
}

/// <summary>Which parts the Aftermarket catalogue shows.</summary>
public sealed record AftermarketFilter
{
    public static string OwnershipName(string ownership) => ownership == Kits.KitFilter.All ? "All Parts" : Kits.KitFilter.OwnershipName(ownership);

    /// <summary>A <see cref="PaintFilterOption.Key"/>; null shows every brand.</summary>
    public string? Brand { get; init; }
    /// <summary>Null shows every type. Unknown types count as Other.</summary>
    public string? Type { get; init; }
    public string? Scale { get; init; }
    /// <summary>Only owned parts have a status, so choosing one shows owned parts only.</summary>
    public string? Status { get; init; }
    public string Ownership { get; init; } = Kits.KitFilter.All;

    public bool IsActive => Brand is not null || Type is not null || Scale is not null || Status is not null || Ownership != Kits.KitFilter.All;

    public bool Includes(AftermarketItem item, IReadOnlyDictionary<string, Project> projects) =>
        (Brand is null || PaintIdentity.Words(item.Manufacturer) == Brand)
        && (Type is null || (AftermarketKinds.Types.Contains(item.Type) ? item.Type : "other") == Type)
        && (Scale is null || PaintIdentity.Words(item.Scale ?? "") == Scale)
        && (Status is null || (item.Owned && Kits.KitText.Shown(item.Status) == Status))
        && Ownership switch
        {
            Kits.KitFilter.Owned => item.Owned,
            Kits.KitFilter.NotOwned => !item.Owned,
            Kits.KitFilter.ForSale => item.ForSale,
            Kits.KitFilter.Unallocated => item.ProjectId is null,
            Kits.KitFilter.Needed => AftermarketKinds.IsNeeded(item, projects),
            _ => true,
        };
}

public sealed class AftermarketException(string message) : Exception(message)
{
    public static AftermarketException BlankName() => new("A part needs a name.");
    public static AftermarketException InvalidUrl() => new("The product page isn't a web address.");
    public static AftermarketException NotAnImage(string name) => new($"“{name}” isn't an image BenchBook can use.");
    public static AftermarketException NoPageImage() => new("The product page doesn't offer a picture BenchBook can use.");
}

/// <summary>
/// The Aftermarket catalogue (AftermarketService.swift, #119): adding and
/// editing parts, status, ownership and sale changes, putting parts in
/// projects, pictures and deleting, with clean-up of stored files. Parts work
/// like kits. Changing a part doesn't change its project's last updated date;
/// adding a part to a project, or removing it, does.
/// </summary>
public static class AftermarketService
{
    /// <summary>A new part in the catalogue, and in the project if one is given.</summary>
    public static AftermarketItem Create(LibraryStore store, AftermarketDraft draft, Project? project = null)
    {
        Validate(draft);
        var now = IsoDate.Now();
        var item = new AftermarketItem
        {
            Id = Ids.New(), CreatedAt = now, UpdatedAt = now,
            ProductName = "", Manufacturer = "", Type = draft.Type, Status = KitStatus.Bnib,
        };
        Apply(draft, item);
        if (project is not null)
        {
            item.ProjectId = project.Id;
            Follow(item, project.Status, now);
            item.UpdatedAt = now;
        }
        store.SaveAftermarketItems([item], project is null ? null : [project.Id]);
        return item;
    }

    /// <summary>Saves the draft over the part. Nothing changes, not even the date, if the draft is the same.</summary>
    public static AftermarketItem Update(LibraryStore store, AftermarketItem item, AftermarketDraft draft)
    {
        Validate(draft);
        if (Tidy(draft) == Tidy(AftermarketDraft.From(item))) return item;
        Apply(draft, item);
        item.UpdatedAt = IsoDate.Now();
        store.SaveAftermarketItems([item]);
        return item;
    }

    /// <summary>
    /// Another of the same part: the same name, maker, number, type, material,
    /// scale, fits, page and picture, owned and BNIB, with no price, rating,
    /// sale details or notes.
    /// </summary>
    public static AftermarketItem AddCopy(LibraryStore store, AftermarketItem item)
    {
        var now = IsoDate.Now();
        var copy = new AftermarketItem
        {
            Id = Ids.New(), CreatedAt = now, UpdatedAt = now,
            ProductName = item.ProductName, Manufacturer = item.Manufacturer, ProductNumber = item.ProductNumber,
            Type = item.Type, Material = item.Material, Scale = item.Scale, Fits = item.Fits, ProductUrl = item.ProductUrl,
            ImageAssetId = item.ImageAssetId, Owned = true, Status = KitStatus.Bnib, ForSale = false,
        };
        store.SaveAftermarketItems([copy]);
        return copy;
    }

    /// <summary>The other entries for the same part, oldest first, leaving out the one being edited.</summary>
    public static List<AftermarketItem> Copies(IEnumerable<AftermarketItem> items, AftermarketDraft draft, AftermarketItem? excluding = null) =>
        items.Where(i => excluding is null || !Ids.Comparer.Equals(i.Id, excluding.Id))
            .Where(i => Kits.KitIdentity.IsSameKit(draft.Manufacturer, NullIfBlank(draft.ProductNumber), NullIfBlank(draft.Scale), draft.ParsedUrl,
                i.Manufacturer, i.ProductNumber, i.Scale, i.ProductUrl))
            .OrderBy(i => i.CreatedAt)
            .ToList();

    /// <summary>"You already have 2 of this part. This adds another." or "You have 1 more of this part."; null for none.</summary>
    public static string? CopiesMessage(int copies, bool editing) => copies == 0
        ? null
        : editing
            ? $"You have {copies:N0} more of this part."
            : $"You already have {copies:N0} of this part. This adds another.";

    public static void SetStatus(LibraryStore store, IEnumerable<AftermarketItem> items, string status) =>
        Change(store, items.Where(i => i.Status != status), i => i.Status = status);

    public static void SetOwned(LibraryStore store, IEnumerable<AftermarketItem> items, bool owned) =>
        Change(store, items.Where(i => i.Owned != owned), i => i.Owned = owned);

    /// <summary>A needed part has been bought: it's owned, and BNIB.</summary>
    public static void MarkBought(LibraryStore store, IEnumerable<AftermarketItem> items) =>
        Change(store, items.Where(i => !i.Owned), i => { i.Owned = true; i.Status = KitStatus.Bnib; });

    /// <summary>Turning For Sale off keeps the sale price.</summary>
    public static void SetForSale(LibraryStore store, IEnumerable<AftermarketItem> items, bool forSale) =>
        Change(store, items.Where(i => i.ForSale != forSale), i => i.ForSale = forSale);

    /// <summary>Parts that aren't in any project, which a project can use.</summary>
    public static List<AftermarketItem> Unallocated(LibraryStore store) => store.AllAftermarketItems().Where(i => i.ProjectId is null).ToList();

    /// <summary>Adds the parts to the project. A part in another project moves to this one; both are updated.</summary>
    public static void Add(LibraryStore store, IEnumerable<AftermarketItem> items, Project project)
    {
        var now = IsoDate.Now();
        var changed = new List<AftermarketItem>();
        var touched = new List<string?>();
        foreach (var item in items.Where(i => !Ids.Comparer.Equals(i.ProjectId, project.Id)))
        {
            touched.Add(item.ProjectId);
            item.ProjectId = project.Id;
            Follow(item, project.Status, now);
            item.UpdatedAt = now;
            changed.Add(item);
        }
        if (changed.Count == 0) return;
        touched.Add(project.Id);
        store.SaveAftermarketItems(changed, touched);
    }

    /// <summary>Takes the parts out of their projects. They stay in the catalogue, in no project, with their status.</summary>
    public static void Remove(LibraryStore store, IEnumerable<AftermarketItem> items)
    {
        var now = IsoDate.Now();
        var changed = items.Where(i => i.ProjectId is not null).ToList();
        if (changed.Count == 0) return;
        var touched = changed.Select(i => i.ProjectId).ToList();
        foreach (var item in changed)
        {
            item.ProjectId = null;
            item.UpdatedAt = now;
        }
        store.SaveAftermarketItems(changed, touched);
    }

    /// <summary>
    /// Moves an owned part forward to match its project, as a kit does: In
    /// Progress makes BNIB or Opened WIP, and Completed makes it Built. True if
    /// it changed.
    /// </summary>
    public static bool Follow(AftermarketItem item, string? projectStatus, DateTimeOffset now)
    {
        if (!item.Owned) return false;
        string target;
        switch (projectStatus ?? ProjectStatus.Researching)
        {
            case ProjectStatus.InProgress:
                if (item.Status != KitStatus.Bnib && item.Status != KitStatus.Opened) return false;
                target = KitStatus.Wip;
                break;
            case ProjectStatus.Completed:
                if (item.Status == KitStatus.Built) return false;
                target = KitStatus.Built;
                break;
            default:
                return false;
        }
        item.Status = target;
        item.UpdatedAt = now;
        return true;
    }

    /// <summary>The question before deleting parts (screens.md, "Aftermarket catalogue").</summary>
    public static (string Title, string Message) DeletionMessage(IReadOnlyList<AftermarketItem> items) =>
        (items.Count == 1 ? $"Delete “{AftermarketKinds.DisplayName(items[0])}”?" : $"Delete {items.Count:N0} Parts?",
         "They're removed from the catalogue and any project using them, with their pictures. This can't be undone.");

    /// <summary>Deletes the parts, then their pictures if nothing else uses them.</summary>
    public static void Delete(LibraryStore store, LibraryLocation location, IReadOnlyCollection<string> ids)
    {
        foreach (var asset in store.DeleteAftermarketItems(ids)) ReferenceService.RemoveAssetIfUnused(store, location, asset);
    }

    /// <summary>
    /// Copies an image file into the library as the part's picture, replacing
    /// any earlier one. The file is checked by its contents, like any capture.
    /// </summary>
    public static void SetImage(IStoreAccess store, LibraryLocation location, AftermarketItem item, string path, string displayName, Func<string, bool> pdfHasPages)
    {
        var asset = Kits.PictureImport.Import(location, path, displayName, pdfHasPages);
        var previous = item.ImageAssetId;
        item.ImageAssetId = asset.Id;
        item.UpdatedAt = IsoDate.Now();
        try
        {
            store.With(s => { s.SaveAftermarketItems([item], asset: asset); return 0; });
        }
        catch
        {
            item.ImageAssetId = previous;
            Kits.PictureImport.Discard(location, asset);
            throw;
        }
        if (previous is not null) store.With(s => { ReferenceService.RemoveAssetIfUnused(s, location, previous); return 0; });
    }

    public static void RemoveImage(LibraryStore store, LibraryLocation location, AftermarketItem item)
    {
        if (item.ImageAssetId is not { } previous) return;
        item.ImageAssetId = null;
        item.UpdatedAt = IsoDate.Now();
        store.SaveAftermarketItems([item]);
        ReferenceService.RemoveAssetIfUnused(store, location, previous);
    }

    /// <summary>
    /// Downloads the picture a product page offers for link previews into a file
    /// in <paramref name="folder"/>, ready for <see cref="SetImage"/>. Site icons
    /// aren't pictures of the product, so they're not used.
    /// </summary>
    public static async Task<string> DownloadPageImage(LinkFetcher fetcher, IImageScaler images, Uri page, string folder)
    {
        PageInfo info;
        try { info = await PageDetails.Fetch(fetcher, page); }
        catch (Exception error) when (error is LinkNotFoundException or LinkUnavailableException) { throw AftermarketException.NoPageImage(); }
        if (await PageDetails.Preview(fetcher, images, info, allowIcons: false) is not { } preview) throw AftermarketException.NoPageImage();
        var isPng = preview.Data.Length > 4 && preview.Data[0] == 0x89 && preview.Data[1] == 0x50;
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, $"Product Image.{(isPng ? "png" : "jpg")}");
        await File.WriteAllBytesAsync(file, preview.Data);
        return file;
    }

    private static void Change(LibraryStore store, IEnumerable<AftermarketItem> items, Action<AftermarketItem> change)
    {
        var now = IsoDate.Now();
        var changed = items.ToList();
        foreach (var item in changed)
        {
            change(item);
            item.UpdatedAt = now;
        }
        if (changed.Count > 0) store.SaveAftermarketItems(changed);
    }

    private static void Validate(AftermarketDraft draft)
    {
        if (!draft.HasValidName) throw AftermarketException.BlankName();
        if (!draft.HasValidUrl) throw AftermarketException.InvalidUrl();
        if (!draft.HasValidPricePaid || !draft.HasValidSalePrice) throw Kits.KitException.InvalidPrice();
    }

    private static AftermarketDraft Tidy(AftermarketDraft d) => d with
    {
        ProductName = d.ProductName.Trim(), Manufacturer = d.Manufacturer.Trim(), ProductNumber = d.ProductNumber.Trim(),
        Material = AftermarketKinds.IsDecals(d.Type) || string.IsNullOrWhiteSpace(d.Material) ? null : d.Material,
        Scale = Kits.ScaleText.Normalized(d.Scale), Fits = d.Fits.Trim(),
        ProductUrl = d.ParsedUrl ?? "", Notes = d.Notes.Trim(),
        PricePaid = Kits.KitPrice.Parse(d.PricePaid) is { } paid ? Kits.KitPrice.Plain(paid) : "",
        SalePrice = Kits.KitPrice.Parse(d.SalePrice) is { } sale ? Kits.KitPrice.Plain(sale) : "",
        Stars = d.Stars is >= 1 and <= 5 ? d.Stars : null,
    };

    private static void Apply(AftermarketDraft draft, AftermarketItem item)
    {
        var t = Tidy(draft);
        item.ProductName = t.ProductName;
        item.Manufacturer = t.Manufacturer;
        item.ProductNumber = NullIfBlank(t.ProductNumber);
        item.Type = t.Type;
        // Decals of either kind have no material.
        item.Material = t.Material;
        item.Scale = NullIfBlank(t.Scale);
        item.Fits = NullIfBlank(t.Fits);
        item.Owned = t.Owned;
        // Leaves an unknown stored status alone unless the user chose another.
        if (t.Status != Kits.KitText.Shown(item.Status)) item.Status = t.Status;
        item.Rating = t.Stars;
        item.ProductUrl = NullIfBlank(t.ProductUrl);
        item.PricePaid = Kits.KitPrice.Parse(t.PricePaid);
        item.ForSale = t.ForSale;
        item.SalePrice = Kits.KitPrice.Parse(t.SalePrice);
        item.Notes = NullIfBlank(t.Notes);
    }

    private static string? NullIfBlank(string text) => text.Trim() is { Length: > 0 } t ? t : null;
}
