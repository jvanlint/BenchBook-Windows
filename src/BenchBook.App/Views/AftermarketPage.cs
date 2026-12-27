using System.Text;
using BenchBook.App.Services;
using BenchBook.Core.Kits;
using BenchBook.Core.Model;
using BenchBook.Core.Paints;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace BenchBook.App.Views;

/// <summary>The Aftermarket catalogue (screens.md, "Aftermarket catalogue", #119): one row per physical part.</summary>
internal sealed partial class AftermarketPage : Page
{
    /// <summary>A column: its key, heading, width, whether it sorts, and whether it can be hidden.</summary>
    private sealed record Column(string Key, string Title, string Width, bool Sorts = true, bool Hideable = true);

    private static readonly Column[] Columns =
    [
        new("picture", "Picture", "48", Sorts: false),
        new("brand", "Brand", "1*", Hideable: false),
        new("name", "Name", "1.6*", Hideable: false),
        new("notes", "Notes", "1*"),
        new("scale", "Scale", "60"),
        new("number", "Number", "80"),
        new("type", "Type", "110"),
        new("material", "Material", "90"),
        new("fits", "Fits", "1*"),
        new("status", "Status", "100"),
        new("rating", "Rating", "80"),
        new("project", "Project", "1*"),
        new("pricePaid", "Price Paid", "84"),
        new("forSale", "For Sale", "60"),
        new("salePrice", "Sale Price", "84"),
        new("link", "Link", "44", Sorts: false),
    ];

    private readonly AppServices _services;
    private readonly TextBlock _count = new() { Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"], VerticalAlignment = VerticalAlignment.Center };
    private readonly DropDownButton _brand = new();
    private readonly DropDownButton _type = new();
    private readonly DropDownButton _scale = new();
    private readonly DropDownButton _status = new();
    private readonly DropDownButton _show = new();
    private readonly ContentControl _header = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly ListView _list;
    private readonly ColumnLayout _layout;
    private readonly StackPanel _empty = new() { Spacing = 8, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 60, 0, 0) };

    private List<AftermarketItem> _items = [];
    private Dictionary<string, Project> _projects = [];
    private AftermarketFilter _filter = new();
    private string _sortKey = "brand";
    private bool _ascending = true;

    public AftermarketPage(AppServices services, string? selectId = null)
    {
        _services = services;
        _list = TableRows.List(FillRow);
        _layout = new ColumnLayout(services, "aftermarket", _list);
        _list.DoubleTapped += async (_, e) =>
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is AftermarketItem item) await Edit(item);
        };
        _list.ContextRequested += List_ContextRequested;
        _list.KeyDown += async (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Delete && Selected().Count > 0) { e.Handled = true; await Delete(Selected()); }
            else if (e.Key == Windows.System.VirtualKey.Enter && Selected().Count == 1) { e.Handled = true; await Edit(Selected()[0]); }
        };

        var import = new AppBarButton { Label = "Import CSV…", Icon = new FontIcon { Glyph = "\uE8B5" } };
        ToolTipService.SetToolTip(import, "Import parts from a Scalemates stash export or a BenchBook aftermarket file. Kits in the file go to Kits.");
        import.Click += async (_, _) => await Import();
        var export = new AppBarButton { Label = "Export CSV…", Icon = new FontIcon { Glyph = "\uEDE1" } };
        ToolTipService.SetToolTip(export, "Save the catalogue as a CSV file that BenchBook can import");
        export.Click += async (_, _) => await Export();
        var add = new AppBarButton { Label = "Add Part", Icon = new SymbolIcon(Symbol.Add) };
        ToolTipService.SetToolTip(add, "Add an aftermarket part to the catalogue");
        add.Click += async (_, _) => await Edit(null);
        var commands = new CommandBar { DefaultLabelPosition = CommandBarDefaultLabelPosition.Right, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        commands.PrimaryCommands.Add(import);
        commands.PrimaryCommands.Add(export);
        commands.PrimaryCommands.Add(add);

        var title = new Grid();
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        title.Children.Add(new TextBlock { Text = "Aftermarket", Style = (Style)Application.Current.Resources["TitleTextBlockStyle"] });
        Grid.SetColumn(commands, 1);
        title.Children.Add(commands);

        ToolTipService.SetToolTip(_brand, "Show one brand's parts");
        ToolTipService.SetToolTip(_type, "Show parts of one type");
        ToolTipService.SetToolTip(_scale, "Show parts in one scale");
        ToolTipService.SetToolTip(_status, "Show owned parts with one status");
        ToolTipService.SetToolTip(_show, "Show all parts, owned parts, parts you don't own yet, parts for sale, parts not in a project, or parts needed for a build");
        var filters = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var child in new UIElement[] { _brand, _type, _scale, _status, _show, _count }) filters.Children.Add(child);

        var root = new Grid { Padding = new Thickness(32, 20, 32, 12), RowSpacing = 10 };
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star) })
            root.RowDefinitions.Add(new RowDefinition { Height = height });
        root.Children.Add(title);
        Grid.SetRow(filters, 1);
        root.Children.Add(filters);
        // The header and list scroll sideways together when the window is too narrow (#40).
        var table = _layout.Scroller(_header, 10);
        Grid.SetRow(table, 2);
        Grid.SetRowSpan(table, 2);
        root.Children.Add(table);
        Grid.SetRow(_empty, 3);
        root.Children.Add(_empty);
        Content = root;
        Load(selectId);
    }

    // MARK: Loading

    private void Load(string? select = null)
    {
        (_items, var projects) = _services.WithStore(s => (s.AllAftermarketItems(), s.Projects()));
        _projects = projects.ToDictionary(p => p.Id, Ids.Comparer);
        Apply(select);
    }

    private void Changed(string? select = null)
    {
        Load(select);
        _services.NotifyLibraryChanged();
    }

    private Column[] Visible => Columns.Where(c => !c.Hideable || !_services.Settings.HiddenPartColumns.Contains(c.Key)).ToArray();

    /// <summary>Applies the filters and sort, and rebuilds the menus with their counts.</summary>
    private void Apply(string? select = null)
    {
        var brands = PaintFilterOption.For(_items.Select(i => i.Manufacturer));
        if (_filter.Brand is not null && brands.All(b => b.Key != _filter.Brand)) _filter = _filter with { Brand = null };
        var scales = PaintFilterOption.For(_items.Select(i => i.Scale ?? ""));
        if (_filter.Scale is not null && scales.All(b => b.Key != _filter.Scale)) _filter = _filter with { Scale = null };

        _brand.Content = Label("All Brands", brands, _filter.Brand);
        _brand.Flyout = FilterMenu("All Brands", brands, _filter.Brand, key => { _filter = _filter with { Brand = key }; Apply(); });
        _scale.Content = Label("All Scales", scales, _filter.Scale);
        _scale.Flyout = FilterMenu("All Scales", scales, _filter.Scale, key => { _filter = _filter with { Scale = key }; Apply(); });
        _scale.Visibility = scales.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Types in the menu's own order; a type this version doesn't know counts as Other.
        var types = AftermarketKinds.Types
            .Select(t => new PaintFilterOption(t, AftermarketKinds.TypeName(t), _items.Count(i => (AftermarketKinds.Types.Contains(i.Type) ? i.Type : "other") == t)))
            .Where(o => o.Count > 0 || o.Key == _filter.Type).ToList();
        _type.Content = Label("All Types", types, _filter.Type);
        _type.Flyout = FilterMenu("All Types", types, _filter.Type, key => { _filter = _filter with { Type = key }; Apply(); }, sortByName: false);

        // Status counts owned parts only.
        var statuses = KitStatus.All
            .Select(s => new PaintFilterOption(s, KitText.StatusName(s), _items.Count(i => i.Owned && KitText.Shown(i.Status) == s)))
            .Where(o => o.Count > 0 || o.Key == _filter.Status).ToList();
        _status.Content = _filter.Status is null ? "Any Status" : $"{KitText.StatusName(_filter.Status)} ({statuses.FirstOrDefault(o => o.Key == _filter.Status)?.Count ?? 0:N0})";
        _status.Flyout = FilterMenu("Any Status", statuses, _filter.Status, key => { _filter = _filter with { Status = key }; Apply(); }, sortByName: false);

        _show.Content = AftermarketFilter.OwnershipName(_filter.Ownership);
        var show = new MenuFlyout();
        foreach (var ownership in KitFilter.Ownerships)
        {
            var item = new RadioMenuFlyoutItem { Text = AftermarketFilter.OwnershipName(ownership), GroupName = "partShow", IsChecked = _filter.Ownership == ownership };
            item.Click += (_, _) => { _filter = _filter with { Ownership = ownership }; Apply(); };
            show.Items.Add(item);
            if (ownership == KitFilter.All) show.Items.Add(new MenuFlyoutSeparator());
        }
        _show.Flyout = show;

        var sorted = Sort(_items.Where(i => _filter.Includes(i, _projects))).ToList();
        _list.ItemsSource = sorted;

        // "42 parts · 3 not owned", or "8 of 42 parts · 3 not owned" while filtered.
        var notOwned = _items.Count(i => !i.Owned);
        var counted = _filter.IsActive ? $"{sorted.Count:N0} of {AftermarketKinds.Count(_items.Count)}" : AftermarketKinds.Count(_items.Count);
        _count.Text = notOwned > 0 ? $"{counted} · {notOwned:N0} not owned" : counted;

        var columns = Visible;
        var header = TableRows.Header(_layout.Widths(columns.Select(c => c.Key).ToArray(), columns.Select(c => c.Width).ToArray()),
            columns.Select(c => (c.Title, c.Sorts ? c.Key : null)).ToArray(),
            _sortKey, _ascending, key =>
            {
                _ascending = _sortKey != key || !_ascending;
                _sortKey = key;
                Apply();
            }, _layout);
        header.ContextRequested += Header_ContextRequested;
        _header.Content = header;

        ShowEmpty(sorted.Count == 0);
        if (select is not null && sorted.FirstOrDefault(i => Ids.Comparer.Equals(i.Id, select)) is { } chosen)
        {
            _list.SelectedItem = chosen;
            _list.ScrollIntoView(chosen);
        }
    }

    private static string Label(string all, List<PaintFilterOption> options, string? key) =>
        key is null ? all : options.FirstOrDefault(o => o.Key == key) is { } o ? $"{o.Name} ({o.Count:N0})" : all;

    private IEnumerable<AftermarketItem> Sort(IEnumerable<AftermarketItem> items)
    {
        var start = AftermarketKinds.Sorted(items);
        IComparer<string> natural = _ascending ? NaturalComparer.Instance : Comparer<string>.Create((a, b) => NaturalComparer.Instance.Compare(b, a));
        IOrderedEnumerable<AftermarketItem> Text(Func<AftermarketItem, string> key) => _ascending ? start.OrderBy(key, NaturalComparer.Instance) : start.OrderByDescending(key, NaturalComparer.Instance);
        // Empty values sort last whichever way: OrderBy keeps the default order for ties.
        IOrderedEnumerable<AftermarketItem> Optional(Func<AftermarketItem, string?> key) => start.OrderBy(i => string.IsNullOrEmpty(key(i))).ThenBy(i => key(i) ?? "", natural);
        IOrderedEnumerable<AftermarketItem> By<T>(Func<AftermarketItem, T> key) => _ascending ? start.OrderBy(key) : start.OrderByDescending(key);
        return _sortKey switch
        {
            "name" => Text(i => i.ProductName),
            "scale" => Optional(i => i.Scale),
            "number" => Optional(i => i.ProductNumber),
            "type" => Text(i => AftermarketKinds.TypeName(i.Type)),
            "material" => Optional(i => AftermarketKinds.MaterialName(i.Material)),
            "fits" => Optional(i => i.Fits),
            "notes" => Optional(i => TableRows.FirstLine(i.Notes)),
            "status" => By(AftermarketKinds.StatusSortKey),
            "rating" => start.OrderBy(i => AftermarketKinds.Stars(i) is null).ThenBy(i => _ascending ? AftermarketKinds.Stars(i) ?? 0 : -(AftermarketKinds.Stars(i) ?? 0)),
            "project" => Optional(ProjectName),
            "pricePaid" => start.OrderBy(i => i.PricePaid is null).ThenBy(i => _ascending ? i.PricePaid ?? 0 : -(i.PricePaid ?? 0)),
            "forSale" => By(i => i.ForSale ? 0 : 1),
            "salePrice" => start.OrderBy(i => i.SalePrice is null).ThenBy(i => _ascending ? i.SalePrice ?? 0 : -(i.SalePrice ?? 0)),
            "brand" when !_ascending => start.AsEnumerable().Reverse(),
            _ => start,
        };
    }

    private string? ProjectName(AftermarketItem item) => item.ProjectId is { } id && _projects.TryGetValue(id, out var project) ? project.Name : null;

    private static MenuFlyout FilterMenu(string allTitle, List<PaintFilterOption> options, string? current, Action<string?> choose, bool sortByName = true)
    {
        var menu = new MenuFlyout();
        var all = new RadioMenuFlyoutItem { Text = allTitle, GroupName = allTitle, IsChecked = current is null };
        all.Click += (_, _) => choose(null);
        menu.Items.Add(all);
        if (options.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var option in sortByName ? options : options.AsEnumerable())
        {
            var item = new RadioMenuFlyoutItem { Text = $"{option.Name} ({option.Count:N0})", GroupName = allTitle, IsChecked = current == option.Key };
            var key = option.Key;
            item.Click += (_, _) => choose(key);
            menu.Items.Add(item);
        }
        return menu;
    }

    /// <summary>Right-click a heading to hide columns, except Brand and Name.</summary>
    private void Header_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        args.Handled = true;
        var menu = new MenuFlyout();
        foreach (var column in Columns.Where(c => c.Hideable))
        {
            var item = new ToggleMenuFlyoutItem { Text = column.Title, IsChecked = !_services.Settings.HiddenPartColumns.Contains(column.Key) };
            item.Click += (_, _) =>
            {
                var hidden = _services.Settings.HiddenPartColumns;
                if (!hidden.Remove(column.Key)) hidden.Add(column.Key);
                _services.SaveSettings();
                Apply();
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(_layout.ResetItem());
        if (args.TryGetPosition(sender, out var point)) menu.ShowAt(sender, new FlyoutShowOptions { Position = point });
        else menu.ShowAt((FrameworkElement)sender);
    }

    private void ShowEmpty(bool empty)
    {
        _empty.Children.Clear();
        _empty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        _list.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        _header.Visibility = _list.Visibility;
        if (!empty) return;
        var (title, message) = _items.Count == 0
            ? ("No Aftermarket Parts", "Add the decals, resin, photo-etch and other parts in your stash, and the ones you want, or import a Scalemates stash export. Each set is its own entry, with its own status.")
            : ("No Matching Parts", "No parts match the chosen brand, type, scale, status and ownership.");
        _empty.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], HorizontalAlignment = HorizontalAlignment.Center });
        _empty.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        if (_items.Count == 0)
        {
            var add = new Button { Content = "Add Part" };
            add.Click += async (_, _) => await Edit(null);
            var import = new Button { Content = "Import CSV…" };
            import.Click += async (_, _) => await Import();
            buttons.Children.Add(add);
            buttons.Children.Add(import);
        }
        else
        {
            var showAll = new Button { Content = "Show All Parts" };
            showAll.Click += (_, _) => { _filter = new AftermarketFilter(); Apply(); };
            buttons.Children.Add(showAll);
        }
        _empty.Children.Add(buttons);
    }

    // MARK: Rows

    private void FillRow(Grid grid, object value)
    {
        var item = (AftermarketItem)value;
        grid.DataContext = item;
        var columns = Visible;
        TableRows.Columns(grid, _layout.Widths(columns.Select(c => c.Key).ToArray(), columns.Select(c => c.Width).ToArray()));
        for (var i = 0; i < columns.Length; i++)
            if (Cell(item, columns[i].Key) is { } cell) TableRows.Cell(grid, cell, i);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grid, $"{AftermarketKinds.DisplayName(item)}, {AftermarketKinds.StatusOrNotOwned(item)}");
    }

    private FrameworkElement? Cell(AftermarketItem item, string key)
    {
        switch (key)
        {
            case "picture": return KitViews.Picture(_services, item.ImageAssetId);
            case "brand": return TableRows.Text(item.Manufacturer);
            case "name":
                var name = TableRows.Text(item.ProductName);
                if (item.Notes is { } notes) ToolTipService.SetToolTip(name, notes);
                return name;
            case "notes": return TableRows.NotesCell(item.Notes);
            case "scale": return TableRows.Text(item.Scale ?? "", secondary: true);
            case "number": return TableRows.Text(item.ProductNumber ?? "", secondary: true);
            case "type": return TableRows.Text(AftermarketKinds.TypeName(item.Type), secondary: true);
            case "material": return TableRows.Text(AftermarketKinds.MaterialName(item.Material) ?? "", secondary: true);
            case "fits": return TableRows.Text(item.Fits ?? "", secondary: true);
            case "status":
                var status = TableRows.Text(AftermarketKinds.StatusOrNotOwned(item), secondary: !item.Owned);
                if (item.Owned) ToolTipService.SetToolTip(status, KitText.LongName(item.Status));
                return status;
            case "rating":
                var stars = TableRows.Text(AftermarketViews.Stars(item));
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(stars, AftermarketKinds.Stars(item) is { } n ? $"{n} {(n == 1 ? "star" : "stars")}" : "No rating");
                return stars;
            case "project":
                if (ProjectName(item) is not { } project) return null;
                var text = TableRows.Text(project, secondary: true);
                ToolTipService.SetToolTip(text, AftermarketKinds.IsNeeded(item, _projects) ? $"Needed for {project}" : project);
                return text;
            case "pricePaid": return TableRows.Text(item.PricePaid is { } paid ? KitPrice.Display(paid) : "");
            case "forSale":
                var box = new CheckBox { IsChecked = item.ForSale, MinWidth = 0, Padding = new Thickness(0) };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, $"For sale: {AftermarketKinds.DisplayName(item)}");
                box.Click += (_, _) => SetForSale([item], box.IsChecked == true);
                return box;
            case "salePrice": return TableRows.Text(item.SalePrice is { } sale ? KitPrice.Display(sale) : "", secondary: !item.ForSale);
            case "link": return AftermarketViews.LinkButton(item);
            default: return null;
        }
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
            var copy = new MenuFlyoutItem { Text = "Add Another Copy", Icon = new SymbolIcon(Symbol.Copy) };
            copy.Click += (_, _) =>
            {
                var added = _services.WithStore(s => AftermarketService.AddCopy(s, clicked));
                Changed(added.Id);
            };
            menu.Items.Add(copy);
            if (clicked.ProductUrl is { } url)
            {
                var open = new MenuFlyoutItem { Text = "Open Product Page", Icon = new SymbolIcon(Symbol.World) };
                open.Click += async (_, _) => await Opener.OpenLink(url);
                menu.Items.Add(open);
            }
            if (clicked.ProjectId is { } projectId)
            {
                var showProject = new MenuFlyoutItem { Text = "Show Project" };
                showProject.Click += (_, _) => _services.ShowAftermarket?.Invoke(projectId);
                menu.Items.Add(showProject);
            }
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(AftermarketViews.StatusMenu(_services, chosen, () => Changed()));
        if (chosen.Any(i => !i.Owned))
        {
            var own = new MenuFlyoutItem { Text = "Mark as Owned" };
            own.Click += (_, _) => SetOwned(chosen, true);
            menu.Items.Add(own);
        }
        if (chosen.Any(i => i.Owned))
        {
            var notOwn = new MenuFlyoutItem { Text = "Mark as Not Owned" };
            notOwn.Click += (_, _) => SetOwned(chosen, false);
            menu.Items.Add(notOwn);
        }
        if (chosen.Any(i => !i.ForSale))
        {
            var sale = new MenuFlyoutItem { Text = "Mark as For Sale" };
            sale.Click += (_, _) => SetForSale(chosen, true);
            menu.Items.Add(sale);
        }
        if (chosen.Any(i => i.ForSale))
        {
            var notSale = new MenuFlyoutItem { Text = "Mark as Not For Sale" };
            notSale.Click += (_, _) => SetForSale(chosen, false);
            menu.Items.Add(notSale);
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        var move = new MenuFlyoutSubItem { Text = "Move to Project" };
        foreach (var project in _projects.Values.OrderBy(p => p.Name, NaturalComparer.Instance))
        {
            var item = new MenuFlyoutItem { Text = project.Name };
            // The part's own project is dimmed.
            item.IsEnabled = !chosen.All(i => Ids.Comparer.Equals(i.ProjectId, project.Id));
            item.Click += (_, _) => { _services.WithStore(s => { AftermarketService.Add(s, chosen, project); return 0; }); Changed(); };
            move.Items.Add(item);
        }
        move.IsEnabled = _projects.Count > 0;
        menu.Items.Add(move);
        var inProjects = chosen.Where(i => i.ProjectId is not null).ToList();
        if (inProjects.Count > 0)
        {
            var remove = new MenuFlyoutItem { Text = inProjects.Count == 1 ? "Remove from Project" : $"Remove {inProjects.Count:N0} Parts from Projects" };
            remove.Click += (_, _) => { _services.WithStore(s => { AftermarketService.Remove(s, inProjects); return 0; }); Changed(); };
            menu.Items.Add(remove);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var delete = new MenuFlyoutItem { Text = chosen.Count == 1 ? "Delete Part…" : $"Delete {chosen.Count:N0} Parts…", Icon = new SymbolIcon(Symbol.Delete) };
        delete.Click += async (_, _) => await Delete(chosen);
        menu.Items.Add(delete);
        if (args.TryGetPosition(_list, out var point)) menu.ShowAt(_list, new FlyoutShowOptions { Position = point });
        else menu.ShowAt(element);
    }

    // MARK: Commands

    private void SetOwned(List<AftermarketItem> items, bool owned)
    {
        _services.WithStore(s => { AftermarketService.SetOwned(s, items, owned); return 0; });
        Changed();
    }

    private void SetForSale(List<AftermarketItem> items, bool forSale)
    {
        _services.WithStore(s => { AftermarketService.SetForSale(s, items, forSale); return 0; });
        Changed();
    }

    private async Task Edit(AftermarketItem? item)
    {
        if (await AftermarketViews.Edit(XamlRoot, _services, item) is { } saved) Changed(saved.Id);
    }

    private async Task Delete(List<AftermarketItem> items)
    {
        if (await AftermarketViews.Delete(XamlRoot, _services, items)) Changed();
    }

    private async Task Import()
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(App.MainWindow!.AppWindow.Id);
        picker.FileTypeFilter.Add(".csv");
        picker.FileTypeFilter.Add(".txt");
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;
        KitImportSummary summary;
        try
        {
            var text = await Task.Run(() => KitsPage.ReadText(file.Path));
            summary = await _services.WithStoreAsync(s => KitCsvImporter.Import(s, text));
        }
        catch (Exception error) when (error is KitImportException or IOException or UnauthorizedAccessException or SqliteException)
        {
            await ReferenceActions.Message(XamlRoot, "Couldn't Import Parts", error.Message);
            return;
        }
        Changed();
        await ReferenceActions.Message(XamlRoot, summary.Title, string.Join("\n", summary.Lines()));
    }

    private async Task Export()
    {
        var notes = new CheckBox { Content = "Include notes" };
        var panel = new StackPanel { Spacing = 12, MaxWidth = 460 };
        panel.Children.Add(new TextBlock { Text = AftermarketCsvExporter.ExportMessage(_items.Count), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(notes);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = "Export Aftermarket", Content = panel,
            PrimaryButtonText = "Export…", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(App.MainWindow!.AppWindow.Id)
        {
            SuggestedFileName = Path.GetFileNameWithoutExtension(AftermarketCsvExporter.FileName(DateTime.Now)),
            DefaultFileExtension = ".csv",
        };
        picker.FileTypeChoices.Add("CSV file", [".csv"]);
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        try
        {
            await File.WriteAllTextAsync(file.Path, AftermarketCsvExporter.Csv(_items, notes.IsChecked == true), new UTF8Encoding(false));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            await ReferenceActions.Message(XamlRoot, "Couldn't Export Aftermarket", error.Message);
        }
    }
}
