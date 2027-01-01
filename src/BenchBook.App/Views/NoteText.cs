using BenchBook.Core.Library;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace BenchBook.App.Views;

/// <summary>The colours a note is drawn in: the app's theme on screen, always light on paper (#45).</summary>
internal sealed record NotePalette(Brush? Text, Brush Secondary, Brush Tertiary, Brush Accent, Brush CodeFill, Brush Stroke, Brush Rule)
{
    /// <summary>The app's theme colours. Text is left to inherit, so it follows the theme.</summary>
    public static NotePalette Screen() => new(null, Theme("TextFillColorSecondaryBrush"), Theme("TextFillColorTertiaryBrush"),
        Theme("AccentTextFillColorPrimaryBrush"), Theme("SubtleFillColorSecondaryBrush"), Theme("CardStrokeColorDefaultBrush"),
        Theme("DividerStrokeColorDefaultBrush"));

    /// <summary>Light colours for printing, whatever the app's appearance.</summary>
    public static NotePalette Paper() => new(Solid(0xE4, 0, 0, 0), Solid(0x9E, 0, 0, 0), Solid(0x72, 0, 0, 0),
        Solid(0xFF, 0x00, 0x5F, 0xB8), Solid(0xFF, 0xF0, 0xF0, 0xF0), Solid(0xFF, 0xD6, 0xD6, 0xD6), Solid(0xFF, 0xD6, 0xD6, 0xD6));

    private static Brush Theme(string key) => (Brush)Application.Current.Resources[key];

    private static SolidColorBrush Solid(byte a, byte r, byte g, byte b) => new(Color.FromArgb(a, r, g, b));
}

/// <summary>
/// Draws notes with their Markdown formatted (behaviour.md › Markdown in
/// notes): bold, italic, strikethrough, code and links inline, and headings,
/// lists, task lists, quotes, code blocks, tables and rules as blocks (#43, #44;
/// the Mac's MarkdownNotesView). Text is selectable a block at a time.
/// </summary>
internal static class NoteText
{
    public static readonly FontFamily Monospaced = new("Cascadia Mono, Consolas");

    private const double BlockSpacing = 10, ItemSpacing = 4;

    /// <summary>Replaces the inlines with the notes as formatted lines, for short places such as tiles (#44).</summary>
    public static void Fill(InlineCollection inlines, string? notes) => Fill(inlines, MarkdownNotes.Runs(notes));

    public static void Fill(InlineCollection inlines, IEnumerable<NoteRun> runs)
    {
        inlines.Clear();
        foreach (var run in runs) inlines.Add(Inline(run));
    }

    /// <summary>The notes drawn as blocks, one above another.</summary>
    public static StackPanel View(string? notes, NotePalette? palette = null, bool selectable = true)
    {
        var colours = palette ?? NotePalette.Screen();
        return Blocks(MarkdownNotes.Blocks(notes), new Look(colours, selectable, colours.Text, false), BlockSpacing);
    }

    /// <summary>
    /// The pieces a note is printed in: its blocks, with lists taken apart into
    /// their items so a page can break between them, each with the space to
    /// leave above it (the Mac's MarkdownNotesPrintout.pieces).
    /// </summary>
    public static List<(Func<FrameworkElement> Make, double SpaceAbove)> Pieces(string notes, NotePalette palette)
    {
        var look = new Look(palette, false, palette.Text, false);
        var pieces = new List<(Func<FrameworkElement>, double)>();
        foreach (var block in MarkdownNotes.Blocks(notes))
        {
            if (block is NoteList list)
            {
                var width = MarkerWidth(list);
                for (var i = 0; i < list.Items.Count; i++)
                {
                    var item = list.Items[i];
                    pieces.Add((() => ItemRow(item, width, look), i == 0 ? BlockSpacing : ItemSpacing));
                }
            }
            else
            {
                pieces.Add((() => Block(block, look), BlockSpacing));
            }
        }
        return pieces;
    }

    /// <summary>How text is drawn here: the colours, whether it can be selected, and a done task's look.</summary>
    private sealed record Look(NotePalette Palette, bool Selectable, Brush? Foreground, bool Struck);

    private static StackPanel Blocks(IEnumerable<NoteBlock> blocks, Look look, double spacing)
    {
        var panel = new StackPanel { Spacing = spacing };
        foreach (var block in blocks) panel.Children.Add(Block(block, look));
        return panel;
    }

    private static FrameworkElement Block(NoteBlock block, Look look)
    {
        switch (block)
        {
            case NoteHeading heading:
                var title = Paragraph(heading.Runs, look);
                (title.FontSize, title.FontWeight) = heading.Level switch
                {
                    1 => (22.0, FontWeights.Bold),
                    2 => (18.0, FontWeights.Bold),
                    3 => (15.0, FontWeights.SemiBold),
                    _ => (13.0, FontWeights.Bold),
                };
                title.Margin = new Thickness(0, heading.Level <= 2 ? 4 : 2, 0, 0);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetHeadingLevel(title, (Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel)heading.Level);
                return title;
            case NoteList list:
                return List(list, look);
            case NoteQuote quote:
                var quoted = new Grid { ColumnSpacing = 10 };
                quoted.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
                quoted.ColumnDefinitions.Add(new ColumnDefinition());
                quoted.Children.Add(new Border { CornerRadius = new CornerRadius(1.5), Background = look.Palette.Tertiary });
                var inner = Blocks(quote.Blocks, look with { Foreground = look.Palette.Secondary }, 6);
                Grid.SetColumn(inner, 1);
                quoted.Children.Add(inner);
                return quoted;
            case NoteCode code:
                var text = Text(look);
                text.Text = code.Code;
                text.FontFamily = Monospaced;
                text.FontSize = 13;
                return new Border { Child = text, Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(6), Background = look.Palette.CodeFill };
            case NoteTable table:
                return Table(table, look);
            case NoteRule:
                return new Rectangle { Height = 1, Fill = look.Palette.Rule, Margin = new Thickness(0, 2, 0, 2) };
            case NoteParagraph paragraph:
                return Paragraph(paragraph.Runs, look);
            default:
                return new Border();
        }
    }

    private static TextBlock Text(Look look)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = look.Selectable };
        if (look.Foreground is { } brush) text.Foreground = brush;
        if (look.Struck) text.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
        return text;
    }

    private static TextBlock Paragraph(IEnumerable<NoteRun> runs, Look look)
    {
        var text = Text(look);
        Fill(text.Inlines, runs);
        return text;
    }

    /// <summary>A list in one grid, so the markers share a column and numbers line up on the right.</summary>
    private static Grid List(NoteList list, Look look)
    {
        var grid = new Grid { ColumnSpacing = 6, RowSpacing = ItemSpacing };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 14 });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < list.Items.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var (marker, content) = ItemParts(list.Items[i], look);
            Grid.SetRow(marker, i);
            Grid.SetRow(content, i);
            Grid.SetColumn(content, 1);
            grid.Children.Add(marker);
            grid.Children.Add(content);
        }
        return grid;
    }

    /// <summary>One item alone, for printing, with its marker as wide as the list's widest.</summary>
    private static Grid ItemRow(NoteListItem item, double markerWidth, Look look)
    {
        var grid = new Grid { ColumnSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(markerWidth) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var (marker, content) = ItemParts(item, look);
        Grid.SetColumn(content, 1);
        grid.Children.Add(marker);
        grid.Children.Add(content);
        return grid;
    }

    /// <summary>The width of a list's widest marker, measured.</summary>
    private static double MarkerWidth(NoteList list)
    {
        if (list.WidestNumber is not { } widest) return 14;
        var probe = new TextBlock { Text = $"{widest}." };
        probe.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return Math.Max(14, Math.Ceiling(probe.DesiredSize.Width) + 1);
    }

    private static (FrameworkElement Marker, FrameworkElement Content) ItemParts(NoteListItem item, Look look)
    {
        FrameworkElement marker = item.Task switch
        {
            NoteTask.ToDo => Box("\uE739", look.Palette.Secondary, "To do"),
            NoteTask.Done => Box("\uE73A", look.Palette.Accent, "Done"),
            _ => new TextBlock
            {
                Text = item.Marker, Foreground = look.Palette.Secondary, HorizontalAlignment = HorizontalAlignment.Right,
                TextAlignment = TextAlignment.Right,
            },
        };
        // A done task is struck through and secondary.
        var done = item.Task == NoteTask.Done;
        var content = Blocks(item.Blocks, done ? look with { Foreground = look.Palette.Secondary, Struck = true } : look, ItemSpacing);
        return (marker, content);
    }

    /// <summary>A task's box. It only shows; it isn't a button.</summary>
    private static FontIcon Box(string glyph, Brush brush, string name)
    {
        var icon = new FontIcon
        {
            Glyph = glyph, FontSize = 14, Foreground = brush, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(icon, name);
        return icon;
    }

    private static Border Table(NoteTable table, Look look)
    {
        var grid = new Grid { ColumnSpacing = 16 };
        foreach (var _ in table.Alignments) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var row = 0;
        AddRow(table.Header, header: true);
        foreach (var cells in table.Rows)
        {
            // A line under each row.
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var line = new Rectangle { Height = 1, Fill = look.Palette.Rule, Margin = new Thickness(0, 6, 0, 6) };
            Grid.SetRow(line, row++);
            Grid.SetColumnSpan(line, Math.Max(table.Alignments.Count, 1));
            grid.Children.Add(line);
            AddRow(cells, header: false);
        }
        return new Border
        {
            Child = grid, Padding = new Thickness(10), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
            BorderBrush = look.Palette.Stroke, HorizontalAlignment = HorizontalAlignment.Left,
        };

        void AddRow(IReadOnlyList<IReadOnlyList<NoteRun>> cells, bool header)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var column = 0; column < cells.Count && column < table.Alignments.Count; column++)
            {
                var cell = Paragraph(cells[column], look);
                cell.MaxWidth = 320;
                if (header) cell.FontWeight = FontWeights.SemiBold;
                (cell.TextAlignment, cell.HorizontalAlignment) = table.Alignments[column] switch
                {
                    NoteAlignment.Center => (TextAlignment.Center, HorizontalAlignment.Center),
                    NoteAlignment.Trailing => (TextAlignment.Right, HorizontalAlignment.Right),
                    _ => (TextAlignment.Left, HorizontalAlignment.Left),
                };
                Grid.SetRow(cell, row);
                Grid.SetColumn(cell, column);
                grid.Children.Add(cell);
            }
            row++;
        }
    }

    private static Inline Inline(NoteRun note)
    {
        var run = new Run { Text = note.Text };
        if (note.Style.HasFlag(NoteStyle.Bold)) run.FontWeight = FontWeights.SemiBold;
        if (note.Style.HasFlag(NoteStyle.Italic)) run.FontStyle = Windows.UI.Text.FontStyle.Italic;
        if (note.Style.HasFlag(NoteStyle.Code)) run.FontFamily = Monospaced;
        if (note.Style.HasFlag(NoteStyle.Strikethrough)) run.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
        if (note.Link is { } link && Uri.TryCreate(link, UriKind.Absolute, out var uri))
        {
            var hyperlink = new Hyperlink { NavigateUri = uri };
            hyperlink.Inlines.Add(run);
            return hyperlink;
        }
        return run;
    }
}

/// <summary>Fills a TextBlock in XAML with notes as formatted lines (#43, #44): views:NotePreview.Notes="{x:Bind …}".</summary>
public static class NotePreview
{
    public static readonly DependencyProperty NotesProperty = DependencyProperty.RegisterAttached(
        "Notes", typeof(string), typeof(NotePreview), new PropertyMetadata(null, (target, args) =>
        {
            if (target is TextBlock block) NoteText.Fill(block.Inlines, args.NewValue as string);
        }));

    public static string? GetNotes(DependencyObject target) => (string?)target.GetValue(NotesProperty);

    public static void SetNotes(DependencyObject target, string? value) => target.SetValue(NotesProperty, value);
}
