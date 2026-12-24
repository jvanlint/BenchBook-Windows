using System.Globalization;
using System.Runtime.InteropServices;
using BenchBook.Core.EntrySheets;
using BenchBook.Core.Markups;

namespace BenchBook.Pdf;

/// <summary>The four faces of the system font the entry sheet uses.</summary>
public enum FontFace { Regular, Semibold, Bold, Italic }

/// <summary>The width of a line of text, in points, in the system font.</summary>
public delegate double MeasureFace(string text, double size, FontFace face);

/// <summary>A picture ready to place: a JPEG the right way up, and its size in pixels.</summary>
public sealed record SheetImage(byte[] Jpeg, int PixelWidth, int PixelHeight);

/// <summary>TrueType font files for each face. A missing face falls back to Regular.</summary>
public sealed record SheetFonts(byte[] Regular, byte[]? Semibold, byte[]? Bold, byte[]? Italic);

/// <summary>
/// Draws an entry sheet as a PDF with PDFium (behaviour.md, "Entry sheet PDF";
/// EntrySheetPDF.swift): a cover, the work done with build photos, then the
/// colour scheme references. Black on white, for printing.
/// </summary>
public static class EntrySheetPdf
{
    public const double Margin = 48;
    /// <summary>How tall a picture can be, as a share of the space inside the margins.</summary>
    public const double PictureShare = 0.42;
    public const double CoverPictureShare = 0.45;
    /// <summary>A picture is never scaled up more than this.</summary>
    public const double MaxUpscale = 1.5;

    /// <summary>A4, for when there's no printer to ask.</summary>
    public static readonly (double Width, double Height) A4 = (595.28, 841.89);

    // MARK: Layout

    /// <summary>One styled piece of a line.</summary>
    public sealed record Run(string Text, double Size, FontFace Face, byte Grey);

    /// <summary>Something placed on a page. Positions are from the top-left corner, in points.</summary>
    public abstract record Block;

    /// <summary>A line of text, drawn from <paramref name="X"/> along its baseline.</summary>
    public sealed record TextLine(double X, double Baseline, IReadOnlyList<Run> Runs) : Block;

    public sealed record ImageBlock(SheetImage Image, double X, double Y, double Width, double Height, IReadOnlyList<EntrySheetContent.Note> Notes) : Block;

    private const byte Ink = 0;
    private const byte SecondaryInk = 77; // 30% white
    private const byte FooterInk = 102; // 40% white

    // Segoe UI's ascent and line spacing, as shares of the font size.
    private const double Ascent = 1.08;
    private const double LineSpacing = 1.33;

    private abstract record Flow;
    private sealed record HeadingFlow(string Text) : Flow;
    private sealed record TextFlow(IReadOnlyList<IReadOnlyList<Run>> Paragraphs, double ParagraphSpacing) : Flow;
    private sealed record PictureFlow(EntrySheetContent.Picture Picture, double Share) : Flow;
    private sealed record PageBreakFlow : Flow;

    private static TextFlow Plain(string text, double size, FontFace face, byte grey, double paragraphSpacing = 0) =>
        new(text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(p => (IReadOnlyList<Run>)[new Run(p, size, face, grey)]).ToList(), paragraphSpacing);

    private static TextFlow Body(string text) => Plain(text, 11, FontFace.Regular, Ink, 4);

    /// <summary>"Class: Open" and so on, one per line, leaving out empty values.</summary>
    private static TextFlow? Fields(params (string Label, string Value)[] fields)
    {
        var lines = fields.Where(f => f.Value.Length > 0)
            .Select(f => (IReadOnlyList<Run>)[new Run(f.Label + ": ", 12, FontFace.Semibold, Ink), new Run(f.Value, 12, FontFace.Regular, Ink)])
            .ToList();
        return lines.Count == 0 ? null : new TextFlow(lines, 0);
    }

    /// <summary>The caption, then each note box's text by number.</summary>
    private static TextFlow Caption(EntrySheetContent.Picture picture)
    {
        var paragraphs = new List<IReadOnlyList<Run>>();
        if (picture.Caption.Length > 0)
            paragraphs.AddRange(Plain(picture.Caption, 10.5, FontFace.Regular, Ink).Paragraphs);
        foreach (var note in picture.Notes.Where(n => n.Text.Length > 0))
            paragraphs.AddRange(Plain($"{note.Number}. {note.Text}", 9.5, FontFace.Regular, SecondaryInk).Paragraphs);
        return new TextFlow(paragraphs, 0);
    }

    /// <summary>Splits the sheet into pages. Pictures whose files can't be read are left out.</summary>
    public static List<List<Block>> Layout(EntrySheetContent content, double pageWidth, double pageHeight, MeasureFace measure, Func<string, SheetImage?> loadImage)
    {
        var pages = new List<List<Block>> { new() };
        var width = pageWidth - Margin * 2;
        var bottom = pageHeight - Margin - 18; // room for the footer
        var usable = bottom - Margin;
        var y = Margin;

        void NewPage()
        {
            pages.Add([]);
            y = Margin;
        }
        void Place(Block block) => pages[^1].Add(block);

        List<(IReadOnlyList<Run> Runs, double Height, bool EndsParagraph)> Lines(TextFlow text)
        {
            var lines = new List<(IReadOnlyList<Run>, double, bool)>();
            foreach (var paragraph in text.Paragraphs)
            {
                var wrapped = Wrap(paragraph, width, measure);
                for (var i = 0; i < wrapped.Count; i++)
                {
                    var size = wrapped[i].Count > 0 ? wrapped[i].Max(r => r.Size) : paragraph.Max(r => r.Size);
                    lines.Add((wrapped[i], size * LineSpacing, i == wrapped.Count - 1));
                }
            }
            return lines;
        }

        double TextHeight(TextFlow text) =>
            Lines(text).Sum(l => l.Height + (l.EndsParagraph ? text.ParagraphSpacing : 0)) - (text.Paragraphs.Count > 0 ? text.ParagraphSpacing : 0);

        // Fills what's left of the page, then carries on over new pages.
        void FlowText(TextFlow text, double spacingAfter)
        {
            var lines = Lines(text);
            for (var i = 0; i < lines.Count; i++)
            {
                var (runs, height, endsParagraph) = lines[i];
                if (y + height > bottom && y > Margin) NewPage();
                var size = runs.Count > 0 ? runs.Max(r => r.Size) : height / LineSpacing;
                if (runs.Count > 0) Place(new TextLine(Margin, y + size * Ascent, runs));
                y += height;
                if (endsParagraph && i < lines.Count - 1) y += text.ParagraphSpacing;
            }
            y += spacingAfter;
        }

        var flow = new List<Flow> { Plain(content.ModelName, 24, FontFace.Bold, Ink) };
        foreach (var kit in content.Kits)
            if (Fields(("Manufacturer", kit.Manufacturer), ("Kit", kit.Name), ("Scale", kit.Scale), ("Kit number", kit.Number)) is { } fields)
                flow.Add(fields);
        if (Fields(("Class", content.EntryClass), ("Category", content.Category), ("Entry number", content.EntryNumber), ("Entrant", content.EntrantName)) is { } entry)
            flow.Add(entry);
        if (content.CoverPhoto is { } cover) flow.Add(new PictureFlow(cover, CoverPictureShare));
        if (content.History.Length > 0)
        {
            flow.Add(new HeadingFlow("About the Model"));
            flow.Add(Body(content.History));
        }
        if (content.MentionsInstructions) flow.Add(Plain(EntrySheetRules.InstructionsText, 11, FontFace.Italic, SecondaryInk));

        flow.Add(new PageBreakFlow());
        flow.Add(new HeadingFlow("Work Done"));
        if (content.BuiltOutOfBox) flow.Add(Body(EntrySheetRules.OutOfBoxText));
        else if (content.WorkDone.Length > 0) flow.Add(Body(content.WorkDone));
        flow.AddRange(content.BuildPhotos.Select(p => new PictureFlow(p, PictureShare)));

        if (content.FinishNotes.Length > 0 || content.References.Count > 0)
        {
            flow.Add(new HeadingFlow("Colour Scheme and Markings"));
            if (content.FinishNotes.Length > 0) flow.Add(Body(content.FinishNotes));
            flow.AddRange(content.References.Select(p => new PictureFlow(p, PictureShare)));
        }

        var images = new Dictionary<string, SheetImage?>(StringComparer.OrdinalIgnoreCase);
        SheetImage? Image(string path) => images.TryGetValue(path, out var image) ? image : images[path] = loadImage(path);

        for (var index = 0; index < flow.Count; index++)
        {
            switch (flow[index])
            {
                case PageBreakFlow:
                    if (pages[^1].Count > 0) NewPage();
                    break;

                case HeadingFlow heading:
                    var text = Plain(heading.Text, 16, FontFace.Semibold, Ink);
                    var height = TextHeight(text);
                    // Keep a heading with at least a few lines of what follows it.
                    var following = index + 1 < flow.Count ? flow[index + 1] switch
                    {
                        PictureFlow => usable * PictureShare * 0.5,
                        TextFlow next => Math.Min(TextHeight(next), 60),
                        _ => 0,
                    } : 0;
                    if (y > Margin && y + height + following > bottom) NewPage();
                    if (y > Margin) y += 10;
                    FlowText(text, 6);
                    break;

                case TextFlow body:
                    FlowText(body, 10);
                    break;

                case PictureFlow { Picture: var picture, Share: var share }:
                    if (Image(picture.FilePath) is not { PixelWidth: > 0, PixelHeight: > 0 } image) break;
                    var scale = Math.Min(Math.Min(width / image.PixelWidth, usable * share / image.PixelHeight), MaxUpscale);
                    var (w, h) = (Math.Floor(image.PixelWidth * scale), Math.Floor(image.PixelHeight * scale));
                    var caption = Caption(picture);
                    var captionHeight = caption.Paragraphs.Count > 0 ? TextHeight(caption) + 4 : 0;
                    if (y > Margin && y + h + Math.Min(captionHeight, 60) > bottom) NewPage();
                    Place(new ImageBlock(image, Margin + (width - w) / 2, y, w, h, picture.Notes));
                    y += h + 4;
                    if (caption.Paragraphs.Count > 0) FlowText(caption, 14);
                    else y += 14;
                    break;
            }
        }
        return pages;
    }

    /// <summary>
    /// Breaks styled text into lines no wider than the width, at spaces where
    /// it can. A word too long for a line is broken where it must be.
    /// </summary>
    public static List<List<Run>> Wrap(IReadOnlyList<Run> paragraph, double width, MeasureFace measure)
    {
        // Words, each with its style and whether a space comes before it, even from the run before ("Kit: " then "Mosquito").
        var words = new List<(string Text, Run Style, bool Space)>();
        var space = false;
        foreach (var run in paragraph)
        {
            var parts = run.Text.Split(' ');
            for (var i = 0; i < parts.Length; i++)
            {
                if (i > 0) space = true;
                if (parts[i].Length == 0) continue;
                words.Add((parts[i], run, space));
                space = false;
            }
        }

        var lines = new List<List<Run>>();
        var line = new List<Run>();
        double Width(List<Run> runs) => runs.Sum(r => measure(r.Text, r.Size, r.Face));
        List<Run> With(List<Run> runs, string text, Run style, bool space)
        {
            var copy = new List<Run>(runs);
            var piece = (space && copy.Count > 0 ? " " : "") + text;
            if (copy.Count > 0 && copy[^1] with { Text = "" } == style with { Text = "" }) copy[^1] = copy[^1] with { Text = copy[^1].Text + piece };
            else if (piece.Length > 0) copy.Add(style with { Text = piece });
            return copy;
        }

        foreach (var (text, style, spaced) in words)
        {
            var candidate = With(line, text, style, spaced);
            if (Width(candidate) <= width || line.Count == 0 && text.Length <= 1) { line = candidate; continue; }
            if (line.Count > 0) lines.Add(line);
            line = [];
            var rest = text;
            while (rest.Length > 1 && measure(rest, style.Size, style.Face) > width)
            {
                var cut = rest.Length - 1;
                while (cut > 1 && measure(rest[..cut], style.Size, style.Face) > width) cut--;
                lines.Add([style with { Text = rest[..cut] }]);
                rest = rest[cut..];
            }
            line = With(line, rest, style, false);
        }
        lines.Add(line);
        return lines;
    }

    /// <summary>e.g. "Mosquito FB Mk.VI · A12 · 345 — Page 2 of 4", so loose pages can be matched up.</summary>
    public static string Footer(EntrySheetContent content, int page, int total) =>
        string.Create(CultureInfo.InvariantCulture, $"{content.FooterName} — Page {page} of {total}");

    // MARK: Drawing

    /// <summary>The PDF. Pictures whose files can't be read are left out.</summary>
    public static byte[] Make(EntrySheetContent content, double pageWidth, double pageHeight, SheetFonts fonts, MeasureFace measure, Func<string, SheetImage?> loadImage)
    {
        var pages = Layout(content, pageWidth, pageHeight, measure, loadImage);
        Pdfium.EnsureInitialised();
        var handles = new List<GCHandle>();
        try
        {
            lock (Pdfium.Lock)
            {
                var doc = Pdfium.FPDF_CreateNewDocument();
                if (doc == IntPtr.Zero) throw new PdfOpenException("The entry sheet couldn't be made.");
                var loaded = new List<IntPtr>();
                try
                {
                    IntPtr Load(byte[]? data)
                    {
                        if (data is null) return IntPtr.Zero;
                        var handle = GCHandle.Alloc(data, GCHandleType.Pinned);
                        handles.Add(handle);
                        var font = Pdfium.FPDFText_LoadFont(doc, handle.AddrOfPinnedObject(), (uint)data.Length, Pdfium.FontTrueType, true);
                        if (font != IntPtr.Zero) loaded.Add(font);
                        return font;
                    }
                    var regular = Load(fonts.Regular);
                    var faces = new Dictionary<FontFace, IntPtr>
                    {
                        [FontFace.Regular] = regular,
                        [FontFace.Semibold] = Load(fonts.Semibold) is var s && s != IntPtr.Zero ? s : regular,
                        [FontFace.Bold] = Load(fonts.Bold) is var b && b != IntPtr.Zero ? b : regular,
                        [FontFace.Italic] = Load(fonts.Italic) is var i && i != IntPtr.Zero ? i : regular,
                    };

                    for (var index = 0; index < pages.Count; index++)
                    {
                        var page = Pdfium.FPDFPage_New(doc, index, pageWidth, pageHeight);
                        try
                        {
                            foreach (var block in pages[index]) Draw(doc, page, pageHeight, block, faces, measure);
                            var footer = Footer(content, index + 1, pages.Count);
                            var footerWidth = measure(footer, 8, FontFace.Regular);
                            Text(doc, page, faces[FontFace.Regular], footer, 8, (pageWidth - footerWidth) / 2, Margin / 2, FooterInk);
                            Pdfium.FPDFPage_GenerateContent(page);
                        }
                        finally
                        {
                            Pdfium.FPDF_ClosePage(page);
                        }
                    }
                    return PdfExporter.Save(doc, "The entry sheet couldn't be made.");
                }
                finally
                {
                    foreach (var font in loaded) Pdfium.FPDFFont_Close(font);
                    Pdfium.FPDF_CloseDocument(doc);
                }
            }
        }
        finally
        {
            foreach (var handle in handles) handle.Free();
        }
    }

    private static void Draw(IntPtr doc, IntPtr page, double pageHeight, Block block, Dictionary<FontFace, IntPtr> faces, MeasureFace measure)
    {
        switch (block)
        {
            case TextLine line:
                var x = line.X;
                foreach (var run in line.Runs)
                {
                    Text(doc, page, faces[run.Face], run.Text, run.Size, x, pageHeight - line.Baseline, run.Grey);
                    x += measure(run.Text, run.Size, run.Face);
                }
                break;

            case ImageBlock image:
                var bottom = pageHeight - image.Y - image.Height;
                if (!PlaceJpeg(doc, page, image.Image.Jpeg, image.X, bottom, image.Width, image.Height)) return;
                foreach (var note in image.Notes) NoteBox(doc, page, faces[FontFace.Bold], note, image, pageHeight, measure);
                break;
        }
    }

    private static bool PlaceJpeg(IntPtr doc, IntPtr page, byte[] jpeg, double x, double y, double width, double height)
    {
        var obj = Pdfium.FPDFPageObj_NewImageObj(doc);
        if (obj == IntPtr.Zero) return false;
        Pdfium.GetBlockHandler read = (_, position, buffer, size) =>
        {
            if ((ulong)position + size > (ulong)jpeg.Length) return 0;
            Marshal.Copy(jpeg, (int)position, buffer, (int)size);
            return 1;
        };
        var access = new Pdfium.FileAccess { FileLength = (uint)jpeg.Length, GetBlock = Marshal.GetFunctionPointerForDelegate(read) };
        var loaded = Pdfium.FPDFImageObj_LoadJpegFileInline(IntPtr.Zero, 0, obj, ref access);
        GC.KeepAlive(read);
        if (!loaded) return false;
        Pdfium.FPDFImageObj_SetMatrix(obj, width, 0, 0, height, x, y);
        Pdfium.FPDFPage_InsertObject(page, obj);
        return true;
    }

    /// <summary>
    /// A numbered box or oval, as the image viewer shows it: a dark edge under a
    /// yellow line, and a yellow badge at a box's top-left corner, or centred on
    /// an oval's outline there.
    /// </summary>
    private static void NoteBox(IntPtr doc, IntPtr page, IntPtr bold, EntrySheetContent.Note note, ImageBlock image, double pageHeight, MeasureFace measure)
    {
        var left = image.X + note.X * image.Width;
        var top = pageHeight - (image.Y + note.Y * image.Height);
        var (w, h) = (note.Width * image.Width, note.Height * image.Height);
        var oval = note.Shape == NoteShape.Oval;
        foreach (var (r, g, b, a, lineWidth) in new[] { (0u, 0u, 0u, 115u, 3f), (255u, 204u, 0u, 255u, 1.5f) })
        {
            IntPtr box;
            if (oval)
            {
                box = PdfExporter.Ellipse(left + w / 2, top - h / 2, w / 2, h / 2);
            }
            else
            {
                box = Pdfium.FPDFPageObj_CreateNewPath((float)left, (float)(top - h));
                Pdfium.FPDFPath_LineTo(box, (float)(left + w), (float)(top - h));
                Pdfium.FPDFPath_LineTo(box, (float)(left + w), (float)top);
                Pdfium.FPDFPath_LineTo(box, (float)left, (float)top);
                Pdfium.FPDFPath_Close(box);
            }
            Pdfium.FPDFPageObj_SetStrokeColor(box, r, g, b, a);
            Pdfium.FPDFPageObj_SetStrokeWidth(box, lineWidth);
            Pdfium.FPDFPath_SetDrawMode(box, Pdfium.FillNone, true);
            Pdfium.FPDFPage_InsertObject(page, box);
        }

        const double diameter = 14;
        // The anchor is measured from the top left; PDF space is bottom-up.
        var (ax, ay) = NoteGeometry.BadgeAnchor(new PixelRect(0, 0, w, h), note.Shape);
        var (cx, cy) = oval ? (left + ax, top - ay) : (left + diameter / 6, top - diameter / 6);
        var badge = PdfExporter.Circle(cx, cy, diameter / 2);
        Pdfium.FPDFPageObj_SetFillColor(badge, 255, 204, 0, 255);
        Pdfium.FPDFPath_SetDrawMode(badge, Pdfium.FillWinding, false);
        Pdfium.FPDFPage_InsertObject(page, badge);
        var label = note.Number.ToString(CultureInfo.InvariantCulture);
        Text(doc, page, bold, label, 8, cx - measure(label, 8, FontFace.Bold) / 2, cy - 2.9, Ink);
    }

    private static void Text(IntPtr doc, IntPtr page, IntPtr font, string text, double size, double x, double baseline, byte grey)
    {
        if (text.Length == 0 || font == IntPtr.Zero) return;
        var obj = Pdfium.FPDFPageObj_CreateTextObj(doc, font, (float)size);
        if (obj == IntPtr.Zero) return;
        Pdfium.FPDFText_SetText(obj, text);
        Pdfium.FPDFPageObj_SetFillColor(obj, grey, grey, grey, 255);
        Pdfium.FPDFPageObj_Transform(obj, 1, 0, 0, 1, x, baseline);
        Pdfium.FPDFPage_InsertObject(page, obj);
    }
}
