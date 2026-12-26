using BenchBook.Core.Kits;
using BenchBook.Core.Model;
using BenchBook.Core.Paints;
using BenchBook.Core.Projects;
using BenchBook.Core.Store;

namespace BenchBook.Core.Backup;

public enum ProjectImportMode
{
    /// <summary>The project isn't in the library.</summary>
    Add,
    /// <summary>Replace the library's project that has the same id.</summary>
    Replace,
    /// <summary>Keep the library's project and add this one beside it, with new ids and " Copy" after its name.</summary>
    KeepBoth,
}

/// <summary>What an import brought in, for "Project Imported".</summary>
public sealed record ProjectImportSummary(
    string ProjectId,
    string ProjectName,
    int PaintsAdded,
    int PaintsMatched,
    int TagsAdded,
    int KitsAdded,
    int KitsMatched,
    IReadOnlyList<string> KitsInOtherProjects,
    int PartsAdded = 0,
    int PartsMatched = 0,
    IReadOnlyList<string>? PartsInOtherProjects = null)
{
    /// <summary>
    /// e.g. "“F-16C Viper” has 212 references, 14 build photos and 4 aftermarket
    /// parts.", then the paints, tags and kits lines that apply (screens.md, "Export and import a project").
    /// </summary>
    public string Message(ProjectFileCounts counts) => Message([(this, counts)]);

    /// <summary>A line per project, then the paints, tags and kits lines for all of them together.</summary>
    public static string Message(IReadOnlyList<(ProjectImportSummary Summary, ProjectFileCounts Counts)> imports)
    {
        var lines = imports.Select(i =>
            $"“{i.Summary.ProjectName}” has {Count(i.Counts.References, "reference", "references")}, {Count(i.Counts.BuildPhotos, "build photo", "build photos")} and {Count(i.Counts.AftermarketItems, "aftermarket part", "aftermarket parts")}.").ToList();
        var paintsAdded = imports.Sum(i => i.Summary.PaintsAdded);
        var paintsMatched = imports.Sum(i => i.Summary.PaintsMatched);
        var tagsAdded = imports.Sum(i => i.Summary.TagsAdded);
        var kitsAdded = imports.Sum(i => i.Summary.KitsAdded);
        var kitsMatched = imports.Sum(i => i.Summary.KitsMatched);
        var kitsInOtherProjects = imports.SelectMany(i => i.Summary.KitsInOtherProjects).ToList();
        var partsAdded = imports.Sum(i => i.Summary.PartsAdded);
        var partsMatched = imports.Sum(i => i.Summary.PartsMatched);
        var partsInOtherProjects = imports.SelectMany(i => i.Summary.PartsInOtherProjects ?? []).ToList();
        if (paintsAdded + paintsMatched > 0) lines.Add($"Paints: {paintsAdded:N0} added to your catalogue, {paintsMatched:N0} already there.");
        if (tagsAdded > 0) lines.Add($"{Count(tagsAdded, "new tag", "new tags")}.");
        if (kitsAdded + kitsMatched > 0) lines.Add($"Kits: {kitsAdded:N0} added to your catalogue, {kitsMatched:N0} already there.");
        if (kitsInOtherProjects.Count > 0) lines.Add($"{List(kitsInOtherProjects)} stayed in the project already building them.");
        if (partsAdded + partsMatched > 0) lines.Add($"Aftermarket parts: {partsAdded:N0} added to your catalogue, {partsMatched:N0} already there.");
        if (partsInOtherProjects.Count > 0) lines.Add($"{List(partsInOtherProjects)} stayed in the project already using them.");
        return string.Join("\n", lines);
    }

    private static string Count(long count, string singular, string plural) => $"{count:N0} {(count == 1 ? singular : plural)}";

    /// <summary>"A", "A and B", or "A, B and C".</summary>
    internal static string List(IReadOnlyList<string> names) => names.Count <= 1
        ? string.Concat(names)
        : $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}";
}

/// <summary>
/// What happened to each file of one Import Project…, in order, and the one
/// message that says so at the end (behaviour.md, "Exporting and importing a
/// project"; screens.md, "Importing several files").
/// </summary>
public sealed class ProjectImportReport
{
    public List<(ProjectImportSummary Summary, ProjectFileCounts Counts)> Imported { get; } = [];
    public List<string> Skipped { get; } = [];
    public List<(string File, string Reason)> Failed { get; } = [];

    /// <summary>The first imported project, which is selected.</summary>
    public string? FirstProjectId => Imported.Count > 0 ? Imported[0].Summary.ProjectId : null;

    /// <summary>
    /// The title and message to show, or null when there's nothing to say: the
    /// one file was cancelled, or every file was skipped. One file says what it
    /// always has.
    /// </summary>
    public (string Title, string Message)? Notice(bool several)
    {
        if (!several)
        {
            if (Imported.Count > 0) return ("Project Imported", ProjectImportSummary.Message(Imported));
            if (Failed.Count > 0) return ("Couldn't Import Project", Failed[0].Reason);
            return null;
        }
        if (Imported.Count == 0 && Failed.Count == 0) return null;
        var sections = new List<string>();
        if (Imported.Count > 0) sections.Add(ProjectImportSummary.Message(Imported));
        if (Failed.Count > 0) sections.Add(string.Join("\n", Failed.Select(f => $"“{f.File}”: {f.Reason}").Prepend("Couldn't import:")));
        if (Skipped.Count > 0) sections.Add($"Skipped: {ProjectImportSummary.List(Skipped)}");
        return (Imported.Count == 0 ? "Couldn't Import Project" : "Projects Imported", string.Join("\n\n", sections));
    }
}

/// <summary>
/// Adds a project file's project to the library, merging with what's there
/// (library-format.md, "Project file › Importing"): paints match by identity key
/// and tags by name, and neither is changed; files already in the library (same
/// asset id and checksum) are shared; kits are never copied. It's one save, so
/// it all imports or nothing does. The file's records are used up: discard the
/// file afterwards.
/// </summary>
public static class ProjectImporter
{
    /// <summary>The library's project with the file's project id, if any.</summary>
    public static Project? ExistingProject(LibraryStore store, ProjectFile file) => store.Project(file.Project.Id);

    public static ProjectImportSummary Import(LibraryStore store, LibraryLocation location, ProjectFile file, ProjectImportMode mode)
    {
        var records = file.Records;
        var library = store.ReadSnapshot();
        var replaced = mode == ProjectImportMode.Replace
            ? library.Projects.FirstOrDefault(p => Ids.Comparer.Equals(p.Id, records.Projects[0].Id))
            : null;
        var keepBoth = mode == ProjectImportMode.KeepBoth;

        // Records of the replaced project free their ids; nothing else's do.
        var freed = replaced is null ? new HashSet<string>(Ids.Comparer) : OwnedIds(library, replaced.Id);
        var taken = new HashSet<string>(library.AllRecords().Select(r => r.Id).Where(id => !freed.Contains(id)), Ids.Comparer);
        // The file's id, unless the library uses it (or Keep Both asks for new ones).
        string Fresh(string id, bool renew = false)
        {
            var result = renew || taken.Contains(id) ? Ids.New() : id;
            taken.Add(result);
            return result;
        }
        string NewId(string id) => Fresh(id, keepBoth);

        var added = new LibrarySnapshot();
        var copied = new List<string>();
        try
        {
            var assets = MergeAssets(library, records, location, file, added, copied, id => Fresh(id));
            var (tags, tagsAdded) = MergeTags(library, records, added, id => Fresh(id));
            var (paints, paintsAdded, paintsMatched) = MergePaints(library, records, added, id => Fresh(id));

            // The project and everything that's its own.
            var project = records.Projects[0];
            var oldProjectId = project.Id;
            project.Id = NewId(project.Id);
            if (keepBoth) project.Name = $"{project.Name} Copy";
            // A file never makes a favourite; replacing a project keeps whether it was one.
            project.Favorite = replaced?.IsFavorite == true ? true : null;
            added.Projects.Add(project);

            var references = new Dictionary<string, string>(Ids.Comparer);
            foreach (var reference in records.References)
            {
                var old = reference.Id;
                reference.Id = NewId(old);
                reference.ProjectId = project.Id;
                reference.AssetId = Mapped(assets, reference.AssetId);
                references[old] = reference.Id;
                added.References.Add(reference);
            }
            AddLinks(records.ReferenceTags, added.ReferenceTags, l => l.ReferenceId, (l, v) => l.ReferenceId = v, references, tags, NewId);
            foreach (var moment in records.VideoMoments)
            {
                moment.Id = NewId(moment.Id);
                moment.ReferenceId = references[moment.ReferenceId];
                added.VideoMoments.Add(moment);
            }

            var photos = new Dictionary<string, string>(Ids.Comparer);
            foreach (var photo in records.BuildPhotos)
            {
                var old = photo.Id;
                photo.Id = NewId(old);
                photo.ProjectId = project.Id;
                photo.AssetId = assets[photo.AssetId];
                photos[old] = photo.Id;
                added.BuildPhotos.Add(photo);
            }
            // A build photo, or since Mac 1.7.5 an image reference.
            project.ProjectPhotoId = Mapped(photos, project.ProjectPhotoId) ?? Mapped(references, project.ProjectPhotoId);
            AddLinks(records.BuildPhotoTags, added.BuildPhotoTags, l => l.BuildPhotoId, (l, v) => l.BuildPhotoId = v, photos, tags, NewId);
            foreach (var markup in records.Markups)
            {
                markup.Id = NewId(markup.Id);
                markup.ReferenceId = Mapped(references, markup.ReferenceId);
                markup.BuildPhotoId = Mapped(photos, markup.BuildPhotoId);
                added.Markups.Add(markup);
            }

            foreach (var row in records.ProjectPaints)
            {
                row.Id = NewId(row.Id);
                row.ProjectId = project.Id;
                row.PaintId = Mapped(paints, row.PaintId);
                added.ProjectPaints.Add(row);
            }
            // A part is one physical thing, like a kit (#119): one already in the
            // library isn't copied, and one in another project stays there.
            var libraryParts = library.AftermarketItems.ToDictionary(i => i.Id, Ids.Comparer);
            var partsToJoin = new List<string>();
            var partsInOtherProjects = new List<string>();
            var partsAdded = 0;
            foreach (var item in records.AftermarketItems)
            {
                if (libraryParts.TryGetValue(item.Id, out var existing))
                {
                    if (existing.ProjectId is not null && !Ids.Comparer.Equals(existing.ProjectId, replaced?.Id))
                        partsInOtherProjects.Add(AftermarketKinds.DisplayName(existing));
                    else
                        partsToJoin.Add(existing.Id);
                    continue;
                }
                item.Id = NewId(item.Id);
                // A Not using part from an older file was converted out of the project: it joins the catalogue only.
                item.ProjectId = item.ProjectId is null ? null : project.Id;
                item.ImageAssetId = Mapped(assets, item.ImageAssetId);
                added.AftermarketItems.Add(item);
                partsAdded++;
            }

            // The entry sheet, with only the pictures it shows that came in.
            foreach (var sheet in records.EntrySheets)
            {
                var oldSheet = sheet.Id;
                sheet.Id = NewId(oldSheet);
                sheet.ProjectId = project.Id;
                added.EntrySheets.Add(sheet);
                foreach (var item in records.EntrySheetItems.Where(i => Ids.Comparer.Equals(i.EntrySheetId, oldSheet)))
                {
                    var photo = Mapped(photos, item.BuildPhotoId);
                    var reference = photo is null ? Mapped(references, item.ReferenceId) : null;
                    if (photo is null && reference is null) continue;
                    item.Id = NewId(item.Id);
                    item.EntrySheetId = sheet.Id;
                    item.BuildPhotoId = photo;
                    item.ReferenceId = reference;
                    added.EntrySheetItems.Add(item);
                }
            }

            // The checklist (#120). Blank items are skipped.
            foreach (var item in records.ChecklistItems)
            {
                if (Checklist.Cleaned(item.Text) is not { } text) continue;
                item.Id = NewId(item.Id);
                item.ProjectId = project.Id;
                item.Text = text;
                added.ChecklistItems.Add(item);
            }

            // A kit is one physical box: it's never copied, and a kit building another project stays there.
            var libraryKits = library.Kits.ToDictionary(k => k.Id, Ids.Comparer);
            var kitsToJoin = new List<string>();
            var kitsInOtherProjects = new List<string>();
            var kitsAdded = 0;
            foreach (var kit in records.Kits)
            {
                if (libraryKits.TryGetValue(kit.Id, out var existing))
                {
                    if (existing.ProjectId is not null && !Ids.Comparer.Equals(existing.ProjectId, replaced?.Id))
                        kitsInOtherProjects.Add(KitText.DisplayName(existing));
                    else
                        kitsToJoin.Add(existing.Id);
                    continue;
                }
                kit.Id = NewId(kit.Id);
                kit.ProjectId = project.Id;
                kit.PictureAssetId = Mapped(assets, kit.PictureAssetId);
                added.Kits.Add(kit);
                kitsAdded++;
            }

            // One save. The records keep the file's dates, so "last updated" isn't changed.
            store.InsertImportedProject(replaced?.Id, added, kitsToJoin, project.Id, partsToJoin);

            AfterSave(store, location, file, library, replaced, references);
            return new ProjectImportSummary(project.Id, project.Name, paintsAdded, paintsMatched, tagsAdded,
                kitsAdded, kitsToJoin.Count, kitsInOtherProjects, partsAdded, partsToJoin.Count, partsInOtherProjects);
        }
        catch
        {
            foreach (var path in copied) BackupWriter.TryDeleteFile(path);
            throw;
        }
    }

    private static string? Mapped(Dictionary<string, string> map, string? id) =>
        id is not null && map.TryGetValue(id, out var mapped) ? mapped : null;

    /// <summary>Tag links, once per tag, pointing at the imported records and the merged tags.</summary>
    private static void AddLinks<T>(
        List<T> links, List<T> into, Func<T, string> owner, Action<T, string> setOwner,
        Dictionary<string, string> owners, Dictionary<string, string> tags, Func<string, string> newId)
        where T : LibraryRecord
    {
        var seen = new HashSet<(string, string)>();
        foreach (var link in links)
        {
            var ownerId = owners[owner(link)];
            var tagId = tags[link switch { ReferenceTag r => r.TagId, BuildPhotoTag b => b.TagId, _ => throw new InvalidOperationException() }];
            // Two tags in the file can match one tag in the library.
            if (!seen.Add((ownerId.ToUpperInvariant(), tagId.ToUpperInvariant()))) continue;
            link.Id = newId(link.Id);
            setOwner(link, ownerId);
            switch (link)
            {
                case ReferenceTag r: r.TagId = tagId; break;
                case BuildPhotoTag b: b.TagId = tagId; break;
            }
            into.Add(link);
        }
    }

    /// <summary>
    /// Files: an asset whose id and checksum are already in the library is
    /// shared. Otherwise the file is copied into Originals under its id (a new
    /// one if that's taken). Returns the file's asset ids mapped to the library's.
    /// </summary>
    private static Dictionary<string, string> MergeAssets(
        LibrarySnapshot library, LibrarySnapshot records, LibraryLocation location, ProjectFile file,
        LibrarySnapshot added, List<string> copied, Func<string, string> fresh)
    {
        var libraryAssets = library.Assets.ToDictionary(a => a.Id, Ids.Comparer);
        var assets = new Dictionary<string, string>(Ids.Comparer);
        foreach (var asset in records.Assets)
        {
            var old = asset.Id;
            if (libraryAssets.TryGetValue(old, out var existing) && existing.Sha256 == asset.Sha256)
            {
                assets[old] = existing.Id;
                continue;
            }
            var source = file.PathOf(BackupWriter.LibraryPrefix + asset.OriginalRelativePath);
            asset.Id = fresh(old);
            asset.OriginalRelativePath = $"Originals/{asset.Id}{Path.GetExtension(asset.OriginalRelativePath)}";
            var destination = location.FullPath(asset.OriginalRelativePath)!;
            Directory.CreateDirectory(location.OriginalsFolder);
            // Copied under a partial name first, so an interrupted copy is never taken for the file.
            var partial = Path.Combine(location.OriginalsFolder, LibraryPaths.PartialPrefix + Guid.NewGuid().ToString("N"));
            try
            {
                File.Copy(source, partial);
                File.Move(partial, destination, overwrite: true);
            }
            finally
            {
                BackupWriter.TryDeleteFile(partial);
            }
            copied.Add(destination);
            // A thumbnail left from an earlier file with this id would be wrong.
            BackupWriter.TryDeleteFile(location.ThumbnailPath(asset.Id));
            assets[old] = asset.Id;
            added.Assets.Add(asset);
        }
        return assets;
    }

    /// <summary>Tags by name, ignoring case and spacing. One already in the library is used as it is; a new one keeps its colour.</summary>
    private static (Dictionary<string, string> Tags, int Added) MergeTags(
        LibrarySnapshot library, LibrarySnapshot records, LibrarySnapshot added, Func<string, string> fresh)
    {
        var byName = library.Tags.ToDictionary(t => t.NormalizedName, t => t.Id, StringComparer.Ordinal);
        var tags = new Dictionary<string, string>(Ids.Comparer);
        var count = 0;
        foreach (var tag in records.Tags)
        {
            var normalized = TagNames.Normalize(tag.Name);
            if (byName.TryGetValue(normalized, out var existing))
            {
                tags[tag.Id] = existing;
                continue;
            }
            var old = tag.Id;
            tag.Id = fresh(old);
            tag.NormalizedName = normalized;
            byName[normalized] = tag.Id;
            tags[old] = tag.Id;
            added.Tags.Add(tag);
            count++;
        }
        return (tags, count);
    }

    /// <summary>
    /// Paints by identity key, recomputed from brand, range and code (brand and
    /// name for a mix). One already in the catalogue is used as it is and never
    /// changed. A new one is added, owned only if the file says so; a new mix gets its recipe.
    /// </summary>
    private static (Dictionary<string, string> Paints, int Added, int Matched) MergePaints(
        LibrarySnapshot library, LibrarySnapshot records, LibrarySnapshot added, Func<string, string> fresh)
    {
        var byKey = library.Paints.ToDictionary(p => p.IdentityKey, StringComparer.Ordinal);
        var owned = records.OwnedPaints.GroupBy(o => o.PaintId, Ids.Comparer).ToDictionary(g => g.Key, g => g.First(), Ids.Comparer);
        var paints = new Dictionary<string, string>(Ids.Comparer);
        var addedPaints = new Dictionary<string, Paint>(Ids.Comparer);
        int addedCount = 0, matched = 0;
        foreach (var paint in records.Paints)
        {
            var key = paint.IsMix ? PaintIdentity.MixKey(paint.Brand, paint.Name) : PaintIdentity.Key(paint.Brand, paint.Range, paint.Code);
            if (byKey.TryGetValue(key, out var existing))
            {
                paints[paint.Id] = existing.Id;
                matched++;
                continue;
            }
            var old = paint.Id;
            paint.Id = fresh(old);
            paint.IdentityKey = key;
            paint.SwatchHex = Swatch.Normalize(paint.SwatchHex);
            if (paint.StandardSystem.Length == 0)
            {
                paint.StandardCode = "";
                paint.Match = "";
            }
            byKey[key] = paint;
            paints[old] = paint.Id;
            addedPaints[old] = paint;
            added.Paints.Add(paint);
            addedCount++;
            if (!paint.IsMix && owned.TryGetValue(old, out var ownership))
            {
                ownership.Id = fresh(ownership.Id);
                ownership.PaintId = paint.Id;
                added.OwnedPaints.Add(ownership);
            }
        }

        // Recipes only for mixes this import added.
        var isMix = library.Paints.Concat(added.Paints).ToDictionary(p => p.Id, p => p.IsMix, Ids.Comparer);
        var lines = new HashSet<(string, string)>();
        foreach (var part in records.PaintMixParts.OrderBy(p => p.Position))
        {
            if (!addedPaints.TryGetValue(part.MixId, out var mix) || !paints.TryGetValue(part.PaintId, out var ingredient)) continue;
            if (isMix[ingredient] || !lines.Add((mix.Id.ToUpperInvariant(), ingredient.ToUpperInvariant()))) continue;
            part.Id = fresh(part.Id);
            part.MixId = mix.Id;
            part.PaintId = ingredient;
            added.PaintMixParts.Add(part);
        }
        return (paints, addedCount, matched);
    }

    /// <summary>The ids of a project's own records, freed when it's replaced. Not its kits or parts, which aren't its own.</summary>
    private static HashSet<string> OwnedIds(LibrarySnapshot library, string projectId)
    {
        bool Mine(string? id) => Ids.Comparer.Equals(id, projectId);
        var references = new HashSet<string>(library.References.Where(r => Mine(r.ProjectId)).Select(r => r.Id), Ids.Comparer);
        var photos = new HashSet<string>(library.BuildPhotos.Where(p => Mine(p.ProjectId)).Select(p => p.Id), Ids.Comparer);
        var ids = new HashSet<string>(Ids.Comparer) { projectId };
        ids.UnionWith(references);
        ids.UnionWith(photos);
        ids.UnionWith(library.ReferenceTags.Where(t => references.Contains(t.ReferenceId)).Select(t => t.Id));
        ids.UnionWith(library.VideoMoments.Where(m => references.Contains(m.ReferenceId)).Select(m => m.Id));
        ids.UnionWith(library.Markups.Where(m => (m.ReferenceId is { } r && references.Contains(r)) || (m.BuildPhotoId is { } p && photos.Contains(p))).Select(m => m.Id));
        ids.UnionWith(library.BuildPhotoTags.Where(t => photos.Contains(t.BuildPhotoId)).Select(t => t.Id));
        ids.UnionWith(library.ProjectPaints.Where(p => Mine(p.ProjectId)).Select(p => p.Id));
        var sheets = new HashSet<string>(library.EntrySheets.Where(s => Mine(s.ProjectId)).Select(s => s.Id), Ids.Comparer);
        ids.UnionWith(sheets);
        ids.UnionWith(library.EntrySheetItems.Where(i => sheets.Contains(i.EntrySheetId)).Select(i => i.Id));
        ids.UnionWith(library.ChecklistItems.Where(i => Mine(i.ProjectId)).Select(i => i.Id));
        return ids;
    }

    /// <summary>
    /// After the save: the replaced project's posters go, the file's posters are
    /// copied under the imported references' ids, and files the replaced project
    /// used that nothing uses now are removed. Posters are previews, so a missing one isn't an error.
    /// </summary>
    private static void AfterSave(
        LibraryStore store, LibraryLocation location, ProjectFile file, LibrarySnapshot library,
        Project? replaced, Dictionary<string, string> references)
    {
        var oldAssets = new List<string>();
        if (replaced is not null)
        {
            bool Mine(string? id) => Ids.Comparer.Equals(id, replaced.Id);
            foreach (var reference in library.References.Where(r => Mine(r.ProjectId)))
            {
                BackupWriter.TryDeleteFile(location.PosterPath(reference.Id));
                if (reference.AssetId is not null) oldAssets.Add(reference.AssetId);
            }
            oldAssets.AddRange(library.BuildPhotos.Where(p => Mine(p.ProjectId)).Select(p => p.AssetId));
            oldAssets.AddRange(library.Kits.Where(k => Mine(k.ProjectId) && k.PictureAssetId is not null).Select(k => k.PictureAssetId!));
        }

        foreach (var (old, id) in references)
        {
            var poster = file.PathOf($"{BackupWriter.LibraryPrefix}Posters/{old}.jpg");
            if (!File.Exists(poster)) continue;
            try
            {
                Directory.CreateDirectory(location.PostersFolder);
                File.Copy(poster, location.PosterPath(id), overwrite: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // It's made again when the link's details are fetched.
            }
        }

        ProjectService.RemoveUnusedFiles(store, location, oldAssets.Distinct(Ids.Comparer));
    }
}
