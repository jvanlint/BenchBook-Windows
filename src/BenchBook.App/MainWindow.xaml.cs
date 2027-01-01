using BenchBook.App.Services;
using BenchBook.App.Views;
using BenchBook.Core.Backup;
using BenchBook.Core.Capture;
using BenchBook.Core.Model;
using BenchBook.Core.Projects;
using BenchBook.Core.Search;
using BenchBook.Core.Store;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;

namespace BenchBook.App;

public sealed partial class MainWindow : Window
{
    private readonly AppServices _services;
    private RestoreOutcome? _outcome;

    /// <summary>What the last update left, reported once the window shows.</summary>
    public BenchBook.Core.Updates.UpdateResult? Updated { get; set; }
    private List<Project> _projects = [];
    private ILookup<string, Kit> _kits = Array.Empty<Kit>().ToLookup(k => k.Id);
    private bool _rebuilding;
    private bool _showAllTags;
    private bool _sidebarStale;
    private string? _paintToShow;
    private LibrarySearch? _searchIndex;
    private SearchPage? _searchPage;
    private readonly List<Tag> _searchTags = [];

    /// <summary>A tag offered as a search token while typing.</summary>
    private sealed record TagSuggestion(Tag Tag)
    {
        public override string ToString() => $"Tag: {Tag.Name}";
    }
    private readonly AutoSuggestBox _search = new() { PlaceholderText = "Search everything", QueryIcon = new SymbolIcon(Symbol.Find) };
    private readonly List<object> _tagItems = [];
    private const int CollapsedTagCount = 10;

    /// <summary>A tag in the sidebar.</summary>
    private sealed record TagItem(string Id);

    public MainWindow(AppServices services, RestoreOutcome? outcome)
    {
        _services = services;
        _outcome = outcome;
        InitializeComponent();
        // Opens at the size and place it had when it was last closed.
        Viewers.WindowFrames.Restore(this, services, "main", 1200, 800);
        Closed += (_, _) => Viewers.WindowFrames.Save(this, services, "main");
        AppWindow.SetIcon(App.IconPath);
        BuildSidebar(select: null);
        // Tag counts change as references are tagged, so the Tags section follows the library.
        services.LibraryChanged += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            _searchIndex = null;
            // A project photo may have changed. Loading it doesn't move the focus.
            _ = LoadRowPhotosAsync();
            // Rebuilding the sidebar moves the focus, which would bring this window in front of a viewer.
            if (!_services.MainWindowActive) { _sidebarStale = true; return; }
            ReorderProjects();
            UpdateTags();
            UpdateShoppingCount();
        });
        Activated += (_, e) =>
        {
            var active = e.WindowActivationState != WindowActivationState.Deactivated;
            if (active && _sidebarStale)
            {
                _sidebarStale = false;
                ReorderProjects();
                UpdateTags();
                UpdateShoppingCount();
            }
            _services.SetMainWindowActive(active);
            // A share that arrived while the inbox couldn't be watched is picked up here.
            if (active) App.Inbox?.Import();
        };
        services.ShowProject = ShowProject;
        services.ShowPaint = id => { EndSearch(); ShowPaint(id); };
        services.ShowAftermarket = projectId =>
        {
            ShowProject(projectId);
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (ContentFrame.Content is ProjectPage page) page.ShowAftermarket();
            });
        };
        services.ShowChecklist = projectId =>
        {
            // Whether the panel shows is one setting, so it's open for the project when its page loads.
            _services.Settings.ShowsChecklist = true;
            _services.SaveSettings();
            ShowProject(projectId);
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (ContentFrame.Content is ProjectPage page) page.ShowChecklist(true);
            });
        };
        services.ShowBuildPhoto = (projectId, photoId) =>
        {
            ShowProject(projectId);
            // Once the project's page is showing.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (ContentFrame.Content is ProjectPage page) page.RevealBuildPhoto(photoId);
            });
        };
        services.ShowKit = ShowKit;
        services.ShowPart = ShowPart;
        services.ShowWelcome = ShowWelcome;
        services.NewProjectFromKit = kit => _ = NewProject(kit.Name, new[] { kit });

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_search, "Search everything");
        _search.TextChanged += Search_TextChanged;
        _search.UpdateTextOnSelect = false;
        _search.QuerySubmitted += (_, args) =>
        {
            if (args.ChosenSuggestion is TagSuggestion suggestion) AddSearchTag(suggestion.Tag);
            else ShowSearch();
        };
        Navigation.AutoSuggestBox = _search;
        var find = new KeyboardAccelerator { Modifiers = Windows.System.VirtualKeyModifiers.Control, Key = Windows.System.VirtualKey.F };
        find.Invoked += (_, args) =>
        {
            args.Handled = true;
            _search.Focus(FocusState.Keyboard);
        };
        Navigation.KeyboardAccelerators.Add(find);
    }

    private string? StatusFilter => _services.Settings.ProjectStatusFilter;

    // MARK: Sidebar

    /// <summary>Lists the projects, filtered by status, then the library. Selects the given project if it's shown.</summary>
    private void BuildSidebar(string? select)
    {
        _projects = _services.WithStore(s => s.Projects());
        _kits = Words.KitsByProject(_services);
        _projects = BenchBook.Core.Projects.ProjectSort.Sorted(_projects, _services.Settings.ProjectSort);
        // Favourites have their own section, whatever the status filter, and aren't listed again under Projects (#32).
        var favourites = _projects.Where(p => p.IsFavorite).ToList();
        var visible = _projects.Where(p => !p.IsFavorite && (StatusFilter is null || (p.Status ?? ProjectStatus.Researching) == StatusFilter)).ToList();

        _rebuilding = true;
        Navigation.MenuItems.Clear();
        _rowPhotos.Clear();

        NavigationViewItem? selected = null;
        void AddProjects(IEnumerable<Project> projects)
        {
            foreach (var project in projects)
            {
                var item = ProjectItem(project);
                if (select is not null && Ids.Comparer.Equals(project.Id, select)) selected = item;
                Navigation.MenuItems.Add(item);
            }
        }

        if (favourites.Count == 0)
        {
            // A NavigationViewItemHeader shows only text, so the title and its buttons sit in the pane's header row.
            Navigation.PaneHeader = ProjectsHeader();
        }
        else
        {
            // Favourites come first, so the Projects title and its buttons go in the list, below them.
            Navigation.PaneHeader = null;
            Navigation.MenuItems.Add(new NavigationViewItemHeader { Content = "Favourites" });
            AddProjects(favourites);
            Navigation.MenuItems.Add(HeaderItem(ProjectsHeader()));
        }
        AddProjects(visible);
        // Only when no project has the status: favourites with it are under Favourites.
        if (visible.Count == 0 && _projects.Count > 0 && StatusFilter is not null
            && !_projects.Any(p => (p.Status ?? ProjectStatus.Researching) == StatusFilter))
            Navigation.MenuItems.Add(NoMatchingProjects());

        Navigation.MenuItems.Add(new NavigationViewItemHeader { Content = "Library" });
        Navigation.MenuItems.Add(Item("Kits", "\uE7B8", "kits"));
        Navigation.MenuItems.Add(Item("Aftermarket", "\uEA86", "aftermarket"));
        Navigation.MenuItems.Add(Item("Paints", "\uE790", "paints"));
        Navigation.MenuItems.Add(Item("Shopping List", "\uE7BF", "shopping"));
        Navigation.MenuItems.Add(Item("Tags", "\uE8EC", "tags"));
        _tagItems.Clear();
        AddTagItems();
        UpdateShoppingCount();
        _rebuilding = false;
        _ = LoadRowPhotosAsync();

        if (selected is not null) Navigation.SelectedItem = selected;
        else if (Navigation.SelectedItem is null || !ReferenceEquals(Navigation.SelectedItem, Navigation.SettingsItem))
            ShowStart();
    }

    /// <summary>"Projects" or "Projects · In Progress", with the status filter and New Project.</summary>
    private Grid ProjectsHeader()
    {
        var grid = new Grid { ColumnSpacing = 2, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var title = new TextBlock
        {
            Text = StatusFilter is null ? "Projects" : $"Projects · {Words.StatusName(StatusFilter)}",
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(4, 0, 0, 0),
        };
        grid.Children.Add(title);

        var menu = new MenuFlyout();
        var all = new RadioMenuFlyoutItem { Text = $"All Projects ({_projects.Count})", GroupName = "status", IsChecked = StatusFilter is null };
        all.Click += (_, _) => SetStatusFilter(null);
        menu.Items.Add(all);
        menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var status in ProjectStatus.All)
        {
            var count = _projects.Count(p => (p.Status ?? ProjectStatus.Researching) == status);
            var option = new RadioMenuFlyoutItem
            {
                Text = $"{Words.StatusName(status)} ({count})",
                GroupName = "status",
                IsChecked = StatusFilter == status,
            };
            option.Click += (_, _) => SetStatusFilter(status);
            menu.Items.Add(option);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var sortBy = new MenuFlyoutSubItem { Text = "Sort By" };
        foreach (var sort in BenchBook.Core.Projects.ProjectSort.All)
        {
            var option = new RadioMenuFlyoutItem
            {
                Text = BenchBook.Core.Projects.ProjectSort.Shown(sort),
                GroupName = "sort",
                IsChecked = _services.Settings.ProjectSort == sort,
            };
            option.Click += (_, _) => SetProjectSort(sort);
            sortBy.Items.Add(option);
        }
        menu.Items.Add(sortBy);
        var filter = SmallButton(StatusFilter is null ? "\uE71C" : "\uE16E", "Show projects by status, or sort them");
        AutomationName(filter, "Filter Projects by Status");
        filter.Flyout = menu;
        Grid.SetColumn(filter, 1);
        grid.Children.Add(filter);

        // Adding a project: a new one, or one exported from BenchBook on a Mac or a PC.
        var addMenu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        var newProject = new MenuFlyoutItem { Text = "New Project", Icon = new FontIcon { Glyph = "\uE710" }, KeyboardAcceleratorTextOverride = "Ctrl+N" };
        newProject.Click += async (_, _) => await NewProject();
        addMenu.Items.Add(newProject);
        var import = new MenuFlyoutItem { Text = "Import Project…", Icon = new FontIcon { Glyph = "\uE8B5" } };
        import.Click += async (_, _) => await ImportProject();
        addMenu.Items.Add(import);
        var add = SmallButton("\uE710", "New Project (Ctrl+N) or Import Project");
        AutomationName(add, "Add Project");
        add.Flyout = addMenu;
        Grid.SetColumn(add, 2);
        grid.Children.Add(add);
        return grid;
    }

    /// <summary>
    /// The status as a small tag: its name in the status colour on a light tint of it.
    /// Made from markup so the colours follow light, dark and high contrast as they change.
    /// </summary>
    private static FrameworkElement StatusTag(string? status)
    {
        var key = status switch
        {
            ProjectStatus.InProgress => "InProgress",
            ProjectStatus.Paused => "Paused",
            ProjectStatus.Completed => "Completed",
            _ => "Researching",
        };
        var name = System.Security.SecurityElement.Escape(Words.StatusName(status));
        return (FrameworkElement)Microsoft.UI.Xaml.Markup.XamlReader.Load(
            "<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
            $"Background='{{ThemeResource BenchBookStatus{key}TintBrush}}' CornerRadius='4' Padding='6,1,6,2' VerticalAlignment='Center'>" +
            $"<TextBlock Text='{name}' FontSize='10' FontWeight='Medium' Foreground='{{ThemeResource BenchBookStatus{key}Brush}}' /></Border>");
    }

    /// <summary>
    /// Loads each project row's photo, and reloads it when it's changed: set, cleared,
    /// deleted or moved. A row without one keeps its monogram.
    /// </summary>
    private async Task LoadRowPhotosAsync()
    {
        var rows = _rowPhotos.ToList();
        var assets = await _services.WithStoreAsync(s => rows.ToDictionary(r => r.Key, r => s.ProjectPhoto(r.Key)?.Asset, Ids.Comparer));
        foreach (var (projectId, row) in rows)
        {
            var asset = assets[projectId];
            if (Ids.Comparer.Equals(asset?.Id, row.AssetId) && (asset is null || row.Image.Source is not null)) continue;
            row.AssetId = asset?.Id;
            row.Image.Source = null;
            if (asset is null || await _services.Thumbnails.PathFor(asset) is not { } path || row.AssetId != asset.Id) continue;
            try
            {
                var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelWidth = 80, DecodePixelType = Microsoft.UI.Xaml.Media.Imaging.DecodePixelType.Physical };
                using (var stream = File.OpenRead(path)) await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
                if (row.AssetId == asset.Id) row.Image.Source = bitmap;
            }
            catch (Exception)
            {
                // Without a thumbnail the monogram shows.
            }
        }
    }

    private static Button SmallButton(string glyph, string tip)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 14 },
            Padding = new Thickness(6),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        ToolTipService.SetToolTip(button, tip);
        return button;
    }

    private static void AutomationName(UIElement element, string name) =>
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, name);

    /// <summary>A project row's picture: the project photo once loaded, else the monogram under it.</summary>
    private sealed class RowPhoto(Image image)
    {
        public Image Image { get; } = image;
        public string? AssetId { get; set; }
    }

    private readonly Dictionary<string, RowPhoto> _rowPhotos = new(Ids.Comparer);

    /// <summary>
    /// A project's row (screens.md, "Sidebar"): its photo or monogram, its name in
    /// semibold with the status tag, and its summary underneath.
    /// </summary>
    private NavigationViewItem ProjectItem(Project project)
    {
        var content = new Grid { ColumnSpacing = 10, Padding = new Thickness(0, 3, 0, 3) };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var picture = new Grid
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center,
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
        };
        picture.Children.Add(new TextBlock
        {
            Text = BenchBook.Core.Projects.ProjectMonogram.Text(project.Name),
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var image = new Image { Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        picture.Children.Add(image);
        _rowPhotos[project.Id] = new RowPhoto(image);
        content.Children.Add(picture);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        Grid.SetColumn(text, 1);
        var nameRow = new Grid { ColumnSpacing = 6 };
        nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        nameRow.Children.Add(new TextBlock { Text = project.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        var tag = StatusTag(project.Status);
        Grid.SetColumn(tag, 1);
        nameRow.Children.Add(tag);
        text.Children.Add(nameRow);
        var summary = Words.ProjectSummary(project, _kits[project.Id].ToList());
        if (summary.Length > 0)
            text.Children.Add(new TextBlock
            {
                Text = summary,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        content.Children.Add(text);

        var item = new NavigationViewItem { Content = content, Tag = project, AllowDrop = true };
        // References dropped here move to the project; holding Ctrl copies them, as in Explorer.
        item.DragOver += (_, e) =>
        {
            // Files, links or text dropped on a project are added to it, without selecting it.
            if (CaptureReader.CanCapture(e.DataView))
            {
                e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
                e.DragUIOverride.Caption = $"Add to {project.Name}";
                return;
            }
            if (!e.DataView.Contains(AppServices.ReferencesDragFormat)) return;
            var copy = e.Modifiers.HasFlag(Windows.ApplicationModel.DataTransfer.DragDrop.DragDropModifiers.Control);
            e.AcceptedOperation = copy ? Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy : Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
            e.DragUIOverride.Caption = copy ? $"Copy to {project.Name}" : $"Move to {project.Name}";
        };
        item.Drop += async (_, e) =>
        {
            if (CaptureReader.CanCapture(e.DataView))
            {
                var deferral = e.GetDeferral();
                IReadOnlyList<string> playlists;
                try
                {
                    (var report, playlists) = await CaptureReader.CaptureAsync(_services, e.DataView, project.Id);
                    _services.NotifyLibraryChanged();
                    if (report is not null) await ShowMessage(report.Title, report.Message);
                }
                finally
                {
                    deferral.Complete();
                }
                // After the drop has finished, so the app it came from isn't kept waiting.
                await Views.PlaylistDialog.ShowForAsync(_services, Content.XamlRoot, project, playlists, () =>
                {
                    _services.NotifyLibraryChanged();
                    return Task.CompletedTask;
                });
                return;
            }
            if (await DraggedReferences(e) is not { } ids) return;
            var mode = e.Modifiers.HasFlag(Windows.ApplicationModel.DataTransfer.DragDrop.DragDropModifiers.Control) ? TransferMode.Copy : TransferMode.Move;
            await DropOnProject(ids, project, mode);
        };
        AutomationName(item, string.Join(", ", new[] { project.Name, summary, Words.StatusName(project.Status) }.Where(s => s.Length > 0)));

        var menu = new MenuFlyout();
        var edit = new MenuFlyoutItem { Text = "Edit Project…", Icon = new SymbolIcon(Symbol.Edit) };
        edit.Click += async (_, _) => await EditProject(project);
        menu.Items.Add(edit);
        var statusMenu = new MenuFlyoutSubItem { Text = "Status" };
        foreach (var option in ProjectStatus.All)
        {
            var choice = new RadioMenuFlyoutItem
            {
                Text = Words.StatusName(option),
                GroupName = "projectStatus",
                IsChecked = (project.Status ?? ProjectStatus.Researching) == option,
            };
            choice.Click += async (_, _) => await SetStatus(project, option);
            statusMenu.Items.Add(choice);
        }
        menu.Items.Add(statusMenu);
        var favourite = new MenuFlyoutItem
        {
            Text = project.IsFavorite ? "Remove from Favourites" : "Add to Favourites",
            Icon = new FontIcon { Glyph = project.IsFavorite ? "\uE8D9" : "\uE734" },
        };
        favourite.Click += async (_, _) => await SetFavorite(project, !project.IsFavorite);
        menu.Items.Add(favourite);
        menu.Items.Add(new MenuFlyoutSeparator());
        var entrySheet = new MenuFlyoutItem { Text = "Entry Sheet…", Icon = new FontIcon { Glyph = "\uE8A5" } };
        entrySheet.Click += (_, _) => Viewers.EntrySheetWindow.Show(_services, project.Id);
        menu.Items.Add(entrySheet);
        var export = new MenuFlyoutItem { Text = "Export Project…", Icon = new FontIcon { Glyph = "\uEDE1" } };
        export.Click += async (_, _) => await ExportProject(project);
        menu.Items.Add(export);
        menu.Items.Add(new MenuFlyoutSeparator());
        var delete = new MenuFlyoutItem { Text = "Delete Project…", Icon = new SymbolIcon(Symbol.Delete) };
        delete.Click += async (_, _) => await DeleteProject(project);
        menu.Items.Add(delete);
        item.ContextFlyout = menu;
        return item;
    }

    /// <summary>A row in the list that holds a header with buttons. It can't be selected, and doesn't light up under the pointer.</summary>
    private static NavigationViewItem HeaderItem(FrameworkElement header)
    {
        var item = new NavigationViewItem { Content = header, SelectsOnInvoked = false, IsTabStop = false, Margin = new Thickness(0, 8, 0, 0) };
        var clear = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var key in new[] { "NavigationViewItemBackgroundPointerOver", "NavigationViewItemBackgroundPressed" })
            item.Resources[key] = clear;
        return item;
    }

    /// <summary>"No In Progress Projects", with "Show All Projects".</summary>
    private NavigationViewItem NoMatchingProjects()
    {
        var panel = new StackPanel { Spacing = 4, Padding = new Thickness(0, 4, 0, 4) };
        panel.Children.Add(new TextBlock
        {
            Text = $"No {Words.StatusName(StatusFilter)} Projects",
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        });
        var showAll = new HyperlinkButton { Content = "Show All Projects", Padding = new Thickness(0) };
        showAll.Click += (_, _) => SetStatusFilter(null);
        panel.Children.Add(showAll);
        return new NavigationViewItem { Content = panel, SelectsOnInvoked = false, IsTabStop = false };
    }

    // MARK: Search

    private LibrarySearch SearchIndex() => _searchIndex ??= _services.WithStore(s => new LibrarySearch(s));

    private void Search_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        sender.ItemsSource = TagSuggestions(sender.Text);
        ShowSearch();
    }

    /// <summary>Tags whose name contains the word being typed, offered as tokens.</summary>
    private List<TagSuggestion> TagSuggestions(string text)
    {
        var word = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        if (word is null || char.IsWhiteSpace(text[^1])) return [];
        var folded = SearchField.Fold(word);
        return _services.WithStore(s => s.TagsByUsage())
            .Where(u => u.References > 0 && !_searchTags.Any(t => Ids.Comparer.Equals(t.Id, u.Tag.Id)) && SearchField.Fold(u.Tag.Name).Contains(folded, StringComparison.Ordinal))
            .Take(6).Select(u => new TagSuggestion(u.Tag)).ToList();
    }

    /// <summary>Turns the word being typed into a tag token.</summary>
    private void AddSearchTag(Tag tag)
    {
        if (!_searchTags.Any(t => Ids.Comparer.Equals(t.Id, tag.Id))) _searchTags.Add(tag);
        var text = _search.Text.TrimEnd();
        var space = text.LastIndexOfAny([' ', '\t']);
        _search.Text = space < 0 ? "" : text[..(space + 1)];
        _search.ItemsSource = null;
        ShowSearch();
    }

    private void RemoveSearchTag(string tagId)
    {
        _searchTags.RemoveAll(t => Ids.Comparer.Equals(t.Id, tagId));
        ShowSearch();
    }

    /// <summary>Shows results in place of the page; with no words and no tags, goes back to what was selected.</summary>
    private void ShowSearch()
    {
        var text = _search.Text;
        if (string.IsNullOrWhiteSpace(text) && _searchTags.Count == 0)
        {
            _searchPage = null;
            var selected = Navigation.SelectedItem;
            _rebuilding = true;
            Navigation.SelectedItem = null;
            _rebuilding = false;
            if (selected is not null) Navigation.SelectedItem = selected;
            else ShowStart();
            return;
        }
        if (_searchPage is null || !ReferenceEquals(ContentFrame.Content, _searchPage))
        {
            _searchPage = new SearchPage(_services, SearchIndex, RemoveSearchTag);
            ContentFrame.Content = _searchPage;
        }
        _searchPage.Show(text, _searchTags.ToList());
    }

    /// <summary>Leaves search: the field and the tag tokens are cleared.</summary>
    private void EndSearch()
    {
        _search.Text = "";
        _search.ItemsSource = null;
        _searchTags.Clear();
        _searchPage = null;
    }

    /// <summary>Selects a project in the sidebar, showing all projects if the filter hides it.</summary>
    private void ShowProject(string projectId)
    {
        EndSearch();
        var item = Navigation.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => i.Tag is Project p && Ids.Comparer.Equals(p.Id, projectId));
        if (item is null && StatusFilter is not null)
        {
            _services.Settings.ProjectStatusFilter = null;
            _services.SaveSettings();
            BuildSidebar(projectId);
            return;
        }
        if (item is null) return;
        if (ReferenceEquals(Navigation.SelectedItem, item))
        {
            _rebuilding = true;
            Navigation.SelectedItem = null;
            _rebuilding = false;
        }
        Navigation.SelectedItem = item;
    }

    // MARK: Dropping references on the sidebar

    private static async Task<List<string>?> DraggedReferences(DragEventArgs e)
    {
        if (!e.DataView.Contains(AppServices.ReferencesDragFormat)) return null;
        var deferral = e.GetDeferral();
        try
        {
            var text = await e.DataView.GetDataAsync(AppServices.ReferencesDragFormat) as string;
            var ids = (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
            return ids.Count > 0 ? ids : null;
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async Task DropOnProject(List<string> ids, Project project, TransferMode mode)
    {
        TransferResult result;
        try
        {
            result = _services.WithStore(s => ReferenceTransfer.Transfer(s, _services.Location, ids, project.Id, mode));
        }
        catch (Exception error) when (error is CaptureException or Microsoft.Data.Sqlite.SqliteException)
        {
            await ShowMessage(mode == TransferMode.Move ? "Couldn't Move" : "Couldn't Copy", error.Message);
            return;
        }
        if (result.Transferred.Count == 0 && result.Duplicates.Count == 0) return;
        _services.NotifyLibraryChanged();
        _services.NoticeTransfer(result.Notice(mode, project.Name), project.Id, result.Transferred.Count > 0);
    }

    // MARK: Paints

    /// <summary>The number of paints to buy, beside Shopping List.</summary>
    private void UpdateShoppingCount()
    {
        if (Navigation.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => i.Tag as string == "shopping") is not { } item) return;
        // Paints to buy, and needed kits and parts.
        var count = _services.WithStore(s => new BenchBook.Core.Paints.ShoppingList(s).BadgeCount);
        item.InfoBadge = count > 0 ? new InfoBadge { Value = count } : null;
        AutomationName(item, count > 0 ? $"Shopping List, {count:N0} {(count == 1 ? "thing" : "things")} to buy" : "Shopping List");
    }

    private string? _kitToShow;

    /// <summary>Shows a kit on the Kits screen, e.g. from a project's Kits tab.</summary>
    private void ShowKit(string kitId)
    {
        EndSearch();
        if (Navigation.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => i.Tag as string == "kits") is not { } item) return;
        if (ReferenceEquals(Navigation.SelectedItem, item))
        {
            ContentFrame.Content = new KitsPage(_services, kitId);
            return;
        }
        _kitToShow = kitId;
        Navigation.SelectedItem = item;
    }

    private string? _partToShow;

    /// <summary>Shows a part on the Aftermarket screen, e.g. from a project's Aftermarket tab.</summary>
    private void ShowPart(string partId)
    {
        EndSearch();
        if (Navigation.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => i.Tag as string == "aftermarket") is not { } item) return;
        if (ReferenceEquals(Navigation.SelectedItem, item))
        {
            ContentFrame.Content = new AftermarketPage(_services, partId);
            return;
        }
        _partToShow = partId;
        Navigation.SelectedItem = item;
    }

    /// <summary>Shows a paint in the catalogue, e.g. from the shopping list.</summary>
    private void ShowPaint(string paintId)
    {
        _paintToShow = paintId;
        if (Navigation.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => i.Tag as string == "paints") is not { } item) return;
        if (ReferenceEquals(Navigation.SelectedItem, item))
        {
            ContentFrame.Content = new PaintsPage(_services, paintId);
            _paintToShow = null;
        }
        else
        {
            Navigation.SelectedItem = item;
        }
    }

    // MARK: Tags in the sidebar

    /// <summary>The ten most used tags with their colour and count, then Show More or Show Less.</summary>
    private void AddTagItems()
    {
        var tags = _services.WithStore(s => s.TagsByUsage());
        if (tags.Count == 0) return;
        var items = new List<object> { new NavigationViewItemHeader { Content = "Tags" } };
        foreach (var usage in _showAllTags ? tags : tags.Take(CollapsedTagCount))
            items.Add(TagNavigationItem(usage));
        if (tags.Count > CollapsedTagCount)
        {
            var more = new HyperlinkButton
            {
                Content = _showAllTags ? "Show Less" : $"Show More ({tags.Count - CollapsedTagCount:N0})",
                Padding = new Thickness(0),
            };
            more.Click += (_, _) =>
            {
                _showAllTags = !_showAllTags;
                UpdateTags();
            };
            items.Add(new NavigationViewItem { Content = more, SelectsOnInvoked = false, IsTabStop = false });
        }
        foreach (var item in items) Navigation.MenuItems.Add(item);
        _tagItems.AddRange(items);
    }

    private NavigationViewItem TagNavigationItem(TagUsage usage)
    {
        var tag = usage.Tag;
        var content = new Grid { ColumnSpacing = 8 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var dot = TagCommands.Dot(tag.Color);
        dot.VerticalAlignment = VerticalAlignment.Center;
        content.Children.Add(dot);
        var name = new TextBlock { Text = tag.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(name, 1);
        content.Children.Add(name);
        var count = new TextBlock
        {
            Text = usage.References.ToString("N0"),
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(count, 2);
        content.Children.Add(count);

        var item = new NavigationViewItem { Content = content, Tag = new TagItem(tag.Id), AllowDrop = true, CanDrag = true };
        // A tag dragged onto references in the gallery tags them.
        item.DragStarting += (_, e) =>
        {
            e.Data.SetData(AppServices.TagDragFormat, tag.Id);
            e.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
        };
        // References or build photos dropped here get the tag.
        item.DragOver += (_, e) =>
        {
            if (!e.DataView.Contains(AppServices.ReferencesDragFormat) && !e.DataView.Contains(AppServices.BuildPhotosDragFormat)) return;
            // Must be one the gallery offers (move or copy), or Windows refuses the drop.
            e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
            e.DragUIOverride.Caption = $"Tag with “{tag.Name}”";
        };
        item.Drop += async (_, e) =>
        {
            if (e.DataView.Contains(AppServices.BuildPhotosDragFormat))
            {
                if (await e.DataView.GetDataAsync(AppServices.BuildPhotosDragFormat) is not string text) return;
                var photos = text.Split(',', StringSplitOptions.RemoveEmptyEntries);
                try
                {
                    _services.WithStore(s => { s.AddTagToBuildPhotos(tag.Id, photos); return 0; });
                }
                catch (Microsoft.Data.Sqlite.SqliteException error)
                {
                    await ShowMessage("Couldn't Change Tags", error.Message);
                    return;
                }
                _services.NotifyLibraryChanged();
                return;
            }
            if (await DraggedReferences(e) is not { } ids) return;
            try
            {
                _services.WithStore(s => { s.AddTag(tag.Id, ids); return 0; });
            }
            catch (Microsoft.Data.Sqlite.SqliteException error)
            {
                await ShowMessage("Couldn't Change Tags", error.Message);
                return;
            }
            _services.NotifyLibraryChanged();
        };
        AutomationName(item, $"{tag.Name}, {usage.Summary}");

        var menu = new MenuFlyout();
        var show = new MenuFlyoutItem { Text = "Show Tagged Items" };
        show.Click += (_, _) => ShowTag(tag.Id);
        menu.Items.Add(show);
        var rename = new MenuFlyoutItem { Text = "Rename…" };
        rename.Click += async (_, _) => { if (await TagCommands.Rename(Content.XamlRoot, _services, tag)) TagsChanged(); };
        menu.Items.Add(rename);
        menu.Items.Add(TagCommands.ColourMenu(_services, new[] { tag }, () => { TagsChanged(); return Task.CompletedTask; }));
        var manage = new MenuFlyoutItem { Text = "Manage Tags…" };
        manage.Click += (_, _) => SelectLibraryItem("tags");
        menu.Items.Add(manage);
        menu.Items.Add(new MenuFlyoutSeparator());
        var delete = new MenuFlyoutItem { Text = "Delete Tag…", Icon = new SymbolIcon(Symbol.Delete) };
        delete.Click += async (_, _) => { if (await TagCommands.Delete(Content.XamlRoot, _services, new[] { usage })) TagsChanged(); };
        menu.Items.Add(delete);
        item.ContextFlyout = menu;
        return item;
    }

    /// <summary>Rebuilds only the Tags section, so the project on screen keeps its state.</summary>
    private void UpdateTags()
    {
        var selected = (Navigation.SelectedItem as NavigationViewItem)?.Tag as TagItem;
        _rebuilding = true;
        foreach (var item in _tagItems) Navigation.MenuItems.Remove(item);
        _tagItems.Clear();
        AddTagItems();
        if (selected is not null)
            Navigation.SelectedItem = _tagItems.OfType<NavigationViewItem>().FirstOrDefault(i => i.Tag is TagItem t && Ids.Comparer.Equals(t.Id, selected.Id));
        _rebuilding = false;
    }

    /// <summary>After a tag change made from the sidebar: refresh what's on screen too.</summary>
    private void TagsChanged()
    {
        _services.NotifyLibraryChanged();
        switch ((Navigation.SelectedItem as NavigationViewItem)?.Tag)
        {
            case Project project:
                ContentFrame.Navigate(typeof(ProjectPage), new ProjectPageArgs(_services, project, EditProject, DeleteProject, ExportProject), new SuppressNavigationTransitionInfo());
                break;
            case TagItem tag:
                ContentFrame.Content = new TagReferencesPage(new TagPageArgs(_services, tag.Id));
                break;
            case "tags":
                ContentFrame.Content = new TagsPage(_services, ShowTag);
                break;
        }
    }

    /// <summary>Shows every reference with the tag, selecting it in the sidebar when it's listed there.</summary>
    private void ShowTag(string tagId)
    {
        var item = _tagItems.OfType<NavigationViewItem>().FirstOrDefault(i => i.Tag is TagItem t && Ids.Comparer.Equals(t.Id, tagId));
        if (item is not null) Navigation.SelectedItem = item;
        else ContentFrame.Content = new TagReferencesPage(new TagPageArgs(_services, tagId));
    }

    private void SelectLibraryItem(string tag) =>
        Navigation.SelectedItem = Navigation.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => i.Tag as string == tag);

    private static NavigationViewItem Item(string title, string glyph, string tag) =>
        new() { Content = title, Tag = tag, Icon = new FontIcon { Glyph = glyph } };

    private void SetProjectSort(string sort)
    {
        _services.Settings.ProjectSort = sort;
        _services.SaveSettings();
        var current = (Navigation.SelectedItem as NavigationViewItem)?.Tag as Project;
        BuildSidebar(current?.Id);
    }

    /// <summary>
    /// Sorted by Last Updated, an edit can move a project up the list; sorted
    /// by Status, a new status moves it to its group. Moves
    /// the items into the new order without rebuilding the sidebar, keeping the
    /// selection.
    /// </summary>
    private void ReorderProjects()
    {
        if (_services.Settings.ProjectSort is not (BenchBook.Core.Projects.ProjectSort.LastUpdated or BenchBook.Core.Projects.ProjectSort.Status)) return;
        var all = Navigation.MenuItems.OfType<NavigationViewItem>().Where(i => i.Tag is Project).ToList();
        if (all.Count < 2) return;
        var fresh = _services.WithStore(s => s.Projects()).ToDictionary(p => p.Id, Ids.Comparer);
        // Favourites and the rest are sorted each in their own section.
        foreach (var section in all.GroupBy(i => ((Project)i.Tag).IsFavorite))
            ReorderSection(section.ToList(), fresh);
    }

    private void ReorderSection(List<NavigationViewItem> items, Dictionary<string, Project> fresh)
    {
        if (items.Count < 2) return;
        var current = items.ToDictionary(i => fresh.TryGetValue(((Project)i.Tag).Id, out var p) ? p : (Project)i.Tag, i => i);
        var sorted = BenchBook.Core.Projects.ProjectSort.Sorted(current.Keys, _services.Settings.ProjectSort).Select(p => current[p]).ToList();
        if (sorted.SequenceEqual(items)) return;
        var selected = Navigation.SelectedItem;
        var start = Navigation.MenuItems.IndexOf(items[0]);
        _rebuilding = true;
        foreach (var item in items) Navigation.MenuItems.Remove(item);
        for (var i = 0; i < sorted.Count; i++) Navigation.MenuItems.Insert(start + i, sorted[i]);
        if (selected is not null) Navigation.SelectedItem = selected;
        _rebuilding = false;
    }

    private void SetStatusFilter(string? status)
    {
        _services.Settings.ProjectStatusFilter = status;
        _services.SaveSettings();
        var current = (Navigation.SelectedItem as NavigationViewItem)?.Tag as Project;
        BuildSidebar(current?.Id);
    }

    /// <summary>
    /// Get Started while the library has no projects, kits or paints
    /// (behaviour.md, "Getting started"), then the usual empty states.
    /// </summary>
    private void ShowStart()
    {
        Placeholder message;
        if (_projects.Count > 0)
            message = new Placeholder("No Project Selected", "Select a project in the sidebar.");
        else if (_services.WithStore(s => s.Holdings()).IsEmpty)
            message = new Placeholder("Get Started",
                "Start a project for a build you're researching, or begin with the kits in your stash or the paints on your rack.",
                Actions: [("New Project", () => _ = NewProject()), ("Import Project", () => _ = ImportProject()), ("Add Kits", () => SelectLibraryItem("kits")), ("Add Paints", () => SelectLibraryItem("paints"))]);
        else
            message = new Placeholder("No Projects", "Create a project for each build to keep its references, paint and aftermarket parts together.", "Choose + beside Projects, or press Ctrl+N.",
                Actions: [("New Project", () => _ = NewProject()), ("Import Project", () => _ = ImportProject())]);
        ContentFrame.Navigate(typeof(PlaceholderPage), message, new SuppressNavigationTransitionInfo());
    }

    /// <summary>Shows the welcome. Afterwards, Get Started gives way if the welcome filled the library.</summary>
    private async Task ShowWelcome()
    {
        var welcome = new WelcomeDialog(_services) { XamlRoot = Content.XamlRoot };
        try
        {
            await welcome.ShowAsync();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return; // Another dialog is open, and only one can show at a time.
        }
        if (welcome.Changed && Navigation.SelectedItem is null) ShowStart();
    }

    private void Navigation_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_rebuilding) return;
        // Choosing something in the sidebar leaves search.
        if (_search.Text.Length > 0 || _searchTags.Count > 0) EndSearch();
        if (args.IsSettingsSelected)
        {
            ContentFrame.Navigate(typeof(SettingsPage), _services, new SuppressNavigationTransitionInfo());
            return;
        }
        switch ((args.SelectedItem as NavigationViewItem)?.Tag)
        {
            case Project project:
                ContentFrame.Navigate(typeof(ProjectPage), new ProjectPageArgs(_services, project, EditProject, DeleteProject, ExportProject), new SuppressNavigationTransitionInfo());
                // The share window starts with the project last open here.
                App.Inbox?.PublishProjects(project.Id);
                break;
            case "kits":
                ContentFrame.Content = new KitsPage(_services, _kitToShow);
                _kitToShow = null;
                break;
            case "aftermarket":
                ContentFrame.Content = new AftermarketPage(_services, _partToShow);
                _partToShow = null;
                break;
            case "paints":
                ContentFrame.Content = new PaintsPage(_services, _paintToShow);
                _paintToShow = null;
                break;
            case "shopping":
                ContentFrame.Content = new ShoppingListPage(_services, ShowPaint);
                break;
            case "tags":
                ContentFrame.Content = new TagsPage(_services, ShowTag);
                break;
            case TagItem tag:
                ContentFrame.Content = new TagReferencesPage(new TagPageArgs(_services, tag.Id));
                break;
        }
    }

    private void ShowPlaceholder(Placeholder placeholder) =>
        ContentFrame.Navigate(typeof(PlaceholderPage), placeholder, new SuppressNavigationTransitionInfo());

    // MARK: Project commands

    private async void NewProject_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await NewProject();
    }

    /// <param name="name">For New Project from Kit…: the kit's name.</param>
    /// <param name="kits">The kits it starts with.</param>
    private async Task NewProject(string? name = null, IReadOnlyList<Kit>? kits = null)
    {
        var dialog = new ProjectEditorDialog(_services, null, name, kits) { XamlRoot = Content.XamlRoot };
        if (await dialog.RunAsync() is not { } project) return;
        // A new project that the filter would hide shows all projects instead.
        if (StatusFilter is not null && project.Status != StatusFilter)
        {
            _services.Settings.ProjectStatusFilter = null;
            _services.SaveSettings();
        }
        BuildSidebar(project.Id);
    }

    private async Task EditProject(Project project)
    {
        var dialog = new ProjectEditorDialog(_services, project) { XamlRoot = Content.XamlRoot };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || dialog.Saved is not { } saved) return;
        BuildSidebar(saved.Id);
        if (Navigation.SelectedItem is NavigationViewItem { Tag: Project shown } && shown.Id == saved.Id)
            ContentFrame.Navigate(typeof(ProjectPage), new ProjectPageArgs(_services, saved, EditProject, DeleteProject, ExportProject), new SuppressNavigationTransitionInfo());
    }

    private async Task SetStatus(Project project, string status)
    {
        try
        {
            var saved = _services.WithStore(s => ProjectService.SetStatus(s, project, status));
            var wasShown = Navigation.SelectedItem is NavigationViewItem { Tag: Project shown } && shown.Id == saved.Id;
            BuildSidebar(saved.Id);
            if (wasShown)
                ContentFrame.Navigate(typeof(ProjectPage), new ProjectPageArgs(_services, saved, EditProject, DeleteProject, ExportProject), new SuppressNavigationTransitionInfo());
        }
        catch (Exception error) when (error is ProjectException or SqliteException)
        {
            await ShowMessage("Couldn't Save Project", error.Message);
        }
    }

    /// <summary>Adds the project to Favourites or takes it out. Its row moves, and stays selected if it was.</summary>
    private async Task SetFavorite(Project project, bool favorite)
    {
        try
        {
            _services.WithStore(s => { ProjectService.SetFavorite(s, project, favorite); return 0; });
            // Whatever was shown stays: a project, or Kits, Paints and the rest.
            var current = (Navigation.SelectedItem as NavigationViewItem)?.Tag;
            BuildSidebar((current as Project)?.Id);
            if (current is string page) SelectLibraryItem(page);
        }
        catch (Exception error) when (error is ProjectException or SqliteException)
        {
            await ShowMessage("Couldn't Save Project", error.Message);
        }
    }

    private Task ExportProject(Project project) => ProjectTransfer.ExportAsync(Content.XamlRoot, _services, project);

    /// <summary>Import Project…: adds a .benchbookproject file's project, then shows it.</summary>
    private Task ImportProject() => ProjectTransfer.ImportAsync(Content.XamlRoot, _services, id =>
    {
        var project = _services.WithStore(s => s.Project(id));
        if (project is null) return;
        // An imported project that the filter would hide shows all projects instead.
        if (StatusFilter is not null && (project.Status ?? ProjectStatus.Researching) != StatusFilter)
        {
            _services.Settings.ProjectStatusFilter = null;
            _services.SaveSettings();
        }
        var wasShown = Navigation.SelectedItem is NavigationViewItem { Tag: Project shown } && Ids.Comparer.Equals(shown.Id, id);
        BuildSidebar(id);
        // A replaced project keeps its id, so the page showing it is shown again.
        if (wasShown)
            ContentFrame.Navigate(typeof(ProjectPage), new ProjectPageArgs(_services, project, EditProject, DeleteProject, ExportProject), new SuppressNavigationTransitionInfo());
    });

    private async Task DeleteProject(Project project)
    {
        var contents = _services.WithStore(s => s.ProjectContents(project.Id));
        var confirm = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = $"Delete “{project.Name}”?",
            Content = Wrapped(ProjectService.DeletionMessage(contents)),
            PrimaryButtonText = "Delete Project",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        try
        {
            await _services.WithStoreAsync(s => { ProjectService.Delete(s, _services.Location, project); return 0; });
        }
        catch (SqliteException error)
        {
            await ShowMessage("Couldn't Delete Project", error.Message);
            return;
        }
        Viewers.EntrySheetWindow.CloseFor(project.Id);
        BuildSidebar(select: null);
        ShowStart();
    }

    // MARK: Messages

    /// <summary>Tells the user how a restore finished, once.</summary>
    private async void Navigation_Loaded(object sender, RoutedEventArgs e)
    {
        await ShowRestoreOutcome();
        // A new, empty library is welcomed, once (behaviour.md, "Getting started").
        if (!_services.Settings.WelcomeOffered)
        {
            var welcome = BenchBook.Core.Onboarding.TakeWelcome(_services.Settings, _services.WithStore(s => s.Holdings()).IsEmpty);
            _services.SaveSettings();
            if (welcome) await ShowWelcome();
        }
        // After the restore's message and the welcome: only one dialog can be open at a time.
        var updated = Updated;
        Updated = null;
        if (_services.Updates is { } updates) await updates.LaunchedAsync(updated);
    }

    private async Task ShowRestoreOutcome()
    {
        if (_outcome is not { } outcome) return;
        _outcome = null;

        var dialog = new ContentDialog { XamlRoot = Content.XamlRoot, CloseButtonText = "OK", DefaultButton = ContentDialogButton.Close };
        switch (outcome)
        {
            case RestoreOutcome.Restored restored:
                dialog.Title = "Library Restored";
                dialog.Content = Wrapped(restored.PreviousLibrary is { } previous
                    ? $"Your library is back as it was on {Words.DateAndTime(restored.BackupDate)}. The library you had before is kept in “{Path.GetFileName(previous)}”, also listed in Settings › Backup."
                    : $"Your library is back as it was on {Words.DateAndTime(restored.BackupDate)}.");
                if (restored.PreviousLibrary is not null) dialog.PrimaryButtonText = "Show Earlier Library";
                if (await dialog.ShowAsync() == ContentDialogResult.Primary && restored.PreviousLibrary is { } folder)
                    Shell.ShowInExplorer(folder);
                break;
            case RestoreOutcome.Failed failed:
                dialog.Title = "Restore Didn't Finish";
                dialog.Content = Wrapped(failed.Message);
                await dialog.ShowAsync();
                break;
            case RestoreOutcome.Deleted:
                dialog.Title = "Library Deleted";
                dialog.Content = Wrapped("BenchBook has started again with a new, empty library. Your backups, and any libraries kept from earlier restores, haven't been touched.");
                await dialog.ShowAsync();
                break;
            case RestoreOutcome.DeleteFailed failed:
                dialog.Title = "Couldn't Delete Library";
                dialog.Content = Wrapped(failed.Message);
                await dialog.ShowAsync();
                break;
        }
    }

    /// <summary>Says what couldn't be added from a share, or was already saved.</summary>
    public async Task ShowReport(BenchBook.Core.Capture.CaptureReport report)
    {
        try
        {
            await ShowMessage(report.Title, report.Message);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Another dialog is open, and only one can show at a time. The items that
            // could be added are saved either way.
        }
    }

    private async Task ShowMessage(string title, string message)
    {
        var dialog = new ContentDialog { XamlRoot = Content.XamlRoot, Title = title, Content = Wrapped(message), CloseButtonText = "OK" };
        await dialog.ShowAsync();
    }

    private static TextBlock Wrapped(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
}
