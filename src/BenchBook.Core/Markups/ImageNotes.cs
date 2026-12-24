using BenchBook.Core.Model;
using BenchBook.Core.Store;

namespace BenchBook.Core.Markups;

/// <summary>A rectangle in image pixels, origin at the top left, y going down.</summary>
public readonly record struct PixelRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;

    public bool Contains(double x, double y) => x >= X && x <= Right && y >= Y && y <= Bottom;
}

public enum Corner { TopLeft, TopRight, BottomLeft, BottomRight }

/// <summary>The outline of a note on an image or build photo (#108).</summary>
public enum NoteShape { Box, Oval }

/// <summary>
/// How a shape is stored: a box as markup kind <c>note</c>, an oval as
/// <c>ellipse</c>. Any other kind on an image is read as a box, as versions
/// before ovals do (library-format.md, markups).
/// </summary>
public static class NoteShapes
{
    public const string OvalKind = "ellipse";

    public static NoteShape Of(Markup note) => note.Kind == OvalKind ? NoteShape.Oval : NoteShape.Box;

    public static string Kind(NoteShape shape) => shape == NoteShape.Oval ? OvalKind : MarkupKinds.Note;

    /// <summary>"box" or "oval", as kept in Settings.json.</summary>
    public static string Key(NoteShape shape) => shape == NoteShape.Oval ? "oval" : "box";

    public static NoteShape FromKey(string? key) => key == "oval" ? NoteShape.Oval : NoteShape.Box;

    /// <summary>"box" or "oval", for sentences.</summary>
    public static string Word(NoteShape shape) => shape == NoteShape.Oval ? "oval" : "box";
}

/// <summary>
/// Note boxes on images (behaviour.md, "Image notes"): stored as fractions of
/// the image from its top-left corner, kept inside the image, and treated as a
/// click when smaller than 8 × 8 image pixels.
/// </summary>
public static class NoteGeometry
{
    public const double MinimumSide = 8;

    public static PixelRect ToPixels(Markup note, double imageWidth, double imageHeight) =>
        new(note.X * imageWidth, note.Y * imageHeight, note.Width * imageWidth, note.Height * imageHeight);

    /// <summary>Pixels to fractions, kept inside the image.</summary>
    public static (double X, double Y, double Width, double Height) ToFractions(PixelRect rect, double imageWidth, double imageHeight)
    {
        if (imageWidth <= 0 || imageHeight <= 0) return (0, 0, 0, 0);
        var r = Clamp(rect, imageWidth, imageHeight);
        return (r.X / imageWidth, r.Y / imageHeight, r.Width / imageWidth, r.Height / imageHeight);
    }

    /// <summary>Keeps the rectangle inside the image, keeping its size where it fits.</summary>
    public static PixelRect Clamp(PixelRect rect, double imageWidth, double imageHeight)
    {
        var x = Math.Min(rect.X, rect.Right);
        var y = Math.Min(rect.Y, rect.Bottom);
        var width = Math.Min(Math.Abs(rect.Width), imageWidth);
        var height = Math.Min(Math.Abs(rect.Height), imageHeight);
        x = Math.Min(Math.Max(x, 0), imageWidth - width);
        y = Math.Min(Math.Max(y, 0), imageHeight - height);
        return new PixelRect(x, y, width, height);
    }

    /// <summary>
    /// The rectangle a drag spans, with both ends kept inside the image.
    /// <paramref name="square"/> (Shift held) keeps it square, so an oval is a
    /// circle: the shorter side wins, growing from the start towards the end.
    /// </summary>
    public static PixelRect FromDrag(double x1, double y1, double x2, double y2, double imageWidth, double imageHeight, bool square = false)
    {
        static double Inside(double v, double max) => Math.Min(Math.Max(v, 0), max);
        var (ax, ay, bx, by) = (Inside(x1, imageWidth), Inside(y1, imageHeight), Inside(x2, imageWidth), Inside(y2, imageHeight));
        if (square)
        {
            // Both corners are inside the image, so a square between them is too.
            var side = Math.Min(Math.Abs(bx - ax), Math.Abs(by - ay));
            bx = ax + (bx < ax ? -side : side);
            by = ay + (by < ay ? -side : side);
        }
        return new PixelRect(Math.Min(ax, bx), Math.Min(ay, by), Math.Abs(ax - bx), Math.Abs(ay - by));
    }

    public static bool IsLargeEnough(PixelRect rect) => rect.Width >= MinimumSide && rect.Height >= MinimumSide;

    /// <summary>Whether a click hits a note: anywhere in a box, but only inside an oval's outline, not the corners around it.</summary>
    public static bool Contains(double x, double y, PixelRect rect, NoteShape shape, double tolerance)
    {
        var outer = new PixelRect(rect.X - tolerance / 2, rect.Y - tolerance / 2, rect.Width + tolerance, rect.Height + tolerance);
        if (shape == NoteShape.Box) return outer.Contains(x, y);
        if (outer.Width <= 0 || outer.Height <= 0) return false;
        var dx = (x - (outer.X + outer.Width / 2)) / (outer.Width / 2);
        var dy = (y - (outer.Y + outer.Height / 2)) / (outer.Height / 2);
        return dx * dx + dy * dy <= 1;
    }

    /// <summary>Where the number badge goes: a box's top-left corner, or the point on an oval's outline towards its top left (45°).</summary>
    public static (double X, double Y) BadgeAnchor(PixelRect rect, NoteShape shape)
    {
        if (shape == NoteShape.Box) return (rect.X, rect.Y);
        var factor = 1 - 1 / Math.Sqrt(2);
        return (rect.X + rect.Width / 2 * factor, rect.Y + rect.Height / 2 * factor);
    }

    public static (double X, double Y) Point(Corner corner, PixelRect rect) => corner switch
    {
        Corner.TopLeft => (rect.X, rect.Y),
        Corner.TopRight => (rect.Right, rect.Y),
        Corner.BottomLeft => (rect.X, rect.Bottom),
        _ => (rect.Right, rect.Bottom),
    };

    /// <summary>The corner within <paramref name="tolerance"/> of the point, if any.</summary>
    public static Corner? CornerAt(double x, double y, PixelRect rect, double tolerance)
    {
        foreach (var corner in Enum.GetValues<Corner>())
        {
            var (cx, cy) = Point(corner, rect);
            if (Math.Abs(cx - x) <= tolerance && Math.Abs(cy - y) <= tolerance) return corner;
        }
        return null;
    }

    /// <summary>The rectangle with one corner dragged to the point; the opposite corner stays put. <paramref name="square"/> keeps it square, as when drawing.</summary>
    public static PixelRect Resize(PixelRect rect, Corner corner, double x, double y, double imageWidth, double imageHeight, bool square = false)
    {
        var (ax, ay) = corner switch
        {
            Corner.TopLeft => (rect.Right, rect.Bottom),
            Corner.TopRight => (rect.X, rect.Bottom),
            Corner.BottomLeft => (rect.Right, rect.Y),
            _ => (rect.X, rect.Y),
        };
        return FromDrag(ax, ay, x, y, imageWidth, imageHeight, square);
    }

    /// <summary>The rectangle moved by an offset, kept inside the image.</summary>
    public static PixelRect Move(PixelRect rect, double dx, double dy, double imageWidth, double imageHeight) =>
        Clamp(rect with { X = rect.X + dx, Y = rect.Y + dy }, imageWidth, imageHeight);
}

/// <summary>Creating, moving, editing and deleting an image's note boxes and ovals.</summary>
public static class ImageNotes
{
    /// <summary>An image's notes in the order they were added, which is also their number (the first is 1).</summary>
    public static List<Markup> Sorted(IEnumerable<Markup> markups) => markups.OrderBy(m => m.CreatedAt).ThenBy(m => m.Id, StringComparer.Ordinal).ToList();

    /// <summary>Adds a note for a box or oval drawn in image pixels, on a reference or a build photo. Null for a shape too small to be deliberate.</summary>
    public static Markup? Add(LibraryStore store, string? referenceId, PixelRect drawn, double imageWidth, double imageHeight, string? buildPhotoId = null, NoteShape shape = NoteShape.Box)
    {
        var rect = NoteGeometry.Clamp(drawn, imageWidth, imageHeight);
        if (!NoteGeometry.IsLargeEnough(rect)) return null;
        var (x, y, w, h) = NoteGeometry.ToFractions(rect, imageWidth, imageHeight);
        var now = IsoDate.Now();
        var note = new Markup
        {
            Id = Ids.New(), CreatedAt = now, UpdatedAt = now, ReferenceId = referenceId, BuildPhotoId = buildPhotoId,
            PageIndex = 0, Kind = NoteShapes.Kind(shape), Color = "yellow", X = x, Y = y, Width = w, Height = h, Points = [], Text = "",
        };
        store.InsertMarkup(note);
        return note;
    }

    public static void Move(LibraryStore store, Markup note, PixelRect rect, double imageWidth, double imageHeight)
    {
        var (x, y, w, h) = NoteGeometry.ToFractions(rect, imageWidth, imageHeight);
        if ((note.X, note.Y, note.Width, note.Height) == (x, y, w, h)) return;
        (note.X, note.Y, note.Width, note.Height) = (x, y, w, h);
        note.UpdatedAt = IsoDate.Now();
        store.UpdateMarkup(note);
    }

    /// <summary>Changes a box to an oval or back, keeping its place, number and note.</summary>
    public static void SetShape(LibraryStore store, Markup note, NoteShape shape)
    {
        if (NoteShapes.Of(note) == shape) return;
        note.Kind = NoteShapes.Kind(shape);
        note.UpdatedAt = IsoDate.Now();
        store.UpdateMarkup(note);
    }

    public static void SetText(LibraryStore store, Markup note, string text)
    {
        if (note.Text == text) return;
        note.Text = text;
        note.UpdatedAt = IsoDate.Now();
        store.UpdateMarkup(note);
    }
}
