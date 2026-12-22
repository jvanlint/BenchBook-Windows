using System.Text.Json;
using BenchBook.Core.Capture;

namespace BenchBook.Core.Links;

/// <summary>One video a playlist's page lists.</summary>
public sealed record PlaylistVideo(string VideoId, string? Title = null, string? Channel = null, double? DurationSeconds = null)
{
    /// <summary>The address the video is saved with: its watch link, without the playlist.</summary>
    public string WatchUrl => $"https://www.youtube.com/watch?v={VideoId}";

    /// <summary>A small poster for lists.</summary>
    public Uri PosterUrl => new($"https://i.ytimg.com/vi/{VideoId}/mqdefault.jpg");
}

/// <summary>
/// A YouTube playlist's title and the videos its page lists (behaviour.md,
/// "YouTube playlists"; VideoPlaylist.swift).
/// </summary>
/// <param name="HasMore">The playlist has more videos than its page lists (YouTube shows 100 at a time).</param>
public sealed record VideoPlaylist(string Id, string? Title, IReadOnlyList<PlaylistVideo> Videos, bool HasMore = false)
{
    /// <summary>Never more videos than this from one playlist.</summary>
    public const int MaxVideos = 200;

    private static readonly HashSet<string> Hosts =
        ["youtube.com", "www.youtube.com", "m.youtube.com", "music.youtube.com", "youtu.be", "www.youtu.be"];

    /// <summary>
    /// The YouTube playlist a link names, from <c>list=</c> on a playlist or watch
    /// link. Mixes and personal lists (Watch Later, Liked) are left out: they
    /// can't be read without signing in, or change every time.
    /// </summary>
    public static string? PlaylistId(string? address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url) || string.IsNullOrEmpty(url.Host)) return null;
        if (!Hosts.Contains(url.Host.ToLowerInvariant())) return null;
        string? id = null;
        foreach (var pair in url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=');
            if (equals < 0 || Uri.UnescapeDataString(pair[..equals]) != "list") continue;
            id = Uri.UnescapeDataString(pair[(equals + 1)..]);
            break;
        }
        if (id is null || id.Length is < 2 or > 64) return null;
        if (!id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return null;
        if (id is "WL" or "LL" or "LM" || id.StartsWith("RD", StringComparison.Ordinal)) return null;
        return id;
    }

    /// <summary>The playlist's own page.</summary>
    public static Uri PageUrl(string id) => new($"https://www.youtube.com/playlist?list={Uri.EscapeDataString(id)}");

    /// <summary>A link to a playlist rather than to one of its videos.</summary>
    public static bool IsPlaylistLink(string? address) => PlaylistId(address) is not null && VideoLink.Parse(address) is null;

    /// <summary>
    /// Reads a playlist's title and videos from its public page. Throws
    /// <see cref="LinkNotFoundException"/> for a private, deleted or empty
    /// playlist, and <see cref="LinkUnavailableException"/> when YouTube can't
    /// be reached or its page can't be read.
    /// </summary>
    public static async Task<VideoPlaylist> Fetch(LinkFetcher fetcher, string id, CancellationToken cancellation = default)
    {
        FetchedResponse response;
        try
        {
            response = await fetcher.Get(PageUrl(id), "text/html", FetchRules.Video, youTubeConsent: true, cancellation: cancellation);
        }
        catch (LinkUnavailableException)
        {
            throw;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            throw new LinkUnavailableException(error);
        }
        if (response.Status is >= 400 and < 500) throw new LinkNotFoundException();
        if (response.Status != 200) throw new LinkUnavailableException();
        var playlist = ParseYouTubePage(LinkFetcher.Text(response.Body), id) ?? throw new LinkUnavailableException();
        if (playlist.Videos.Count == 0) throw new LinkNotFoundException();
        return playlist;
    }

    // MARK: Reading the page

    /// <summary>
    /// Reads a YouTube playlist page's embedded data. Null when the page has
    /// none, such as a consent page. Videos repeated in the list appear once;
    /// private and deleted ones (no title) are left out.
    /// </summary>
    public static VideoPlaylist? ParseYouTubePage(string html, string id)
    {
        if (EmbeddedJson("ytInitialData", html) is not { } json) return null;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 512 });
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var videos = new List<PlaylistVideo>();
            var seen = new HashSet<string>();
            string? title = null;
            var hasMore = false;

            void Add(PlaylistVideo? video)
            {
                if (video?.Title is not null && seen.Add(video.VideoId)) videos.Add(video);
            }

            void Walk(JsonElement value)
            {
                if (value.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in value.EnumerateObject())
                    {
                        switch (property.Name)
                        {
                            case "lockupViewModel": Add(LockupVideo(property.Value)); break;
                            case "playlistVideoRenderer": Add(RendererVideo(property.Value)); break;
                            case "playlistMetadataRenderer":
                                title ??= Dig(property.Value, "title") is { ValueKind: JsonValueKind.String } t ? t.GetString() : null;
                                break;
                            case "continuationItemRenderer" or "continuationItemViewModel": hasMore = true; break;
                            default: Walk(property.Value); break;
                        }
                    }
                }
                else if (value.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in value.EnumerateArray()) Walk(item);
                }
            }

            try
            {
                Walk(document.RootElement);
            }
            catch (InvalidOperationException)
            {
                return null;
            }

            if (videos.Count > MaxVideos)
            {
                videos = videos.Take(MaxVideos).ToList();
                hasMore = true;
            }
            return new VideoPlaylist(id, Trimmed(title), videos, hasMore);
        }
    }

    /// <summary>The newer layout: a "lockup" with the video's id and a title.</summary>
    private static PlaylistVideo? LockupVideo(JsonElement lockup)
    {
        if (lockup.ValueKind != JsonValueKind.Object) return null;
        if (Text(Dig(lockup, "contentId")) is not { } id || !IsPlausibleVideoId(id)) return null;
        if (Dig(lockup, "contentType") is { ValueKind: JsonValueKind.String } type && type.GetString() != "LOCKUP_CONTENT_TYPE_VIDEO") return null;
        var metadata = Dig(lockup, "metadata", "lockupMetadataViewModel");
        var title = Text(Dig(metadata, "title", "content"));
        string? channel = null;
        if (Dig(metadata, "metadata", "contentMetadataViewModel", "metadataRows") is { ValueKind: JsonValueKind.Array } rows
            && rows.GetArrayLength() > 0
            && Dig(rows[0], "metadataParts") is { ValueKind: JsonValueKind.Array } parts && parts.GetArrayLength() > 0)
            channel = Text(Dig(parts[0], "text", "content"));
        return new PlaylistVideo(id, Trimmed(title), Trimmed(channel), BadgeDuration(Dig(lockup, "contentImage")));
    }

    /// <summary>The older layout.</summary>
    private static PlaylistVideo? RendererVideo(JsonElement renderer)
    {
        if (renderer.ValueKind != JsonValueKind.Object) return null;
        if (Text(Dig(renderer, "videoId")) is not { } id || !IsPlausibleVideoId(id)) return null;
        double? duration = Text(Dig(renderer, "lengthSeconds")) is { } length
            && double.TryParse(length, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
            && seconds > 0 ? seconds : null;
        return new PlaylistVideo(id, Trimmed(Runs(Dig(renderer, "title"))), Trimmed(Runs(Dig(renderer, "shortBylineText"))), duration);
    }

    /// <summary>The length printed on the poster, such as "13:41".</summary>
    private static double? BadgeDuration(JsonElement? value)
    {
        if (value is not { } start) return null;
        double? found = null;
        void Walk(JsonElement element)
        {
            if (found is not null) return;
            if (element.ValueKind == JsonValueKind.Object)
            {
                if (Text(Dig(element, "thumbnailBadgeViewModel", "text")) is { } text && text.Contains(':')
                    && VideoLink.ParseTimestamp(text) is > 0 and var seconds)
                {
                    found = seconds;
                    return;
                }
                foreach (var property in element.EnumerateObject()) Walk(property.Value);
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray()) Walk(item);
            }
        }
        Walk(start);
        return found;
    }

    /// <summary>"simpleText", or the "runs" joined.</summary>
    private static string? Runs(JsonElement? value)
    {
        if (value is not { ValueKind: JsonValueKind.Object } element) return null;
        if (Text(Dig(element, "simpleText")) is { } simple) return simple;
        if (Dig(element, "runs") is not { ValueKind: JsonValueKind.Array } runs) return null;
        return string.Concat(runs.EnumerateArray().Select(r => Text(Dig(r, "text"))).OfType<string>());
    }

    private static JsonElement? Dig(JsonElement? value, params string[] keys)
    {
        var current = value;
        foreach (var key in keys)
        {
            if (current is not { ValueKind: JsonValueKind.Object } element || !element.TryGetProperty(key, out var child)) return null;
            current = child;
        }
        return current;
    }

    private static string? Text(JsonElement? value) => value is { ValueKind: JsonValueKind.String } element ? element.GetString() : null;

    private static string? Trimmed(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static bool IsPlausibleVideoId(string id) =>
        id.Length is > 0 and <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>The JSON object assigned to <paramref name="name"/> in one of the page's scripts.</summary>
    internal static string? EmbeddedJson(string name, string html)
    {
        foreach (var marker in new[] { $"var {name} = ", $"window[\"{name}\"] = ", $"{name} = " })
        {
            var at = html.IndexOf(marker, StringComparison.Ordinal);
            if (at < 0) continue;
            var start = at + marker.Length;
            if (start >= html.Length || html[start] != '{') continue;
            if (EndOfObject(html, start) is { } end) return html[start..end];
        }
        return null;
    }

    /// <summary>Just past the brace that closes the object starting at <paramref name="start"/>, skipping braces inside strings.</summary>
    private static int? EndOfObject(string text, int start)
    {
        var depth = 0;
        var inString = false;
        var escaped = false;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (escaped) escaped = false;
                else if (c == '\\') escaped = true;
                else if (c == '"') inString = false;
                continue;
            }
            switch (c)
            {
                case '"': inString = true; break;
                case '{': depth++; break;
                case '}':
                    depth--;
                    if (depth == 0) return i + 1;
                    break;
            }
        }
        return null;
    }
}
