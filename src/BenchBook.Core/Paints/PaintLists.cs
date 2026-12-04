using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using BenchBook.Core.Capture;
using BenchBook.Core.Model;
using BenchBook.Core.Store;

namespace BenchBook.Core.Paints;

/// <summary>One range in a website paint list, such as Tamiya Acrylic XF.</summary>
/// <param name="File">The list file it's in.</param>
public sealed record PaintListRange(string Brand, string Name, int Paints, PaintType? Type, IReadOnlyList<string> Swatches, Uri File)
{
    public string Id => $"{PaintIdentity.Words(Brand)}|{PaintIdentity.Words(Name)}";
}

/// <summary>A brand's ranges, from one or more lists.</summary>
public sealed record PaintListBrand(string Name, IReadOnlyList<PaintListRange> Ranges)
{
    public string Id => PaintIdentity.Words(Name);
    public int Paints => Ranges.Sum(r => r.Paints);
}

/// <summary>Why the lists couldn't be loaded or added, in words for the user.</summary>
public sealed class PaintListException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>What adding lists did: "1,021 paints added." and "12 paints already in your catalogue."</summary>
/// <param name="AlreadyThere">Paints in the chosen ranges already in the catalogue, left as they are.</param>
public sealed record PaintListSummary(int Added, int AlreadyThere, IReadOnlyList<string> Problems)
{
    public string Message
    {
        get
        {
            var lines = new List<string> { $"{Added:N0} {(Added == 1 ? "paint" : "paints")} added." };
            if (AlreadyThere > 0) lines.Add($"{AlreadyThere:N0} {(AlreadyThere == 1 ? "paint" : "paints")} already in your catalogue.");
            lines.AddRange(Problems.Take(10));
            if (Problems.Count > 10) lines.Add($"…and {Problems.Count - 10:N0} more problems.");
            return string.Join("\n", lines);
        }
    }
}

/// <summary>
/// The ready-made paint lists published on the website: a manifest,
/// <c>paint-lists.json</c>, and a CSV file per list beside it. Fetched when
/// needed, never bundled (behaviour.md, "Paint lists").
/// </summary>
public static class PaintLists
{
    public const int Format = 1;
    public const int ManifestLimit = 1_000_000;
    public const int ListLimit = 5_000_000;

    public static readonly Uri DefaultManifestUrl = new("https://jvanlint.github.io/BenchBook-Site/assets/paints/paint-lists.json");

    /// <summary>Gets an address's bytes, refusing anything over the limit.</summary>
    public delegate Task<byte[]> Fetch(Uri url, int limit);

    // MARK: Manifest

    /// <summary>Fetches the manifest and lists its brands alphabetically, each with its ranges alphabetically.</summary>
    public static async Task<List<PaintListBrand>> Load(Uri manifestUrl, Fetch fetch) =>
        Brands(await fetch(manifestUrl, ManifestLimit), manifestUrl);

    /// <summary>
    /// The manifest's brands. Unknown keys are ignored; a list or range that
    /// can't be read, a list with no ranges and a range with no name are
    /// skipped. A brand and range is in one list only: the first.
    /// </summary>
    public static List<PaintListBrand> Brands(byte[] json, Uri manifestUrl)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(json); }
        catch (JsonException error) { throw new PaintListException("The paint lists couldn't be read.", error); }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var format) || !format.TryGetInt32(out var number))
                throw new PaintListException("The paint lists couldn't be read.");
            if (number > Format) throw new PaintListException("These paint lists need a newer version of BenchBook.");

            var brands = new Dictionary<string, (string Name, List<PaintListRange> Ranges)>(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var list in Array(root, "lists"))
            {
                var brand = Text(list, "brand")?.Trim() ?? "";
                if (brand.Length == 0 || Text(list, "file") is not { } name || FileUrl(name, manifestUrl) is not { } file) continue;
                foreach (var range in Array(list, "ranges"))
                {
                    var rangeName = Text(range, "name")?.Trim() ?? "";
                    if (rangeName.Length == 0) continue;
                    var paints = range.TryGetProperty("paints", out var count) && count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out var n) ? Math.Max(0, n) : 0;
                    var swatches = Array(range, "swatches")
                        .Select(s => s.ValueKind == JsonValueKind.String ? Swatch.Normalize(s.GetString()) : null)
                        .OfType<string>().Take(8).ToList();
                    var entry = new PaintListRange(brand, rangeName, paints, Text(range, "type") is { } type ? PaintType.FromText(type) : null, swatches, file);
                    if (!seen.Add(entry.Id)) continue;
                    var key = PaintIdentity.Words(brand);
                    if (!brands.TryGetValue(key, out var group)) brands[key] = group = (brand, []);
                    group.Ranges.Add(entry);
                }
            }
            return brands.Values
                .Select(b => new PaintListBrand(b.Name, b.Ranges.OrderBy(r => r.Name, NaturalComparer.Instance).ToList()))
                .OrderBy(b => b.Name, NaturalComparer.Instance)
                .ToList();
        }
    }

    /// <summary>A list's file in the manifest's folder. Null for a path, an address or anything hidden.</summary>
    public static Uri? FileUrl(string name, Uri manifestUrl)
    {
        if (name.Length == 0 || name.Contains('/') || name.Contains('\\') || name.Contains(':') || name.StartsWith('.')
            || name.Contains('?') || name.Contains('#'))
            return null;
        return new Uri(manifestUrl, Uri.EscapeDataString(name));
    }

    private static IEnumerable<JsonElement> Array(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object || e.ValueKind == JsonValueKind.String).ToList()
            : [];

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // MARK: Adding

    /// <summary>
    /// Downloads each list with a chosen range once, then adds the chosen
    /// ranges' paints that aren't in the catalogue, in one save. Paints already
    /// there are left exactly as they are; new paints aren't owned.
    /// </summary>
    public static async Task<PaintListSummary> Add(IStoreAccess store, IReadOnlyCollection<PaintListRange> ranges, Fetch fetch)
    {
        var texts = new List<(string Text, IReadOnlySet<string> Ranges)>();
        foreach (var group in ranges.GroupBy(r => r.File).OrderBy(g => g.Key.AbsoluteUri, StringComparer.Ordinal))
        {
            var bytes = await fetch(group.Key, ListLimit);
            string text;
            try { text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes); }
            catch (DecoderFallbackException error) { throw new PaintListException("A paint list couldn't be read.", error); }
            texts.Add((text, group.Select(r => PaintIdentity.Words(r.Name)).ToHashSet(StringComparer.Ordinal)));
        }
        return await Task.Run(() => store.With(s => Add(s, texts)));
    }

    /// <summary>Adds the given ranges of each list text, all at once or not at all.</summary>
    public static PaintListSummary Add(LibraryStore store, IReadOnlyList<(string Text, IReadOnlySet<string> Ranges)> lists)
    {
        int added = 0, already = 0;
        var problems = new List<string>();
        store.RunInTransaction(transaction =>
        {
            foreach (var (text, ranges) in lists)
            {
                var result = PaintCsvImporter.Import(store, text, new PaintCsvOptions(ranges, KeepsExisting: true), transaction);
                added += result.Added;
                already += result.UpToDate + result.Updated;
                problems.AddRange(result.Problems);
            }
        });
        return new PaintListSummary(added, already, problems);
    }

    // MARK: Fetching

    /// <summary>
    /// HTTPS only, from the address's own host, with User-Agent "BenchBook".
    /// Nothing about the user or the library is sent. A request gives up after
    /// 20 seconds. <paramref name="allowFiles"/> lets a Debug build read a
    /// manifest from a folder.
    /// </summary>
    public static Fetch WebFetch(HttpClient? client = null, bool allowFiles = false)
    {
        client ??= new HttpClient(new SocketsHttpHandler { UseCookies = false, AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(20),
        };
        return async (url, limit) =>
        {
            if (allowFiles && url.IsFile)
            {
                var data = await File.ReadAllBytesAsync(url.LocalPath);
                return data.Length <= limit ? data : throw TooLarge();
            }
            if (url.Scheme != Uri.UriSchemeHttps) throw new PaintListException("The paint lists must come from a secure (https) address.");
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", "BenchBook");
            try
            {
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
                var final = response.RequestMessage?.RequestUri ?? url;
                if (final.Scheme != Uri.UriSchemeHttps || !string.Equals(final.Host, url.Host, StringComparison.OrdinalIgnoreCase))
                    throw new PaintListException("The website sent BenchBook somewhere else, so the paint lists weren't loaded.");
                if (!response.IsSuccessStatusCode) throw new PaintListException($"The website answered with error {(int)response.StatusCode}.");
                if (response.Content.Headers.ContentLength > limit) throw TooLarge();
                await using var stream = await response.Content.ReadAsStreamAsync();
                using var body = new MemoryStream();
                var buffer = new byte[81920];
                int read;
                while ((read = await stream.ReadAsync(buffer)) > 0)
                {
                    if (body.Length + read > limit) throw TooLarge();
                    body.Write(buffer, 0, read);
                }
                return body.ToArray();
            }
            catch (TaskCanceledException error)
            {
                throw new PaintListException("The website didn't answer in time.", error);
            }
            catch (Exception error) when (error is HttpRequestException or IOException)
            {
                throw new PaintListException(System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable()
                    ? error.Message
                    : "You're not connected to the internet.", error);
            }
        };
    }

    private static PaintListException TooLarge() => new("A paint list is larger than BenchBook expects, so it wasn't loaded.");
}
