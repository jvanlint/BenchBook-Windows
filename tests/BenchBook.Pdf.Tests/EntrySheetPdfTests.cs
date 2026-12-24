using BenchBook.Core.EntrySheets;
using BenchBook.Core.Markups;
using static BenchBook.Pdf.EntrySheetPdf;

namespace BenchBook.Pdf.Tests;

/// <summary>The entry sheet PDF (#12; behaviour.md, "Entry sheet PDF").</summary>
public class EntrySheetPdfTests
{
    private static readonly string Jpeg = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ten-by-ten.jpg");

    /// <summary>Half the size per character, a little more for bold and semibold.</summary>
    private static double Measure(string text, double size, FontFace face) =>
        text.Length * size * (face is FontFace.Bold or FontFace.Semibold ? 0.56 : 0.5);

    private static SheetImage? Load(string path) =>
        File.Exists(path) ? new SheetImage(File.ReadAllBytes(path), 10, 10) : null;

    private static SheetFonts Fonts() => new(
        TestPdfs.Font("segoeui.ttf"), TestPdfs.Font("seguisb.ttf"), TestPdfs.Font("segoeuib.ttf"), TestPdfs.Font("segoeuii.ttf"));

    private static EntrySheetContent Content(Func<EntrySheetContent, EntrySheetContent>? change = null)
    {
        var content = new EntrySheetContent
        {
            ModelName = "Mosquito FB Mk.VI",
            Kits = [new("Tamiya", "Mosquito FB Mk.VI", "1:48", "61062")],
            EntryClass = "Out of Box",
            Category = "A12",
            EntryNumber = "345",
            EntrantName = "",
            History = "A made-up history.",
            WorkDone = "• Eduard Cockpit set",
            BuildPhotos = [new(Jpeg, "Cockpit before closing up", [new(0.1, 0.1, 0.5, 0.5, 1, "Seam filled")])],
            FinishNotes = "Acrylics, oil wash.",
            References = [new(Jpeg, "Seat colour", [])],
        };
        return change is null ? content : change(content);
    }

    private static List<string> Texts(IEnumerable<Block> page) =>
        page.OfType<TextLine>().Select(l => string.Concat(l.Runs.Select(r => r.Text))).ToList();

    [Fact]
    public void TheCoverThenWorkDoneOnANewPageThenTheColourScheme()
    {
        var pages = Layout(Content(), A4.Width, A4.Height, Measure, Load);
        Assert.Equal(2, pages.Count);
        var cover = Texts(pages[0]);
        Assert.Equal("Mosquito FB Mk.VI", cover[0]);
        Assert.Equal(["Manufacturer: Tamiya", "Kit: Mosquito FB Mk.VI", "Scale: 1:48", "Kit number: 61062"], cover[1..5]);
        Assert.Equal(["Class: Out of Box", "Category: A12", "Entry number: 345"], cover[5..8]); // No entrant: no name line.
        Assert.Contains("About the Model", cover);
        Assert.Equal(EntrySheetRules.InstructionsText, cover[^1]);

        var work = Texts(pages[1]);
        Assert.Equal("Work Done", work[0]);
        Assert.Equal(["• Eduard Cockpit set", "Cockpit before closing up", "1. Seam filled", "Colour Scheme and Markings", "Acrylics, oil wash.", "Seat colour"], work[1..]);
        Assert.Equal(2, pages[1].OfType<ImageBlock>().Count());
    }

    [Fact]
    public void LabelsAreSemiboldAndTheTitleIsBold()
    {
        var pages = Layout(Content(), A4.Width, A4.Height, Measure, Load);
        var lines = pages[0].OfType<TextLine>().ToList();
        Assert.Equal((24, FontFace.Bold), (lines[0].Runs[0].Size, lines[0].Runs[0].Face));
        Assert.Equal([FontFace.Semibold, FontFace.Regular], lines[1].Runs.Select(r => r.Face));
        Assert.Equal(12, lines[1].Runs[0].Size);
        Assert.Equal(FontFace.Italic, lines[^1].Runs[0].Face);
    }

    [Fact]
    public void BuiltOutOfBoxReplacesTheListAndTheColourSchemeIsLeftOutWhenEmpty()
    {
        var pages = Layout(Content(c => c with { BuiltOutOfBox = true, FinishNotes = "", References = [], BuildPhotos = [] }), A4.Width, A4.Height, Measure, Load);
        var work = Texts(pages[1]);
        Assert.Equal(["Work Done", EntrySheetRules.OutOfBoxText], work);
    }

    [Fact]
    public void PicturesAreCentredAndNeverScaledUpMoreThanHalfAgain()
    {
        var pages = Layout(Content(), A4.Width, A4.Height, Measure, Load);
        var image = pages[1].OfType<ImageBlock>().First();
        Assert.Equal((15, 15), (image.Width, image.Height));
        Assert.Equal(A4.Width / 2, image.X + image.Width / 2, 0.5);
    }

    [Fact]
    public void ABigPictureFitsTheWidthAndItsShareOfTheHeight()
    {
        SheetImage? Wide(string path) => new(File.ReadAllBytes(Jpeg), 4000, 1000);
        SheetImage? Tall(string path) => new(File.ReadAllBytes(Jpeg), 1000, 4000);
        var width = A4.Width - Margin * 2;
        var usable = A4.Height - Margin - 18 - Margin;
        var wide = Layout(Content(), A4.Width, A4.Height, Measure, Wide)[1].OfType<ImageBlock>().First();
        Assert.Equal(Math.Floor(width), wide.Width);
        var tall = Layout(Content(), A4.Width, A4.Height, Measure, Tall)[1].OfType<ImageBlock>().First();
        Assert.Equal(Math.Floor(usable * PictureShare), tall.Height);
    }

    [Fact]
    public void APictureThatCantBeReadIsLeftOut()
    {
        var pages = Layout(Content(c => c with { BuildPhotos = [new("C:\\nowhere\\missing.jpg", "Gone", [])] }), A4.Width, A4.Height, Measure, Load);
        Assert.DoesNotContain("Gone", Texts(pages[1]));
        Assert.Single(pages[1].OfType<ImageBlock>()); // Only the reference.
    }

    [Fact]
    public void LongTextCarriesOnOverTheNextPage()
    {
        // One long paragraph of about 68 lines (22 words a line here): the cover holds about 40 of them.
        var history = string.Join(" ", Enumerable.Range(1, 1500).Select(n => $"w{n % 10}"));
        var pages = Layout(Content(c => c with { History = history }), A4.Width, A4.Height, Measure, Load);
        Assert.Equal(3, pages.Count);
        Assert.Equal(EntrySheetRules.InstructionsText, Texts(pages[1])[^1]);
        Assert.Equal("Work Done", Texts(pages[2])[0]);
        var bottom = A4.Height - Margin - 18;
        Assert.All(pages.SelectMany(p => p.OfType<TextLine>()), l => Assert.True(l.Baseline <= bottom));
    }

    [Fact]
    public void AHeadingStaysWithWhatFollowsIt()
    {
        // As many parts as fit under the Work Done heading (each a paragraph: 11 pt lines, 4 apart),
        // which leaves no room for the next heading and a line of what follows it.
        var bottom = A4.Height - Margin - 18;
        var lines = (int)Math.Floor((bottom - Margin - (16 * 1.33 + 6) + 4) / (11 * 1.33 + 4));
        var work = string.Join("\n", Enumerable.Range(1, lines).Select(n => $"Part {n}"));
        var pages = Layout(Content(c => c with { WorkDone = work, BuildPhotos = [] }), A4.Width, A4.Height, Measure, Load);
        Assert.DoesNotContain("Colour Scheme and Markings", Texts(pages[1]));
        Assert.Equal("Colour Scheme and Markings", Texts(pages[2])[0]);
    }

    [Fact]
    public void LabelsAndValuesWrapTogether()
    {
        Run[] paragraph = [new("Kit: ", 12, FontFace.Semibold, 0), new("Mosquito FB Mk.VI with a long name", 12, FontFace.Regular, 0)];
        var lines = Wrap(paragraph, 120, Measure);
        Assert.Equal(FontFace.Semibold, lines[0][0].Face);
        Assert.StartsWith("Kit: Mosquito", string.Concat(lines[0].Select(r => r.Text)));
        Assert.True(lines.Count > 1);
        Assert.All(lines, l => Assert.True(l.Sum(r => Measure(r.Text, r.Size, r.Face)) <= 120));
        Assert.Equal("Kit: Mosquito FB Mk.VI with a long name", string.Join(" ", lines.Select(l => string.Concat(l.Select(r => r.Text)))));
    }

    [Fact]
    public void TheFooterNamesTheEntryOnEveryPage()
    {
        Assert.Equal("Mosquito FB Mk.VI · A12 · 345 — Page 2 of 4", Footer(Content(), 2, 4));
        Assert.Equal("Mosquito FB Mk.VI — Page 1 of 2", Footer(Content(c => c with { Category = "", EntryNumber = "" }), 1, 2));
    }

    [Fact]
    public void ThePdfHasEveryPageWithItsText()
    {
        var data = Make(Content(), A4.Width, A4.Height, Fonts(), Measure, Load);
        using var pdf = PdfDocument.Open(data);
        Assert.Equal(2, pdf.Pages.Count);
        Assert.Equal(A4.Width, pdf.Pages[0].ShownWidth, 0.01);
        Assert.Contains(pdf.Find("Mosquito FB Mk.VI"), m => m.Page == 0);
        Assert.Contains(pdf.Find("Work Done"), m => m.Page == 1);
        Assert.Contains(pdf.Find("Seam filled"), m => m.Page == 1);
        Assert.Contains(pdf.Find("Page 2 of 2"), m => m.Page == 1);
        Assert.Contains(pdf.Find("Page 1 of 2"), m => m.Page == 0);
    }

    [Fact]
    public void AnOvalNoteIsDrawnWithTheRest()
    {
        var content = Content(c => c with
        {
            BuildPhotos = [new(Jpeg, "Cockpit", [new(0.1, 0.1, 0.5, 0.5, 1, "Seam filled"), new(0.5, 0.2, 0.3, 0.6, 2, "Gauge faces", NoteShape.Oval)])],
        });
        var data = Make(content, A4.Width, A4.Height, Fonts(), Measure, Load);
        using var pdf = PdfDocument.Open(data);
        Assert.Equal(2, pdf.Pages.Count);
        Assert.Contains(pdf.Find("Gauge faces"), m => m.Page == 1);
    }
}
