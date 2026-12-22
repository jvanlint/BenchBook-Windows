using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Nodes;
using BenchBook.Core.Model;

namespace BenchBook.Core.Capture;

/// <summary>
/// What became of a capture from the browser, written by the app after it
/// imports the envelope, so the extension can tell the user (CaptureResult.swift).
/// </summary>
public sealed record CaptureResult(string EnvelopeId, string Status, string? ProjectName = null, string? Message = null, IReadOnlyList<string>? ReferenceIds = null)
{
    public const string Saved = "saved";
    /// <summary>Everything in it is already in the project.</summary>
    public const string Duplicate = "duplicate";
    public const string Failed = "failed";

    /// <summary>The browser can't ask which videos to add, so a playlist link is saved as a webpage, and this says what to do next.</summary>
    public const string PlaylistLinkMessage = "Saved the playlist’s link. To add its videos, right-click it in BenchBook and choose Add Videos from Playlist.";

    /// <summary>The result for what an import or Change… did, as the Mac's CaptureCoordinator writes it.</summary>
    public static CaptureResult From(string envelopeId, IReadOnlyList<CaptureOutcome> outcomes, string? projectName)
    {
        var status = Failed;
        string? message = null;
        var ids = new List<string>();
        foreach (var outcome in outcomes)
        {
            switch (outcome)
            {
                case CaptureOutcome.Added added:
                    status = Saved;
                    ids.Add(added.Reference.Id);
                    if (added.Reference.Kind == ReferenceKind.Webpage && Links.VideoPlaylist.IsPlaylistLink(added.Reference.SourcePageUrl))
                        message = PlaylistLinkMessage;
                    break;
                case CaptureOutcome.Duplicate:
                    if (status != Saved) status = Duplicate;
                    break;
                case CaptureOutcome.Moment moment:
                    // No reference ids: Change… would move the whole video.
                    if (moment.IsNew) status = Saved;
                    else if (status != Saved) status = Duplicate;
                    message = moment.Message;
                    break;
                case CaptureOutcome.Failed failed:
                    if (ids.Count == 0 && status == Failed) message = failed.Message;
                    break;
            }
        }
        if (outcomes.Count == 0) message = "There was nothing to save.";
        return new CaptureResult(envelopeId, status, projectName, message, ids);
    }
}

/// <summary>Results waiting for the browser helper, one file per envelope: <c>Inbox\Results\&lt;envelope id&gt;.json</c>.</summary>
public sealed class CaptureResultStore(string folder)
{
    public string Folder { get; } = Path.GetFullPath(folder);

    private string PathFor(string envelopeId) => Path.Combine(Folder, $"{Ids.Normalize(envelopeId) ?? throw new ArgumentException("Not an id.")}.json");

    public void Write(CaptureResult result)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var path = PathFor(result.EnvelopeId);
            File.WriteAllText(path + ".partial", JsonSerializer.Serialize(result, CaptureInbox.Json));
            File.Move(path + ".partial", path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The browser says "Sent to BenchBook" instead, and the app reports any failure itself.
        }
    }

    /// <summary>Reads and removes the result, if it has arrived.</summary>
    public CaptureResult? Take(string envelopeId)
    {
        var path = PathFor(envelopeId);
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length > CaptureInbox.MaxEnvelopeBytes) return null;
            var result = JsonSerializer.Deserialize<CaptureResult>(File.ReadAllText(path), CaptureInbox.Json);
            File.Delete(path);
            return result;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Removes results nobody collected, such as after the browser gave up waiting.</summary>
    public void RemoveStale(DateTimeOffset now)
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            foreach (var file in new DirectoryInfo(Folder).EnumerateFiles())
                if (now - file.LastWriteTimeUtc > TimeSpan.FromDays(1)) file.Delete();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>A request from the browser extension that BenchBook refuses, with the reason to show.</summary>
public sealed class BrowserRequestException(string message) : Exception(message)
{
    public static BrowserRequestException Invalid() => new("BenchBook didn't understand the request from the browser.");
    public static BrowserRequestException NotAWebPage() => new("Only web pages can be saved.");
    public static BrowserRequestException NoProjects() => new("There are no projects yet. Open BenchBook, make a project, then try again.");
    public static BrowserRequestException UploadMissing() => new("The download didn't reach BenchBook. Try again.");
    public static BrowserRequestException TooLarge() => new("The file is too large to save. Files can be up to 200 MB.");
}

/// <summary>
/// A message from the browser extension, checked before anything is written.
/// Anything unexpected is refused rather than guessed at (SafariRequest in
/// SafariCapture.swift).
/// </summary>
public abstract record BrowserRequest
{
    public const int MaxChunkBytes = 8 * 1024 * 1024;
    public const int MaxTitleLength = 1_000;
    public const int MaxNoteLength = 10_000;
    public const int MaxTags = 50;
    public const int MaxTagLength = 100;
    public const int MaxReferenceIds = 50;

    /// <summary>Projects, the last project used and tag names, for the panel.</summary>
    public sealed record State : BrowserRequest;
    /// <summary>Starts a file upload, which then arrives in chunks.</summary>
    public sealed record Begin : BrowserRequest;
    public sealed record Chunk(string Upload, byte[] Data) : BrowserRequest;
    public sealed record Save(BrowserSave Item) : BrowserRequest;
    /// <summary>Change… after a save: moves the saved references and adds tags and a note.</summary>
    public sealed record Amend(IReadOnlyList<string> ReferenceIds, string ProjectId, IReadOnlyList<string> Tags, string? Note) : BrowserRequest;
    public sealed record Cancel(string Upload) : BrowserRequest;

    public static BrowserRequest Parse(JsonNode? message)
    {
        if (message is not JsonObject body || String(body["action"]) is not { } action) throw BrowserRequestException.Invalid();
        switch (action)
        {
            case "state": return new State();
            case "begin": return new Begin();
            case "chunk":
                if (String(body["data"]) is not { } text || text.Length > MaxChunkBytes * 4 / 3 + 4) throw BrowserRequestException.Invalid();
                byte[] data;
                try { data = Convert.FromBase64String(text); }
                catch (FormatException) { throw BrowserRequestException.Invalid(); }
                if (data.Length == 0) throw BrowserRequestException.Invalid();
                return new Chunk(Id(body["upload"]), data);
            case "save": return new Save(BrowserSave.Parse(body));
            case "amend":
                if (body["referenceIDs"] is not JsonArray raw || raw.Count == 0 || raw.Count > MaxReferenceIds) throw BrowserRequestException.Invalid();
                return new Amend(raw.Select(Id).ToList(), Id(body["projectID"]), TagList(body["tags"]), Text(body["note"], MaxNoteLength));
            case "cancel": return new Cancel(Id(body["upload"]));
            default: throw BrowserRequestException.Invalid();
        }
    }

    internal static string? String(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    public static string Id(JsonNode? node) => Ids.Normalize(String(node)) ?? throw BrowserRequestException.Invalid();

    /// <summary>Trimmed text, cut to <paramref name="limit"/> characters; null when absent or blank.</summary>
    public static string? Text(JsonNode? node, int limit)
    {
        var trimmed = String(node)?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed.Length > limit ? trimmed[..limit] : trimmed;
    }

    public static IReadOnlyList<string> TagList(JsonNode? node)
    {
        if (node is null) return [];
        if (node is not JsonArray raw || raw.Count > MaxTags) throw BrowserRequestException.Invalid();
        return raw.Select(item => item is JsonValue v && v.GetValueKind() == JsonValueKind.String ? Text(item, MaxTagLength) : throw BrowserRequestException.Invalid())
            .OfType<string>().ToList();
    }

    /// <summary>Only web addresses: anything else (such as <c>file:</c> or <c>javascript:</c>) is refused.</summary>
    public static string? WebUrl(JsonNode? node)
    {
        var text = String(node);
        if (text is null || text.Length > 8_192 || !Uri.TryCreate(text, UriKind.Absolute, out var url)) return null;
        return (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps) && url.Host.Length > 0 ? text : null;
    }
}

/// <summary>What to save from the browser.</summary>
public sealed record BrowserSave(BrowserSave.Kind ItemKind, string? Url, string? Title, string? Text, string? PageUrl, string? Upload, string? Filename)
{
    public enum Kind { Page, Text, File }

    /// <summary>Null saves to the last project used.</summary>
    public string? ProjectId { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public string? Note { get; init; }

    public static BrowserSave Parse(JsonObject message)
    {
        if (message["item"] is not JsonObject item || BrowserRequest.String(item["kind"]) is not { } kind) throw BrowserRequestException.Invalid();
        var title = BrowserRequest.Text(item["title"], BrowserRequest.MaxTitleLength);
        var pageUrl = BrowserRequest.WebUrl(item["pageURL"]);
        var save = kind switch
        {
            "page" => new BrowserSave(Kind.Page, BrowserRequest.WebUrl(item["url"]) ?? throw BrowserRequestException.NotAWebPage(), title, null, null, null, null),
            "text" => new BrowserSave(Kind.Text, null, title, BrowserRequest.Text(item["text"], ReferenceImporter.MaxTextLength) ?? throw BrowserRequestException.Invalid(), pageUrl, null, null),
            "file" => FileSave(item, message, pageUrl),
            _ => throw BrowserRequestException.Invalid(),
        };
        return save with
        {
            ProjectId = message["projectID"] is { } project ? BrowserRequest.Id(project) : null,
            Tags = BrowserRequest.TagList(message["tags"]),
            Note = BrowserRequest.Text(message["note"], BrowserRequest.MaxNoteLength),
        };
    }

    private static BrowserSave FileSave(JsonObject item, JsonObject message, string? pageUrl)
    {
        var resource = BrowserRequest.WebUrl(item["url"]);
        return new BrowserSave(Kind.File, resource, null, null, pageUrl, BrowserRequest.Id(message["upload"]), SafeFilename(BrowserRequest.String(item["filename"]), resource));
    }

    /// <summary>A plain file name: no folders, no hidden files, nothing a file system would treat specially.</summary>
    public static string SafeFilename(string? name, string? fallbackUrl)
    {
        var candidate = name ?? (fallbackUrl is not null && Uri.TryCreate(fallbackUrl, UriKind.Absolute, out var url) ? url.Segments.LastOrDefault() ?? "" : "");
        var last = candidate.Split(['/', '\\', ':'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
        var visible = new string(last.Where(c => !char.IsControl(c) && !Path.GetInvalidFileNameChars().Contains(c)).ToArray()).Trim(' ', '\t', '.');
        return visible.Length == 0 ? "Download" : visible.Length > 200 ? visible[..200] : visible;
    }
}

/// <summary>
/// The browser helper's work: answers the extension, hands captures to the app
/// through the inbox, starts the app if needed, and waits briefly for the result
/// (SafariCaptureService in SafariCapture.swift). It never opens the library.
/// </summary>
public sealed class BrowserCaptureService(CaptureInbox inbox, CaptureResultStore results, string directoryPath, Action launchApp)
{
    public const long MaxFileBytes = 200L * 1024 * 1024;
    private const string PartName = "upload.part";

    public TimeSpan ResultTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The reply for the extension: <c>ok</c> with details, or <c>ok: false</c> and an <c>error</c>.</summary>
    public async Task<JsonObject> RespondAsync(JsonNode? message)
    {
        try
        {
            return await HandleAsync(BrowserRequest.Parse(message));
        }
        catch (Exception error) when (error is BrowserRequestException or CaptureException)
        {
            return new JsonObject { ["ok"] = false, ["error"] = error.Message };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new JsonObject { ["ok"] = false, ["error"] = $"BenchBook couldn't save it ({error.Message})." };
        }
    }

    private ShareDirectory Directory => ShareDirectory.Load(directoryPath);

    public async Task<JsonObject> HandleAsync(BrowserRequest request)
    {
        switch (request)
        {
            case BrowserRequest.State:
            {
                var directory = Directory;
                var reply = new JsonObject
                {
                    ["ok"] = true,
                    ["projects"] = new JsonArray(directory.Projects.Select(p => (JsonNode)new JsonObject { ["id"] = p.Id, ["name"] = p.Name, ["detail"] = p.Detail }).ToArray()),
                    ["tags"] = new JsonArray(directory.Tags.Select(t => (JsonNode)JsonValue.Create(t)).ToArray()),
                };
                if (directory.InitialProjectId is { } active) reply["activeProjectID"] = active;
                return reply;
            }
            case BrowserRequest.Begin:
            {
                inbox.RemoveStaleStagingFolders(DateTimeOffset.UtcNow);
                var upload = Ids.New();
                var folder = inbox.StagingFolderFor(upload, create: true)!;
                File.WriteAllBytes(Path.Combine(folder, PartName), []);
                return new JsonObject { ["ok"] = true, ["upload"] = upload };
            }
            case BrowserRequest.Chunk chunk:
            {
                var folder = UploadFolder(chunk.Upload);
                var part = Path.Combine(folder, PartName);
                var size = File.Exists(part) ? new FileInfo(part).Length : 0;
                if (size + chunk.Data.Length > MaxFileBytes)
                {
                    CaptureInbox.Discard(folder);
                    throw BrowserRequestException.TooLarge();
                }
                using (var stream = new FileStream(part, FileMode.Append, FileAccess.Write)) stream.Write(chunk.Data);
                return new JsonObject { ["ok"] = true };
            }
            case BrowserRequest.Cancel cancel:
                if (inbox.StagingFolderFor(cancel.Upload, create: false) is { } staging) CaptureInbox.Discard(staging);
                return new JsonObject { ["ok"] = true };
            case BrowserRequest.Save save:
                return await SaveAsync(save.Item);
            case BrowserRequest.Amend amend:
            {
                var envelope = new CaptureEnvelope
                {
                    Id = Ids.New(), CreatedAt = DateTimeOffset.UtcNow, ProjectId = amend.ProjectId, Tags = amend.Tags, Note = amend.Note,
                    Source = CaptureEnvelope.BrowserSource, Amends = amend.ReferenceIds,
                };
                return await SendAsync(envelope, inbox.MakeStagingFolder());
            }
            default:
                throw BrowserRequestException.Invalid();
        }
    }

    private async Task<JsonObject> SaveAsync(BrowserSave save)
    {
        var directory = Directory;
        if ((save.ProjectId ?? directory.InitialProjectId) is not { } projectId)
        {
            if (save.Upload is { } upload && inbox.StagingFolderFor(upload, create: false) is { } staging) CaptureInbox.Discard(staging);
            throw BrowserRequestException.NoProjects();
        }

        string id, folder;
        EnvelopeItem item;
        string? pageUrl = null;
        switch (save.ItemKind)
        {
            case BrowserSave.Kind.Page:
                id = Ids.New();
                folder = inbox.MakeStagingFolder();
                item = new EnvelopeItem("link", Url: save.Url, Title: save.Title);
                break;
            case BrowserSave.Kind.Text:
                id = Ids.New();
                folder = inbox.MakeStagingFolder();
                item = new EnvelopeItem("text", Text: save.Text, SourceUrl: save.PageUrl, Title: save.Title);
                break;
            default:
                id = save.Upload!;
                folder = UploadFolder(id);
                var part = Path.Combine(folder, PartName);
                if (!File.Exists(part) || new FileInfo(part).Length == 0)
                {
                    CaptureInbox.Discard(folder);
                    throw BrowserRequestException.UploadMissing();
                }
                // The envelope's own file can't be overwritten by a download's name.
                var name = save.Filename is null or CaptureEnvelope.FileName or PartName ? "Download" : save.Filename;
                File.Move(part, Path.Combine(folder, name));
                item = new EnvelopeItem("file", Name: name, OriginalFilename: save.Filename, ResourceUrl: save.Url);
                pageUrl = save.PageUrl;
                break;
        }

        var envelope = new CaptureEnvelope
        {
            Id = id, CreatedAt = DateTimeOffset.UtcNow, ProjectId = projectId, Tags = save.Tags, Note = save.Note,
            Items = [item], Source = CaptureEnvelope.BrowserSource, PageUrl = pageUrl,
        };
        // The project saved to comes first next time, in the browser and the share window.
        try { (directory with { ActiveProjectId = projectId }).Save(directoryPath); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }

        var reply = await SendAsync(envelope, folder);
        if (reply["projectName"] is null && directory.Projects.FirstOrDefault(p => Ids.Comparer.Equals(p.Id, projectId)) is { } project)
            reply["projectName"] = project.Name;
        return reply;
    }

    /// <summary>Hands the envelope over, then waits for the app's result. If none comes in time, the reply says it was sent and the app reports later.</summary>
    private async Task<JsonObject> SendAsync(CaptureEnvelope envelope, string folder)
    {
        try
        {
            inbox.Commit(envelope, folder);
        }
        catch
        {
            CaptureInbox.Discard(folder);
            throw;
        }
        launchApp();

        var deadline = DateTime.UtcNow + ResultTimeout;
        while (DateTime.UtcNow < deadline)
        {
            if (results.Take(envelope.Id) is { } result)
            {
                var reply = new JsonObject
                {
                    ["ok"] = true,
                    ["status"] = result.Status,
                    ["referenceIDs"] = new JsonArray((result.ReferenceIds ?? []).Select(r => (JsonNode)JsonValue.Create(r)).ToArray()),
                };
                if (result.ProjectName is { } name) reply["projectName"] = name;
                if (result.Message is { } words) reply["message"] = words;
                return reply;
            }
            await Task.Delay(100);
        }
        return new JsonObject { ["ok"] = true, ["status"] = "sent" };
    }

    private string UploadFolder(string upload) => inbox.StagingFolderFor(upload, create: false) ?? throw BrowserRequestException.UploadMissing();
}

/// <summary>
/// Browsers' native messaging: each message is a 32-bit length in the
/// machine's byte order (little-endian on Windows), then that much UTF-8 JSON.
/// </summary>
public static class NativeMessaging
{
    /// <summary>The largest message read: a chunk is 2 MB, a third larger as base64.</summary>
    public const int MaxIncomingBytes = 16 * 1024 * 1024;
    /// <summary>Browsers refuse replies over 1 MB.</summary>
    public const int MaxOutgoingBytes = 1024 * 1024;

    /// <summary>The next message, or null at the end of the input. A message that's too large or not JSON ends it too.</summary>
    public static JsonNode? Read(Stream input, out bool ended)
    {
        ended = true;
        Span<byte> header = stackalloc byte[4];
        if (!Fill(input, header)) return null;
        var length = BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (length > MaxIncomingBytes) return null;
        var body = new byte[length];
        if (!Fill(input, body)) return null;
        ended = false;
        try { return JsonNode.Parse(body); }
        catch (JsonException) { return null; }
    }

    public static void Write(Stream output, JsonNode reply)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(reply);
        if (body.Length > MaxOutgoingBytes)
            body = JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["ok"] = false, ["error"] = "BenchBook's answer was too long for the browser." });
        Span<byte> header = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)body.Length);
        output.Write(header);
        output.Write(body);
        output.Flush();
    }

    /// <summary>Answers messages until the browser closes the input.</summary>
    public static async Task ServeAsync(Stream input, Stream output, Func<JsonNode?, Task<JsonObject>> respond)
    {
        while (true)
        {
            var message = Read(input, out var ended);
            if (ended) return;
            Write(output, await respond(message));
        }
    }

    private static bool Fill(Stream input, Span<byte> buffer)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var count = input.Read(buffer[read..]);
            if (count == 0) return false;
            read += count;
        }
        return true;
    }
}
