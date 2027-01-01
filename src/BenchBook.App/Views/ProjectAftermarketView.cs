using BenchBook.App.Services;
using BenchBook.Core.Model;
using BenchBook.Core.Paints;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace BenchBook.App.Views;

/// <summary>A project's Aftermarket tab (screens.md, "Aftermarket tab", #119): the parts this build uses, from the catalogue.</summary>
internal sealed partial class ProjectAftermarketView : UserControl, IWorkspaceStatus
{
    private static readonly string[] Widths = ["48", "2*", "1*", "1*", "60", "1*", "130", "44"];

    private readonly AppServices _services;
    private readonly Project _project;
    private List<AftermarketItem> _items = [];

    public event EventHandler? StatusChanged;

    /// <summary>"3 parts · 1 not owned · 2 selected" (#33).</summary>
    public List<StatusPart> StatusParts
    {
        get
        {
            var notOwned = _items.Count(i => !i.Owned);
            var parts = new List<StatusPart> { new(AftermarketKinds.Count(_items.Count)) };
            if (notOwned > 0) parts.Add(new StatusPart($"{notOwned:N0} not owned"));
            parts.AddRange(StatusText.Selected(_list.SelectedItems.Count));
            return parts;
        }
    }
    private readonly ListView _list;
    private readonly ColumnLayout _layout;
    private readonly FrameworkElement _header;
    private readonly StackPanel _top;
    private readonly StackPanel _empty = new() { Spacing = 10, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

    public ProjectAftermarketView(AppServices services, Project project)
    {
        _services = services;
        _project = project;
        _list = TableRows.List(FillRow);
        _layout = new ColumnLayout(services, "projectAftermarket", _list);
        _list.DoubleTapped += async (_, e) =>
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is AftermarketItem item) await Edit(item);
        };
        _list.ContextRequested += List_ContextRequested;
        _list.SelectionChanged += (_, _) => StatusChanged?.Invoke(this, EventArgs.Empty);
        // Delete removes from the project without asking; the parts stay in the catalogue.
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Delete && Selected().Count > 0) { e.Handled = true; Remove(Selected()); }
        };
        (string Title, string? SortKey)[] columns =
            [("Picture", null), ("Part", null), ("Type", null), ("Material", null), ("Scale", null), ("Fits", null), ("Status", null), ("Link", null)];
        _header = TableRows.Header(_layout.Widths(columns.Select(c => c.Title).ToArray(), Widths), columns, null, true, null, _layout);

        // The counts are in the status bar.
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _top = Buttons();
        Grid.SetColumn(_top, 1);
        top.Children.Add(_top);

        _empty.Children.Add(new TextBlock { Text = "No Aftermarket Parts", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], HorizontalAlignment = HorizontalAlignment.Center });
        _empty.Children.Add(new TextBlock
        {
            Text = "Choose the decals, resin, photo-etch and other parts for this build from your Aftermarket catalogue, or add a new one.",
            TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        });
        var emptyButtons = Buttons();
        emptyButtons.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.Children.Add(emptyButtons);

        var root = new Grid { RowSpacing = 8 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(top);
        // The header and list scroll sideways together when the window is too narrow (#40).
        var table = _layout.Scroller(_header, 8);
        Grid.SetRow(table, 1);
        Grid.SetRowSpan(table, 2);
        root.Children.Add(table);
        Grid.SetRow(_empty, 2);
        root.Children.Add(_empty);
        Content = root;
        Load();
    }

    private StackPanel Buttons()
    {
        var add = new Button { Content = "Add from Aftermarket…" };
        ToolTipService.SetToolTip(add, "Choose parts for this build from your Aftermarket catalogue");
        add.Click += async (_, _) => await AddFromAftermarket();
        var create = new Button { Content = "New Part…" };
        ToolTipService.SetToolTip(create, "Add a part to your catalogue and to this build");
        create.Click += async (_, _) => await Edit(null);
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { add, create } };
    }

    private Project Current => _services.WithStore(s => s.Project(_project.Id)) ?? _project;

    private void Load()
    {
        var items = AftermarketKinds.SortedInProject(_services.WithStore(s => s.AftermarketItems(_project.Id)));
        _list.ItemsSource = items;
        _items = items;
        StatusChanged?.Invoke(this, EventArgs.Empty);

        var empty = items.Count == 0;
        _empty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        _list.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        _header.Visibility = _list.Visibility;
        _top.Visibility = _list.Visibility;
    }

    private void Changed()
    {
        Load();
        _services.NotifyLibraryChanged();
    }

    private void FillRow(Grid grid, object value)
    {
        var item = (AftermarketItem)value;
        grid.DataContext = item;
        TableRows.Columns(grid, _layout.Current);
        TableRows.Cell(grid, KitViews.Picture(_services, item.ImageAssetId), 0);
        var name = TableRows.Cell(grid, TableRows.TwoLines(item.ProductName, AftermarketKinds.SecondaryLine(item)), 1);
        if (item.Notes is { } notes) ToolTipService.SetToolTip(name, BenchBook.Core.Library.MarkdownNotes.PlainText(notes));
        TableRows.Cell(grid, TableRows.Text(AftermarketKinds.TypeName(item.Type), secondary: true), 2);
        TableRows.Cell(grid, TableRows.Text(AftermarketKinds.MaterialName(item.Material) ?? "", secondary: true), 3);
        TableRows.Cell(grid, TableRows.Text(item.Scale ?? "", secondary: true), 4);
        TableRows.Cell(grid, TableRows.Text(item.Fits ?? "", secondary: true), 5);
        TableRows.Cell(grid, AftermarketViews.StatusCell(_services, item, Changed), 6);
        if (AftermarketViews.LinkButton(item) is { } link) TableRows.Cell(grid, link, 7);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grid, $"{AftermarketKinds.DisplayName(item)}, {AftermarketKinds.StatusOrNotOwned(item)}");
    }

    private List<AftermarketItem> Selected() => _list.SelectedItems.OfType<AftermarketItem>().ToList();

    private void List_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        var element = args.OriginalSource as FrameworkElement;
        while (element is not null && element.DataContext is not AftermarketItem) element = VisualTreeHelper.GetParent(element) as FrameworkElement;
        if (element?.DataContext is not AftermarketItem clicked) return;
        args.Handled = true;
        if (!_list.SelectedItems.Contains(clicked))
        {
            _list.SelectedItems.Clear();
            _list.SelectedItems.Add(clicked);
        }
        var chosen = Selected();
        var menu = new MenuFlyout();
        if (chosen.Count == 1)
        {
            var edit = new MenuFlyoutItem { Text = "Edit Part…", Icon = new SymbolIcon(Symbol.Edit) };
            edit.Click += async (_, _) => await Edit(clicked);
            menu.Items.Add(edit);
            var show = new MenuFlyoutItem { Text = "Show in Aftermarket" };
            show.Click += (_, _) => _services.ShowPart?.Invoke(clicked.Id);
            menu.Items.Add(show);
            if (clicked.ProductUrl is { } url)
            {
                var open = new MenuFlyoutItem { Text = "Open Product Page", Icon = new SymbolIcon(Symbol.World) };
                open.Click += async (_, _) => await Opener.OpenLink(url);
                menu.Items.Add(open);
            }
        }
        var notOwned = chosen.Where(i => !i.Owned).ToList();
        if (notOwned.Count > 0)
        {
            var own = new MenuFlyoutItem { Text = "Mark as Owned" };
            own.Click += (_, _) => { _services.WithStore(s => { AftermarketService.SetOwned(s, notOwned, true); return 0; }); Changed(); };
            menu.Items.Add(own);
        }
        if (chosen.Any(i => i.Owned)) menu.Items.Add(AftermarketViews.StatusMenu(_services, chosen, Changed));
        menu.Items.Add(new MenuFlyoutSeparator());
        var remove = new MenuFlyoutItem { Text = chosen.Count == 1 ? "Remove from Project" : $"Remove {chosen.Count:N0} Parts from Project" };
        remove.Click += (_, _) => Remove(chosen);
        menu.Items.Add(remove);
        if (args.TryGetPosition(_list, out var point)) menu.ShowAt(_list, new FlyoutShowOptions { Position = point });
        else menu.ShowAt(element);
    }

    /// <summary>Add from Aftermarket…: parts that aren't in a project, the project's scale first.</summary>
    public async Task AddFromAftermarket()
    {
        var scales = _services.WithStore(s => s.ProjectKits(_project.Id)).Select(k => k.Scale);
        var picker = new AftermarketPickerDialog(_services, _project.Name, scales) { XamlRoot = XamlRoot };
        var chosen = await picker.PickAsync();
        if (chosen.Count == 0) return;
        _services.WithStore(s => { AftermarketService.Add(s, chosen, Current); return 0; });
        Changed();
    }

    public Task AddPart() => Edit(null);

    private async Task Edit(AftermarketItem? item)
    {
        if (await AftermarketViews.Edit(XamlRoot, _services, item, item is null ? Current : null) is not null) Changed();
    }

    private void Remove(List<AftermarketItem> items)
    {
        _services.WithStore(s => { AftermarketService.Remove(s, items); return 0; });
        Changed();
    }
}
