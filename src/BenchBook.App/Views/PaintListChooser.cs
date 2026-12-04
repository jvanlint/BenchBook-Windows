using BenchBook.Core.Paints;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace BenchBook.App.Views;

/// <summary>
/// The website's paint lists, grouped by brand, with a tick box for each brand
/// and range (screens.md, "Add paint lists"). Used by Add Paint Lists… and the
/// welcome. Loads the lists itself; ticks are kept while it lives.
/// </summary>
internal sealed partial class PaintListChooser : UserControl
{
    private readonly StackPanel _brands = new() { Spacing = 2 };
    private readonly TextBlock _footer = new() { Foreground = Brush("TextFillColorSecondaryBrush") };
    private readonly ContentControl _body = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly ScrollViewer _scroller;
    private readonly HashSet<string> _ticked = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (CheckBox Box, PaintListBrand Brand)> _brandBoxes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CheckBox> _rangeBoxes = new(StringComparer.Ordinal);
    private List<PaintListBrand> _lists = [];
    private bool _updating;

    /// <summary>Raised when ranges are ticked or unticked.</summary>
    public event EventHandler? SelectionChanged;

    /// <param name="listHeight">The height of the scrolling list of brands.</param>
    public PaintListChooser(double listHeight)
    {
        _scroller = new ScrollViewer { Content = _brands, Height = listHeight, Padding = new Thickness(0, 0, 16, 0) };
        var root = new Grid { RowSpacing = 8 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(_body);
        Grid.SetRow(_footer, 1);
        root.Children.Add(_footer);
        Content = root;
        _ = LoadAsync();
    }

    /// <summary>The ticked ranges.</summary>
    public List<PaintListRange> Chosen => _lists.SelectMany(b => b.Ranges).Where(r => _ticked.Contains(r.Id)).ToList();

    /// <summary>How many paints the ticked ranges have, as the manifest counts them.</summary>
    public int ChosenPaints => Chosen.Sum(r => r.Paints);

    // MARK: Loading

    private async Task LoadAsync()
    {
        _footer.Visibility = Visibility.Collapsed;
        var loading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Height = _scroller.Height };
        loading.Children.Add(new ProgressRing { IsActive = true, Width = 20, Height = 20 });
        loading.Children.Add(new TextBlock { Text = "Loading paint lists…", VerticalAlignment = VerticalAlignment.Center });
        _body.Content = loading;
        try
        {
            _lists = await PaintLists.Load(App.PaintListsUrl, App.PaintListFetch);
        }
        catch (PaintListException error)
        {
            ShowFailure(error.Message);
            return;
        }
        Build();
    }

    private void ShowFailure(string reason)
    {
        var failure = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Height = _scroller.Height };
        failure.Children.Add(new TextBlock { Text = "Couldn't load the paint lists.", Style = ThemeStyle("BodyStrongTextBlockStyle"), HorizontalAlignment = HorizontalAlignment.Center });
        failure.Children.Add(new TextBlock { Text = reason, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Foreground = Brush("TextFillColorSecondaryBrush") });
        var again = new Button { Content = "Try Again", HorizontalAlignment = HorizontalAlignment.Center };
        again.Click += async (_, _) => await LoadAsync();
        failure.Children.Add(again);
        _body.Content = failure;
    }

    private void Build()
    {
        _brands.Children.Clear();
        _brandBoxes.Clear();
        _rangeBoxes.Clear();
        foreach (var brand in _lists)
        {
            var brandBox = new CheckBox { Content = Labelled(brand.Name, brand.Paints, strong: true) };
            brandBox.Click += (_, _) => TickBrand(brand);
            _brandBoxes[brand.Id] = (brandBox, brand);
            _brands.Children.Add(brandBox);
            foreach (var range in brand.Ranges)
            {
                var row = new Grid { ColumnSpacing = 12, Margin = new Thickness(28, 0, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var box = new CheckBox { Content = RangeLabel(range) };
                box.Click += (_, _) => TickRange(range, box.IsChecked == true);
                _rangeBoxes[range.Id] = box;
                row.Children.Add(box);
                var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                foreach (var hex in range.Swatches) strip.Children.Add(PaintSwatch.Make(hex, 12));
                Grid.SetColumn(strip, 1);
                row.Children.Add(strip);
                _brands.Children.Add(row);
            }
        }
        _body.Content = _lists.Count == 0
            ? new TextBlock { Text = "There are no paint lists to add yet.", Foreground = Brush("TextFillColorSecondaryBrush"), Height = _scroller.Height }
            : _scroller;
        // Ticks from before a reload are kept for ranges still listed.
        _ticked.IntersectWith(_lists.SelectMany(b => b.Ranges).Select(r => r.Id));
        _footer.Visibility = Visibility.Visible;
        Refresh();
    }

    // MARK: Ticking

    /// <summary>Ticking a brand ticks all its ranges; ticking it when they're all ticked unticks them.</summary>
    private void TickBrand(PaintListBrand brand)
    {
        var all = brand.Ranges.All(r => _ticked.Contains(r.Id));
        foreach (var range in brand.Ranges)
            if (all) _ticked.Remove(range.Id);
            else _ticked.Add(range.Id);
        Refresh();
    }

    private void TickRange(PaintListRange range, bool ticked)
    {
        if (ticked) _ticked.Add(range.Id);
        else _ticked.Remove(range.Id);
        Refresh();
    }

    private void Refresh()
    {
        if (_updating) return;
        _updating = true;
        foreach (var (box, brand) in _brandBoxes.Values)
        {
            var count = brand.Ranges.Count(r => _ticked.Contains(r.Id));
            // Mixed when only some of its ranges are ticked.
            box.IsChecked = count == 0 ? false : count == brand.Ranges.Count ? true : null;
        }
        foreach (var (id, box) in _rangeBoxes) box.IsChecked = _ticked.Contains(id);
        _updating = false;

        var chosen = Chosen;
        _footer.Text = chosen.Count == 0
            ? "Tick the ranges you use."
            : $"{Count(chosen.Sum(r => r.Paints), "paint", "paints")} in {Count(chosen.Count, "range", "ranges")}";
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    // MARK: Pieces

    private static StackPanel Labelled(string name, int paints, bool strong)
    {
        var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        label.Children.Add(new TextBlock { Text = name, Style = strong ? ThemeStyle("BodyStrongTextBlockStyle") : ThemeStyle("BodyTextBlockStyle") });
        label.Children.Add(new TextBlock { Text = Count(paints, "paint", "paints"), Foreground = Brush("TextFillColorSecondaryBrush") });
        return label;
    }

    private static StackPanel RangeLabel(PaintListRange range)
    {
        var label = Labelled(range.Name, range.Paints, strong: false);
        if (range.Type is { } type)
            label.Children.Insert(1, new TextBlock { Text = type.Shown, Foreground = Brush("TextFillColorSecondaryBrush") });
        return label;
    }

    private static string Count(int n, string one, string many) => $"{n:N0} {(n == 1 ? one : many)}";

    private static Style ThemeStyle(string key) => (Style)Application.Current.Resources[key];
    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];
}
