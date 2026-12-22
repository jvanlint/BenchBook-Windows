using BenchBook.App.Services;
using BenchBook.Core.Model;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace BenchBook.App.Views;

/// <summary>One part of a status line, such as "25 references". "To buy" is orange, as it's what the Shopping List is for.</summary>
internal sealed record StatusPart(string Text, bool ToBuy = false);

/// <summary>Words for status lines.</summary>
internal static class StatusText
{
    /// <summary>"1 kit" or "2 kits".</summary>
    public static StatusPart Count(int count, string one, string many) => new($"{count:N0} {(count == 1 ? one : many)}");

    /// <summary>"3 selected", or nothing for no selection.</summary>
    public static List<StatusPart> Selected(int count) => count > 0 ? [new StatusPart($"{count:N0} selected")] : [];
}

/// <summary>A project tab that shows its counts in the status bar (#33, Mac #105).</summary>
internal interface IWorkspaceStatus
{
    /// <summary>What the tab shows, such as "25 references" and "3 selected".</summary>
    List<StatusPart> StatusParts { get; }

    /// <summary>Raised when the counts or the selection change.</summary>
    event EventHandler? StatusChanged;

    /// <summary>The gallery whose thumbnail size the slider sets ("references", "buildPhotos"), or null for none.</summary>
    string? TileSizeKey => null;

    /// <summary>False while the gallery is empty, so there's nothing to size.</summary>
    bool HasTiles => false;

    /// <summary>Shows the tiles at this size.</summary>
    void SetTileSize(double size) { }

    /// <summary>Called after the bar shows the "to buy" part, with its element, or null when there's none, so a tip can point at it.</summary>
    void ToBuyShown(FrameworkElement? element) { }
}

/// <summary>
/// The width of gallery tiles, from the status bar's slider (GalleryTileSize in
/// WorkspaceStatusBar.swift). Each gallery keeps its own, on this PC.
/// </summary>
internal static class GalleryTileSize
{
    public const double Smallest = 140;
    public const double Largest = 240;
    public const double Standard = 180;
    /// <summary>Each column grows up to this much wider than the chosen size, to fill the row.</summary>
    public const double Stretch = 1.45;
    /// <summary>The space a GridViewItem keeps around its tile.</summary>
    private const double ContainerMargin = 4;
    /// <summary>Room left for the vertical scroll bar.</summary>
    private const double ScrollBarRoom = 16;

    public static double Saved(AppServices services, string key) =>
        services.Settings.TileSizes.TryGetValue(key, out var size) ? Math.Clamp(size, Smallest, Largest) : Standard;

    public static void Save(AppServices services, string key, double size)
    {
        services.Settings.TileSizes[key] = Math.Round(Math.Clamp(size, Smallest, Largest));
        services.SaveSettings();
    }

    /// <summary>The picture's height in a tile of this size: 140 at the standard size.</summary>
    public static double PictureHeight(double size) => Math.Round(size * 140 / Standard);

    /// <summary>
    /// Sizes the grid's tiles: as many columns of at least <paramref name="size"/>
    /// as fit, each stretched to fill the row, but no more than 1.45 times as wide.
    /// <paramref name="textHeight"/> is the tile's height below its picture.
    /// </summary>
    public static void Apply(GridView gallery, double size, double textHeight)
    {
        if (gallery.ItemsPanelRoot is not ItemsWrapGrid panel) return;
        var available = gallery.ActualWidth - gallery.Padding.Left - gallery.Padding.Right - ScrollBarRoom;
        var slot = size + ContainerMargin;
        if (available > slot)
        {
            var columns = Math.Max(1, Math.Floor(available / slot));
            slot = Math.Min(Math.Floor(available / columns), size * Stretch + ContainerMargin);
        }
        panel.ItemWidth = slot;
        panel.ItemHeight = PictureHeight(size) + textHeight + ContainerMargin;
    }
}

/// <summary>
/// The slim bar along the bottom of a project's tabs (screens.md, "Status bar"),
/// as in File Explorer. On the left, what the tab shows; while link details are
/// being fetched for the project, that instead. On References and Build Photos,
/// a thumbnail size slider on the right. Only information goes here.
/// </summary>
internal sealed partial class WorkspaceStatusBar : UserControl
{
    private readonly AppServices _services;
    private readonly string _projectId;
    private readonly StackPanel _parts = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly ProgressRing _spinner = new() { Width = 12, Height = 12, MinWidth = 12, MinHeight = 12, IsActive = false, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _slider = new()
    {
        Minimum = GalleryTileSize.Smallest, Maximum = GalleryTileSize.Largest, StepFrequency = 1, Width = 120,
        IsThumbToolTipEnabled = false, VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly StackPanel _sizer = new() { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    private IWorkspaceStatus? _source;
    private bool _settingSlider;
    private int _fetching;

    public WorkspaceStatusBar(AppServices services, string projectId)
    {
        _services = services;
        _projectId = projectId;
        Height = 28;
        IsTabStop = false;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, "Status");

        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(_spinner);
        left.Children.Add(_parts);

        _sizer.Children.Add(PhotoIcon(10));
        _sizer.Children.Add(_slider);
        _sizer.Children.Add(PhotoIcon(14));
        ToolTipService.SetToolTip(_sizer, "Thumbnail Size");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_slider, "Thumbnail Size");
        _slider.ValueChanged += (_, e) =>
        {
            if (_settingSlider || _source?.TileSizeKey is not { } key) return;
            _source.SetTileSize(e.NewValue);
            GalleryTileSize.Save(_services, key, e.NewValue);
        };

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(left);
        Grid.SetColumn(_sizer, 1);
        grid.Children.Add(_sizer);
        Content = new Border
        {
            Background = Brush("LayerFillColorDefaultBrush"),
            BorderBrush = Brush("DividerStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 0, 12, 0),
            Child = grid,
        };

        Loaded += (_, _) =>
        {
            _services.FetchingChanged -= FetchingChanged;
            _services.FetchingChanged += FetchingChanged;
            FetchingChanged(null, EventArgs.Empty);
        };
        Unloaded += (_, _) => _services.FetchingChanged -= FetchingChanged;
    }

    /// <summary>Shows this tab's status, and follows it as it changes.</summary>
    public void Show(IWorkspaceStatus? source)
    {
        if (_source is not null) _source.StatusChanged -= SourceChanged;
        _source = source;
        if (_source is not null)
        {
            _source.StatusChanged += SourceChanged;
            if (_source.TileSizeKey is { } key)
            {
                var size = GalleryTileSize.Saved(_services, key);
                _settingSlider = true;
                _slider.Value = size;
                _settingSlider = false;
                _source.SetTileSize(size);
            }
        }
        Update();
    }

    private void SourceChanged(object? sender, EventArgs e) => Update();

    private void FetchingChanged(object? sender, EventArgs e)
    {
        var ids = _services.FetchingIds;
        var count = 0;
        if (ids.Count > 0)
        {
            var mine = _services.WithStore(s => s.ProjectReferenceIds(_projectId));
            count = ids.Count(mine.Contains);
        }
        if (count == _fetching) return;
        _fetching = count;
        Update();
    }

    private void Update()
    {
        _parts.Children.Clear();
        FrameworkElement? toBuy = null;
        if (_fetching > 0)
        {
            _spinner.Visibility = Visibility.Visible;
            _spinner.IsActive = true;
            _parts.Children.Add(Text(_fetching == 1 ? "Fetching 1 preview…" : $"Fetching {_fetching:N0} previews…", null));
        }
        else
        {
            _spinner.IsActive = false;
            _spinner.Visibility = Visibility.Collapsed;
            var parts = _source?.StatusParts ?? [];
            for (var i = 0; i < parts.Count; i++)
            {
                if (i > 0) _parts.Children.Add(Text(" · ", null));
                var orange = parts[i].ToBuy ? new SolidColorBrush(NamedColors.Color("orange")!.Value) : null;
                var text = Text(parts[i].Text, orange);
                if (parts[i].ToBuy) toBuy = text;
                _parts.Children.Add(text);
            }
        }
        _sizer.Visibility = _source is { TileSizeKey: not null, HasTiles: true } ? Visibility.Visible : Visibility.Collapsed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_parts, string.Concat(_parts.Children.OfType<TextBlock>().Select(t => t.Text)));
        _source?.ToBuyShown(toBuy);
    }

    private static TextBlock Text(string text, Brush? foreground) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        Foreground = foreground ?? Brush("TextFillColorSecondaryBrush"),
        VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.NoWrap,
    };

    private static FontIcon PhotoIcon(double size) =>
        new() { Glyph = "\uE91B", FontSize = size, Foreground = Brush("TextFillColorSecondaryBrush"), VerticalAlignment = VerticalAlignment.Center };

    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];
}
