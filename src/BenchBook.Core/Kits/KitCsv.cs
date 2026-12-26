using BenchBook.Core.Model;
using BenchBook.Core.Paints;
using BenchBook.Core.Store;

namespace BenchBook.Core.Kits;

/// <summary>What a kit and aftermarket import did, for the summary.</summary>
/// <param name="Updated">Existing kits the file changed.</param>
/// <param name="Unchanged">Rows for kits the library already has as they are.</param>
/// <param name="Skipped">Rows that aren't kits or parts, by their Type, most first.</param>
public sealed record KitImportSummary(int Added, int Updated, int Unchanged, IReadOnlyList<(string Type, int Count)> Skipped, IReadOnlyList<string> Problems)
{
    /// <summary>The same counts for aftermarket parts (#119).</summary>
    public int PartsAdded { get; init; }
    public int PartsUpdated { get; init; }
    public int PartsUnchanged { get; init; }

    public int SkippedCount => Skipped.Sum(s => s.Count);
    public bool HasParts => PartsAdded + PartsUpdated + PartsUnchanged > 0;
    private bool HasKits => Added + Updated + Unchanged > 0;

    /// <summary>"Added 3 Kits and Updated 1", "Added 2 Parts", "No Kits Added", or for both "Imported Kits and Aftermarket Parts".</summary>
    public string Title
    {
        get
        {
            if (HasParts && HasKits) return "Imported Kits and Aftermarket Parts";
            if (HasParts) return Counted(PartsAdded, PartsUpdated, "Part", "Parts");
            return Counted(Added, Updated, "Kit", "Kits");
        }
    }

    private static string Counted(int added, int updated, string one, string many) => (added, updated) switch
    {
        ( > 0, > 0) => $"Added {added:N0} {(added == 1 ? one : many)} and Updated {updated:N0}",
        ( > 0, _) => $"Added {added:N0} {(added == 1 ? one : many)}",
        (_, > 0) => $"Updated {updated:N0} {(updated == 1 ? one : many)}",
        _ => $"No {many} Added",
    };

    /// <summary>Kits and parts already there (a line each when the file had both), the skipped rows, then up to ten problems.</summary>
    public List<string> Lines()
    {
        var lines = new List<string>();
        if (HasParts && HasKits)
        {
            lines.Add($"Kits: {Added:N0} added, {Updated:N0} updated, {Unchanged:N0} already in your catalogue.");
            lines.Add($"Aftermarket parts: {PartsAdded:N0} added, {PartsUpdated:N0} updated, {PartsUnchanged:N0} already in your catalogue.");
        }
        else if (Unchanged + PartsUnchanged > 0)
        {
            lines.Add($"Already in your catalogue: {Unchanged + PartsUnchanged:N0}.");
        }
        if (SkippedCount > 0)
            lines.Add($"Skipped {SkippedCount:N0} {(SkippedCount == 1 ? "row" : "rows")} for things other than kits and aftermarket parts: {string.Join(", ", Skipped.Select(s => $"{s.Type} {s.Count:N0}"))}.");
        lines.AddRange(Problems.Take(10));
        if (Problems.Count > 10) lines.Add($"…and {Problems.Count - 10:N0} more problems.");
        return lines;
    }
}

public sealed class KitImportException(string message) : Exception(message);

/// <summary>
/// What a stash file's Type column says about a row (#119): a kit, an
/// aftermarket part (with its type if the Type settles it), or something else.
/// </summary>
public static class StashRowKind
{
    /// <summary>"Static model kits", or no Type: a kit. Decals and masks are typed; detail sets and the like are typed from their title.</summary>
    public static (bool IsKit, bool IsPart, string? PartType) Of(string? type)
    {
        var text = type?.Trim().ToLowerInvariant() ?? "";
        if (text.Length == 0 || text == KitCsvImporter.KitType.ToLowerInvariant()) return (true, false, null);
        if (text.Contains("decal") || text.Contains("marking")) return (false, true, "decals");
        if (text.Contains("mask")) return (false, true, "masks");
        if (new[] { "detail", "conversion", "aftermarket", "update set", "accessor" }.Any(text.Contains)) return (false, true, null);
        return (false, false, null);
    }
}

/// <summary>
/// Imports kits and aftermarket parts from a Scalemates stash export or
/// BenchBook's own kit or aftermarket export, which have a "BenchBook ID"
/// column (behaviour.md, "Kits › Import" and "Aftermarket › Import";
/// KitCSVImporter.swift). Each row is one physical kit or part; the Type column
/// decides which. All of it imports, or none.
/// </summary>
public static class KitCsvImporter
{
    /// <summary>The Scalemates type of a kit. Other rows are decals, detail sets and so on.</summary>
    public const string KitType = "Static model kits";
    /// <summary>The Type that BenchBook's aftermarket export writes on every row.</summary>
    public const string PartType = "Aftermarket";

    private enum Column { Id, Brand, Name, Scale, Number, Type, PartType, Material, Fits, Price, Link, Owned, Status, Rating, ForSale, SalePrice, Notes }

    private static readonly Dictionary<string, Column> Headers = new(StringComparer.Ordinal)
    {
        ["benchbook id"] = Column.Id,
        ["brand"] = Column.Brand, ["manufacturer"] = Column.Brand,
        ["title"] = Column.Name, ["name"] = Column.Name,
        ["scale"] = Column.Scale,
        ["number"] = Column.Number, ["kit number"] = Column.Number,
        ["type"] = Column.Type,
        ["part type"] = Column.PartType, ["material"] = Column.Material, ["fits"] = Column.Fits,
        ["price"] = Column.Price, ["price paid"] = Column.Price,
        ["link"] = Column.Link, ["url"] = Column.Link,
        ["owned"] = Column.Owned, ["status"] = Column.Status, ["rating"] = Column.Rating,
        ["for sale"] = Column.ForSale, ["sale price"] = Column.SalePrice, ["notes"] = Column.Notes,
    };

    private static readonly HashSet<string> Yes = ["yes", "y", "true", "1", "x", "✓", "✔"];

    public static bool IsYes(string text) => Yes.Contains(text.Trim().ToLowerInvariant());

    /// <summary>One kit or part row, read and checked. Optional fields are only set when the file has them.</summary>
    private sealed class Row
    {
        public required int Line;
        public bool IsPart;
        /// <summary>A part's type: from the file, a Scalemates type or the title. Null leaves a part's type alone.</summary>
        public string? PartType;
        /// <summary>Whether the row sets the material, and to what (null for none).</summary>
        public bool HasMaterial;
        public string? Material;
        public bool HasFits;
        public string? Fits;
        public string? Id;
        public required string Brand;
        public required string Name;
        public string? Scale;
        public string? Number;
        public string? Link;
        public decimal? Price;
        // Only in BenchBook's own files.
        public bool? Owned;
        public string? Status;
        public bool HasRating;
        public int? Rating;
        public bool? ForSale;
        public decimal? SalePrice;
        public bool HasNotes;
        public string? Notes;
    }

    public static KitImportSummary Import(LibraryStore store, string text)
    {
        var table = CsvParser.Parse(text);
        if (table.Count == 0) throw new KitImportException("The file has no rows to import.");

        var columns = new Dictionary<Column, int>();
        var header = table[0].Fields;
        for (var index = 0; index < header.Count; index++)
            if (Headers.TryGetValue(header[index].Trim().ToLowerInvariant(), out var column)) columns.TryAdd(column, index);
        var missing = new[] { (Column.Brand, "Brand"), (Column.Name, "Title") }.Where(c => !columns.ContainsKey(c.Item1)).Select(c => c.Item2).ToList();
        if (missing.Count > 0) throw new KitImportException($"The file's first row must name the columns. Missing: {PaintText.List(missing)}.");
        if (table.Count < 2) throw new KitImportException("The file has no rows to import.");

        var isBenchBook = columns.ContainsKey(Column.Id);
        var problems = new List<string>();
        var skipped = new Dictionary<string, (string Name, int Count)>(StringComparer.Ordinal);
        var rows = new List<Row>();

        foreach (var (line, fields) in table.Skip(1))
        {
            string? Value(Column column) => columns.TryGetValue(column, out var index) && index < fields.Count ? fields[index].Trim() : null;
            string? Filled(Column column) => Value(column) is { Length: > 0 } v ? v : null;

            var kind = StashRowKind.Of(Value(Column.Type));
            if (!kind.IsKit && !kind.IsPart)
            {
                var type = Filled(Column.Type)!;
                var key = type.ToLowerInvariant();
                skipped[key] = skipped.TryGetValue(key, out var s) ? (s.Name, s.Count + 1) : (type, 1);
                continue;
            }
            if (Filled(Column.Brand) is not { } brand || Filled(Column.Name) is not { } name)
            {
                problems.Add(kind.IsKit ? $"Line {line}: a kit needs a brand and a name." : $"Line {line}: a part needs a brand and a name.");
                continue;
            }
            var row = new Row { Line = line, Brand = brand, Name = name, Scale = Filled(Column.Scale) is { } scale ? ScaleText.Normalized(scale) : null, Number = Filled(Column.Number), Id = Ids.Normalize(Value(Column.Id)) };

            if (kind.IsPart)
            {
                row.IsPart = true;
                if (Filled(Column.PartType) is { } partType)
                {
                    if (AftermarketKinds.TypeFromCsv(partType) is { } known) row.PartType = known;
                    else
                    {
                        problems.Add($"Line {line}: “{partType}” isn't a part type, so it's Other.");
                        row.PartType = "other";
                    }
                }
                else if (!isBenchBook)
                {
                    row.PartType = kind.PartType ?? AftermarketKinds.GuessType(name) ?? "detailSet";
                }
                // In a BenchBook file an empty Part Type leaves the part's type alone; a new part is a detail set.
                if (Value(Column.Material) is { } material)
                {
                    if (material.Length == 0) { row.HasMaterial = true; row.Material = null; }
                    else if (AftermarketKinds.MaterialFromCsv(material) is { } knownMaterial) { row.HasMaterial = true; row.Material = knownMaterial; }
                    else problems.Add($"Line {line}: “{material}” isn't a material, so it was left out.");
                }
                else if (!isBenchBook && row.PartType is { } guessedType && !AftermarketKinds.IsDecals(guessedType)
                         && AftermarketKinds.GuessMaterial(name) is { } guessed)
                {
                    row.HasMaterial = true;
                    row.Material = guessed;
                }
                if (Value(Column.Fits) is { } fits) { row.HasFits = true; row.Fits = fits.Length == 0 ? null : fits; }
            }

            if (Filled(Column.Link) is { } link)
            {
                if (WebAddress.Parse(link) is { } url) row.Link = url;
                else problems.Add($"Line {line}: “{link}” isn't a web address, so the link was left out.");
            }
            row.Price = Price(Value(Column.Price), line, zeroIsBlank: !isBenchBook, problems);
            row.SalePrice = Price(Value(Column.SalePrice), line, zeroIsBlank: false, problems);

            if (isBenchBook)
            {
                if (Value(Column.Owned) is { } owned) row.Owned = IsYes(owned);
                if (Value(Column.ForSale) is { } forSale) row.ForSale = IsYes(forSale);
                if (Value(Column.Notes) is { } notes) { row.HasNotes = true; row.Notes = notes.Length == 0 ? null : notes; }
                if (Filled(Column.Status) is { } status)
                {
                    // The file's words are English whatever the language.
                    if (KitStatus.All.Contains(status.ToLowerInvariant())) row.Status = status.ToLowerInvariant();
                    else problems.Add($"Line {line}: “{status}” isn't a status. Use BNIB, Opened, WIP or Built.");
                }
                if (Value(Column.Rating) is { } rating)
                {
                    if (rating.Length == 0) { row.HasRating = true; row.Rating = null; }
                    else if (int.TryParse(rating, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var stars) && stars is >= 1 and <= 5)
                    { row.HasRating = true; row.Rating = stars; }
                    else problems.Add($"Line {line}: “{rating}” isn't a rating from 1 to 5.");
                }
            }
            rows.Add(row);
        }

        var skippedList = skipped.Values
            .OrderByDescending(s => s.Count).ThenBy(s => s.Name, NaturalComparer.Instance)
            .Select(s => (s.Name, s.Count)).ToList();

        var kits = store.Kits().OrderBy(k => k.CreatedAt).Cast<IStashEntry>().ToList();
        var parts = store.AllAftermarketItems().OrderBy(i => i.CreatedAt).Cast<IStashEntry>().ToList();
        var kitCounts = new Counts();
        var partCounts = new Counts();
        var save = new List<IStashEntry>();
        var kitRows = rows.Where(r => !r.IsPart).ToList();
        var partRows = rows.Where(r => r.IsPart).ToList();
        if (isBenchBook)
        {
            ImportBenchBook(kitRows, kits, kitCounts, save, NewKit);
            ImportBenchBook(partRows, parts, partCounts, save, NewPart);
        }
        else
        {
            ImportScalemates(kitRows, kits, kitCounts, save, NewKit);
            ImportScalemates(partRows, parts, partCounts, save, NewPart);
        }

        // One transaction for the whole file: it all imports, or nothing does.
        store.SaveStash(save.Distinct().OfType<Kit>(), save.Distinct().OfType<AftermarketItem>());
        return new KitImportSummary(kitCounts.Added, kitCounts.Updated, kitCounts.Unchanged, skippedList, problems)
        {
            PartsAdded = partCounts.Added, PartsUpdated = partCounts.Updated, PartsUnchanged = partCounts.Unchanged,
        };
    }

    private static IStashEntry NewKit(string id, Row row, DateTimeOffset now) => new Kit
    {
        Id = id, CreatedAt = now, UpdatedAt = now, Brand = row.Brand, Name = row.Name,
        Owned = true, Status = KitStatus.Bnib, ForSale = false,
    };

    private static IStashEntry NewPart(string id, Row row, DateTimeOffset now) => new AftermarketItem
    {
        Id = id, CreatedAt = now, UpdatedAt = now, Manufacturer = row.Brand, ProductName = row.Name,
        Type = row.PartType ?? "detailSet", Owned = true, Status = KitStatus.Bnib, ForSale = false,
    };

    private sealed class Counts
    {
        public int Added, Updated, Unchanged;
    }

    /// <summary>
    /// Rows for the same kit or part are compared with the library's entries
    /// for it: owned entries count first, then entries that aren't owned become
    /// owned, then new entries are added for any rows left.
    /// </summary>
    private static void ImportScalemates(List<Row> rows, List<IStashEntry> entries, Counts counts, List<IStashEntry> save,
        Func<string, Row, DateTimeOffset, IStashEntry> make)
    {
        var groups = new List<List<Row>>();
        foreach (var row in rows)
        {
            var group = groups.FirstOrDefault(g => IsSame(row, g[0].Brand, g[0].Name, g[0].Number, g[0].Scale, g[0].Link));
            if (group is null) groups.Add([row]);
            else group.Add(row);
        }

        var claimed = new HashSet<string>(Ids.Comparer);
        var now = IsoDate.Now();
        foreach (var group in groups)
        {
            var first = group[0];
            var matches = entries.Where(e => !claimed.Contains(e.Id) && IsSame(first, e.Brand, e.Name, e.Number, e.Scale, e.Link)).ToList();
            claimed.UnionWith(matches.Select(e => e.Id));
            var changed = new HashSet<string>(Ids.Comparer);
            // The details on every entry for it follow the file.
            foreach (var entry in matches.Where(e => ApplyDetails(first, e))) changed.Add(entry.Id);

            var kept = matches.Where(e => e.Owned).ToList();
            foreach (var entry in matches.Where(e => !e.Owned).Take(Math.Max(group.Count - kept.Count, 0)))
            {
                entry.Owned = true;
                changed.Add(entry.Id);
                kept.Add(entry);
            }
            while (kept.Count < group.Count)
            {
                var entry = make(Ids.New(), first, now);
                ApplyDetails(first, entry);
                // A new part's type and material come from the row; matching entries keep theirs.
                if (entry is AftermarketItem part && first.HasMaterial) part.Material = first.Material;
                kept.Add(entry);
                save.Add(entry);
                counts.Added++;
            }

            // Prices only fill entries that have none, row by row.
            var existing = matches.Select(e => e.Id).ToHashSet(Ids.Comparer);
            foreach (var (row, entry) in group.Zip(kept))
            {
                if (entry.PricePaid is not null || row.Price is not { } price) continue;
                entry.PricePaid = price;
                if (existing.Contains(entry.Id)) changed.Add(entry.Id);
            }

            foreach (var entry in matches.Where(e => changed.Contains(e.Id)))
            {
                entry.UpdatedAt = now;
                save.Add(entry);
            }
            counts.Updated += changed.Count;
            // Rows whose entry was already there, just as the file has it.
            counts.Unchanged += kept.Take(group.Count).Count(e => existing.Contains(e.Id) && !changed.Contains(e.Id));
        }
    }

    /// <summary>Each row matches its entry by BenchBook ID and sets every field the file has. Rows without a known ID are added.</summary>
    private static void ImportBenchBook(List<Row> rows, List<IStashEntry> entries, Counts counts, List<IStashEntry> save,
        Func<string, Row, DateTimeOffset, IStashEntry> make)
    {
        var byId = new Dictionary<string, IStashEntry>(Ids.Comparer);
        foreach (var entry in entries) byId.TryAdd(entry.Id, entry);
        var now = IsoDate.Now();
        foreach (var row in rows)
        {
            if (row.Id is { } id && byId.TryGetValue(id, out var entry))
            {
                if (ApplyAll(row, entry))
                {
                    entry.UpdatedAt = now;
                    save.Add(entry);
                    counts.Updated++;
                }
                else
                {
                    counts.Unchanged++;
                }
            }
            else
            {
                entry = make(row.Id ?? Ids.New(), row, now);
                ApplyAll(row, entry);
                byId[entry.Id] = entry;
                save.Add(entry);
                counts.Added++;
            }
        }
    }

    /// <summary>Brand, name, scale, number and link from the file. Blank values never clear the entry's.</summary>
    private static bool ApplyDetails(Row row, IStashEntry entry)
    {
        var changed = false;
        void Set(string? current, string? value, Action<string> apply)
        {
            if (value is null || current == value) return;
            apply(value);
            changed = true;
        }
        Set(entry.Brand, row.Brand, v => entry.Brand = v);
        Set(entry.Name, row.Name, v => entry.Name = v);
        Set(entry.Scale, row.Scale, v => entry.Scale = v);
        Set(entry.Number, row.Number, v => entry.Number = v);
        Set(entry.Link, row.Link, v => entry.Link = v);
        return changed;
    }

    private static bool ApplyAll(Row row, IStashEntry entry)
    {
        var changed = ApplyDetails(row, entry);
        if (row.Owned is { } owned && entry.Owned != owned) { entry.Owned = owned; changed = true; }
        if (row.Status is { } status && entry.Status != status) { entry.Status = status; changed = true; }
        if (row.HasRating && entry.Rating != row.Rating) { entry.Rating = row.Rating; changed = true; }
        if (row.Price is { } price && entry.PricePaid != price) { entry.PricePaid = price; changed = true; }
        if (row.ForSale is { } forSale && entry.ForSale != forSale) { entry.ForSale = forSale; changed = true; }
        if (row.SalePrice is { } sale && entry.SalePrice != sale) { entry.SalePrice = sale; changed = true; }
        if (row.HasNotes && entry.Notes != row.Notes) { entry.Notes = row.Notes; changed = true; }
        if (entry is AftermarketItem part)
        {
            if (row.PartType is { } type && part.Type != type) { part.Type = type; changed = true; }
            if (row.HasMaterial && part.Material != row.Material) { part.Material = row.Material; changed = true; }
            if (row.HasFits && part.Fits != row.Fits) { part.Fits = row.Fits; changed = true; }
        }
        return changed;
    }

    /// <summary>
    /// The same kit or part, as the editor decides it. Rows with neither a
    /// number nor a Scalemates address also match on brand, name and scale, so
    /// importing such a file twice doesn't add everything again.
    /// </summary>
    private static bool IsSame(Row row, string brand, string name, string? number, string? scale, string? link)
    {
        if (KitIdentity.IsSameKit(row.Brand, row.Number, row.Scale, row.Link, brand, number, scale, link)) return true;
        var neither = row.Number is null && number is null
            && KitIdentity.ScalematesKey(row.Link) is null && KitIdentity.ScalematesKey(link) is null;
        return neither
            && KitIdentity.Fold(row.Brand) == KitIdentity.Fold(brand)
            && KitIdentity.Fold(row.Name) == KitIdentity.Fold(name)
            && KitIdentity.ScaleKey(row.Scale) == KitIdentity.ScaleKey(scale);
    }

    /// <summary>Null for blank, and for 0 in a Scalemates file, which means not entered.</summary>
    private static decimal? Price(string? text, int line, bool zeroIsBlank, List<string> problems)
    {
        if (text is not { Length: > 0 }) return null;
        if (KitPrice.Parse(text) is not { } price)
        {
            problems.Add($"Line {line}: “{text}” isn't a price, so it was left out.");
            return null;
        }
        return zeroIsBlank && price == 0 ? null : price;
    }
}

/// <summary>Writes kits as a CSV file the importer reads back unchanged (behaviour.md, "Kits › Export").</summary>
public static class KitCsvExporter
{
    public static readonly IReadOnlyList<string> Header =
        ["BenchBook ID", "Brand", "Title", "Scale", "Number", "Type", "Price", "Link", "Owned", "Status", "Rating", "For Sale", "Sale Price"];

    /// <summary>Sorted by brand, number and scale, then the order they were added. CRLF line endings. Notes only when asked.</summary>
    public static string Csv(IEnumerable<Kit> kits, bool includeNotes = false)
    {
        var header = Header.ToList();
        if (includeNotes) header.Add("Notes");
        var lines = new List<IEnumerable<string>> { header };
        foreach (var kit in kits.OrderBy(k => k.Brand, NaturalComparer.Instance)
                     .ThenBy(k => k.Number ?? "", NaturalComparer.Instance)
                     .ThenBy(k => k.Scale ?? "", NaturalComparer.Instance)
                     .ThenBy(k => k.CreatedAt))
        {
            var fields = new List<string>
            {
                kit.Id, kit.Brand, kit.Name, kit.Scale ?? "", kit.Number ?? "", KitCsvImporter.KitType,
                kit.PricePaid is { } paid ? KitPrice.Plain(paid) : "", kit.Link ?? "",
                kit.Owned ? "Yes" : "", Status(kit.Status), KitText.Stars(kit)?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
                kit.ForSale ? "Yes" : "", kit.SalePrice is { } sale ? KitPrice.Plain(sale) : "",
            };
            if (includeNotes) fields.Add(kit.Notes ?? "");
            lines.Add(fields);
        }
        return string.Concat(lines.Select(l => string.Join(",", l.Select(Escape)) + "\r\n"));
    }

    /// <summary>e.g. "BenchBook Kits 2026-11-19.csv".</summary>
    public static string FileName(DateTime localDate) => $"BenchBook Kits {localDate:yyyy-MM-dd}.csv";

    /// <summary>"116 kits will be saved, one row per kit, …".</summary>
    public static string ExportMessage(int count) =>
        $"{KitText.Count(count)} will be saved, one row per kit, with details, status, rating, prices and links, in a CSV file BenchBook can import. Pictures aren't included; a backup has them.";

    /// <summary>BNIB, Opened, WIP or Built. An unknown stored status is written as it is.</summary>
    internal static string Status(string raw) => KitStatus.All.Contains(raw) ? KitText.StatusName(raw) : raw;

    internal static string Escape(string field)
    {
        var needsQuotes = field.Any(c => c is ',' or '"' or '\n' or '\r') || (field.Length > 0 && (char.IsWhiteSpace(field[0]) || char.IsWhiteSpace(field[^1])));
        return needsQuotes ? "\"" + field.Replace("\"", "\"\"") + "\"" : field;
    }
}

/// <summary>
/// Writes aftermarket parts as a CSV file that the importer reads back
/// unchanged (behaviour.md, "Aftermarket › Export", #119): one row per part,
/// with Type "Aftermarket" and the part's own type in Part Type.
/// </summary>
public static class AftermarketCsvExporter
{
    public static readonly IReadOnlyList<string> Header =
    [
        "BenchBook ID", "Brand", "Title", "Scale", "Number", "Type", "Part Type", "Material", "Fits", "Price", "Link",
        "Owned", "Status", "Rating", "For Sale", "Sale Price",
    ];

    /// <summary>Sorted by brand, number and scale, then the order they were added. CRLF line endings. Notes only when asked.</summary>
    public static string Csv(IEnumerable<AftermarketItem> items, bool includeNotes = false)
    {
        var header = Header.ToList();
        if (includeNotes) header.Add("Notes");
        var lines = new List<IEnumerable<string>> { header };
        foreach (var item in items.OrderBy(i => i.Manufacturer, NaturalComparer.Instance)
                     .ThenBy(i => i.ProductNumber ?? "", NaturalComparer.Instance)
                     .ThenBy(i => i.Scale ?? "", NaturalComparer.Instance)
                     .ThenBy(i => i.CreatedAt))
        {
            var fields = new List<string>
            {
                item.Id, item.Manufacturer, item.ProductName, item.Scale ?? "", item.ProductNumber ?? "", KitCsvImporter.PartType,
                // Unknown values from a newer app are written as stored.
                AftermarketKinds.Types.Contains(item.Type) ? AftermarketKinds.TypeName(item.Type) : item.Type,
                item.Material is null ? "" : AftermarketKinds.Materials.Contains(item.Material) ? AftermarketKinds.MaterialName(item.Material)! : item.Material,
                item.Fits ?? "", item.PricePaid is { } paid ? KitPrice.Plain(paid) : "", item.ProductUrl ?? "",
                item.Owned ? "Yes" : "", KitCsvExporter.Status(item.Status),
                AftermarketKinds.Stars(item)?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
                item.ForSale ? "Yes" : "", item.SalePrice is { } sale ? KitPrice.Plain(sale) : "",
            };
            if (includeNotes) fields.Add(item.Notes ?? "");
            lines.Add(fields);
        }
        return string.Concat(lines.Select(l => string.Join(",", l.Select(KitCsvExporter.Escape)) + "\r\n"));
    }

    /// <summary>e.g. "BenchBook Aftermarket 2026-11-19.csv".</summary>
    public static string FileName(DateTime localDate) => $"BenchBook Aftermarket {localDate:yyyy-MM-dd}.csv";

    /// <summary>"12 parts will be saved, one row per part, …".</summary>
    public static string ExportMessage(int count) =>
        $"{AftermarketKinds.Count(count)} will be saved, one row per part, with details, status, rating, prices and links, in a CSV file BenchBook can import. Pictures aren't included; a backup has them.";
}
