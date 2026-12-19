using System.Text.Json.Nodes;
using BenchBook.Core.Capture;
using BenchBook.Core.Model;
using BenchBook.Core.Projects;

namespace BenchBook.Core.Tests;

/// <summary>
/// The browser helper (#21; behaviour.md › Browser extension). The app's import
/// is played by <see cref="ImportNow"/>, which the helper calls in place of
/// starting BenchBook, so each save is answered as it would be with BenchBook open.
/// </summary>
public sealed class BrowserCaptureTests : IDisposable
{
    private readonly TestLibrary _library = new();
    private readonly Store.LibraryStore _store;
    private readonly Project _project;
    private readonly Project _other;
    private readonly CaptureInbox _inbox;
    private readonly CaptureResultStore _results;
    private readonly ReferenceImporter _importer;
    private bool _appOpen = true;

    public BrowserCaptureTests()
    {
        _store = _library.OpenStore();
        _project = ProjectService.Create(_store, new ProjectDraft { Name = "F-16C" });
        _other = ProjectService.Create(_store, new ProjectDraft { Name = "Spitfire" });
        _inbox = new CaptureInbox(_library.Location.InboxFolder);
        _results = new CaptureResultStore(_library.Location.CaptureResultsFolder);
        _importer = new ReferenceImporter(new DirectStore(_store), _library.Location, _ => true);
        new ShareDirectory
        {
            Projects = [new ShareProject(_project.Id, "F-16C", ""), new ShareProject(_other.Id, "Spitfire", "")],
            ActiveProjectId = _other.Id,
            Tags = ["Cockpit", "Gear"],
        }.Save(_library.Location.ShareProjectsPath);
    }

    public void Dispose()
    {
        _store.Dispose();
        _library.Dispose();
    }

    private BrowserCaptureService Service => new(_inbox, _results, _library.Location.ShareProjectsPath, ImportNow)
    {
        ResultTimeout = TimeSpan.FromMilliseconds(300),
    };

    private void ImportNow()
    {
        if (_appOpen) _inbox.ImportPending(_importer, _results);
    }

    private Task<JsonObject> Send(string json) => Service.RespondAsync(JsonNode.Parse(json));

    [Fact]
    public async Task StateListsTheProjectsTheLastOneUsedAndTheTags()
    {
        var reply = await Send("""{ "action": "state" }""");

        Assert.True(reply["ok"]!.GetValue<bool>());
        Assert.Equal(["F-16C", "Spitfire"], reply["projects"]!.AsArray().Select(p => p!["name"]!.GetValue<string>()));
        Assert.Equal(_other.Id, reply["activeProjectID"]!.GetValue<string>());
        Assert.Equal(["Cockpit", "Gear"], reply["tags"]!.AsArray().Select(t => t!.GetValue<string>()));
    }

    [Fact]
    public async Task APageIsSavedToTheChosenProjectWhichComesFirstNextTime()
    {
        var reply = await Send($$"""
            { "action": "save", "projectID": "{{_project.Id.ToLowerInvariant()}}", "tags": [" Gear ", ""], "note": " Walkround ",
              "item": { "kind": "page", "url": "https://example.com/f16", "title": "F-16 walkround" } }
            """);

        Assert.Equal("saved", reply["status"]!.GetValue<string>());
        Assert.Equal("F-16C", reply["projectName"]!.GetValue<string>());
        var saved = Assert.Single(_store.ProjectReferences(_project.Id));
        Assert.Equal(saved.Reference.Id, Assert.Single(reply["referenceIDs"]!.AsArray())!.GetValue<string>());
        Assert.Equal("Walkround", saved.Reference.Note);
        Assert.Equal(["Gear"], saved.Tags.Select(t => t.Name));
        Assert.Equal(_project.Id, ShareDirectory.Load(_library.Location.ShareProjectsPath).ActiveProjectId);
        Assert.Empty(_inbox.PendingFolders());
    }

    [Fact]
    public async Task WithoutAProjectItGoesToTheLastOneUsedAndADuplicateSaysSo()
    {
        const string save = """{ "action": "save", "item": { "kind": "text", "text": "Gear legs white.\n  Doors red.", "pageURL": "https://example.com/guide" } }""";
        Assert.Equal("saved", (await Send(save))["status"]!.GetValue<string>());
        var text = Assert.Single(_store.ProjectReferences(_other.Id)).Reference;
        Assert.Equal("Gear legs white.\n  Doors red.", text.Text);

        var page = """{ "action": "save", "item": { "kind": "page", "url": "https://example.com/spitfire" } }""";
        await Send(page);
        var again = await Send(page);
        Assert.Equal("duplicate", again["status"]!.GetValue<string>());
        Assert.Equal("Spitfire", again["projectName"]!.GetValue<string>());
    }

    [Fact]
    public async Task AFileArrivesInChunksAndIsSavedWithItsPage()
    {
        var upload = (await Send("""{ "action": "begin" }"""))["upload"]!.GetValue<string>();
        var png = Images.Png(40, 30);
        foreach (var part in png.Chunk(50))
            Assert.True((await Send($$"""{ "action": "chunk", "upload": "{{upload}}", "data": "{{Convert.ToBase64String(part)}}" }"""))["ok"]!.GetValue<bool>());

        var reply = await Send($$"""
            { "action": "save", "upload": "{{upload}}", "projectID": "{{_project.Id}}",
              "item": { "kind": "file", "filename": "../../envelope.json", "url": "https://cdn.example.com/gear.png", "pageURL": "https://example.com/gear" } }
            """);

        Assert.Equal("saved", reply["status"]!.GetValue<string>());
        var image = Assert.Single(_store.ProjectReferences(_project.Id));
        Assert.Equal(ReferenceKind.Image, image.Reference.Kind);
        Assert.Equal("https://cdn.example.com/gear.png", image.Reference.OriginalResourceUrl);
        Assert.Equal("https://example.com/gear", image.Reference.SourcePageUrl);
    }

    [Fact]
    public async Task ChangeMovesWhatWasSavedAndAddsTagsAndANote()
    {
        var saved = await Send("""{ "action": "save", "tags": ["Gear"], "note": "First", "item": { "kind": "page", "url": "https://example.com/a" } }""");
        var id = Assert.Single(saved["referenceIDs"]!.AsArray())!.GetValue<string>();

        var changed = await Send($$"""{ "action": "amend", "referenceIDs": ["{{id}}"], "projectID": "{{_project.Id}}", "tags": ["Cockpit"], "note": "Second" }""");

        Assert.Equal("saved", changed["status"]!.GetValue<string>());
        Assert.Equal("F-16C", changed["projectName"]!.GetValue<string>());
        Assert.Empty(_store.ProjectReferences(_other.Id));
        var moved = Assert.Single(_store.ProjectReferences(_project.Id));
        Assert.Equal("First\n\nSecond", moved.Reference.Note);
        Assert.Equal(["Cockpit", "Gear"], moved.Tags.Select(t => t.Name).Order());
    }

    [Fact]
    public async Task AMomentOnASavedVideoSaysWhereWithNoReferences()
    {
        await Send($$"""{ "action": "save", "projectID": "{{_project.Id}}", "item": { "kind": "page", "url": "https://www.youtube.com/watch?v=abc123", "title": "Gear doors" } }""");

        var moment = await Send($$"""{ "action": "save", "projectID": "{{_project.Id}}", "item": { "kind": "page", "url": "https://www.youtube.com/watch?v=abc123&t=754s" } }""");

        Assert.Equal("saved", moment["status"]!.GetValue<string>());
        Assert.Empty(moment["referenceIDs"]!.AsArray());
        Assert.Matches("^Added a moment at 12:34 to “.+”\\.$", moment["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task WhenBenchBookDoesntAnswerInTimeItWasSent()
    {
        _appOpen = false;
        var reply = await Send("""{ "action": "save", "item": { "kind": "page", "url": "https://example.com/later" } }""");

        Assert.Equal("sent", reply["status"]!.GetValue<string>());
        var waiting = Assert.Single(_inbox.PendingFolders());
        Assert.True(Assert.IsType<CaptureEnvelope>(CaptureInbox.Read(waiting)).IsFromBrowser);
    }

    [Theory]
    [InlineData("""{ "action": "save", "item": { "kind": "page", "url": "file:///C:/Windows/win.ini" } }""", "Only web pages can be saved.")]
    [InlineData("""{ "action": "save", "item": { "kind": "page", "url": "javascript:alert(1)" } }""", "Only web pages can be saved.")]
    [InlineData("""{ "action": "delete" }""", "BenchBook didn't understand the request from the browser.")]
    [InlineData("""{ "action": "chunk", "upload": "../../Library", "data": "AAAA" }""", "BenchBook didn't understand the request from the browser.")]
    [InlineData("""{ "action": "chunk", "upload": "6F9619FF-8B86-D011-B42D-00C04FC964FF", "data": "AAAA" }""", "The download didn't reach BenchBook. Try again.")]
    [InlineData("""{ "action": "save", "projectID": "not an id", "item": { "kind": "page", "url": "https://example.com" } }""", "BenchBook didn't understand the request from the browser.")]
    [InlineData("""[1, 2]""", "BenchBook didn't understand the request from the browser.")]
    public async Task AnythingElseIsRefusedAndNothingIsWritten(string request, string error)
    {
        var reply = await Send(request);

        Assert.False(reply["ok"]!.GetValue<bool>());
        Assert.Equal(error, reply["error"]!.GetValue<string>());
        Assert.Empty(_inbox.PendingFolders());
    }

    [Fact]
    public async Task WithNoProjectsItSaysSo()
    {
        new ShareDirectory().Save(_library.Location.ShareProjectsPath);
        var reply = await Send("""{ "action": "save", "item": { "kind": "page", "url": "https://example.com" } }""");
        Assert.Equal("There are no projects yet. Open BenchBook, make a project, then try again.", reply["error"]!.GetValue<string>());
    }

    [Fact]
    public void TextTagsAndFileNamesAreCutToTheirLimits()
    {
        var tags = BrowserRequest.TagList(new JsonArray(Enumerable.Range(0, 3).Select(i => (JsonNode)JsonValue.Create(new string('x', 150) + i)).ToArray()));
        Assert.All(tags, t => Assert.Equal(BrowserRequest.MaxTagLength, t.Length));
        Assert.Throws<BrowserRequestException>(() => BrowserRequest.TagList(new JsonArray(Enumerable.Range(0, 51).Select(_ => (JsonNode)JsonValue.Create("a")).ToArray())));

        Assert.Equal("secret.png", BrowserSave.SafeFilename(@"..\..\secret.png", null));
        Assert.Equal("Download", BrowserSave.SafeFilename("...", null));
        Assert.Equal("gear.jpg", BrowserSave.SafeFilename(null, "https://cdn.example.com/a/gear.jpg"));
        Assert.Equal("ab.pdf", BrowserSave.SafeFilename(".a\u0001b.pdf", null));
    }

    [Fact]
    public async Task MessagesAreFramedAsBrowsersFrameThem()
    {
        using var input = new MemoryStream();
        foreach (var message in new[] { """{"action":"state"}""", """{"action":"nope"}""" })
            NativeMessaging.Write(input, JsonNode.Parse(message)!);
        input.Position = 0;
        using var output = new MemoryStream();

        await NativeMessaging.ServeAsync(input, output, Service.RespondAsync);

        output.Position = 0;
        var first = NativeMessaging.Read(output, out _)!;
        var second = NativeMessaging.Read(output, out _)!;
        Assert.True(first["ok"]!.GetValue<bool>());
        Assert.False(second["ok"]!.GetValue<bool>());
        Assert.Null(NativeMessaging.Read(output, out var ended));
        Assert.True(ended);
    }
}
