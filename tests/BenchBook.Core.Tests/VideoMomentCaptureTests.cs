using BenchBook.Core.Capture;
using BenchBook.Core.Model;
using BenchBook.Core.Projects;

namespace BenchBook.Core.Tests;

/// <summary>A timestamped link to a video already in the project adds a moment to it (#13; behaviour.md, "Capture", Links).</summary>
public sealed class VideoMomentCaptureTests : IDisposable
{
    private readonly TestLibrary _library = new();
    private readonly Store.LibraryStore _store;
    private readonly Project _project;
    private readonly ReferenceImporter _importer;

    public VideoMomentCaptureTests()
    {
        _store = _library.OpenStore();
        _project = ProjectService.Create(_store, new ProjectDraft { Name = "F-16C" });
        _importer = new ReferenceImporter(new DirectStore(_store), _library.Location, _ => true);
    }

    public void Dispose()
    {
        _store.Dispose();
        _library.Dispose();
    }

    private CaptureOutcome One(string url, IReadOnlyList<string>? tags = null, string? note = null) =>
        Assert.Single(_importer.Import([new CapturedItem.Link(url, "Gear doors")], _project.Id, tags, note));

    private Store.ReferenceEntry Entry(string id) => Assert.Single(_store.ReferenceEntries([id]));

    [Fact]
    public void AVideoIsMatchedByIdWhateverFormItsAddressTakes()
    {
        var saved = Assert.IsType<CaptureOutcome.Added>(One("https://www.youtube.com/watch?v=abc123")).Reference;

        foreach (var address in new[] { "https://youtu.be/abc123", "https://m.youtube.com/watch?v=abc123&feature=share", "https://www.youtube.com/shorts/abc123" })
            Assert.Equal(saved.Id, Assert.IsType<CaptureOutcome.Duplicate>(One(address)).Existing.Id);
        // Another video, or a Vimeo video, is new; Vimeo's player address is the same video.
        Assert.IsType<CaptureOutcome.Added>(One("https://youtu.be/xyz789"));
        Assert.IsType<CaptureOutcome.Added>(One("https://vimeo.com/123456"));
        Assert.IsType<CaptureOutcome.Duplicate>(One("https://player.vimeo.com/video/123456"));
        Assert.Equal(3, _store.ProjectReferences(_project.Id).Count);
    }

    [Fact]
    public void ATimestampAddsAMomentWithTheNoteAndTagsTheVideo()
    {
        var saved = Assert.IsType<CaptureOutcome.Added>(One("https://youtu.be/abc123?t=90", ["Gear"])).Reference;
        var before = _store.Project(_project.Id)!.UpdatedAt;
        Thread.Sleep(5);

        var moment = Assert.IsType<CaptureOutcome.Moment>(One("https://www.youtube.com/watch?v=abc123&t=12m34s", ["Wheels", "gear"], " Brake lines "));
        Assert.True(moment.IsNew);
        Assert.Equal(saved.Id, moment.Video.Id);
        Assert.Equal("Added a moment at 12:34 to “Gear doors”.", moment.Message);

        var entry = Entry(saved.Id);
        Assert.Equal([90.0, 754.0], entry.Moments.Select(m => m.OffsetSeconds).Order());
        Assert.Equal("Brake lines", entry.Moments.Single(m => m.OffsetSeconds == 754).Note);
        Assert.Equal(["Gear", "Wheels"], entry.Tags.Select(t => t.Name).Order()); // Added to its own, not doubled.
        Assert.Single(_store.ProjectReferences(_project.Id)); // No second copy.
        Assert.True(_store.Project(_project.Id)!.UpdatedAt > before);
        Assert.True(entry.Reference.UpdatedAt > saved.UpdatedAt);
    }

    [Fact]
    public void AMomentLessThanASecondAwayIsntAddedAgain()
    {
        var saved = Assert.IsType<CaptureOutcome.Added>(One("https://youtu.be/abc123?t=90")).Reference;
        var again = Assert.IsType<CaptureOutcome.Moment>(One("https://youtu.be/abc123?t=90.5"));
        Assert.False(again.IsNew);
        Assert.Equal("“Gear doors” already has a moment at 1:30.", again.Message);
        // The same address again says so too, rather than being a plain duplicate.
        Assert.False(Assert.IsType<CaptureOutcome.Moment>(One("https://youtu.be/abc123?t=90")).IsNew);
        Assert.True(Assert.IsType<CaptureOutcome.Moment>(One("https://youtu.be/abc123?t=91")).IsNew);
        Assert.Equal(2, Entry(saved.Id).Moments.Count);
    }

    [Fact]
    public void TheReportSaysWhichMomentsWereAdded()
    {
        var video = new Reference { Id = Ids.New(), CreatedAt = Sample.Date, UpdatedAt = Sample.Date, ProjectId = _project.Id, Kind = ReferenceKind.VideoLink, CapturedAt = Sample.Date };
        var added = new CaptureOutcome.Moment(video, "Gear doors", 754, true);
        var there = new CaptureOutcome.Moment(video, "Gear doors", 90, false);
        var duplicate = new CaptureOutcome.Duplicate(video, "Walkaround");

        var one = ReferenceImporter.Report([added])!;
        Assert.Equal(("Added a Moment", "Added a moment at 12:34 to “Gear doors”."), (one.Title, one.Message));
        Assert.Equal("Added 2 Moments", ReferenceImporter.Report([added, added, there])!.Title);
        var none = ReferenceImporter.Report([there, duplicate])!;
        Assert.Equal("Already Saved to This Project", none.Title);
        Assert.Equal("“Gear doors” already has a moment at 1:30.\n“Walkaround” is already saved to this project.", none.Message);
        var failed = ReferenceImporter.Report([new CaptureOutcome.Failed(new CapturedItem.Link("x"), "Bad."), added])!;
        Assert.Equal(("An Item Couldn't Be Added", "Bad.\nAdded a moment at 12:34 to “Gear doors”."), (failed.Title, failed.Message));
    }
}
