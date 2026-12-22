using BenchBook.Core.Capture;
using BenchBook.Core.Links;
using BenchBook.Core.Model;
using BenchBook.Core.Projects;

namespace BenchBook.Core.Tests;

/// <summary>Reading a YouTube playlist and adding its videos as references (#31, Mac #102; VideoPlaylistTests.swift).</summary>
public sealed class VideoPlaylistTests : IDisposable
{
    private readonly TestLibrary _library = new();
    private readonly Store.LibraryStore _store;
    private readonly Project _project;
    private readonly ReferenceImporter _importer;

    public VideoPlaylistTests()
    {
        _store = _library.OpenStore();
        _project = ProjectService.Create(_store, new ProjectDraft { Name = "F-16" });
        _importer = new ReferenceImporter(new DirectStore(_store), _library.Location, _ => true);
    }

    public void Dispose()
    {
        _store.Dispose();
        _library.Dispose();
    }

    // MARK: Links

    [Theory]
    [InlineData("https://www.youtube.com/playlist?list=PLx0sYbCqOb8TBPRdmBHs5Iftvv9TPboYG", "PLx0sYbCqOb8TBPRdmBHs5Iftvv9TPboYG")]
    [InlineData("https://m.youtube.com/playlist?list=UUBJycsmduvYEL83R_U4JriQ", "UUBJycsmduvYEL83R_U4JriQ")]
    [InlineData("https://www.youtube.com/watch?v=abc123&list=PLabc-_9&index=3", "PLabc-_9")]
    [InlineData("https://youtu.be/abc123?list=PLabc", "PLabc")]
    public void FindsThePlaylist(string address, string id) => Assert.Equal(id, VideoPlaylist.PlaylistId(address));

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=abc123")]
    [InlineData("https://www.youtube.com/playlist?list=WL")]
    [InlineData("https://www.youtube.com/playlist?list=LL")]
    [InlineData("https://www.youtube.com/watch?v=abc123&list=RDabc123")]
    [InlineData("https://www.youtube.com/playlist?list=PL%3Cscript%3E")]
    [InlineData("https://example.com/playlist?list=PLabc")]
    [InlineData("https://vimeo.com/showcase/123?list=PLabc")]
    [InlineData("not a link")]
    public void IgnoresOtherLinks(string address) => Assert.Null(VideoPlaylist.PlaylistId(address));

    [Fact]
    public void OnlyAPlaylistPageIsAPlaylistLink()
    {
        Assert.True(VideoPlaylist.IsPlaylistLink("https://www.youtube.com/playlist?list=PLabc"));
        // A video watched in a playlist is saved as that video.
        Assert.False(VideoPlaylist.IsPlaylistLink("https://www.youtube.com/watch?v=abc123&list=PLabc"));
    }

    // MARK: Reading the page

    private static string Page(string data) => $$"""
        <html><head><title>Playlist - YouTube</title></head><body>
        <script nonce="x">var ytInitialData = {{data}};</script>
        <script>var other = {"a": 1};</script>
        </body></html>
        """;

    private static string Lockup(string id, string? title, string channel = "Scale Model Shop", string length = "13:41") =>
        """
        {"lockupViewModel": {
          "contentImage": {"thumbnailViewModel": {"overlays": [{"thumbnailBottomOverlayViewModel": {"badges": [
            {"thumbnailBadgeViewModel": {"text": "@LENGTH"}}]}}]}},
          "metadata": {"lockupMetadataViewModel": {@TITLE
            "metadata": {"contentMetadataViewModel": {"metadataRows": [
              {"metadataParts": [{"text": {"content": "@CHANNEL"}}]},
              {"metadataParts": [{"text": {"content": "1.7M"}}, {"text": {"content": "9h ago"}}]}]}}}},
          "contentId": "@ID",
          "contentType": "LOCKUP_CONTENT_TYPE_VIDEO"}}
        """
        .Replace("@LENGTH", length).Replace("@CHANNEL", channel).Replace("@ID", id)
        .Replace("@TITLE", title is null ? "" : "\"title\": {\"content\": \"" + title + "\"},");

    /// <summary>Braces and an escaped quote, as JSON.</summary>
    private const string TrickyTitle = "Part 1: Cockpit {and} \\\"seat\\\"";

    [Fact]
    public void ReadsTheCurrentLayout()
    {
        var html = Page("""
            {"metadata": {"playlistMetadataRenderer": {"title": "Tamiya F-16CJ build, part by part"}},
             "contents": {"items": [
            """ + string.Join(",\n",
            Lockup("vid-0000001", TrickyTitle),
            Lockup("vid-0000002", "Part 2: Intakes", length: "1:02:03"),
            Lockup("vid-0000001", "Part 1 again"),
            Lockup("vid-gone", null)) + """
               ,{"lockupViewModel": {"contentId": "PLother", "contentType": "LOCKUP_CONTENT_TYPE_PLAYLIST",
                 "metadata": {"lockupMetadataViewModel": {"title": {"content": "Another playlist"}}}}},
               {"continuationItemViewModel": {"trigger": "CONTINUATION_TRIGGER_ON_ITEM_SHOWN"}}
             ]}}
            """);

        var playlist = Assert.IsType<VideoPlaylist>(VideoPlaylist.ParseYouTubePage(html, "PLabc"));

        Assert.Equal("Tamiya F-16CJ build, part by part", playlist.Title);
        Assert.True(playlist.HasMore);
        Assert.Equal(
            [
                new PlaylistVideo("vid-0000001", "Part 1: Cockpit {and} \"seat\"", "Scale Model Shop", 821),
                new PlaylistVideo("vid-0000002", "Part 2: Intakes", "Scale Model Shop", 3723),
            ],
            playlist.Videos);
        Assert.Equal("https://www.youtube.com/watch?v=vid-0000001", playlist.Videos[0].WatchUrl);
        Assert.Equal("https://i.ytimg.com/vi/vid-0000001/mqdefault.jpg", playlist.Videos[0].PosterUrl.AbsoluteUri);
    }

    [Fact]
    public void ReadsTheOlderLayout()
    {
        var html = Page("""
            {"contents": {"playlistVideoListRenderer": {"contents": [
              {"playlistVideoRenderer": {"videoId": "old0001", "title": {"runs": [{"text": "Walkaround: "}, {"text": "F-16C"}]},
               "shortBylineText": {"runs": [{"text": "Hangar Tours"}]}, "lengthSeconds": "754"}},
              {"playlistVideoRenderer": {"videoId": "old0002", "title": {"simpleText": "Decals"}}}
            ]}}}
            """);

        var playlist = Assert.IsType<VideoPlaylist>(VideoPlaylist.ParseYouTubePage(html, "PLabc"));

        Assert.Null(playlist.Title);
        Assert.False(playlist.HasMore);
        Assert.Equal([new PlaylistVideo("old0001", "Walkaround: F-16C", "Hangar Tours", 754), new PlaylistVideo("old0002", "Decals")], playlist.Videos);
    }

    [Fact]
    public void APageWithoutItsDataIsNotRead()
    {
        Assert.Null(VideoPlaylist.ParseYouTubePage("<html><body>Before you continue to YouTube</body></html>", "PLabc"));
        Assert.Null(VideoPlaylist.ParseYouTubePage(Page("{\"unclosed\": ["), "PLabc"));
    }

    [Fact]
    public void KeepsAtMostTheLimit()
    {
        var items = Enumerable.Range(0, VideoPlaylist.MaxVideos + 5).Select(i => Lockup($"v{i:000000}", $"Part {i}"));
        var html = Page($$"""{"items": [{{string.Join(",", items)}}]}""");

        var playlist = Assert.IsType<VideoPlaylist>(VideoPlaylist.ParseYouTubePage(html, "PLabc"));

        Assert.Equal(VideoPlaylist.MaxVideos, playlist.Videos.Count);
        Assert.True(playlist.HasMore);
    }

    // MARK: Fetching

    private const string PageAddress = "https://www.youtube.com/playlist?list=PLabc";

    private static FakeFetcher Fetcher(int status, string body)
    {
        var fetcher = new FakeFetcher();
        fetcher.Add(PageAddress, body, status: status);
        return fetcher;
    }

    [Fact]
    public async Task FetchesThePlaylistPage()
    {
        var fetcher = Fetcher(200, Page($$"""{"items": [{{Lockup("vid-0000001", "Part 1")}}]}"""));
        var playlist = await VideoPlaylist.Fetch(fetcher, "PLabc", TestContext.Current.CancellationToken);
        Assert.Equal(["vid-0000001"], playlist.Videos.Select(v => v.VideoId));
        Assert.Equal([PageAddress], fetcher.Requested);
    }

    [Fact]
    public async Task APrivateOrEmptyPlaylistIsNotFound()
    {
        var token = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<LinkNotFoundException>(() => VideoPlaylist.Fetch(Fetcher(200, Page("""{"alerts": [{"alertRenderer": {}}]}""")), "PLabc", token));
        await Assert.ThrowsAsync<LinkNotFoundException>(() => VideoPlaylist.Fetch(Fetcher(404, ""), "PLabc", token));
    }

    [Fact]
    public async Task AnUnreadablePageOrServerErrorIsUnavailable()
    {
        var token = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<LinkUnavailableException>(() => VideoPlaylist.Fetch(Fetcher(200, "<html>consent</html>"), "PLabc", token));
        await Assert.ThrowsAsync<LinkUnavailableException>(() => VideoPlaylist.Fetch(Fetcher(503, ""), "PLabc", token));
        await Assert.ThrowsAsync<LinkUnavailableException>(() => VideoPlaylist.Fetch(new FakeFetcher { Offline = true }, "PLabc", token));
    }

    // MARK: Adding videos

    [Fact]
    public void ChosenVideosAreSavedAsVideoLinks()
    {
        _importer.Import([new CapturedItem.Link("https://youtu.be/vid-0000001?t=30")], _project.Id);
        var references = _store.ProjectReferences(_project.Id);
        Assert.True(ReferenceImporter.HasYouTubeVideo(references, "vid-0000001"));
        Assert.False(ReferenceImporter.HasYouTubeVideo(references, "vid-0000002"));

        var videos = new[] { new PlaylistVideo("vid-0000002", "Part 2: Intakes"), new PlaylistVideo("vid-0000003", "Part 3: Paint") };
        var outcomes = _importer.Import(videos.Select(v => (CapturedItem)new CapturedItem.Link(v.WatchUrl, v.Title)).ToList(), _project.Id);

        Assert.All(outcomes, o => Assert.IsType<CaptureOutcome.Added>(o));
        Assert.Null(ReferenceImporter.Report(outcomes, []));
        var saved = _store.ProjectReferences(_project.Id).Select(e => e.Reference).Where(r => r.Kind == ReferenceKind.VideoLink).ToList();
        Assert.Equal(3, saved.Count);
        Assert.Equal(["Part 2: Intakes", "Part 3: Paint"], saved.Select(r => r.Title).OfType<string>().Order());
        Assert.Contains(saved, r => r.SourcePageUrl == "https://www.youtube.com/watch?v=vid-0000003");
    }

    [Fact]
    public void APlaylistLinkFromTheBrowserIsAWebpageAndSaysWhatToDo()
    {
        var outcomes = _importer.Import([new CapturedItem.Link(PageAddress)], _project.Id);

        var saved = Assert.IsType<CaptureOutcome.Added>(Assert.Single(outcomes)).Reference;
        Assert.Equal(ReferenceKind.Webpage, saved.Kind);
        Assert.Equal(PageAddress, saved.SourcePageUrl);
        var result = CaptureResult.From("e1", outcomes, "F-16");
        Assert.Equal(CaptureResult.Saved, result.Status);
        Assert.Equal(CaptureResult.PlaylistLinkMessage, result.Message);

        // A video watched in a playlist is just that video, with no such message.
        var video = _importer.Import([new CapturedItem.Link("https://www.youtube.com/watch?v=abc123&list=PLabc")], _project.Id);
        Assert.Null(CaptureResult.From("e2", video, "F-16").Message);
    }
}
