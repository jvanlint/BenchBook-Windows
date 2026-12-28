using BenchBook.Core.Capture;
using BenchBook.Core.Links;
using BenchBook.Core.Model;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace BenchBook.App.Services;

/// <summary>
/// Turns a drop or the clipboard into captured items and imports them, the same
/// for the gallery and for a project in the sidebar.
/// </summary>
internal static class CaptureReader
{
    /// <summary>
    /// True for an error reading what was dropped, pasted or shared, which is
    /// reported rather than ending the app. Browsers hand over images in ways that
    /// can fail with errors other than IO ones, such as "invalid argument", and one
    /// thrown out of a drop handler closes BenchBook without a word. It's written
    /// to the error log, so the cause can be found.
    /// </summary>
    public static bool CouldntRead(Exception error)
    {
        if (error is OutOfMemoryException) return false;
        App.LogError(error);
        return true;
    }

    /// <summary>True for files, links, pictures or text from outside BenchBook.</summary>
    public static bool CanCapture(DataPackageView data) =>
        !data.Contains(AppServices.ReferencesDragFormat) && !data.Contains(AppServices.TagDragFormat) && !data.Contains(AppServices.BuildPhotosDragFormat)
        && (data.Contains(StandardDataFormats.StorageItems) || data.Contains(StandardDataFormats.WebLink)
            || data.Contains(StandardDataFormats.Bitmap) || data.Contains(StandardDataFormats.Text));

    /// <summary>
    /// Reads what was dropped or pasted and adds it to the project. Returns what
    /// to tell the user, if anything, and the YouTube playlist links, which
    /// aren't saved straight away: the user chooses their videos (#31).
    /// </summary>
    public static async Task<(CaptureReport? Report, IReadOnlyList<string> Playlists)> CaptureAsync(AppServices services, DataPackageView data, string projectId)
    {
        var temporary = Path.Combine(Path.GetTempPath(), "BenchBook Capture", Guid.NewGuid().ToString("N"));
        try
        {
            var (read, skipped) = await Read(data, temporary, share: false);
            var playlists = read.OfType<CapturedItem.Link>().Where(l => VideoPlaylist.IsPlaylistLink(l.Url)).Select(l => l.Url).ToList();
            var items = read.Where(i => i is not CapturedItem.Link link || !playlists.Contains(link.Url)).ToList();
            if (items.Count == 0 && skipped.Count == 0) return (null, playlists);
            return (await ImportAsync(services, items, skipped, projectId), playlists);
        }
        catch (Exception error) when (CouldntRead(error))
        {
            return (new CaptureReport("An Item Couldn't Be Added", $"BenchBook couldn't read what was dropped or pasted ({error.Message})."), []);
        }
        finally
        {
            try { if (Directory.Exists(temporary)) Directory.Delete(temporary, recursive: true); }
            catch (IOException) { }
        }
    }

    /// <summary>Imports the items, then fetches link details in the background. Saving never waits for the network.</summary>
    public static async Task<CaptureReport?> ImportAsync(AppServices services, IReadOnlyList<CapturedItem> items, IReadOnlyList<string> skipped, string projectId)
    {
        var outcomes = await Task.Run(() => services.Importer.Import(items, projectId));
        services.FetchLinkDetails(outcomes.OfType<CaptureOutcome.Added>()
            .Where(a => a.Reference.Kind is ReferenceKind.VideoLink or ReferenceKind.Webpage).Select(a => a.Reference.Id));
        return ReferenceImporter.Report(outcomes, skipped);
    }

    /// <summary>
    /// Reads what's being shared, copying every file into <paramref name="folder"/>
    /// under a new name, since a shared file may vanish when sharing ends. Files
    /// BenchBook can't save are skipped, so the share window can say so.
    /// </summary>
    public static Task<(List<CapturedItem> Items, List<string> Skipped)> ReadForShare(DataPackageView data, string folder) =>
        Read(data, folder, share: true);

    /// <summary>
    /// Reads files and pictures from a drop or the clipboard into <paramref name="temporary"/>
    /// where they have no file of their own, for Build Photos. Links and text aren't photos.
    /// </summary>
    public static async Task<(List<(string Path, string? Name)> Files, List<string> Skipped)> ReadPhotos(DataPackageView data, string temporary)
    {
        var (items, skipped) = await Read(data, temporary, share: false);
        var files = new List<(string, string?)>();
        foreach (var item in items)
        {
            if (item is CapturedItem.File file) files.Add((file.Path, file.OriginalFilename));
            else skipped.Add(item is CapturedItem.Link link ? link.Url : "Text");
        }
        return (files, skipped);
    }

    /// <summary>True for files or pictures from outside BenchBook, which can be build photos.</summary>
    public static bool CanCapturePhotos(DataPackageView data) =>
        CanCapture(data) && (data.Contains(StandardDataFormats.StorageItems) || data.Contains(StandardDataFormats.Bitmap));

    private static async Task<(List<CapturedItem> Items, List<string> Skipped)> Read(DataPackageView data, string temporary, bool share)
    {
        var items = new List<CapturedItem>();
        var skipped = new List<string>();
        // The page files came from, such as the page an image was dragged from, when the source says.
        var page = await PageOf(data);
        // A browser's dragged image is a file with no path on disk, which can fail
        // to read. The same image is usually there as a picture too, so that's next.
        var filesFailed = false;
        if (data.Contains(StandardDataFormats.StorageItems))
        {
            try
            {
                await ReadFiles(data, temporary, share, page, items, skipped);
            }
            catch (Exception error) when (CouldntRead(error))
            {
                items.Clear();
                skipped.Clear();
                if (await ReadVirtualFile(data, temporary, share, page) is { } file) items.Add(file);
                else if (!data.Contains(StandardDataFormats.Bitmap)) throw;
                else filesFailed = true;
            }
        }
        if (data.Contains(StandardDataFormats.StorageItems) && !filesFailed)
        {
            // Read above.
        }
        else if (!filesFailed && data.Contains(StandardDataFormats.WebLink))
        {
            await ReadLink(data, items);
        }
        else if (data.Contains(StandardDataFormats.Bitmap))
        {
            await ReadBitmap(data, temporary, share, page, items);
        }
        else if (data.Contains(StandardDataFormats.Text))
        {
            var text = await data.GetTextAsync();
            items.Add(ReferenceImporter.IsWebLink(text, out var url) && !text.Trim().Contains(' ')
                ? new CapturedItem.Link(url.AbsoluteUri)
                : new CapturedItem.Text(text));
        }
        return (items, skipped);
    }

    private static async Task ReadFiles(DataPackageView data, string temporary, bool share, string? page, List<CapturedItem> items, List<string> skipped)
    {
        foreach (var item in await data.GetStorageItemsAsync())
        {
            if (item is StorageFile file)
            {
                var path = file.Path;
                if (share && !string.IsNullOrEmpty(path) && !FileInspector.LooksSaveable(path, file.Name))
                {
                    skipped.Add(file.Name);
                    continue;
                }
                if (share || string.IsNullOrEmpty(path))
                {
                    // A file with no path on disk, e.g. from a browser, is copied out first.
                    Directory.CreateDirectory(temporary);
                    var name = share ? Guid.NewGuid().ToString("N") + SafeName(Path.GetExtension(file.Name)) : SafeName(file.Name);
                    var copy = await file.CopyAsync(await StorageFolder.GetFolderFromPathAsync(temporary), name, NameCollisionOption.GenerateUniqueName);
                    path = copy.Path;
                    if (share && !FileInspector.LooksSaveable(path, file.Name))
                    {
                        File.Delete(path);
                        skipped.Add(file.Name);
                        continue;
                    }
                }
                items.Add(new CapturedItem.File(path, file.Name, PageUrl: page));
            }
            else
            {
                skipped.Add(item.Name);
            }
        }
    }

    /// <summary>
    /// A name the file can be copied under. A browser can name a dragged image
    /// with characters Windows doesn't allow, and copying it would then fail.
    /// The original name is still the one shown.
    /// </summary>
    internal static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (safe.Length > 120) safe = safe[..(120 - Path.GetExtension(safe).Length)] + Path.GetExtension(safe);
        return safe.Length == 0 || safe.StartsWith('.') ? "Dropped Image" + safe : safe;
    }

    /// <summary>
    /// One image from a drop, for a picture well: the first file, or the picture
    /// when there's no file or it can't be read. Null when there's neither.
    /// </summary>
    public static async Task<(string Path, string Name)?> ReadImage(DataPackageView data, string temporary)
    {
        if (data.Contains(StandardDataFormats.StorageItems))
        {
            try
            {
                var items = new List<CapturedItem>();
                await ReadFiles(data, temporary, share: false, page: null, items, []);
                if (items.OfType<CapturedItem.File>().FirstOrDefault() is { } file) return (file.Path, file.OriginalFilename ?? Path.GetFileName(file.Path));
            }
            catch (Exception error) when (CouldntRead(error))
            {
                if (await ReadVirtualFile(data, temporary, share: false, page: null) is { } file) return (file.Path, file.OriginalFilename ?? Path.GetFileName(file.Path));
                if (!data.Contains(StandardDataFormats.Bitmap)) throw;
                // The picture, then.
            }
        }
        if (!data.Contains(StandardDataFormats.Bitmap)) return null;
        var pictures = new List<CapturedItem>();
        await ReadBitmap(data, temporary, share: false, page: null, pictures);
        var picture = (CapturedItem.File)pictures[0];
        return (picture.Path, "Dropped Image.png");
    }

    private const string FileDescriptorFormat = "FileGroupDescriptorW";
    private const string FileContentsFormat = "FileContents";

    /// <summary>
    /// A file a browser hands over with no path on disk, read straight from the
    /// drag. Windows' own way to read one, as a storage item, needs a packaged
    /// app, so the zip releases can't use it ("The process has no package
    /// identity"). Null when there isn't exactly one such file, or it can't be read.
    /// </summary>
    private static async Task<CapturedItem.File?> ReadVirtualFile(DataPackageView data, string temporary, bool share, string? page)
    {
        if (!data.Contains(FileDescriptorFormat) || !data.Contains(FileContentsFormat)) return null;
        string? path = null;
        try
        {
            string? name;
            using (var descriptor = (await data.GetDataAsync(FileDescriptorFormat) as IRandomAccessStream)?.AsStreamForRead())
            {
                if (descriptor is null) return null;
                using var bytes = new MemoryStream();
                await descriptor.CopyToAsync(bytes);
                name = DescribedFileName(bytes.ToArray());
            }
            if (name is null) return null;
            using var contents = (await data.GetDataAsync(FileContentsFormat) as IRandomAccessStream)?.AsStreamForRead();
            if (contents is null) return null;
            Directory.CreateDirectory(temporary);
            path = UniquePath(temporary, share ? Guid.NewGuid().ToString("N") + SafeName(Path.GetExtension(name)) : SafeName(name));
            using (var output = new FileStream(path, FileMode.CreateNew))
                await contents.CopyToAsync(output);
            if (new FileInfo(path).Length == 0) throw new IOException("The file was empty.");
            return new CapturedItem.File(path, name, PageUrl: page);
        }
        catch (Exception error) when (CouldntRead(error))
        {
            try { if (path is not null) File.Delete(path); }
            catch (IOException) { }
            return null;
        }
    }

    /// <summary>
    /// The name in a FILEGROUPDESCRIPTORW that describes one file, not a folder.
    /// Null for anything else, as only the first file's contents can be asked for.
    /// </summary>
    internal static string? DescribedFileName(byte[] descriptor)
    {
        const int First = 4, Size = 592, Attributes = 36, Name = 72, DirectoryAttribute = 0x10, HasAttributes = 0x4;
        if (descriptor.Length < First + Size || BitConverter.ToInt32(descriptor, 0) != 1) return null;
        var flags = BitConverter.ToInt32(descriptor, First);
        if ((flags & HasAttributes) != 0 && (BitConverter.ToInt32(descriptor, First + Attributes) & DirectoryAttribute) != 0) return null;
        var name = System.Text.Encoding.Unicode.GetString(descriptor, First + Name, Size - Name);
        var end = name.IndexOf('\0');
        name = (end < 0 ? name : name[..end]).Trim();
        // A name with a folder in it keeps only its last part.
        name = name[(name.LastIndexOfAny(['\\', '/']) + 1)..];
        return name.Length == 0 ? null : name;
    }

    /// <summary>A path in the folder that isn't taken, adding " 2", " 3"… before the extension.</summary>
    private static string UniquePath(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        for (var n = 2; File.Exists(path); n++)
            path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)} {n}{Path.GetExtension(name)}");
        return path;
    }

    private static async Task ReadLink(DataPackageView data, List<CapturedItem> items)
    {
        var link = await data.GetWebLinkAsync();
        var pageTitle = string.IsNullOrWhiteSpace(data.Properties.Title) ? null : data.Properties.Title.Trim();
        var title = pageTitle;
        if (data.Contains(StandardDataFormats.Text))
        {
            var text = (await data.GetTextAsync()).Trim();
            if (text.Length > 0 && text != link.OriginalString && text != pageTitle)
            {
                // Text that isn't the page's title is a snippet from the page, with the page
                // as its source, as on the Mac (ItemProviderReader.swift). When the title
                // isn't given separately, one short line is taken to be the title.
                if (pageTitle is null && text.Length <= 300 && !text.Contains('\n')) title = text;
                else
                {
                    items.Add(new CapturedItem.Text(text, link.AbsoluteUri, pageTitle));
                    return;
                }
            }
        }
        items.Add(new CapturedItem.Link(link.AbsoluteUri, title));
    }

    /// <summary>A picture with no file is saved as PNG.</summary>
    private static async Task ReadBitmap(DataPackageView data, string temporary, bool share, string? page, List<CapturedItem> items)
    {
        Directory.CreateDirectory(temporary);
        var shown = $"{(share ? "Shared" : "Pasted")} Image {DateTime.Now:yyyy-MM-dd HH.mm.ss}.png";
        var name = share ? Guid.NewGuid().ToString("N") + ".png" : shown;
        var reference = await data.GetBitmapAsync();
        var folder = await StorageFolder.GetFolderFromPathAsync(temporary);
        var target = await folder.CreateFileAsync(name, CreationCollisionOption.GenerateUniqueName);
        using (var input = await reference.OpenReadAsync())
        using (var output = await target.OpenAsync(FileAccessMode.ReadWrite))
        {
            var decoder = await BitmapDecoder.CreateAsync(input);
            using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
            encoder.SetSoftwareBitmap(bitmap);
            await encoder.FlushAsync();
        }
        items.Add(new CapturedItem.File(target.Path, shown, PageUrl: page));
    }

    /// <summary>
    /// The web page the content came from: the page a share names, else the
    /// SourceURL in the HTML format browsers put beside a dragged or copied image.
    /// </summary>
    private static async Task<string?> PageOf(DataPackageView data)
    {
        if (data.Properties.ContentSourceWebLink is { } link && ReferenceImporter.IsWebLink(link.OriginalString, out var shared)) return shared.AbsoluteUri;
        if (!data.Contains(StandardDataFormats.Html)) return null;
        try
        {
            var html = await data.GetHtmlFormatAsync();
            // The clipboard's HTML format starts with "Name:value" lines, one of them "SourceURL:https://…".
            foreach (var line in html.Split('\n').TakeWhile(l => !l.TrimStart().StartsWith('<')))
                if (line.StartsWith("SourceURL:", StringComparison.OrdinalIgnoreCase) && ReferenceImporter.IsWebLink(line["SourceURL:".Length..].Trim(), out var source))
                    return source.AbsoluteUri;
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            // No page, then.
        }
        return null;
    }
}
