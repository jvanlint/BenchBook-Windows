using BenchBook.Core.EntrySheets;
using BenchBook.Core.Markups;

namespace BenchBook.Core.Tests;

/// <summary>Ovals on images and build photos (#108, MarkupShapeTests.swift on the Mac).</summary>
public class NoteShapeTests
{
    private const double Width = 1000, Height = 500;

    [Fact]
    public void BoxesAreNotesAndOvalsAreEllipses()
    {
        Assert.Equal("note", NoteShapes.Kind(NoteShape.Box));
        Assert.Equal("ellipse", NoteShapes.Kind(NoteShape.Oval));
        Assert.Equal(NoteShape.Oval, NoteShapes.Of(Note("ellipse")));
        // Anything else, including kinds from a newer version, shows as a box.
        Assert.Equal(NoteShape.Box, NoteShapes.Of(Note("note")));
        Assert.Equal(NoteShape.Box, NoteShapes.Of(Note("star")));
        Assert.Equal((NoteShape.Box, NoteShape.Oval, NoteShape.Box), (NoteShapes.FromKey("box"), NoteShapes.FromKey("oval"), NoteShapes.FromKey(null)));
    }

    [Fact]
    public void ShiftKeepsADrawnShapeSquare()
    {
        // The shorter side wins, in whichever direction the drag went.
        Assert.Equal(new PixelRect(100, 100, 60, 60), NoteGeometry.FromDrag(100, 100, 300, 160, Width, Height, square: true));
        Assert.Equal(new PixelRect(250, 250, 50, 50), NoteGeometry.FromDrag(300, 300, 100, 250, Width, Height, square: true));
        // Past the image's edge it stays square and inside.
        Assert.Equal(new PixelRect(900, 400, 100, 100), NoteGeometry.FromDrag(900, 400, 1200, 700, Width, Height, square: true));
        // Without Shift, nothing changes.
        Assert.Equal(new PixelRect(100, 100, 200, 60), NoteGeometry.FromDrag(100, 100, 300, 160, Width, Height));
    }

    [Fact]
    public void ShiftKeepsAResizedShapeSquare()
    {
        var rect = new PixelRect(100, 100, 200, 100);
        Assert.Equal(new PixelRect(100, 100, 80, 80), NoteGeometry.Resize(rect, Corner.BottomRight, 400, 180, Width, Height, square: true));
        Assert.Equal(new PixelRect(120, 20, 180, 180), NoteGeometry.Resize(rect, Corner.TopLeft, 0, 20, Width, Height, square: true));
    }

    [Fact]
    public void AnOvalIsOnlyClickedInsideItsOutline()
    {
        var rect = new PixelRect(100, 100, 200, 100);
        Assert.True(NoteGeometry.Contains(200, 150, rect, NoteShape.Oval, 0));
        Assert.True(NoteGeometry.Contains(299, 150, rect, NoteShape.Oval, 0));
        Assert.False(NoteGeometry.Contains(105, 105, rect, NoteShape.Oval, 0));
        Assert.True(NoteGeometry.Contains(105, 105, rect, NoteShape.Box, 0));
        // The tolerance makes a thin outline easier to catch, as for boxes.
        Assert.True(NoteGeometry.Contains(303, 150, rect, NoteShape.Oval, 8));
        Assert.False(NoteGeometry.Contains(303, 150, rect, NoteShape.Oval, 0));
    }

    [Fact]
    public void TheBadgeSitsOnTheOvalsEdge()
    {
        var rect = new PixelRect(100, 100, 200, 100);
        Assert.Equal((100.0, 100.0), NoteGeometry.BadgeAnchor(rect, NoteShape.Box));
        var (x, y) = NoteGeometry.BadgeAnchor(rect, NoteShape.Oval);
        // On the outline: x²/a² + y²/b² = 1 about the centre, towards the top left.
        var (dx, dy) = ((x - 200) / 100, (y - 150) / 50);
        Assert.True(Math.Abs(dx * dx + dy * dy - 1) < 0.000_001);
        Assert.True(x < 200 && y < 150);
    }

    [Fact]
    public void NotesAreDrawnAsEitherShapeAndCanChange()
    {
        using var library = new TestLibrary();
        var sample = Sample.Install(library);
        using var store = library.OpenStore();
        var id = sample.References[0].Id;
        var rect = new PixelRect(100, 100, 200, 100);

        var box = ImageNotes.Add(store, id, rect, Width, Height)!;
        Thread.Sleep(5);
        var oval = ImageNotes.Add(store, id, rect, Width, Height, shape: NoteShape.Oval)!;
        Assert.Equal(("note", "ellipse"), (box.Kind, oval.Kind));
        Assert.Equal("ellipse", store.Markups(id).Single(m => m.Id == oval.Id).Kind);

        var before = (oval.X, oval.Y, oval.Width, oval.Height, oval.CreatedAt, oval.Text);
        ImageNotes.SetShape(store, oval, NoteShape.Box);
        var saved = store.Markups(id).Single(m => m.Id == oval.Id);
        Assert.Equal(NoteShape.Box, NoteShapes.Of(saved));
        Assert.Equal(before, (saved.X, saved.Y, saved.Width, saved.Height, saved.CreatedAt, saved.Text));
        // Its number stays the same.
        var order = ImageNotes.Sorted(store.Markups(id)).Select(m => m.Id).ToList();
        Assert.True(order.IndexOf(box.Id) < order.IndexOf(oval.Id));

        // A build photo's notes can be ovals too.
        var photoNote = ImageNotes.Add(store, null, rect, Width, Height, buildPhotoId: sample.BuildPhotos[0].Id, shape: NoteShape.Oval)!;
        Assert.Equal("ellipse", store.BuildPhotoMarkups(sample.BuildPhotos[0].Id).Single(m => m.Id == photoNote.Id).Kind);
    }

    [Fact]
    public void EntrySheetsPrintEachNoteInItsOwnShape()
    {
        using var library = new TestLibrary();
        var sample = Sample.Install(library);
        var project = sample.Projects[0];
        using var store = library.OpenStore();
        EntrySheetService.AddReferences(store, project.Id, sample.References);
        var id = sample.References[0].Id;
        Thread.Sleep(5);
        ImageNotes.Add(store, id, new PixelRect(100, 100, 200, 100), Width, Height, shape: NoteShape.Oval);

        var reference = Assert.Single(EntrySheetContent.Make(store, library.Location, project.Id)!.References);
        Assert.Equal([NoteShape.Box, NoteShape.Oval], reference.Notes.Select(n => n.Shape));
        Assert.Equal([1, 2], reference.Notes.Select(n => n.Number));
    }

    private static Model.Markup Note(string kind) => new()
    {
        Id = "a", CreatedAt = DateTimeOffset.UnixEpoch, UpdatedAt = DateTimeOffset.UnixEpoch,
        PageIndex = 0, Kind = kind, Color = "yellow", X = 0, Y = 0, Width = 0.1, Height = 0.1,
    };
}
