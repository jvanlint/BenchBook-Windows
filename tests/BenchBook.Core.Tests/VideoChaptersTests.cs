using BenchBook.Core.Capture;
using BenchBook.Core.Model;
using BenchBook.Core.Projects;
using Chapter = BenchBook.Core.Capture.VideoChapters.Chapter;

namespace BenchBook.Core.Tests;

/// <summary>Chapters in a video's description, and adding them as moments (#15; the Mac's VideoChaptersTests).</summary>
public class VideoChaptersTests
{
    [Fact]
    public void ReadsTheUsualForms()
    {
        const string description = """
            Building Tamiya's 1/48 F-16CJ, start to finish.

            Chapters:
            0:00 Intro
            3:12 - Cockpit and seat
            • 9:40 – Painting: XF-54 over Mr. Surfacer
            (14:05) Decals
            [1:02:03] | Weathering
            ▶ 1:15:00: Final reveal

            Paints used: Tamiya XF-54, Mr. Color C307.
            """;
        Assert.Equal(
            [
                new Chapter(0, "Intro"),
                new Chapter(192, "Cockpit and seat"),
                new Chapter(580, "Painting: XF-54 over Mr. Surfacer"),
                new Chapter(845, "Decals"),
                new Chapter(3723, "Weathering"),
                new Chapter(4500, "Final reveal"),
            ],
            VideoChapters.Parse(description.Replace("\n", "\r\n")));
    }

    [Fact]
    public void NeedsAListThatStartsAtZeroWithThreeChapters()
    {
        Assert.Empty(VideoChapters.Parse("3:12 Cockpit\n9:40 Painting\n14:05 Decals"));
        Assert.Empty(VideoChapters.Parse("0:00 Intro\n3:12 Cockpit"));
        Assert.Empty(VideoChapters.Parse(""));
        Assert.Empty(VideoChapters.Parse(null));
        Assert.Empty(VideoChapters.Parse("Primed at 0:00 and painted by 3:12, decals at 9:40."));
    }

    [Fact]
    public void EndsAtTheFirstLineOutOfOrder() =>
        Assert.Equal([0.0, 120, 300], VideoChapters.Parse("0:00 Intro\n2:00 Cockpit\n5:00 Paint\n1:00 Not a chapter\n8:00 Nor this").Select(c => c.Seconds));

    [Theory]
    [InlineData("1:48.5 scale")]
    [InlineData("12:3 Odd")]
    [InlineData("0:75 Bad seconds")]
    [InlineData("1:2:03 Short")]
    [InlineData("123:00 Long")]
    [InlineData("0:00")]
    [InlineData("0:00   ")]
    [InlineData("Intro 0:00")]
    [InlineData("0:00Intro")]
    public void IgnoresLinesThatArentChapters(string line) =>
        Assert.Empty(VideoChapters.Parse($"{line}\n0:30 B\n1:00 C"));

    [Fact]
    public void CutsLongTitles() =>
        Assert.Equal(VideoChapters.MaxTitleLength, VideoChapters.Parse($"0:00 {new string('x', 300)}\n1:00 B\n2:00 C")[0].Title.Length);

    // MARK: As moments

    private static (TestLibrary Library, Store.LibraryStore Store, string VideoId) Video(string? description, double? length = null)
    {
        var library = new TestLibrary();
        var store = library.OpenStore();
        var project = ProjectService.Create(store, new ProjectDraft { Name = "F-16" });
        var importer = new ReferenceImporter(new DirectStore(store), library.Location, _ => true);
        var video = Assert.IsType<CaptureOutcome.Added>(Assert.Single(importer.Import([new CapturedItem.Link("https://youtu.be/abc123")], project.Id))).Reference;
        var saved = store.Reference(video.Id)!;
        saved.VideoDescription = description;
        saved.VideoDurationSeconds = length;
        store.UpdateReference(saved, userEdit: false);
        return (library, store, video.Id);
    }

    [Fact]
    public void AddsChaptersAsTitledMomentsSkippingZeroTheEndAndOnesAlreadyThere()
    {
        var (library, store, id) = Video("0:00 Intro\n1:00 Cockpit\n2:00 Gear\n3:00 Paint\n20:00 Beyond the end", length: 600);
        using var _ = library;
        using var __ = store;
        Store.ReferenceEntry Entry() => Assert.Single(store.ReferenceEntries([id]));
        VideoMomentService.Add(store, Entry(), "2:00", "My gear note", "");

        Assert.Equal(["Cockpit", "Paint"], VideoMomentService.NewChapters(Entry()).Select(c => c.Title));
        Assert.Equal(2, VideoMomentService.AddChapters(store, Entry()));

        var moments = Entry().Moments.OrderBy(m => m.OffsetSeconds).ToList();
        Assert.Equal([60.0, 120, 180], moments.Select(m => m.OffsetSeconds));
        Assert.Equal(["Cockpit", "My gear note", "Paint"], moments.Select(m => m.Title));
        Assert.All(moments, m => Assert.Null(m.Note));
        Assert.Empty(VideoMomentService.NewChapters(Entry()));
        Assert.Equal(0, VideoMomentService.AddChapters(store, Entry()));
    }

    [Fact]
    public void NothingWithoutADescriptionWithChapters()
    {
        foreach (var description in new[] { null, "Great build, thanks for watching" })
        {
            var (library, store, id) = Video(description);
            using var _ = library;
            using var __ = store;
            Assert.Empty(VideoMomentService.NewChapters(Assert.Single(store.ReferenceEntries([id]))));
        }
    }
}
