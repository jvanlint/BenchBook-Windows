using BenchBook.Core.Capture;
using BenchBook.Core.Model;
using BenchBook.Core.Projects;

namespace BenchBook.Core.Tests;

/// <summary>Adding, editing and deleting a video's moments (#14; behaviour.md, "Video links", Moments).</summary>
public sealed class VideoMomentServiceTests : IDisposable
{
    private readonly TestLibrary _library = new();
    private readonly Store.LibraryStore _store;
    private readonly Project _project;
    private readonly string _videoId;

    public VideoMomentServiceTests()
    {
        _store = _library.OpenStore();
        _project = ProjectService.Create(_store, new ProjectDraft { Name = "F-16C" });
        var importer = new ReferenceImporter(new DirectStore(_store), _library.Location, _ => true);
        var added = Assert.IsType<CaptureOutcome.Added>(Assert.Single(importer.Import([new CapturedItem.Link("https://youtu.be/abc123?t=60")], _project.Id)));
        _videoId = added.Reference.Id;
        var video = _store.Reference(_videoId)!;
        video.VideoDurationSeconds = 723; // 12:03
        _store.UpdateReference(video, userEdit: false);
    }

    public void Dispose()
    {
        _store.Dispose();
        _library.Dispose();
    }

    private Store.ReferenceEntry Video() => Assert.Single(_store.ReferenceEntries([_videoId]));

    private static string Refused(Action action) => Assert.Throws<VideoMomentException>(action).Message;

    [Theory]
    [InlineData("83", 83)]
    [InlineData(" 83s ", 83)]
    [InlineData("1m23s", 83)]
    [InlineData("1:23", 83)]
    [InlineData("1:02:03", 3723)]
    [InlineData("90.7", 90)] // Cut to whole seconds.
    public void ATypedTimeTakesTheTimestampForms(string text, double seconds) =>
        Assert.Equal(seconds, VideoMomentService.ValidatedTime(text, null, []));

    [Fact]
    public void ATimeIsRefusedWithAMessageForTheField()
    {
        var moments = Video().Moments;
        Assert.Equal("Enter a time, such as 1:23 or 1:02:03.", Refused(() => VideoMomentService.ValidatedTime("  ", 723, moments)));
        Assert.Equal("“soon” isn't a time. Enter one such as 1:23 or 1:02:03.", Refused(() => VideoMomentService.ValidatedTime("soon", 723, moments)));
        Assert.Equal("The video is only 12:03 long.", Refused(() => VideoMomentService.ValidatedTime("12:04", 723, moments)));
        Assert.Equal(723, VideoMomentService.ValidatedTime("12:03", 723, moments)); // The very end is fine.
        Assert.Equal(5000, VideoMomentService.ValidatedTime("5000", null, moments)); // Length unknown.
        Assert.Equal("This video already has a moment at 1:00.", Refused(() => VideoMomentService.ValidatedTime("60.5", 723, moments)));
        Assert.Equal(61, VideoMomentService.ValidatedTime("61", 723, moments));
    }

    [Fact]
    public void AddingEditingAndDeletingSaveAndUpdateTheVideoAndProject()
    {
        var before = (Video().Reference.UpdatedAt, _store.Project(_project.Id)!.UpdatedAt);
        Thread.Sleep(5);

        var added = VideoMomentService.Add(_store, Video(), "2:30", "  Cockpit  ", " ");
        var saved = Video().Moments.Single(m => m.Id == added.Id);
        Assert.Equal((150.0, "Cockpit", (string?)null), (saved.OffsetSeconds, saved.Title, saved.Note));
        Assert.True(Video().Reference.UpdatedAt > before.Item1);
        Assert.True(_store.Project(_project.Id)!.UpdatedAt > before.Item2);

        // Editing can keep its own time, but not take another's.
        VideoMomentService.Update(_store, Video(), saved, "2:30", "", "Seat painted");
        Assert.Equal((null, "Seat painted"), (Video().Moments.Single(m => m.Id == added.Id).Title, Video().Moments.Single(m => m.Id == added.Id).Note));
        Assert.Equal("This video already has a moment at 1:00.", Refused(() => VideoMomentService.Update(_store, Video(), saved, "1:00", "", "")));
        Assert.Equal(150, Video().Moments.Single(m => m.Id == added.Id).OffsetSeconds); // A refused edit isn't saved.

        VideoMomentService.Delete(_store, Video().Moments.Single(m => m.Id == added.Id));
        Assert.Equal([60.0], Video().Moments.Select(m => m.OffsetSeconds));
    }
}

/// <summary>The line under a video's tile (#17; screens.md, "References tab").</summary>
public class VideoTileTests
{
    private static Store.ReferenceEntry Video(string? channel, params double[] moments)
    {
        var reference = new Reference
        {
            Id = Ids.New(), CreatedAt = Sample.Date, UpdatedAt = Sample.Date, ProjectId = Ids.New(), Kind = ReferenceKind.VideoLink,
            CapturedAt = Sample.Date, VideoChannel = channel,
        };
        var list = moments.Select(s => new VideoMoment { Id = Ids.New(), CreatedAt = Sample.Date, UpdatedAt = Sample.Date, ReferenceId = reference.Id, OffsetSeconds = s }).ToList();
        return new Store.ReferenceEntry(reference, null, [], 0, list);
    }

    [Fact]
    public void AVideoShowsItsMomentCountElseItsChannel()
    {
        Assert.Equal("Video · 3 moments", ReferenceText.Details(Video("Scale Channel", 90, 120, 300)));
        Assert.Equal("Video · 1 moment", ReferenceText.Details(Video(null, 90)));
        Assert.Equal("Video · Scale Channel", ReferenceText.Details(Video("Scale Channel")));
        Assert.Equal("Video", ReferenceText.Details(Video(null)));
    }
}
