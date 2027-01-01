using BenchBook.Core.BuildPhotos;
using BenchBook.Core.EntrySheets;
using BenchBook.Core.Library;
using BenchBook.Core.Model;

namespace BenchBook.Core.Tests;

/// <summary>Markdown in notes (behaviour.md; the Mac's MarkdownNotesTests, #129 and #130).</summary>
public class MarkdownNotesTests
{
    [Fact]
    public void FormatsInlineMarkdown()
    {
        var runs = MarkdownNotes.Runs("**Wings** done, *two* coats, ~~green~~ `XF-71`, [walkaround](https://example.com)");
        Assert.Equal("Wings done, two coats, green XF-71, walkaround", string.Concat(runs.Select(r => r.Text)));
        Assert.Equal("https://example.com", Assert.Single(runs, r => r.Link is not null).Link);
        Assert.Equal("Wings", Assert.Single(runs, r => r.Style == NoteStyle.Bold).Text);
        Assert.Equal("two", Assert.Single(runs, r => r.Style == NoteStyle.Italic).Text);
        Assert.Equal("green", Assert.Single(runs, r => r.Style == NoteStyle.Strikethrough).Text);
        Assert.Equal("XF-71", Assert.Single(runs, r => r.Style == NoteStyle.Code).Text);
        Assert.Equal("walkaround", Assert.Single(runs, r => r.Link is not null).Text);
    }

    [Fact]
    public void KeepsLinesAsTyped() =>
        Assert.Equal("Wings done\nTail next\nDecals", MarkdownNotes.PlainText("Wings done\nTail next\n\nDecals"));

    [Fact]
    public void PlainTextFlattensBlocks()
    {
        const string notes = "# Decals\n- sheet B\n- [x] roundels\n\n1. prime\n2. paint\n\n| Part | Colour |\n|---|---|\n| Wing | XF-71 |\n\n---\n\n> check fit";
        Assert.Equal("Decals\n• sheet B\n☑ roundels\n1. prime\n2. paint\nPart · Colour\nWing · XF-71\ncheck fit", MarkdownNotes.PlainText(notes));
    }

    [Fact]
    public void ReadsHeadingsAndParagraphs()
    {
        var blocks = MarkdownNotes.Blocks("## Cockpit\nGrey **XF-54**\nthen wash");
        Assert.Equal(2, blocks.Count);
        var heading = Assert.IsType<NoteHeading>(blocks[0]);
        Assert.Equal(2, heading.Level);
        Assert.Equal("Cockpit", Text(heading.Runs));
        Assert.Equal("Grey XF-54\nthen wash", Text(Assert.IsType<NoteParagraph>(blocks[1]).Runs));
    }

    [Fact]
    public void ReadsNestedAndTaskLists()
    {
        var blocks = MarkdownNotes.Blocks("- [ ] mask canopy\n  - inside too\n- [x] prime\n\n3. three\n4. four");
        var tasks = Assert.IsType<NoteList>(blocks[0]);
        Assert.Equal([NoteTask.ToDo, NoteTask.Done], tasks.Items.Select(i => i.Task));
        Assert.Equal(2, tasks.Items[0].Blocks.Count);
        Assert.Equal("mask canopy", Text(Assert.IsType<NoteParagraph>(tasks.Items[0].Blocks[0]).Runs));
        Assert.Equal(["•"], Assert.IsType<NoteList>(tasks.Items[0].Blocks[1]).Items.Select(i => i.Marker));
        var numbered = Assert.IsType<NoteList>(blocks[^1]);
        Assert.Equal([3, 4], numbered.Items.Select(i => i.Number));
        Assert.Equal(4, numbered.WidestNumber);
    }

    [Fact]
    public void ReadsQuotesCodeAndRules()
    {
        var blocks = MarkdownNotes.Blocks("> from the forum\n\n```swift\nlet x = 1\n```\n\n***\n\n    indented code");
        Assert.Equal(4, blocks.Count);
        Assert.Single(Assert.IsType<NoteQuote>(blocks[0]).Blocks);
        Assert.Equal(new NoteCode("swift", "let x = 1"), blocks[1]);
        Assert.IsType<NoteRule>(blocks[2]);
        Assert.Equal(new NoteCode(null, "indented code"), blocks[3]);
    }

    [Fact]
    public void ReadsTablesWithAlignment()
    {
        var table = Assert.IsType<NoteTable>(Assert.Single(MarkdownNotes.Blocks("| Part | Colour | Coats |\n|:--|:-:|--:|\n| Wing | XF-71 | 2 |\n| Tail |")));
        Assert.Equal([NoteAlignment.Leading, NoteAlignment.Center, NoteAlignment.Trailing], table.Alignments);
        Assert.Equal(["Part", "Colour", "Coats"], table.Header.Select(Text));
        Assert.Equal(["Wing", "XF-71", "2"], table.Rows[0].Select(Text));
        Assert.Equal(["Tail", "", ""], table.Rows[1].Select(Text));
    }

    [Fact]
    public void ImagesBecomeLinks()
    {
        var run = Assert.Single(Assert.IsType<NoteParagraph>(Assert.Single(MarkdownNotes.Blocks("![box art](https://example.com/box.jpg)"))).Runs);
        Assert.Equal(new NoteRun("box art", NoteStyle.None, "https://example.com/box.jpg"), run);
    }

    [Fact]
    public void SetextHeadingsFollowCommonMark() =>
        Assert.Equal(1, Assert.IsType<NoteHeading>(Assert.Single(MarkdownNotes.Blocks("Title\n==="))).Level);

    [Theory]
    [InlineData(null, "")]
    [InlineData("  \n \n", "")]
    [InlineData("Bought at the show", "Bought at the show")]
    [InlineData("Missing decals\nAsk the seller\r\nfor a refund", "Missing decals…")]
    [InlineData("\n  Starts lower  \n", "Starts lower")]
    [InlineData("## Decals\nsheet B", "Decals…")]
    [InlineData("- [ ] mask canopy", "☐ mask canopy")]
    [InlineData("| Part | Colour |\n|---|---|\n| Wing | XF-71 |", "Part · Colour…")]
    public void SummaryIsTheFirstLine(string? notes, string expected) =>
        Assert.Equal(expected, Text(MarkdownNotes.Summary(notes)));

    private static string Text(IEnumerable<NoteRun> runs) => string.Concat(runs.Select(r => r.Text));

    [Fact]
    public void PlainTextDropsMarks()
    {
        Assert.Equal("Use XF-71 with X-20A", MarkdownNotes.PlainText("Use **XF-71** with `X-20A`"));
        Assert.Equal("snake_case_name stays", MarkdownNotes.PlainText("snake_case_name stays"));
        Assert.Equal("a *b* c", MarkdownNotes.PlainText(@"a \*b\* c"));
        Assert.Equal("bold italic", MarkdownNotes.PlainText("__bold__ _italic_"));
    }

    [Fact]
    public void WindowsLineEndingsReadAsNewLines() =>
        Assert.Equal("one\ntwo bold", MarkdownNotes.PlainText("one\r\ntwo **bold**"));

    [Fact]
    public void AutolinksShowTheirAddress()
    {
        var run = Assert.Single(MarkdownNotes.Runs("<https://example.com>"));
        Assert.Equal("https://example.com", run.Text);
        Assert.Equal("https://example.com", run.Link);
    }

    [Fact]
    public void OnlyWebAndMailLinksOpen()
    {
        var runs = MarkdownNotes.Runs("[run](javascript:alert(1)) and [file](file:///C:/x)");
        Assert.All(runs, r => Assert.Null(r.Link));
        Assert.Equal("run and file", string.Concat(runs.Select(r => r.Text)));
    }

    [Fact]
    public void NestedFormatsCombine()
    {
        var runs = MarkdownNotes.Runs("***both*** and **bold *and italic***");
        Assert.Contains(runs, r => r.Text == "both" && r.Style == (NoteStyle.Bold | NoteStyle.Italic));
        Assert.Contains(runs, r => r.Text == "and italic" && r.Style == (NoteStyle.Bold | NoteStyle.Italic));
        Assert.Equal("both and bold and italic", MarkdownNotes.PlainText("***both*** and **bold *and italic***"));
    }

    [Fact]
    public void FormatsAcrossLines() =>
        Assert.Contains(MarkdownNotes.Runs("**two\nlines** after"), r => r.Text == "two\nlines" && r.Style == NoteStyle.Bold);

    [Fact]
    public void EmptyNotesHaveNoRuns()
    {
        Assert.Empty(MarkdownNotes.Runs(null));
        Assert.Empty(MarkdownNotes.Runs(""));
    }

    [Theory]
    [InlineData(MarkdownNotes.Format.Bold, "Paint **wings** now", 8, 5)]
    [InlineData(MarkdownNotes.Format.Italic, "Paint *wings* now", 7, 5)]
    [InlineData(MarkdownNotes.Format.Strikethrough, "Paint ~~wings~~ now", 8, 5)]
    [InlineData(MarkdownNotes.Format.Code, "Paint `wings` now", 7, 5)]
    [InlineData(MarkdownNotes.Format.Link, "Paint [wings](https://) now", 14, 8)]
    public void WrapsTheSelection(MarkdownNotes.Format format, string expected, int start, int length)
    {
        var result = MarkdownNotes.Apply(format, "Paint wings now", 6, 5, "text");
        Assert.Equal((expected, start, length), result);
    }

    [Fact]
    public void InsertsAPlaceholderWithNothingSelected() =>
        Assert.Equal(("Wings **bold text**", 8, 9), MarkdownNotes.Apply(MarkdownNotes.Format.Bold, "Wings ", 6, 0, "bold text"));

    [Fact]
    public void ClampsASelectionPastTheEnd() =>
        Assert.Equal("ab*x*", MarkdownNotes.Apply(MarkdownNotes.Format.Italic, "ab", 5, 4, "x").Text);

    [Fact]
    public void MakesLinesIntoAList() =>
        Assert.Equal(("Decals\n- sheet B\n- roundels", 7, 20), Block(MarkdownNotes.BlockFormat.BulletedList, "Decals\nsheet B\nroundels", 9, 8, "item"));

    [Fact]
    public void NumbersLinesAndTakesNumbersOff()
    {
        var numbered = Block(MarkdownNotes.BlockFormat.NumberedList, "prime\n\npaint", 0, 12, "item").Text;
        Assert.Equal("1. prime\n\n2. paint", numbered);
        Assert.Equal("prime\n\n2. paint", Block(MarkdownNotes.BlockFormat.NumberedList, numbered, 0, 3, "item").Text);
        Assert.Equal("prime\n\npaint", Block(MarkdownNotes.BlockFormat.NumberedList, numbered, 0, numbered.Length, "item").Text);
    }

    [Fact]
    public void ChangesAHeadingLevelOrTakesItOff()
    {
        Assert.Equal("## Cockpit", Block(MarkdownNotes.BlockFormat.Heading2, "# Cockpit", 3, 0, "Heading").Text);
        Assert.Equal("Cockpit", Block(MarkdownNotes.BlockFormat.Heading2, "## Cockpit", 3, 0, "Heading").Text);
        Assert.Equal("- [ ] prime", Block(MarkdownNotes.BlockFormat.TaskList, "- prime", 0, 0, "task").Text);
        Assert.Equal("  > quoted", Block(MarkdownNotes.BlockFormat.Quote, "  quoted", 4, 0, "quote").Text);
    }

    [Fact]
    public void PutsAPlaceholderOnAnEmptyLine() =>
        Assert.Equal(("Jobs\n- [ ] task", 11, 4), Block(MarkdownNotes.BlockFormat.TaskList, "Jobs\n", 5, 0, "task"));

    [Fact]
    public void WrapsLinesInACodeBlock() =>
        Assert.Equal(("Mix\n\n```\n3:1 XF-2\n```\n\nthen", 9, 8), Block(MarkdownNotes.BlockFormat.CodeBlock, "Mix\n3:1 XF-2\nthen", 4, 4, "code"));

    [Fact]
    public void InsertsATableAfterTheLine()
    {
        var result = Block(MarkdownNotes.BlockFormat.Table, "Colours here", 3, 0, "Column");
        Assert.Equal(("Colours here\n\n| Column | Column |\n| --- | --- |\n|  |  |", 16, 6), result);
        Assert.IsType<NoteTable>(MarkdownNotes.Blocks(result.Text)[^1]);
    }

    [Fact]
    public void InsertsARuleAsItsOwnBlock()
    {
        var result = Block(MarkdownNotes.BlockFormat.Rule, "Above\nBelow", 2, 0, "");
        Assert.Equal("Above\n\n---\n\nBelow", result.Text);
        Assert.Contains(MarkdownNotes.Blocks(result.Text), b => b is NoteRule);
    }

    private static (string Text, int Start, int Length) Block(MarkdownNotes.BlockFormat format, string text, int start, int length, string placeholder) =>
        MarkdownNotes.Apply(format, text, start, length, placeholder);

    [Fact]
    public void CaptionsDropTheMarks()
    {
        Assert.Equal("Wings on", BuildPhotoText.Caption(Photo("\n**Wings** on\nmore")));
        Assert.Equal("Decals", BuildPhotoText.Caption(Photo("## Decals\nsheet B")));
        Assert.Equal("Use XF-71", EntrySheetRules.Caption(WithNote("  Use `XF-71`  ")));
        Assert.Null(EntrySheetRules.Caption(WithNote("  ")));

        static BuildPhoto Photo(string notes) => new()
        {
            Id = Ids.New(), CreatedAt = Sample.Date, UpdatedAt = Sample.Date, ProjectId = "p", AssetId = "a", TakenAt = Sample.Date, Stage = "wip", Notes = notes,
        };

        static Reference WithNote(string note) => new()
        {
            Id = Ids.New(), CreatedAt = Sample.Date, UpdatedAt = Sample.Date, ProjectId = "p", Kind = "image", CapturedAt = Sample.Date, Note = note,
        };
    }
}
