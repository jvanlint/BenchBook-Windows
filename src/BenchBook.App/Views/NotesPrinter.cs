using BenchBook.Core.Library;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Printing;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Graphics.Printing;

namespace BenchBook.App.Views;

/// <summary>
/// Prints a note as the Preview draws it, not its Markdown (#45;
/// behaviour.md › Markdown in notes › Printing). The editor's header heads the
/// first page, then a line. Pages break between blocks and list items; a block
/// taller than a page is cut. Always in light colours. Windows' print dialog
/// gives the usual choices, Microsoft Print to PDF among them.
/// </summary>
internal static class NotesPrinter
{
    /// <summary>The least space left round the page, in DIPs (half an inch).</summary>
    private const double Margin = 48;

    // Kept alive until the print dialog has what it needs.
    private static PrintDocument? _document;

    /// <summary>Shows the print dialog for the window holding the XAML root. Gives an error to show, or null.</summary>
    public static async Task<string?> PrintAsync(XamlRoot root, string notes, string title, string? subtitle)
    {
        var window = (nint)Win32Interop.GetWindowFromWindowId(root.ContentIslandEnvironment.AppWindowId);
        var document = new PrintDocument();
        var source = document.DocumentSource;
        var pages = new List<UIElement>();
        document.Paginate += (_, args) =>
        {
            pages = Layout(notes, title, subtitle, args.PrintTaskOptions.GetPageDescription(0));
            document.SetPreviewPageCount(pages.Count, PreviewPageCountType.Final);
        };
        document.GetPreviewPage += (_, args) =>
        {
            if (args.PageNumber >= 1 && args.PageNumber <= pages.Count) document.SetPreviewPage(args.PageNumber, pages[args.PageNumber - 1]);
        };
        document.AddPages += (_, _) =>
        {
            foreach (var page in pages) document.AddPage(page);
            document.AddPagesComplete();
        };
        _document = document;

        void Requested(PrintManager sender, PrintTaskRequestedEventArgs args)
        {
            var task = args.Request.CreatePrintTask(title, request => request.SetSource(source));
            task.Completed += (_, _) => root.ContentIsland?.DispatcherQueue.TryEnqueue(() =>
            {
                if (_document == document) _document = null;
            });
        }

        try
        {
            var manager = PrintManagerInterop.GetForWindow(window);
            manager.PrintTaskRequested += Requested;
            try
            {
                await PrintManagerInterop.ShowPrintUIForWindowAsync(window);
            }
            finally
            {
                manager.PrintTaskRequested -= Requested;
            }
            return null;
        }
        catch (Exception e)
        {
            return $"BenchBook couldn't open printing ({e.Message}).";
        }
    }

    /// <summary>The pages, each a canvas the size of the paper.</summary>
    private static List<UIElement> Layout(string notes, string title, string? subtitle, PrintPageDescription description)
    {
        var paper = description.PageSize;
        var printable = description.ImageableRect;
        var left = Math.Max(printable.Left, Margin);
        var top = Math.Max(printable.Top, Margin);
        var right = Math.Min(printable.Right, paper.Width - Margin);
        var bottom = Math.Min(printable.Bottom, paper.Height - Margin);
        var width = Math.Max(right - left, 100);
        var pageHeight = Math.Max(bottom - top, 100);
        var palette = NotePalette.Paper();

        var header = Header(title, subtitle, palette);
        var headerHeight = Measured(header, width);
        var pieces = NoteText.Pieces(notes, palette);
        var sizes = pieces.Select(p => new PrintPagination.Piece(Measured(p.Make(), width), p.SpaceAbove)).ToList();
        var layout = PrintPagination.Pages(sizes, pageHeight, headerHeight + 14);

        var pages = new List<UIElement>();
        for (var number = 0; number < layout.Count; number++)
        {
            var page = new Canvas
            {
                Width = paper.Width, Height = paper.Height, RequestedTheme = ElementTheme.Light,
                Background = new SolidColorBrush(Microsoft.UI.Colors.White),
            };
            if (number == 0)
            {
                Canvas.SetLeft(header, left);
                Canvas.SetTop(header, top);
                page.Children.Add(header);
            }
            foreach (var placement in layout[number])
            {
                // The part of the piece on this page, clipped to it.
                var height = placement.VisibleBottom - placement.VisibleTop;
                var piece = pieces[placement.Piece].Make();
                piece.Width = width;
                Canvas.SetTop(piece, placement.Y - placement.VisibleTop);
                var slot = new Canvas { Width = width, Height = height, Clip = new RectangleGeometry { Rect = new Rect(0, 0, width, height) } };
                slot.Children.Add(piece);
                Canvas.SetLeft(slot, left);
                Canvas.SetTop(slot, top + placement.VisibleTop);
                page.Children.Add(slot);
            }
            pages.Add(page);
        }
        return pages;
    }

    private static double Measured(FrameworkElement element, double width)
    {
        element.Width = width;
        element.Measure(new Size(width, double.PositiveInfinity));
        return element.DesiredSize.Height;
    }

    /// <summary>What the notes belong to in large bold type, the kind of notes below it, and a line.</summary>
    private static StackPanel Header(string title, string? subtitle, NotePalette palette)
    {
        var header = new StackPanel { Spacing = 2 };
        header.Children.Add(new TextBlock { Text = title, FontSize = 26, FontWeight = FontWeights.Bold, Foreground = palette.Text, TextWrapping = TextWrapping.Wrap });
        if (subtitle is { Length: > 0 })
            header.Children.Add(new TextBlock { Text = subtitle, Foreground = palette.Secondary });
        header.Children.Add(new Rectangle { Height = 1, Fill = palette.Rule, Margin = new Thickness(0, 8, 0, 0) });
        return header;
    }
}
