using BenchBook.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace BenchBook.App.Views;

/// <summary>
/// Tables written in code: a virtualised list whose rows are built only when
/// they scroll into view, with column headers that sort.
/// </summary>
internal static class TableRows
{
    private const string RowTemplate =
        "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><Grid /></DataTemplate>";

    /// <summary>A list that calls <paramref name="fill"/> to build each visible row's cells.</summary>
    public static ListView List(Action<Grid, object> fill, ListViewSelectionMode selection = ListViewSelectionMode.Extended)
    {
        var list = new ListView
        {
            SelectionMode = selection,
            ItemTemplate = (DataTemplate)XamlReader.Load(RowTemplate),
        };
        list.ContainerContentChanging += (_, args) =>
        {
            if (args.InRecycleQueue || args.ItemContainer.ContentTemplateRoot is not Grid grid) return;
            grid.Children.Clear();
            grid.ColumnDefinitions.Clear();
            grid.Padding = new Thickness(0, 4, 0, 4);
            fill(grid, args.Item);
            args.Handled = true;
        };
        return list;
    }

    /// <summary>Columns in a row, from widths: a number is pixels, "2*" is a share of what's left, "Auto" fits its content.</summary>
    public static void Columns(Grid grid, params string[] widths)
    {
        grid.ColumnSpacing = 12;
        foreach (var width in widths) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Length(width) });
    }

    /// <summary>A width as Columns reads it.</summary>
    public static GridLength Length(string width) =>
        width == "Auto"
            ? GridLength.Auto
            : width.EndsWith('*')
                ? new GridLength(Share(width), GridUnitType.Star)
                : new GridLength(double.Parse(width, System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>"2*" is 2, "*" is 1; a fixed width is 0.</summary>
    internal static double Share(string width) =>
        !width.EndsWith('*') ? 0 : width.Length == 1 ? 1 : double.Parse(width[..^1], System.Globalization.CultureInfo.InvariantCulture);

    public static T Cell<T>(Grid grid, T element, int column) where T : FrameworkElement
    {
        Grid.SetColumn(element, column);
        element.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(element);
        return element;
    }

    public static TextBlock Text(string text, bool secondary = false)
    {
        var block = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis };
        // Only set when secondary: a null Foreground draws the text with no brush at all.
        if (secondary) block.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        return block;
    }

    /// <summary>
    /// The first non-empty line of some notes, with "…" when more lines follow,
    /// or "" for none (#40; the Mac's NotesCell.summary).
    /// </summary>
    public static string FirstLine(string? notes)
    {
        var lines = (notes ?? "").Split('\n', '\r').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        return lines.Count == 0 ? "" : lines.Count > 1 ? lines[0] + "…" : lines[0];
    }

    /// <summary>A Notes cell: the first line, cut off with "…", and the whole note as its tooltip (#40).</summary>
    public static TextBlock? NotesCell(string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes)) return null;
        var cell = Text(FirstLine(notes), secondary: true);
        ToolTipService.SetToolTip(cell, notes.Trim());
        return cell;
    }

    /// <summary>Two lines: the main text, and smaller secondary text under it.</summary>
    public static StackPanel TwoLines(string first, string second)
    {
        var panel = new StackPanel();
        panel.Children.Add(Text(first));
        if (second.Length > 0)
            panel.Children.Add(new TextBlock
            {
                Text = second,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        return panel;
    }

    /// <summary>
    /// A header row. Columns with a sort key get a button that sorts, showing an
    /// arrow when it's the current sort. With a <paramref name="layout"/>, the
    /// boundaries between titled columns can be dragged to resize them.
    /// </summary>
    public static Grid Header(string[] widths, (string Title, string? SortKey)[] columns, string? sortKey, bool ascending, Action<string>? sort, ColumnLayout? layout = null)
    {
        var grid = new Grid { Padding = new Thickness(12, 0, 12, 4) };
        Columns(grid, widths);
        for (var i = 0; i < columns.Length; i++)
        {
            var (title, key) = columns[i];
            var label = new TextBlock
            {
                Text = key is not null && key == sortKey ? $"{title} {(ascending ? "▲" : "▼")}" : title,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            };
            if (key is null || sort is null)
            {
                Cell(grid, label, i);
                continue;
            }
            var button = new Button
            {
                Content = label,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
            };
            ToolTipService.SetToolTip(button, $"Sort by {title}");
            button.Click += (_, _) => sort(key);
            Cell(grid, button, i);
        }
        layout?.Attach(grid, columns.Select(c => c.Title).ToArray());
        return grid;
    }
}

/// <summary>
/// Column widths the user can drag, as in File Explorer, remembered for each
/// table in Settings. The widest flexible column keeps taking up the space
/// that's left. When the window is too narrow for the columns, the table keeps
/// its minimum width and scrolls sideways (#40). Windows only.
/// </summary>
internal sealed class ColumnLayout(AppServices services, string table, ListView list)
{
    private const double MinWidth = 36;
    private const double MinFiller = 80;
    private const double MaxWidth = 1200;

    /// <summary>The narrowest a flexible column gets before the table scrolls sideways (#40).</summary>
    private const double MinFlexible = 110;
    /// <summary>The header's padding and the list rows' own margins, around the columns.</summary>
    private const double Chrome = 48;

    private ScrollViewer? _scroller;
    private Grid? _table;
    private string[] _keys = [];
    private string[] _defaults = [];
    private int _filler = -1;
    private Grid? _header;
    private (int Column, double Start, double Room, double Pointer, bool Moved)? _drag;

    /// <summary>Sets the columns shown, by key, with their usual widths, and returns the widths to use.</summary>
    public string[] Widths(string[] keys, string[] defaults)
    {
        _keys = keys;
        _defaults = defaults;
        var widest = defaults.Select(TableRows.Share).DefaultIfEmpty(0).Max();
        _filler = widest > 0 ? Array.FindIndex(defaults, d => TableRows.Share(d) == widest) : -1;
        Fit();
        return Current;
    }

    /// <summary>
    /// The narrowest the table can be: fixed and dragged columns at their width,
    /// and each flexible one at a readable minimum. A narrower window scrolls the
    /// table sideways rather than squeezing it (#40).
    /// </summary>
    public double MinimumWidth
    {
        get
        {
            var widths = Current;
            var columns = widths.Sum(w => TableRows.Share(w) > 0 ? MinFlexible : w == "Auto" ? MinFlexible : double.Parse(w, System.Globalization.CultureInfo.InvariantCulture));
            return columns + 12 * Math.Max(0, widths.Length - 1) + Chrome;
        }
    }

    /// <summary>
    /// The header above the list, in a scroller that moves them sideways together
    /// when the window is narrower than <see cref="MinimumWidth"/>. While the table
    /// fits, it fills the width, as before. Only the list scrolls up and down.
    /// </summary>
    public ScrollViewer Scroller(FrameworkElement header, double rowSpacing)
    {
        _table = new Grid { RowSpacing = rowSpacing };
        _table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _table.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _table.Children.Add(header);
        Grid.SetRow(list, 1);
        _table.Children.Add(list);
        _scroller = new ScrollViewer
        {
            Content = _table,
            HorizontalScrollMode = ScrollMode.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            ZoomMode = ZoomMode.Disabled,
        };
        _scroller.SizeChanged += (_, _) => Fit();
        return _scroller;
    }

    /// <summary>The table's width: the window's, or its minimum when that's wider.</summary>
    private void Fit()
    {
        if (_scroller is null || _table is null || _keys.Length == 0) return;
        var width = Math.Round(Math.Max(_scroller.ActualWidth, MinimumWidth));
        if (_table.Width != width) _table.Width = width;
    }

    /// <summary>The widths to use now: a dragged width in pixels, else the usual one. The filling column is never fixed.</summary>
    public string[] Current => _keys.Select((key, i) =>
        i != _filler && Saved?.TryGetValue(key, out var width) == true
            ? width.ToString("0", System.Globalization.CultureInfo.InvariantCulture)
            : _defaults[i]).ToArray();

    private Dictionary<string, double>? Saved => services.Settings.ColumnWidths.GetValueOrDefault(table);

    private Dictionary<string, double> SavedForWriting
    {
        get
        {
            if (Saved is { } saved) return saved;
            var created = new Dictionary<string, double>();
            services.Settings.ColumnWidths[table] = created;
            return created;
        }
    }

    /// <summary>Puts a drag handle at the right edge of each resizable column, and Reset Column Widths on right-click.</summary>
    public void Attach(Grid header, string[] titles)
    {
        _header = header;
        for (var i = 0; i < titles.Length; i++)
        {
            // Dragging the filling column's edge resizes the column after it, so the edge follows the pointer.
            var target = i == _filler ? i + 1 : i;
            if (target >= titles.Length || titles[target].Length == 0) continue;
            var handle = new ResizeHandle(this, i, target);
            Grid.SetColumn(handle, i);
            header.Children.Add(handle);
        }
        var menu = new MenuFlyout();
        menu.Opening += (_, _) => menu.Items[0].IsEnabled = Saved is { Count: > 0 };
        menu.Items.Add(ResetItem());
        header.ContextFlyout = menu;
    }

    /// <summary>Reset Column Widths, for a header that has its own right-click menu.</summary>
    public MenuFlyoutItem ResetItem()
    {
        var item = new MenuFlyoutItem { Text = "Reset Column Widths", IsEnabled = Saved is { Count: > 0 } };
        item.Click += (_, _) =>
        {
            services.Settings.ColumnWidths.Remove(table);
            services.SaveSettings();
            Apply();
        };
        return item;
    }

    private void Begin(int column, double pointer)
    {
        if (_header is null || _filler < 0) return;
        var defs = _header.ColumnDefinitions;
        // The table scrolls sideways once it's wider than the window, so a column can grow past it.
        var room = _scroller is not null ? MaxWidth : Math.Max(0, defs[_filler].ActualWidth - MinFiller);
        _drag = (column, defs[column].ActualWidth, room, pointer, false);
    }

    private void Move(int boundary, double pointer)
    {
        if (_drag is not { } drag || _header is null) return;
        if (!drag.Moved)
        {
            if (Math.Abs(pointer - drag.Pointer) < 2) return;
            // Flexible columns keep the width they have now, so only the filling column gives or takes.
            var defs = _header.ColumnDefinitions;
            var saved = SavedForWriting;
            for (var i = 0; i < _keys.Length && i < defs.Count; i++)
                if (i != _filler && TableRows.Share(_defaults[i]) > 0 && !saved.ContainsKey(_keys[i]))
                    saved[_keys[i]] = Math.Round(defs[i].ActualWidth);
            _drag = drag with { Moved = true };
        }
        var sign = drag.Column == boundary ? 1 : -1;
        var width = Math.Clamp(drag.Start + sign * (pointer - drag.Pointer), MinWidth, Math.Max(MinWidth, drag.Start + drag.Room));
        SavedForWriting[_keys[drag.Column]] = Math.Round(width);
        Apply();
    }

    private void End()
    {
        if (_drag is not { } drag) return;
        _drag = null;
        if (drag.Moved) services.SaveSettings();
    }

    /// <summary>Gives the header and every row on screen the current widths.</summary>
    private void Apply()
    {
        var widths = Current;
        void Set(Grid grid)
        {
            if (grid.ColumnDefinitions.Count != widths.Length) return;
            for (var i = 0; i < widths.Length; i++) grid.ColumnDefinitions[i].Width = TableRows.Length(widths[i]);
        }
        Fit();
        if (_header is not null) Set(_header);
        if (list.ItemsPanelRoot is { } panel)
            foreach (var row in panel.Children.OfType<ListViewItem>())
                if (row.ContentTemplateRoot is Grid grid) Set(grid);
    }

    /// <summary>The strip between two column titles: drag it to resize, as in File Explorer.</summary>
    private sealed partial class ResizeHandle : Grid
    {
        public ResizeHandle(ColumnLayout layout, int boundary, int column)
        {
            Width = 12;
            Margin = new Thickness(0, 0, -12, 0);
            HorizontalAlignment = HorizontalAlignment.Right;
            VerticalAlignment = VerticalAlignment.Stretch;
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.SizeWestEast);
            Children.Add(new Border
            {
                Width = 1, Margin = new Thickness(0, 2, 0, 2), HorizontalAlignment = HorizontalAlignment.Center,
                Background = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"],
            });
            ToolTipService.SetToolTip(this, "Drag to resize the column");
            PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
                layout.Begin(column, e.GetCurrentPoint(null).Position.X);
                CapturePointer(e.Pointer);
                e.Handled = true;
            };
            PointerMoved += (_, e) =>
            {
                layout.Move(boundary, e.GetCurrentPoint(null).Position.X);
                e.Handled = true;
            };
            PointerReleased += (_, e) =>
            {
                layout.End();
                ReleasePointerCapture(e.Pointer);
                e.Handled = true;
            };
            PointerCaptureLost += (_, _) => layout.End();
        }
    }
}
