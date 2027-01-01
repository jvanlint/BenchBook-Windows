using Markdig;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace BenchBook.Core.Library;

/// <summary>How a run of a note's text is drawn.</summary>
[Flags]
public enum NoteStyle
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Strikethrough = 4,
    Code = 8,
}

/// <summary>Some of a note's text, drawn one way. A link run opens its address.</summary>
public sealed record NoteRun(string Text, NoteStyle Style, string? Link = null);

/// <summary>One block of a note's Markdown (#44; the Mac's MarkdownBlock).</summary>
public abstract record NoteBlock;

public sealed record NoteParagraph(IReadOnlyList<NoteRun> Runs) : NoteBlock;

/// <summary>Level 1 to 6.</summary>
public sealed record NoteHeading(int Level, IReadOnlyList<NoteRun> Runs) : NoteBlock;

public sealed record NoteList(IReadOnlyList<NoteListItem> Items) : NoteBlock
{
    /// <summary>The widest number in a numbered list, so the numbers line up; null in a bulleted list.</summary>
    public int? WidestNumber => Items.Max(i => i.Number);
}

public sealed record NoteQuote(IReadOnlyList<NoteBlock> Blocks) : NoteBlock;

/// <summary>A code block. The language after the opening fence, if any.</summary>
public sealed record NoteCode(string? Language, string Code) : NoteBlock;

/// <summary>A table. Every row has a cell for each column.</summary>
public sealed record NoteTable(
    IReadOnlyList<NoteAlignment> Alignments,
    IReadOnlyList<IReadOnlyList<NoteRun>> Header,
    IReadOnlyList<IReadOnlyList<IReadOnlyList<NoteRun>>> Rows) : NoteBlock;

public sealed record NoteRule : NoteBlock;

public enum NoteAlignment { Leading, Center, Trailing }

/// <summary>A task item: "- [ ]" is to do, "- [x]" done.</summary>
public enum NoteTask { ToDo, Done }

/// <summary>A list item: its number in a numbered list, whether it's a task, then its text and any nested lists.</summary>
public sealed record NoteListItem(int? Number, NoteTask? Task, IReadOnlyList<NoteBlock> Blocks)
{
    /// <summary>"•", "3." or a box, as plain text.</summary>
    public string Marker => Task switch
    {
        NoteTask.ToDo => "☐",
        NoteTask.Done => "☑",
        _ => Number is { } n ? $"{n}." : "•",
    };
}

/// <summary>
/// Notes are plain text that may hold Markdown: **bold**, *italic*,
/// ~~strikethrough~~, `code` and links (#43), and headings, lists, task
/// lists, quotes, code blocks, tables and rules (#44). It follows CommonMark
/// with GitHub's tables, task lists and ~~ (behaviour.md › Markdown in notes;
/// the Mac's MarkdownNotes, #129 and #130).
/// </summary>
public static class MarkdownNotes
{
    /// <summary>A format the Notes editor's toolbar puts round the selection.</summary>
    public enum Format { Bold, Italic, Strikethrough, Code, Link }

    /// <summary>What the editor's block buttons make of the selected lines, or insert.</summary>
    public enum BlockFormat { Heading1, Heading2, Heading3, BulletedList, NumberedList, TaskList, Quote, CodeBlock, Table, Rule }

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseEmphasisExtras(EmphasisExtraOptions.Strikethrough)
        .UsePipeTables()
        .UseTaskLists()
        .Build();

    /// <summary>The notes as blocks: headings, paragraphs, lists, quotes, code, tables and rules. Lines in a paragraph stay on their own lines.</summary>
    public static IReadOnlyList<NoteBlock> Blocks(string? notes)
    {
        var text = Normalised(notes);
        if (text.Length == 0) return [];
        try
        {
            return BlocksOf(Markdown.Parse(text, Pipeline));
        }
        catch (Exception)
        {
            // Text that can't be read as Markdown shows as it is, never as an error.
            return [new NoteParagraph([new NoteRun(text, NoteStyle.None)])];
        }
    }

    /// <summary>
    /// The notes as formatted lines, for places with room for only a few:
    /// headings bold, list items with their bullet, number or box, table rows
    /// with their cells joined by " · ". Lines are separated by "\n" runs.
    /// </summary>
    public static IReadOnlyList<NoteRun> Runs(string? notes)
    {
        var runs = new List<NoteRun>();
        var first = true;
        foreach (var line in Lines(Blocks(notes), 0))
        {
            if (!first) Add(runs, "\n", NoteStyle.None, null);
            first = false;
            foreach (var run in line) Add(runs, run.Text, run.Style, run.Link);
        }
        return runs;
    }

    /// <summary>The notes as they read, without their Markdown marks, for tooltips, captions and search rows.</summary>
    public static string PlainText(string? notes) => string.Concat(Runs(notes).Select(r => r.Text));

    /// <summary>
    /// The first non-empty formatted line, without the spaces round it, and
    /// "…" when more lines follow: a Notes column. Empty for no notes.
    /// </summary>
    public static IReadOnlyList<NoteRun> Summary(string? notes)
    {
        var lines = Lines(Blocks(notes), 0).Where(l => !string.IsNullOrWhiteSpace(string.Concat(l.Select(r => r.Text)))).ToList();
        if (lines.Count == 0) return [];
        var line = lines[0].ToList();
        line[0] = line[0] with { Text = line[0].Text.TrimStart() };
        line[^1] = line[^1] with { Text = line[^1].Text.TrimEnd() };
        line.RemoveAll(r => r.Text.Length == 0);
        // A paragraph's later lines count as more lines too.
        var text = string.Concat(line.Select(r => r.Text));
        var cut = text.IndexOf('\n');
        if (cut >= 0)
        {
            var kept = new List<NoteRun>();
            var at = 0;
            foreach (var run in line)
            {
                if (at >= cut) break;
                kept.Add(run with { Text = run.Text[..Math.Min(run.Text.Length, cut - at)] });
                at += run.Text.Length;
            }
            line = kept;
            if (line.Count > 0) line[^1] = line[^1] with { Text = line[^1].Text.TrimEnd() };
        }
        if (lines.Count > 1 || cut >= 0) line.Add(new NoteRun("…", NoteStyle.None));
        return line;
    }

    /// <summary>
    /// Puts a format round the selection (offsets in UTF-16 characters), or
    /// inserts the placeholder to type over when nothing is selected. Returns
    /// the new text and what to select: the formatted words, or a link's address.
    /// </summary>
    public static (string Text, int Start, int Length) Apply(Format format, string text, int start, int length, string placeholder)
    {
        var lower = Math.Clamp(start, 0, text.Length);
        var upper = Math.Clamp(start + Math.Max(length, 0), lower, text.Length);
        var selected = text[lower..upper];
        var inner = selected.Length == 0 ? placeholder : selected;
        var (open, close) = format switch
        {
            Format.Bold => ("**", "**"),
            Format.Italic => ("*", "*"),
            Format.Strikethrough => ("~~", "~~"),
            Format.Code => ("`", "`"),
            _ => ("[", "](https://)"),
        };
        var result = text[..lower] + open + inner + close + text[upper..];
        // A link selects its address, ready to paste over.
        if (format == Format.Link) return (result, lower + open.Length + inner.Length + 2, "https://".Length);
        return (result, lower + open.Length, inner.Length);
    }

    /// <summary>The words a toolbar button types when nothing is selected.</summary>
    public static string Placeholder(Format format) => format switch
    {
        Format.Bold => "bold text",
        Format.Italic => "italic text",
        Format.Strikethrough => "struck text",
        Format.Code => "code",
        _ => "link text",
    };

    /// <summary>The words a block button types on an empty line.</summary>
    public static string Placeholder(BlockFormat format) => format switch
    {
        BlockFormat.Heading1 or BlockFormat.Heading2 or BlockFormat.Heading3 => "Heading",
        BlockFormat.BulletedList or BlockFormat.NumberedList => "List item",
        BlockFormat.TaskList => "To do",
        BlockFormat.Quote => "quoted text",
        BlockFormat.CodeBlock => "code",
        BlockFormat.Table => "Column",
        _ => "",
    };

    /// <summary>
    /// Makes the lines the selection touches (text with "\n" line breaks)
    /// into headings, list items or a quote, or back into plain lines when
    /// they all are already; wraps them in a code block; or inserts a table or
    /// rule as a block of its own after the caret's line. With nothing to work
    /// on, inserts the placeholder to type over. Returns the new text and what
    /// to select (the Mac's MarkdownNotes+Blocks).
    /// </summary>
    public static (string Text, int Start, int Length) Apply(BlockFormat format, string text, int start, int length, string placeholder)
    {
        var lower = Math.Clamp(start, 0, text.Length);
        var upper = Math.Clamp(start + Math.Max(length, 0), lower, text.Length);
        // Whole lines: back to the line's start, on to its end.
        var from = lower;
        while (from > 0 && text[from - 1] != '\n') from--;
        var to = upper > lower && upper > from && text[upper - 1] == '\n' ? upper - 1 : upper;
        while (to < text.Length && text[to] != '\n') to++;

        switch (format)
        {
            case BlockFormat.CodeBlock:
                var selected = text[from..to];
                var empty = string.IsNullOrWhiteSpace(selected);
                var body = empty ? placeholder : selected;
                return InsertBlock("```\n" + body + "\n```", text, empty ? to : from, to, 4, body.Length);
            case BlockFormat.Table:
                var table = $"| {placeholder} | {placeholder} |\n| --- | --- |\n|  |  |";
                return InsertBlock(table, text, to, to, 2, placeholder.Length);
            case BlockFormat.Rule:
                return InsertBlock("---", text, to, to, 3, 0);
            default:
                return PrefixLines(format, text, from, to, placeholder);
        }
    }

    /// <summary>Only web and mail addresses open; anything else shows as text.</summary>
    public static bool Opens(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto";

    private static string Normalised(string? notes) => (notes ?? "").Replace("\r\n", "\n").Replace('\r', '\n');

    // MARK: Reading

    private static List<NoteBlock> BlocksOf(ContainerBlock container)
    {
        var blocks = new List<NoteBlock>();
        foreach (var child in container)
            if (BlockOf(child) is { } block) blocks.Add(block);
        return blocks;
    }

    private static NoteBlock? BlockOf(Block block)
    {
        switch (block)
        {
            case HeadingBlock heading:
                return new NoteHeading(Math.Clamp(heading.Level, 1, 6), InlineRuns(heading.Inline));
            case ListBlock list:
                var items = new List<NoteListItem>();
                var number = list.IsOrdered && int.TryParse(list.OrderedStart, out var first) ? first : 1;
                foreach (var child in list)
                {
                    if (child is not ListItemBlock item) continue;
                    items.Add(Item(item, list.IsOrdered ? (item.Order > 0 ? item.Order : number) : null));
                    number++;
                }
                return new NoteList(items);
            case QuoteBlock quote:
                return new NoteQuote(BlocksOf(quote));
            case Table table:
                return TableOf(table);
            case CodeBlock code:
                var language = (code as FencedCodeBlock)?.Info?.Trim();
                return new NoteCode(string.IsNullOrEmpty(language) ? null : language, code.Lines.ToString().TrimEnd('\n'));
            case ThematicBreakBlock:
                return new NoteRule();
            case ParagraphBlock paragraph:
                return new NoteParagraph(InlineRuns(paragraph.Inline));
            case LinkReferenceDefinitionGroup:
                return null;
            case HtmlBlock html:
                return new NoteParagraph([new NoteRun(html.Lines.ToString().TrimEnd('\n'), NoteStyle.None)]);
            case ContainerBlock other:
                var inner = BlocksOf(other);
                return inner.Count == 0 ? null : inner.Count == 1 ? inner[0] : new NoteQuote(inner);
            case LeafBlock leaf when leaf.Inline is not null:
                return new NoteParagraph(InlineRuns(leaf.Inline));
            default:
                return null;
        }
    }

    private static NoteListItem Item(ListItemBlock item, int? number)
    {
        var blocks = BlocksOf(item);
        NoteTask? task = null;
        // "[ ] " or "[x] " opening the item's first paragraph makes it a task.
        if (item.FirstOrDefault() is ParagraphBlock { Inline.FirstChild: TaskList box }
            && blocks.FirstOrDefault() is NoteParagraph paragraph)
        {
            task = box.Checked ? NoteTask.Done : NoteTask.ToDo;
            var runs = paragraph.Runs.ToList();
            if (runs.Count > 0) runs[0] = runs[0] with { Text = runs[0].Text.TrimStart() };
            runs.RemoveAll(r => r.Text.Length == 0);
            blocks[0] = new NoteParagraph(runs);
        }
        return new NoteListItem(number, task, blocks);
    }

    private static NoteTable TableOf(Table table)
    {
        var rows = table.OfType<TableRow>().ToList();
        var columns = Math.Max(rows.Count == 0 ? 0 : rows.Max(r => r.Count), 1);
        if (rows.FirstOrDefault(r => r.IsHeader) is { } head) columns = head.Count;
        var alignments = Enumerable.Range(0, columns).Select(i =>
            i < table.ColumnDefinitions.Count ? table.ColumnDefinitions[i].Alignment switch
            {
                TableColumnAlign.Center => NoteAlignment.Center,
                TableColumnAlign.Right => NoteAlignment.Trailing,
                _ => NoteAlignment.Leading,
            } : NoteAlignment.Leading).ToList();

        IReadOnlyList<NoteRun>[] Cells(TableRow row)
        {
            // A short row gets empty cells.
            var cells = Enumerable.Range(0, columns).Select(_ => (IReadOnlyList<NoteRun>)[]).ToArray();
            var index = 0;
            foreach (var cell in row.OfType<TableCell>())
            {
                var column = cell.ColumnIndex >= 0 ? cell.ColumnIndex : index;
                if (column < columns)
                    cells[column] = cell.OfType<LeafBlock>().SelectMany(b => InlineRuns(b.Inline)).ToList();
                index++;
            }
            return cells;
        }

        var header = rows.FirstOrDefault(r => r.IsHeader) is { } h ? Cells(h) : Cells(new TableRow());
        var body = rows.Where(r => !r.IsHeader).Select(r => (IReadOnlyList<IReadOnlyList<NoteRun>>)Cells(r)).ToList();
        return new NoteTable(alignments, header, body);
    }

    private static List<NoteRun> InlineRuns(ContainerInline? inline)
    {
        var runs = new List<NoteRun>();
        if (inline is not null) Walk(runs, inline, NoteStyle.None, null);
        return runs;
    }

    private static void Walk(List<NoteRun> runs, ContainerInline container, NoteStyle style, string? link)
    {
        foreach (var child in container)
        {
            switch (child)
            {
                case LiteralInline literal:
                    Add(runs, literal.Content.ToString(), style, link);
                    break;
                case EmphasisInline emphasis:
                    var added = emphasis.DelimiterChar == '~' ? NoteStyle.Strikethrough
                        : emphasis.DelimiterCount >= 2 ? NoteStyle.Bold : NoteStyle.Italic;
                    Walk(runs, emphasis, style | added, link);
                    break;
                case CodeInline code:
                    Add(runs, code.Content, style | NoteStyle.Code, link);
                    break;
                case LinkInline linked:
                    // Notes can't show pictures: a picture's text links to it.
                    Walk(runs, linked, style, Opens(linked.Url) ? linked.Url : link);
                    break;
                case AutolinkInline auto:
                    var target = auto.IsEmail ? "mailto:" + auto.Url : auto.Url;
                    Add(runs, auto.Url, style, Opens(target) ? target : link);
                    break;
                case LineBreakInline:
                    // Lines typed one under another stay that way.
                    Add(runs, "\n", style, link);
                    break;
                case HtmlEntityInline entity:
                    Add(runs, entity.Transcoded.ToString(), style, link);
                    break;
                case HtmlInline html:
                    Add(runs, html.Tag, style, link);
                    break;
                case TaskList:
                    break;
                case ContainerInline other:
                    Walk(runs, other, style, link);
                    break;
            }
        }
    }

    private static void Add(List<NoteRun> runs, string value, NoteStyle style, string? link)
    {
        if (value.Length == 0) return;
        if (runs.Count > 0 && runs[^1].Style == style && runs[^1].Link == link)
            runs[^1] = runs[^1] with { Text = runs[^1].Text + value };
        else
            runs.Add(new NoteRun(value, style, link));
    }

    // MARK: Short places

    private static List<List<NoteRun>> Lines(IReadOnlyList<NoteBlock> blocks, int depth)
    {
        var indent = new string(' ', 4 * depth);
        var lines = new List<List<NoteRun>>();
        List<NoteRun> Line(string lead, IEnumerable<NoteRun> runs, NoteStyle extra = NoteStyle.None)
        {
            var line = new List<NoteRun>();
            Add(line, lead, NoteStyle.None, null);
            foreach (var run in runs) Add(line, run.Text, run.Style | extra, run.Link);
            return line;
        }

        foreach (var block in blocks)
        {
            switch (block)
            {
                case NoteParagraph p:
                    lines.Add(Line(indent, p.Runs));
                    break;
                case NoteHeading h:
                    lines.Add(Line(indent, h.Runs, NoteStyle.Bold));
                    break;
                case NoteList list:
                    foreach (var item in list.Items)
                    {
                        var first = item.Blocks.Count > 0 ? Lines([item.Blocks[0]], 0) : [];
                        if (first.Count == 0) first.Add([]);
                        for (var i = 0; i < first.Count; i++)
                            lines.Add(Line(indent + (i == 0 ? item.Marker + " " : "    "), first[i]));
                        // Nested lists and later paragraphs sit under the item.
                        lines.AddRange(Lines(item.Blocks.Skip(1).ToList(), depth + 1));
                    }
                    break;
                case NoteQuote quote:
                    lines.AddRange(Lines(quote.Blocks, depth));
                    break;
                case NoteCode code:
                    foreach (var line in code.Code.Split('\n'))
                        lines.Add([new NoteRun(indent + line, NoteStyle.Code)]);
                    break;
                case NoteTable table:
                    foreach (var (row, index) in new[] { table.Header }.Concat(table.Rows).Select((r, i) => (r, i)))
                    {
                        var line = new List<NoteRun>();
                        Add(line, indent, NoteStyle.None, null);
                        for (var column = 0; column < row.Count; column++)
                        {
                            if (column > 0) Add(line, " · ", NoteStyle.None, null);
                            foreach (var run in row[column])
                                Add(line, run.Text, run.Style | (index == 0 ? NoteStyle.Bold : NoteStyle.None), run.Link);
                        }
                        lines.Add(line);
                    }
                    break;
            }
        }
        return lines;
    }

    // MARK: Block buttons

    private enum LineKind { None, Heading, Bullet, Number, Task, Quote }

    /// <summary>The marker opening a line, after any indent: "## ", "- ", "3. ", "- [ ] " or "> ".</summary>
    private static (string Indent, LineKind Kind, int Level, string Body) Marker(string line)
    {
        var indentLength = 0;
        while (indentLength < line.Length && line[indentLength] is ' ' or '\t') indentLength++;
        var indent = line[..indentLength];
        var body = line[indentLength..];
        foreach (var task in new[] { "- [ ] ", "- [x] ", "- [X] ", "* [ ] ", "* [x] ", "+ [ ] " })
            if (body.StartsWith(task, StringComparison.Ordinal)) return (indent, LineKind.Task, 0, body[task.Length..]);
        foreach (var bullet in new[] { "- ", "* ", "+ " })
            if (body.StartsWith(bullet, StringComparison.Ordinal)) return (indent, LineKind.Bullet, 0, body[2..]);
        if (body.StartsWith("> ", StringComparison.Ordinal)) return (indent, LineKind.Quote, 0, body[2..]);
        if (body.StartsWith('>')) return (indent, LineKind.Quote, 0, body[1..]);
        var hashes = 0;
        while (hashes < body.Length && body[hashes] == '#') hashes++;
        if (hashes is >= 1 and <= 6 && body.Length > hashes && body[hashes] == ' ')
            return (indent, LineKind.Heading, hashes, body[(hashes + 1)..]);
        var digits = 0;
        while (digits < body.Length && char.IsAsciiDigit(body[digits])) digits++;
        if (digits is >= 1 and <= 9 && body.Length >= digits + 2 && body[digits] is '.' or ')' && body[digits + 1] == ' ')
            return (indent, LineKind.Number, 0, body[(digits + 2)..]);
        return (indent, LineKind.None, 0, body);
    }

    private static (string, int, int) PrefixLines(BlockFormat format, string text, int from, int to, string placeholder)
    {
        var (kind, level) = format switch
        {
            BlockFormat.Heading1 => (LineKind.Heading, 1),
            BlockFormat.Heading2 => (LineKind.Heading, 2),
            BlockFormat.Heading3 => (LineKind.Heading, 3),
            BlockFormat.BulletedList => (LineKind.Bullet, 0),
            BlockFormat.NumberedList => (LineKind.Number, 0),
            BlockFormat.TaskList => (LineKind.Task, 0),
            _ => (LineKind.Quote, 0),
        };
        var lines = text[from..to].Split('\n');
        var parsed = lines.Select(Marker).ToList();
        var filled = parsed.Where((_, i) => !string.IsNullOrWhiteSpace(lines[i])).ToList();
        // Every line already this kind (and level): take the markers off.
        var removing = filled.Count > 0 && filled.All(p => p.Kind == kind && p.Level == level);

        int? selectStart = null;
        var selectLength = 0;
        var number = 0;
        var offset = from;
        for (var i = 0; i < parsed.Count; i++)
        {
            var line = parsed[i];
            var blank = string.IsNullOrWhiteSpace(lines[i]);
            if (removing)
            {
                if (!blank) lines[i] = line.Indent + line.Body;
            }
            else if (!blank || parsed.Count == 1)
            {
                number++;
                var prefix = kind switch
                {
                    LineKind.Heading => new string('#', level) + " ",
                    LineKind.Bullet => "- ",
                    LineKind.Number => $"{number}. ",
                    LineKind.Task => "- [ ] ",
                    _ => "> ",
                };
                var rest = line.Body;
                if (blank)
                {
                    // An empty line: a placeholder to type over.
                    rest = placeholder;
                    selectStart = offset + line.Indent.Length + prefix.Length;
                    selectLength = placeholder.Length;
                }
                lines[i] = line.Indent + prefix + rest;
            }
            offset += lines[i].Length + 1;
        }
        var replacement = string.Join('\n', lines);
        var result = text[..from] + replacement + text[to..];
        return selectStart is { } s ? (result, s, selectLength) : (result, from, replacement.Length);
    }

    /// <summary>
    /// Puts the block in place of from..to, with a blank line before and after
    /// it so it stands apart from the text round it. What to select is within the block.
    /// </summary>
    private static (string, int, int) InsertBlock(string block, string text, int from, int to, int selectStart, int selectLength)
    {
        var before = text[..from];
        var after = text[to..];
        var lead = "";
        if (before.Length > 0)
            lead = before[^1] != '\n' ? "\n\n" : before.Length < 2 || before[^2] != '\n' ? "\n" : "";
        var trail = "";
        if (after.Length > 0)
            trail = after[0] != '\n' ? "\n\n" : after.Length < 2 || after[1] != '\n' ? "\n" : "";
        var offset = before.Length + lead.Length;
        return (before + lead + block + trail + after, offset + selectStart, selectLength);
    }
}
