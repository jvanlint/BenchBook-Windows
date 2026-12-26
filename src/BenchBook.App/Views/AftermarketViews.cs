using BenchBook.App.Services;
using BenchBook.Core.Kits;
using BenchBook.Core.Model;
using BenchBook.Core.Paints;
using BenchBook.Core.Search;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace BenchBook.App.Views;

/// <summary>Pieces the Aftermarket screen, a project's Aftermarket tab, the part picker and the shopping list share (#119).</summary>
internal static class AftermarketViews
{
    /// <summary>"★★★☆☆", or nothing for no rating.</summary>
    public static string Stars(AftermarketItem item) =>
        AftermarketKinds.Stars(item) is { } stars ? new string('★', stars) + new string('☆', 5 - stars) : "";

    /// <summary>The product page's host, for "Open www.hannants.co.uk".</summary>
    public static string? LinkHost(AftermarketItem item) =>
        Uri.TryCreate(item.ProductUrl, UriKind.Absolute, out var url) && url.Scheme is "http" or "https" ? url.Host : null;

    /// <summary>A small button that opens the product page, with the site as its tooltip.</summary>
    public static Button? LinkButton(AftermarketItem item)
    {
        if (item.ProductUrl is not { } link || LinkHost(item) is not { } host) return null;
        var button = new Button { Content = new FontIcon { Glyph = "\uE774", FontSize = 14 }, Padding = new Thickness(6) };
        ToolTipService.SetToolTip(button, $"Open {host}");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Open Product Page");
        button.Click += async (_, _) => await Opener.OpenLink(link);
        return button;
    }

    /// <summary>Status ▸ with BNIB, Opened, WIP and Built, for owned parts.</summary>
    public static MenuFlyoutSubItem StatusMenu(AppServices services, IReadOnlyList<AftermarketItem> items, Action changed)
    {
        var menu = new MenuFlyoutSubItem { Text = "Status" };
        var owned = items.Where(i => i.Owned).ToList();
        menu.IsEnabled = owned.Count > 0;
        foreach (var status in KitStatus.All)
        {
            var option = new RadioMenuFlyoutItem
            {
                Text = KitText.StatusName(status), GroupName = "partStatus",
                IsChecked = owned.Count > 0 && owned.All(i => KitText.Shown(i.Status) == status),
            };
            ToolTipService.SetToolTip(option, KitText.LongName(status));
            option.Click += (_, _) =>
            {
                services.WithStore(s => { AftermarketService.SetStatus(s, owned, status); return 0; });
                changed();
            };
            menu.Items.Add(option);
        }
        return menu;
    }

    /// <summary>A status menu in a row for an owned part, or "Not Owned".</summary>
    public static FrameworkElement StatusCell(AppServices services, AftermarketItem item, Action changed)
    {
        if (!item.Owned) return TableRows.Text("Not Owned", secondary: true);
        var box = new ComboBox { MinWidth = 110 };
        foreach (var status in KitStatus.All)
        {
            var option = new ComboBoxItem { Content = KitText.StatusName(status), Tag = status };
            ToolTipService.SetToolTip(option, KitText.LongName(status));
            box.Items.Add(option);
        }
        box.SelectedIndex = KitStatus.All.ToList().IndexOf(KitText.Shown(item.Status));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, $"Status of {AftermarketKinds.DisplayName(item)}");
        box.SelectionChanged += (_, _) =>
        {
            if ((box.SelectedItem as ComboBoxItem)?.Tag is not string status || status == KitText.Shown(item.Status)) return;
            services.WithStore(s => { AftermarketService.SetStatus(s, new[] { item }, status); return 0; });
            changed();
        };
        return box;
    }

    /// <summary>Opens the part editor. The part, if it was saved.</summary>
    public static async Task<AftermarketItem?> Edit(XamlRoot root, AppServices services, AftermarketItem? item, Project? project = null)
    {
        var dialog = new AftermarketEditorDialog(services, item, project) { XamlRoot = root };
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? dialog.Saved : null;
    }

    /// <summary>Asks, then deletes the parts and pictures nothing else uses. True if they were deleted.</summary>
    public static async Task<bool> Delete(XamlRoot root, AppServices services, IReadOnlyList<AftermarketItem> items)
    {
        if (items.Count == 0) return false;
        var (title, message) = AftermarketService.DeletionMessage(items);
        var confirm = new ContentDialog
        {
            XamlRoot = root, Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = "Delete", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return false;
        try
        {
            services.WithStore(s => { AftermarketService.Delete(s, services.Location, items.Select(i => i.Id).ToList()); return 0; });
        }
        catch (SqliteException error)
        {
            await ReferenceActions.Message(root, "Couldn't Delete", error.Message);
        }
        return true;
    }

    /// <summary>"Eduard · Seats · 1:48 · FE1234", leaving out empty parts.</summary>
    public static string Details(AftermarketItem item) =>
        string.Join(" · ", new[] { item.Manufacturer, AftermarketKinds.TypeName(item.Type), item.Scale ?? "", item.ProductNumber ?? "" }.Where(s => s.Length > 0));
}

/// <summary>
/// "Add Parts to F-16C" (screens.md, "Aftermarket tab"): parts that aren't in a
/// project, the project's scale first, each with a tick box. New Part… adds one
/// to the catalogue and ticks it.
/// </summary>
internal sealed class AftermarketPickerDialog : ContentDialog
{
    private static readonly string[] Widths = ["40", "1*", "90"];

    private readonly AppServices _services;
    private readonly HashSet<string> _scales;
    private readonly TextBox _search = new() { PlaceholderText = "Search brand, name, type, scale or fits" };
    private readonly ListView _list;
    private readonly StackPanel _empty = new() { Spacing = 6, Margin = new Thickness(0, 24, 0, 24) };
    private List<AftermarketItem> _items = [];

    /// <param name="projectScales">The project's kits' scales, which come first.</param>
    public AftermarketPickerDialog(AppServices services, string projectName, IEnumerable<string?> projectScales)
    {
        _services = services;
        _scales = projectScales.OfType<string>().Select(KitIdentity.ScaleKey).Where(s => s.Length > 0).ToHashSet(StringComparer.Ordinal);
        Title = $"Add Parts to {projectName}";
        PrimaryButtonText = "Add Part";
        SecondaryButtonText = "New Part…";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;
        IsPrimaryButtonEnabled = false;

        _list = TableRows.List(FillRow, ListViewSelectionMode.Multiple);
        _list.Height = 360;
        _list.SelectionChanged += (_, _) => UpdateButton();
        _search.TextChanged += (_, _) => Filter();
        PrimaryButtonClick += (_, _) => Chosen = _list.SelectedItems.OfType<AftermarketItem>().ToList();

        var panel = new StackPanel { Spacing = 10, MinWidth = 480 };
        panel.Children.Add(_search);
        panel.Children.Add(_list);
        panel.Children.Add(_empty);
        Content = panel;
        Opened += (_, _) => _search.Focus(FocusState.Programmatic);
        Load();
    }

    public List<AftermarketItem> Chosen { get; private set; } = [];

    private void Load()
    {
        _items = AftermarketKinds.Sorted(_services.WithStore(s => s.AllAftermarketItems()).Where(i => i.ProjectId is null))
            .OrderBy(i => _scales.Contains(KitIdentity.ScaleKey(i.Scale)) ? 0 : 1)
            .ToList();
        Filter();
    }

    private void Filter()
    {
        var selected = _list.SelectedItems.OfType<AftermarketItem>().Select(i => i.Id).ToHashSet(Ids.Comparer);
        var query = new SearchQuery(_search.Text);
        var visible = _items.Where(i => query.Words.Count == 0
            || query.MatchesEveryWord(new[] { i.Manufacturer, i.ProductName, AftermarketKinds.TypeName(i.Type), i.Scale, i.Fits, i.ProductNumber }
                .OfType<string>().Where(t => t.Length > 0).Select(SearchField.Of).ToList())).ToList();
        _list.ItemsSource = visible;
        foreach (var item in visible.Where(i => selected.Contains(i.Id))) _list.SelectedItems.Add(item);

        _empty.Children.Clear();
        var empty = visible.Count == 0;
        _empty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        _list.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (empty)
        {
            var (title, message) = _items.Count == 0
                ? ("No Parts to Add", "Every part in your catalogue is already in a project. Add a new one here, or import your stash from Aftermarket in the sidebar.")
                : ("No Matching Parts", $"No part that isn't already in a project matches “{_search.Text.Trim()}”.");
            _empty.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
            _empty.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] });
        }
        UpdateButton();
    }

    private void UpdateButton()
    {
        var count = _list.SelectedItems.Count;
        IsPrimaryButtonEnabled = count > 0;
        PrimaryButtonText = count > 1 ? $"Add {count:N0} Parts" : "Add Part";
    }

    private void FillRow(Grid grid, object value)
    {
        var item = (AftermarketItem)value;
        grid.DataContext = item;
        TableRows.Columns(grid, Widths);
        TableRows.Cell(grid, KitViews.Picture(_services, item.ImageAssetId, 36), 0);
        TableRows.Cell(grid, TableRows.TwoLines(item.ProductName, AftermarketViews.Details(item)), 1);
        TableRows.Cell(grid, TableRows.Text(AftermarketKinds.StatusOrNotOwned(item), secondary: true), 2);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grid, $"{AftermarketKinds.DisplayName(item)}, {AftermarketKinds.StatusOrNotOwned(item)}");
    }

    /// <summary>
    /// Shows the picker until the user adds parts or cancels. New Part… closes it
    /// (only one dialog can be open), opens the editor, then shows the picker
    /// again with the new part ticked.
    /// </summary>
    public async Task<List<AftermarketItem>> PickAsync()
    {
        var root = XamlRoot;
        while (true)
        {
            var result = await ShowAsync();
            if (result == ContentDialogResult.Primary) return Chosen;
            if (result != ContentDialogResult.Secondary) return [];
            var ticked = _list.SelectedItems.OfType<AftermarketItem>().Select(i => i.Id).ToHashSet(Ids.Comparer);
            if (await AftermarketViews.Edit(root, _services, null) is { } saved) ticked.Add(saved.Id);
            Load();
            foreach (var item in ((IEnumerable<AftermarketItem>)_list.ItemsSource).Where(i => ticked.Contains(i.Id))) _list.SelectedItems.Add(item);
            UpdateButton();
        }
    }
}
