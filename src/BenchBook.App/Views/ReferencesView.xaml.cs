using BenchBook.App.Services;
using BenchBook.App.ViewModels;
using BenchBook.Core.Capture;
using BenchBook.Core.EntrySheets;
using BenchBook.Core.Links;
using BenchBook.Core.Model;
using BenchBook.Core.Projects;
using BenchBook.Core.Store;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace BenchBook.App.Views;

/// <summary>A project's References tab (screens.md, "References tab").</summary>
public sealed partial class ReferencesView : UserControl, IWorkspaceStatus
{
    private AppServices _services = null!;
    private Project _project = null!;
    private List<ReferenceTile> _tiles = [];
    private int _visibleCount;
    private double _tileSize = GalleryTileSize.Standard;

    /// <summary>The height of a tile below its picture: the title's two lines, the details and a row of tags.</summary>
    private const double TileTextHeight = 116;

    // MARK: Status bar (#33)

    public event EventHandler? StatusChanged;

    /// <summary>"25 references · 3 selected", or "8 of 25" while filtered.</summary>
    List<StatusPart> IWorkspaceStatus.StatusParts =>
    [
        _kind is not null || _tags.Count > 0 ? new StatusPart($"{_visibleCount:N0} of {_tiles.Count:N0}") : StatusText.Count(_tiles.Count, "reference", "references"),
        .. StatusText.Selected(Gallery.SelectedItems.Count),
    ];

    string? IWorkspaceStatus.TileSizeKey => "references";

    bool IWorkspaceStatus.HasTiles => _tiles.Count > 0;

    void IWorkspaceStatus.SetTileSize(double size)
    {
        _tileSize = size;
        var height = GalleryTileSize.PictureHeight(size);
        foreach (var tile in _tiles) tile.PictureHeight = height;
        GalleryTileSize.Apply(Gallery, size, TileTextHeight);
    }

    private void Gallery_SizeChanged(object sender, SizeChangedEventArgs e) => GalleryTileSize.Apply(Gallery, _tileSize, TileTextHeight);

    private void StatusNowChanged() => StatusChanged?.Invoke(this, EventArgs.Empty);
    /// <summary>The References tips, one at a time, above the grid.</summary>
    private TeachingTip? _tip;

    // The filter is view state only; it isn't saved.
    private string? _kind;
    private readonly HashSet<string> _tags = new(StringComparer.Ordinal);

    public ReferencesView()
    {
        InitializeComponent();
        var paste = new KeyboardAccelerator { Modifiers = Windows.System.VirtualKeyModifiers.Control, Key = Windows.System.VirtualKey.V };
        paste.Invoked += async (_, args) =>
        {
            args.Handled = true;
            await PasteAsync();
        };
        KeyboardAccelerators.Add(paste);
        var editTags = new KeyboardAccelerator { Modifiers = Windows.System.VirtualKeyModifiers.Control, Key = Windows.System.VirtualKey.T };
        editTags.Invoked += async (_, args) =>
        {
            args.Handled = true;
            await EditTagsAsync([]);
        };
        KeyboardAccelerators.Add(editTags);
        KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        Loaded += (_, _) => { if (_services is not null) UpdateTip(); };

        // Tiles handle their own presses, so listen for handled ones too.
        Gallery.AddHandler(PointerPressedEvent, new PointerEventHandler(Gallery_PointerPressed), handledEventsToo: true);
        Gallery.SelectionChanged += Gallery_SelectionChanged;
        Gallery.AddHandler(PointerMovedEvent, new PointerEventHandler(Gallery_PointerMoved), handledEventsToo: true);
        Gallery.AddHandler(PointerReleasedEvent, new PointerEventHandler(Gallery_PointerReleased), handledEventsToo: true);
        Gallery.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(Gallery_PointerCaptureLost), handledEventsToo: true);
    }

    public async Task ShowAsync(AppServices services, Project project)
    {
        if (_services is not null)
        {
            _services.LinkDetailsSaved -= LinkDetailsSaved;
            _services.LibraryChanged -= LibraryChanged;
            _services.TransferNoticed -= TransferNoticed;
            _services.MainWindowActivated -= MainWindowActivated;
        }
        _services = services;
        _project = project;
        if (_tip is null)
        {
            _tip = TipViews.Create(services, UpdateTip);
            ((Grid)Content).Children.Add(_tip);
        }
        services.LinkDetailsSaved += LinkDetailsSaved;
        services.LibraryChanged += LibraryChanged;
        services.TransferNoticed += TransferNoticed;
        services.MainWindowActivated += MainWindowActivated;
        Unloaded -= View_Unloaded;
        Unloaded += View_Unloaded;
        await ReloadAsync();
    }

    private void View_Unloaded(object sender, RoutedEventArgs e)
    {
        if (_tip is not null) TipViews.Hide(_tip);
        _services.LinkDetailsSaved -= LinkDetailsSaved;
        _services.LibraryChanged -= LibraryChanged;
        _services.TransferNoticed -= TransferNoticed;
        _services.MainWindowActivated -= MainWindowActivated;
    }

    /// <summary>Set when the library changed while another window was in front; the gallery reloads when this window is active again.</summary>
    private bool _stale;

    private async void MainWindowActivated(object? sender, EventArgs e)
    {
        if (!_stale) return;
        _stale = false;
        await ReloadAsync();
    }

    private bool _notifying;

    /// <summary>The library changed somewhere else, e.g. references dropped on a tag: show it.</summary>
    private async void LibraryChanged(object? sender, EventArgs e)
    {
        if (_notifying) return;
        // Reloading moves the focus, which would bring the main window in front of a viewer.
        if (!_services.MainWindowActive) { _stale = true; return; }
        await ReloadAsync();
    }

    private void TransferNoticed(object? sender, (string Message, string ProjectId, bool CanShow) notice) =>
        ShowNotice(notice.Message, notice.ProjectId, notice.CanShow);

    /// <summary>A link in this project got its details or poster: show them.</summary>
    private async void LinkDetailsSaved(object? sender, string referenceId)
    {
        if (!_tiles.Any(t => Ids.Comparer.Equals(t.Reference.Id, referenceId))) return;
        if (!_services.MainWindowActive) { _stale = true; return; }
        await ReloadAsync();
    }

    // MARK: Loading and filtering

    public async Task ReloadAsync()
    {
        var (entries, stored) = await _services.WithStoreAsync(s => (s.ProjectReferences(_project.Id), s.Project(_project.Id)));
        var photoId = stored?.ProjectPhotoId;
        // The sort is saved with the project, and may have changed since this copy was read.
        if (stored is not null) (_project.ReferenceSort, _project.ReferenceSortAscending) = (stored.ReferenceSort, stored.ReferenceSortAscending);
        var selected = Gallery.SelectedItems.OfType<ReferenceTile>().Select(t => t.Reference.Id).ToHashSet(Ids.Comparer);
        var pictureHeight = GalleryTileSize.PictureHeight(_tileSize);
        var sorted = ReferenceOrder.Sorted(entries, ReferenceSort.Of(_project), ReferenceSort.IsAscending(_project));
        _tiles = sorted.Select(e => new ReferenceTile(e)
        {
            IsProjectPhoto = Ids.Comparer.Equals(e.Reference.Id, photoId) && ProjectPhotoEntry.CanBe(e.Reference),
            PictureHeight = pictureHeight,
        }).ToList();

        // Drop filters that no longer match anything in the project.
        if (_kind is not null && _tiles.All(t => t.Reference.Kind != _kind)) _kind = null;
        _tags.IntersectWith(_tiles.SelectMany(t => t.Entry.Tags).Select(t => t.NormalizedName));

        ApplyFilter(selected);
        foreach (var tile in _tiles) _ = tile.LoadPictureAsync(_services);
        UpdateTip();
    }

    /// <summary>Add Research from Anywhere once the project has a reference, then Tag Your References at three.</summary>
    private void UpdateTip()
    {
        if (_tip is null || !IsLoaded) return;
        if (BenchBook.Core.Onboarding.ReferencesTip(_services.Settings.TipsSeen, _tiles.Count) is { } id)
            TipViews.Show(_services, _tip, id, Gallery, TeachingTipPlacementMode.Top);
        else if (_tip.IsOpen)
            TipViews.Hide(_tip);
    }

    private void ApplyFilter(ISet<string>? reselect = null)
    {
        var visible = _tiles.Where(Matches).ToList();
        Gallery.ItemsSource = visible;
        if (reselect is not null)
            foreach (var tile in visible.Where(t => reselect.Contains(t.Reference.Id))) Gallery.SelectedItems.Add(tile);

        BuildFilterBar(visible.Count);
        _visibleCount = visible.Count;
        GalleryTileSize.Apply(Gallery, _tileSize, TileTextHeight);
        StatusNowChanged();
        var empty = _tiles.Count == 0;
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        FilterBar.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        NoMatchState.Visibility = !empty && visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A reference shows when it has the chosen kind, if any, and every chosen tag.</summary>
    private bool Matches(ReferenceTile tile)
    {
        if (_kind is not null && tile.Reference.Kind != _kind) return false;
        if (_tags.Count == 0) return true;
        var tags = tile.Entry.Tags.Select(t => t.NormalizedName).ToHashSet(StringComparer.Ordinal);
        return _tags.IsSubsetOf(tags);
    }

    private static readonly string[] KindOrder =
        [ReferenceKind.Image, ReferenceKind.Pdf, ReferenceKind.Markdown, ReferenceKind.Webpage, ReferenceKind.VideoLink, ReferenceKind.TextSnippet, ReferenceKind.Note];

    // MARK: Sorting (#116)

    private void BuildSortMenu()
    {
        var sort = ReferenceSort.Of(_project);
        var ascending = ReferenceSort.IsAscending(_project);
        SortButton.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { new FontIcon { Glyph = "\uE8CB", FontSize = 14 }, new TextBlock { Text = ReferenceSort.DisplayName(sort) } },
        };
        SortMenu.Items.Clear();
        foreach (var choice in ReferenceSort.All)
        {
            var item = new RadioMenuFlyoutItem { Text = ReferenceSort.DisplayName(choice), GroupName = "sort", IsChecked = choice == sort };
            item.Click += async (_, _) => await SortAsync((s, p) => ProjectService.SetReferenceSort(s, p, choice));
            SortMenu.Items.Add(item);
        }
        SortMenu.Items.Add(new MenuFlyoutSeparator());
        foreach (var (text, value) in new[] { ("Ascending", true), ("Descending", false) })
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = text, GroupName = "direction", IsEnabled = ReferenceSort.HasDirection(sort),
                IsChecked = ReferenceSort.HasDirection(sort) && ascending == value,
            };
            item.Click += async (_, _) => await SortAsync((s, p) => ProjectService.SetReferencesAscending(s, p, value));
            SortMenu.Items.Add(item);
        }
    }

    /// <summary>Changes how the project is sorted, then shows the tiles in the new order.</summary>
    private async Task SortAsync(Action<LibraryStore, Project> change)
    {
        try
        {
            _services.WithStore(s => { change(s, _project); return 0; });
        }
        catch (Exception error) when (error is ProjectException or Microsoft.Data.Sqlite.SqliteException)
        {
            await ShowMessage("Couldn't Sort References", error.Message);
            return;
        }
        await ChangedAsync();
    }

    /// <summary>
    /// Moves tiles beside a target, or to the start or end, as the new custom
    /// order. While sorted by Name or Date Added, this starts from the order on screen.
    /// </summary>
    private async Task ArrangeAsync(List<string>? order)
    {
        if (order is null) return;
        try
        {
            _services.WithStore(s => { ProjectService.ArrangeReferences(s, _project, order); return 0; });
        }
        catch (Exception error) when (error is ProjectException or Microsoft.Data.Sqlite.SqliteException)
        {
            await ShowMessage("Couldn't Rearrange References", error.Message);
            return;
        }
        await ChangedAsync();
    }

    private List<string> Order => _tiles.Select(t => t.Reference.Id).ToList();

    private Task MoveToEndAsync(IEnumerable<ReferenceTile> tiles, bool toEnd) =>
        ArrangeAsync(ReferenceOrder.Moving(tiles.Select(t => t.Reference.Id), toEnd,
            Gallery.Items.OfType<ReferenceTile>().Select(t => t.Reference.Id).ToList(), Order));

    private void BuildFilterBar(int visibleCount)
    {
        BuildSortMenu();
        var counts = _tiles.GroupBy(t => t.Reference.Kind).ToDictionary(g => g.Key, g => g.Count());
        TypeButton.Content = _kind is null ? $"All Types ({_tiles.Count})" : $"{ReferenceText.KindPlural(_kind)} ({counts.GetValueOrDefault(_kind)})";
        TypeMenu.Items.Clear();
        var all = new RadioMenuFlyoutItem { Text = $"All Types ({_tiles.Count})", GroupName = "kind", IsChecked = _kind is null };
        all.Click += (_, _) => SetKind(null);
        TypeMenu.Items.Add(all);
        TypeMenu.Items.Add(new MenuFlyoutSeparator());
        foreach (var kind in KindOrder.Where(counts.ContainsKey).Concat(counts.Keys.Except(KindOrder).Order()))
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = $"{ReferenceText.KindPlural(kind)} ({counts[kind]})",
                GroupName = "kind",
                IsChecked = _kind == kind,
                Icon = new FontIcon { Glyph = ReferenceTile.KindGlyph(kind) },
            };
            item.Click += (_, _) => SetKind(kind);
            TypeMenu.Items.Add(item);
        }

        // Tags used in the project, most used first, then by name.
        TagFilters.Children.Clear();
        var tags = _tiles.SelectMany(t => t.Entry.Tags)
            .GroupBy(t => t.NormalizedName)
            .Select(g => (Tag: g.First(), Count: g.Count()))
            .OrderByDescending(t => t.Count).ThenBy(t => t.Tag.Name, NaturalComparer.Instance);
        foreach (var (tag, _) in tags)
        {
            var isOn = _tags.Contains(tag.NormalizedName);
            var color = NamedColors.TagColor(tag.Color);
            var chip = new ToggleButton
            {
                IsChecked = isOn,
                // Tight text centred in a fixed height, so it sits in the middle of the pill.
                Content = new TextBlock { Text = tag.Name, TextLineBounds = TextLineBounds.Tight, VerticalAlignment = VerticalAlignment.Center },
                Height = 28,
                Padding = new Thickness(10, 0, 10, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(12),
                BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(color),
                Background = isOn ? null : new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(40, color.R, color.G, color.B)),
            };
            ToolTipService.SetToolTip(chip, isOn ? $"Stop filtering by “{tag.Name}”" : $"Show only references tagged “{tag.Name}”");
            var normalized = tag.NormalizedName;
            chip.Click += (_, _) => ToggleTag(normalized);
            TagFilters.Children.Add(chip);
        }

        var active = _kind is not null || _tags.Count > 0;
        FilterSummary.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetKind(string? kind)
    {
        _kind = kind;
        ApplyFilter();
    }

    private void ToggleTag(string normalized)
    {
        if (!_tags.Remove(normalized)) _tags.Add(normalized);
        ApplyFilter();
    }

    private void ClearFilters_Click(object sender, RoutedEventArgs e)
    {
        _kind = null;
        _tags.Clear();
        ApplyFilter();
    }

    private List<ReferenceTile> Selection => Gallery.SelectedItems.OfType<ReferenceTile>().ToList();

    // MARK: Adding

    public async Task AddFilesAsync()
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(App.MainWindow!.AppWindow.Id);
        foreach (var type in new[] { ".jpg", ".jpeg", ".png", ".webp", ".heic", ".heif", ".avif", ".pdf", ".md", ".markdown", ".mdown", ".mkd" })
            picker.FileTypeFilter.Add(type);
        var files = await picker.PickMultipleFilesAsync();
        if (files is null || files.Count == 0) return;
        await ImportAsync(files.Select(f => (CapturedItem)new CapturedItem.File(f.Path)).ToList(), []);
    }

    public async Task NewNoteAsync()
    {
        var dialog = new NoteEditorDialog(_services, _project.Id, null) { XamlRoot = XamlRoot };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await ChangedAsync();
    }

    private async Task PasteAsync()
    {
        DataPackageView content;
        try { content = Clipboard.GetContent(); }
        catch (Exception) { return; }
        await CaptureAsync(content);
    }

    private void View_DragOver(object sender, DragEventArgs e)
    {
        DragScroll(e.GetPosition(Gallery));
        if (_draggingIds is not null && e.DataView.Contains(AppServices.ReferencesDragFormat))
        {
            // Tiles from this grid, dropped beside another, rearrange it (#116).
            if (DropPlace(e.GetPosition(Gallery)) is { } place)
            {
                e.AcceptedOperation = DataPackageOperation.Move;
                e.DragUIOverride.IsCaptionVisible = false;
                ShowDropLine(place.Bounds, place.After);
            }
            else
            {
                e.AcceptedOperation = DataPackageOperation.None;
                DropLine.Visibility = Visibility.Collapsed;
            }
            return;
        }
        if (e.DataView.Contains(AppServices.TagDragFormat))
        {
            // A tag from the sidebar, dropped on a tile, tags it (and the rest of the selection, if it's selected).
            if (TileAt(e.GetPosition(Gallery)) is { } tile)
            {
                e.AcceptedOperation = DataPackageOperation.Copy;
                var count = Gallery.SelectedItems.Contains(tile) ? Selection.Count : 1;
                e.DragUIOverride.Caption = count == 1 ? $"Tag “{tile.Title}”" : $"Tag {count:N0} references";
            }
            else
            {
                e.AcceptedOperation = DataPackageOperation.None;
            }
            return;
        }
        if (CaptureReader.CanCapture(e.DataView))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = $"Add to {_project.Name}";
        }
    }

    private void View_DragLeave(object sender, DragEventArgs e)
    {
        StopDragScroll();
        DropLine.Visibility = Visibility.Collapsed;
    }

    // MARK: Scrolling while dragging (#47)

    /// <summary>Where a drag is over the gallery, kept for the timer that scrolls it.</summary>
    private Windows.Foundation.Point _dragPoint;
    private DispatcherTimer? _dragScroll;

    /// <summary>How close to the gallery's top or bottom edge a drag starts scrolling, and the fastest step.</summary>
    private const double DragScrollEdge = 48, DragScrollFastest = 28;

    /// <summary>
    /// A drag near the top or bottom of the gallery, or above or below it, scrolls
    /// it, faster nearer the edge. DragOver only comes when the pointer moves, so a
    /// timer keeps scrolling while it stays there.
    /// </summary>
    private void DragScroll(Windows.Foundation.Point point)
    {
        _dragPoint = point;
        if (DragScrollStep() == 0) { StopDragScroll(); return; }
        if (_dragScroll is not null) return;
        _dragScroll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _dragScroll.Tick += DragScroll_Tick;
        _dragScroll.Start();
    }

    /// <summary>How far to scroll each tick for the drag's place: negative up, positive down, 0 not at all.</summary>
    private double DragScrollStep()
    {
        var height = Gallery.ActualHeight;
        if (height < DragScrollEdge * 3 || _dragPoint.X < 0 || _dragPoint.X > Gallery.ActualWidth) return 0;
        var depth = _dragPoint.Y < DragScrollEdge ? DragScrollEdge - _dragPoint.Y
            : _dragPoint.Y > height - DragScrollEdge ? -(_dragPoint.Y - (height - DragScrollEdge))
            : 0;
        if (depth == 0) return 0;
        var speed = Math.Min(Math.Abs(depth) / DragScrollEdge, 1) * DragScrollFastest;
        return depth > 0 ? -Math.Max(speed, 4) : Math.Max(speed, 4);
    }

    private void DragScroll_Tick(object? sender, object e)
    {
        var step = DragScrollStep();
        if (step == 0 || Scroller is not { } scroller) { StopDragScroll(); return; }
        var target = Math.Clamp(scroller.VerticalOffset + step, 0, scroller.ScrollableHeight);
        if (target == scroller.VerticalOffset) return;
        scroller.ChangeView(null, target, null, disableAnimation: true);
        // The tiles move under the pointer, so the drop line follows them.
        if (_draggingIds is not null && DropLine.Visibility == Visibility.Visible)
        {
            UpdateLayout();
            if (DropPlace(_dragPoint) is { } place) ShowDropLine(place.Bounds, place.After);
            else DropLine.Visibility = Visibility.Collapsed;
        }
    }

    private void StopDragScroll()
    {
        _dragScroll?.Stop();
        _dragScroll = null;
    }

    private async void View_Drop(object sender, DragEventArgs e)
    {
        StopDragScroll();
        DropLine.Visibility = Visibility.Collapsed;
        var deferral = e.GetDeferral();
        try
        {
            if (_draggingIds is { } dragging && e.DataView.Contains(AppServices.ReferencesDragFormat))
            {
                if (DropPlace(e.GetPosition(Gallery)) is { } place)
                    await ArrangeAsync(ReferenceOrder.Moving(dragging, place.Tile.Reference.Id, place.After, Order));
            }
            else if (e.DataView.Contains(AppServices.TagDragFormat))
                await DropTagAsync(e);
            else if (CaptureReader.CanCapture(e.DataView))
                await CaptureAsync(e.DataView);
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async Task DropTagAsync(DragEventArgs e)
    {
        if (TileAt(e.GetPosition(Gallery)) is not { } tile) return;
        if (await e.DataView.GetDataAsync(AppServices.TagDragFormat) is not string tagId) return;
        var targets = Gallery.SelectedItems.Contains(tile) ? Selection : [tile];
        var ids = targets.Select(t => t.Reference.Id).ToList();
        try
        {
            _services.WithStore(s => { s.AddTag(tagId, ids); return 0; });
        }
        catch (Microsoft.Data.Sqlite.SqliteException error)
        {
            await ShowMessage("Couldn't Change Tags", error.Message);
            return;
        }
        await ChangedAsync();
    }

    /// <summary>
    /// Where dragged tiles would land: beside the tile under the point, before it
    /// over its left half and after it over its right half. Null over a tile being dragged.
    /// </summary>
    private (ReferenceTile Tile, bool After, Windows.Foundation.Rect Bounds)? DropPlace(Windows.Foundation.Point point)
    {
        foreach (var tile in Gallery.Items.OfType<ReferenceTile>())
        {
            if (Gallery.ContainerFromItem(tile) is not FrameworkElement container) continue;
            var bounds = container.TransformToVisual(Gallery).TransformBounds(new Windows.Foundation.Rect(0, 0, container.ActualWidth, container.ActualHeight));
            if (!bounds.Contains(point)) continue;
            if (_draggingIds is { } dragging && dragging.Contains(tile.Reference.Id, Ids.Comparer)) return null;
            return (tile, point.X > bounds.X + bounds.Width / 2, bounds);
        }
        return null;
    }

    private void ShowDropLine(Windows.Foundation.Rect bounds, bool after)
    {
        DropLine.Height = bounds.Height;
        Canvas.SetLeft(DropLine, (after ? bounds.Right : bounds.Left) - DropLine.Width / 2);
        Canvas.SetTop(DropLine, bounds.Top);
        DropLine.Visibility = Visibility.Visible;
    }

    /// <summary>The tile under a point in the gallery, if any.</summary>
    private ReferenceTile? TileAt(Windows.Foundation.Point point)
    {
        foreach (var tile in Gallery.Items.OfType<ReferenceTile>())
        {
            if (Gallery.ContainerFromItem(tile) is not FrameworkElement container) continue;
            var bounds = container.TransformToVisual(Gallery).TransformBounds(new Windows.Foundation.Rect(0, 0, container.ActualWidth, container.ActualHeight));
            if (bounds.Contains(point)) return tile;
        }
        return null;
    }

    /// <summary>Reads files, links, pictures and text from a drop or the clipboard, then imports them.</summary>
    private async Task CaptureAsync(DataPackageView data)
    {
        Busy.Visibility = Visibility.Visible;
        CaptureReport? report;
        IReadOnlyList<string> playlists;
        try
        {
            (report, playlists) = await CaptureReader.CaptureAsync(_services, data, _project.Id);
        }
        finally
        {
            Busy.Visibility = Visibility.Collapsed;
        }
        await ChangedAsync();
        if (report is not null) await ShowMessage(report.Title, report.Message);
        // Only one dialog shows at a time, so playlists come after the report, one after another.
        await PlaylistDialog.ShowForAsync(_services, XamlRoot, _project, playlists, ChangedAsync);
    }

    private async Task ImportAsync(IReadOnlyList<CapturedItem> items, IReadOnlyList<string> skipped)
    {
        Busy.Visibility = Visibility.Visible;
        CaptureReport? report;
        try
        {
            report = await CaptureReader.ImportAsync(_services, items, skipped, _project.Id);
        }
        finally
        {
            Busy.Visibility = Visibility.Collapsed;
        }
        await ChangedAsync();
        if (report is not null) await ShowMessage(report.Title, report.Message);
    }

    private async Task SetProjectPhotoAsync(string? referenceId)
    {
        try
        {
            await _services.WithStoreAsync(s => { s.SetProjectPhoto(_project.Id, referenceId); return 0; });
        }
        catch (Microsoft.Data.Sqlite.SqliteException error)
        {
            await ShowMessage("Something Went Wrong", error.Message);
            return;
        }
        await ChangedAsync();
    }

    private async Task ChangedAsync()
    {
        await ReloadAsync();
        _notifying = true;
        try { _services.NotifyLibraryChanged(); }
        finally { _notifying = false; }
    }

    // MARK: Dragging tiles out

    /// <summary>Drags the selected references, to drop on a project or tag in the sidebar.</summary>
    private void Gallery_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        var ids = e.Items.OfType<ReferenceTile>().Select(t => t.Reference.Id).ToList();
        if (ids.Count == 0 || _marquee is not null)
        {
            e.Cancel = true;
            return;
        }
        e.Data.SetData(AppServices.ReferencesDragFormat, string.Join(",", ids));
        e.Data.RequestedOperation = DataPackageOperation.Move | DataPackageOperation.Copy;
        _draggingIds = ids;
    }

    /// <summary>The references being dragged from this grid, which can be dropped beside another tile to rearrange them.</summary>
    private List<string>? _draggingIds;

    private void Gallery_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        _draggingIds = null;
        StopDragScroll();
        DropLine.Visibility = Visibility.Collapsed;
    }

    // MARK: The selection rectangle

    /// <summary>Where the drag began, in the gallery's scrolled content, so it stays put while scrolling.</summary>
    private Windows.Foundation.Point? _marquee;
    private Windows.Foundation.Point _marqueePointer;
    private HashSet<ReferenceTile> _marqueeStartSelection = [];
    private ScrollViewer? _scroller;
    private DispatcherTimer? _autoScroll;

    /// <summary>How close to the top or bottom edge the pointer must be to scroll, and how far each step goes.</summary>
    private const double ScrollEdge = 32, ScrollStep = 24;

    private ScrollViewer? Scroller => _scroller ??= FindScroller(Gallery);

    private static ScrollViewer? FindScroller(DependencyObject root)
    {
        for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer scroller) return scroller;
            if (FindScroller(child) is { } found) return found;
        }
        return null;
    }

    private Windows.Foundation.Point Offset => new(Scroller?.HorizontalOffset ?? 0, Scroller?.VerticalOffset ?? 0);

    private void Gallery_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Gallery);
        if (!point.Properties.IsLeftButtonPressed || IsOnTile(e.OriginalSource as DependencyObject) || IsOnScrollBar(e.OriginalSource as DependencyObject)) return;
        var adding = e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Control) || e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Shift);
        _marqueeStartSelection = adding ? Selection.ToHashSet() : [];
        if (!adding) Gallery.SelectedItems.Clear();
        var offset = Offset;
        _marquee = new Windows.Foundation.Point(point.Position.X + offset.X, point.Position.Y + offset.Y);
        _marqueePointer = point.Position;
        Gallery.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void Gallery_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_marquee is null) return;
        _marqueePointer = e.GetCurrentPoint(Gallery).Position;
        UpdateMarquee();
        // Near the top or bottom edge, keep scrolling while the pointer stays there.
        var nearEdge = _marqueePointer.Y < ScrollEdge || _marqueePointer.Y > Gallery.ActualHeight - ScrollEdge;
        if (nearEdge && _autoScroll is null)
        {
            _autoScroll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            _autoScroll.Tick += AutoScroll_Tick;
            _autoScroll.Start();
        }
        e.Handled = true;
    }

    private void AutoScroll_Tick(object? sender, object e)
    {
        if (_marquee is null || Scroller is not { } scroller) { StopAutoScroll(); return; }
        var step = _marqueePointer.Y < ScrollEdge ? -ScrollStep
            : _marqueePointer.Y > Gallery.ActualHeight - ScrollEdge ? ScrollStep
            : 0;
        if (step == 0) { StopAutoScroll(); return; }
        scroller.ChangeView(null, Math.Clamp(scroller.VerticalOffset + step, 0, scroller.ScrollableHeight), null, disableAnimation: true);
        UpdateMarquee();
    }

    private void StopAutoScroll()
    {
        _autoScroll?.Stop();
        _autoScroll = null;
    }

    /// <summary>Draws the rectangle from where the drag began to the pointer, and selects every tile it touches.</summary>
    private void UpdateMarquee()
    {
        if (_marquee is not { } startInContent) return;
        var offset = Offset;
        var start = new Windows.Foundation.Point(startInContent.X - offset.X, startInContent.Y - offset.Y);
        var rect = new Windows.Foundation.Rect(start, _marqueePointer);
        if (rect.Width < 4 && rect.Height < 4 && Marquee.Visibility == Visibility.Collapsed) return;

        // Draw only the part inside the gallery; the rest has scrolled out of view.
        var visible = rect;
        visible.Intersect(new Windows.Foundation.Rect(0, 0, Gallery.ActualWidth, Gallery.ActualHeight));
        if (visible.IsEmpty) visible = new Windows.Foundation.Rect(0, 0, 0, 0);
        Marquee.Visibility = Visibility.Visible;
        Canvas.SetLeft(Marquee, visible.X);
        Canvas.SetTop(Marquee, visible.Y);
        Marquee.Width = visible.Width;
        Marquee.Height = visible.Height;

        // Select every tile the rectangle touches, plus what was selected before when adding.
        foreach (var tile in Gallery.Items.OfType<ReferenceTile>())
        {
            if (Gallery.ContainerFromItem(tile) is not FrameworkElement container) continue;
            var bounds = container.TransformToVisual(Gallery).TransformBounds(new Windows.Foundation.Rect(0, 0, container.ActualWidth, container.ActualHeight));
            var selected = Intersects(rect, bounds) || _marqueeStartSelection.Contains(tile);
            var isSelected = Gallery.SelectedItems.Contains(tile);
            if (selected && !isSelected) Gallery.SelectedItems.Add(tile);
            else if (!selected && isSelected) Gallery.SelectedItems.Remove(tile);
        }
    }

    private void Gallery_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_openOnRelease is not null) OpenPending();
        if (_marquee is null) return;
        EndMarquee();
        Gallery.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void Gallery_PointerCaptureLost(object sender, PointerRoutedEventArgs e) => EndMarquee();

    private void EndMarquee()
    {
        _marquee = null;
        StopAutoScroll();
        Marquee.Visibility = Visibility.Collapsed;
    }

    private static bool Intersects(Windows.Foundation.Rect a, Windows.Foundation.Rect b) =>
        a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;

    private static bool IsOnTile(DependencyObject? element)
    {
        for (; element is not null; element = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(element))
            if (element is GridViewItem) return true;
        return false;
    }

    private static bool IsOnScrollBar(DependencyObject? element)
    {
        for (; element is not null; element = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(element))
            if (element is ScrollBar) return true;
        return false;
    }

    // MARK: Opening

    private ReferenceTile? _openOnRelease;
    private DispatcherTimer? _openFallback;

    /// <summary>
    /// A double-click arrives while the button is still down. Opening a viewer then
    /// loses it behind this window, which takes the focus back when the button is
    /// released, so the viewer opens once the click has finished.
    /// </summary>
    private void Gallery_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not ReferenceTile tile) return;
        e.Handled = true;
        _openOnRelease = tile;
        // In case no release follows, e.g. some pens.
        _openFallback?.Stop();
        _openFallback = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _openFallback.Tick += (_, _) => OpenPending();
        _openFallback.Start();
    }

    private void OpenPending()
    {
        _openFallback?.Stop();
        _openFallback = null;
        if (_openOnRelease is not { } tile) return;
        _openOnRelease = null;

        // The double-click's first click selected just this tile. If it was one of several
        // selected a moment ago, open those together, and put the selection back.
        if (_earlierSelection is { } earlier && earlier.Contains(tile) && DateTime.UtcNow - _earlierSelectionLost < TimeSpan.FromSeconds(1.5))
        {
            Gallery.SelectedItems.Clear();
            foreach (var other in earlier.Where(_tiles.Contains)) Gallery.SelectedItems.Add(other);
        }
        _earlierSelection = null;
        // After the gallery has finished handling the release, including focusing the tile.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () => await OpenAsync(tile));
    }

    private List<ReferenceTile> _selectionNow = [];
    private List<ReferenceTile>? _earlierSelection;
    private DateTime _earlierSelectionLost;

    /// <summary>Remembers a selection of several tiles when a plain click narrows it to one, for a double-click that follows.</summary>
    private void Gallery_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var now = Selection;
        if (_selectionNow.Count > 1 && now.Count == 1 && _selectionNow.Contains(now[0]))
        {
            _earlierSelection = _selectionNow;
            _earlierSelectionLost = DateTime.UtcNow;
        }
        _selectionNow = now;
        StatusNowChanged();
    }

    private async void Gallery_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case Windows.System.VirtualKey.Enter when Selection.Count > 0:
                e.Handled = true;
                await OpenAsync(Selection[0]);
                break;
            case Windows.System.VirtualKey.Space when Selection.Count > 0:
                e.Handled = true;
                if (Selection[0].Entry.Asset is not null) await OpenFileAsync(Selection[0]);
                else await OpenAsync(Selection[0]);
                break;
            case Windows.System.VirtualKey.Delete when Selection.Count > 0:
                e.Handled = true;
                await DeleteAsync(Selection);
                break;
        }
    }

    private async Task OpenAsync(ReferenceTile tile)
    {
        // With two to four images selected, opening one compares them.
        var images = Selection.Where(t => t.Reference.Kind == ReferenceKind.Image).ToList();
        if (tile.Reference.Kind == ReferenceKind.Image && images.Contains(tile) && images.Count is >= 2 and <= Viewers.CompareWindow.MaxImages && images.Count == Selection.Count)
        {
            Viewers.CompareWindow.Show(_services, images.Select(t => t.Entry).ToList());
            return;
        }
        if (await ReferenceActions.Open(XamlRoot, _services, tile.Entry)) await ChangedAsync();
    }

    private Task OpenFileAsync(ReferenceTile tile) => ReferenceActions.OpenFile(XamlRoot, _services, tile.Entry);

    private async Task EditNoteAsync(ReferenceTile tile)
    {
        if (await ReferenceActions.EditNote(XamlRoot, _services, tile.Entry)) await ChangedAsync();
    }

    private async Task EditDetailsAsync(ReferenceTile tile)
    {
        if (await ReferenceActions.EditDetails(XamlRoot, _services, tile.Entry)) await ChangedAsync();
    }

    // MARK: Right-click

    private void Gallery_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        var tile = (args.OriginalSource as FrameworkElement)?.DataContext as ReferenceTile;
        if (tile is null) return;
        args.Handled = true;
        if (!Gallery.SelectedItems.Contains(tile))
        {
            Gallery.SelectedItems.Clear();
            Gallery.SelectedItems.Add(tile);
        }
        var selection = Selection;
        var menu = selection.Count == 1 ? MenuFor(tile) : MenuFor(selection);
        if (args.TryGetPosition(Gallery, out var point))
            menu.ShowAt(Gallery, new FlyoutShowOptions { Position = point });
        else
            menu.ShowAt(args.OriginalSource as FrameworkElement ?? Gallery);
    }

    private MenuFlyout MenuFor(ReferenceTile tile)
    {
        var reference = tile.Reference;
        var menu = new MenuFlyout();
        void Add(string text, Func<Task> action, Symbol? icon = null)
        {
            var item = new MenuFlyoutItem { Text = text };
            if (icon is { } symbol) item.Icon = new SymbolIcon(symbol);
            item.Click += async (_, _) => await action();
            menu.Items.Add(item);
        }

        Add("Open", () => OpenAsync(tile), Symbol.OpenFile);
        if (tile.Entry.Asset is not null) Add("Open in Default App", () => OpenFileAsync(tile));
        if (reference.Kind == ReferenceKind.Pdf)
            Add("Export Marked-Up Copy…", () => Viewers.PdfViewerWindow.ExportMarkedUpCopy(_services, tile.Entry, XamlRoot, App.MainWindow!.AppWindow.Id));
        foreach (var moment in tile.Entry.Moments)
            Add($"Open at {VideoLink.Format(moment.OffsetSeconds)}",
                () => Opener.OpenLink(VideoLink.PlaybackUrl(reference.SourcePageUrl ?? "", moment.OffsetSeconds)));
        if (reference.SourcePageUrl is not null && reference.Kind is not (ReferenceKind.Webpage or ReferenceKind.VideoLink))
            Add("Open Source Page", () => Opener.OpenLink(reference.SourcePageUrl), Symbol.World);

        if (reference.Kind is ReferenceKind.Webpage or ReferenceKind.VideoLink)
            Add(reference.Kind == ReferenceKind.Webpage ? "Refresh Page Preview" : "Refresh Video Details", () =>
            {
                _services.FetchLinkDetails(new[] { reference.Id }, evenIfOff: true);
                return Task.CompletedTask;
            }, Symbol.Refresh);
        // A playlist link saved from the browser, or a video saved while watching a playlist, can still bring in the rest.
        if (reference.Kind is ReferenceKind.Webpage or ReferenceKind.VideoLink && VideoPlaylist.PlaylistId(reference.SourcePageUrl) is not null)
            Add("Add Videos from Playlist…", () => PlaylistDialog.ShowForAsync(_services, XamlRoot, _project, new[] { reference.SourcePageUrl! }, ChangedAsync), Symbol.List);

        menu.Items.Add(new MenuFlyoutSeparator());
        if (reference.Kind == ReferenceKind.Note) Add("Edit Note…", () => EditNoteAsync(tile), Symbol.Edit);
        else Add("Edit Details…", () => EditDetailsAsync(tile), Symbol.Edit);
        Add("Edit Tags…", () => EditTagsAsync([tile]), Symbol.Tag);
        // An image with its file can be the project photo, as a build photo can.
        if (ProjectPhotoEntry.CanBe(reference))
            Add(tile.IsProjectPhoto ? "Remove as Project Photo" : "Set as Project Photo", () => SetProjectPhotoAsync(tile.IsProjectPhoto ? null : reference.Id));
        menu.Items.Add(TagsMenu([tile]));

        if (tile.Entry.Tags.Count > 0)
        {
            var filterBy = new MenuFlyoutSubItem { Text = "Filter by Tag" };
            foreach (var tag in tile.Entry.Tags)
            {
                var item = new MenuFlyoutItem { Text = tag.Name };
                var normalized = tag.NormalizedName;
                item.Click += (_, _) => { _tags.Add(normalized); ApplyFilter(); };
                filterBy.Items.Add(item);
            }
            menu.Items.Add(filterBy);
        }
        var only = new MenuFlyoutItem { Text = $"Show Only {ReferenceText.KindPlural(reference.Kind)}" };
        only.Click += (_, _) => SetKind(reference.Kind);
        menu.Items.Add(only);

        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Move to Start", () => MoveToEndAsync(new[] { tile }, toEnd: false));
        Add("Move to End", () => MoveToEndAsync(new[] { tile }, toEnd: true));
        menu.Items.Add(TransferMenu([tile], TransferMode.Move));
        menu.Items.Add(TransferMenu([tile], TransferMode.Copy));
        if (EntrySheetRules.CanShow(reference))
            Add("Add to Entry Sheet", () => AddToEntrySheetAsync([tile]));
        if (reference.Kind == ReferenceKind.Image)
            Add("Open Side by Side", () => { Viewers.CompareWindow.Show(_services, new[] { tile.Entry }); return Task.CompletedTask; });

        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Delete…", () => DeleteAsync([tile]), Symbol.Delete);
        return menu;
    }

    private MenuFlyout MenuFor(List<ReferenceTile> tiles)
    {
        var menu = new MenuFlyout();
        var editTags = new MenuFlyoutItem { Text = "Edit Tags…", Icon = new SymbolIcon(Symbol.Tag) };
        editTags.Click += async (_, _) => await EditTagsAsync(tiles);
        menu.Items.Add(editTags);
        menu.Items.Add(TagsMenu(tiles));
        var toStart = new MenuFlyoutItem { Text = "Move to Start" };
        toStart.Click += async (_, _) => await MoveToEndAsync(tiles, toEnd: false);
        menu.Items.Add(toStart);
        var toEnd = new MenuFlyoutItem { Text = "Move to End" };
        toEnd.Click += async (_, _) => await MoveToEndAsync(tiles, toEnd: true);
        menu.Items.Add(toEnd);
        menu.Items.Add(TransferMenu(tiles, TransferMode.Move));
        menu.Items.Add(TransferMenu(tiles, TransferMode.Copy));
        var images = tiles.Where(t => EntrySheetRules.CanShow(t.Reference)).ToList();
        if (images.Count > 0)
        {
            var addToSheet = new MenuFlyoutItem { Text = images.Count == 1 ? "Add 1 Image to Entry Sheet" : $"Add {images.Count:N0} Images to Entry Sheet" };
            addToSheet.Click += async (_, _) => await AddToEntrySheetAsync(images);
            menu.Items.Add(addToSheet);
        }
        if (tiles.All(t => t.Reference.Kind == ReferenceKind.Image) && tiles.Count <= Viewers.CompareWindow.MaxImages)
        {
            var compare = new MenuFlyoutItem { Text = "Open Side by Side" };
            compare.Click += (_, _) => Viewers.CompareWindow.Show(_services, tiles.Select(t => t.Entry).ToList());
            menu.Items.Add(compare);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var delete = new MenuFlyoutItem { Text = $"Delete {tiles.Count:N0} References…", Icon = new SymbolIcon(Symbol.Delete) };
        delete.Click += async (_, _) => await DeleteAsync(tiles);
        menu.Items.Add(delete);
        return menu;
    }

    /// <summary>Adds image references to the project's entry sheet, starting it if needed, and brings its window forward.</summary>
    private async Task AddToEntrySheetAsync(List<ReferenceTile> tiles)
    {
        try
        {
            Viewers.EntrySheetWindow.Add(_services, _project.Id, null, tiles.Select(t => t.Reference).ToList());
        }
        catch (Microsoft.Data.Sqlite.SqliteException error)
        {
            await ReferenceActions.Message(XamlRoot, "Couldn't Add to Entry Sheet", error.Message);
        }
    }

    // MARK: Tags

    public async Task EditTagsAsync(List<ReferenceTile> tiles)
    {
        if (tiles.Count == 0) tiles = Selection;
        if (tiles.Count == 0) return;
        var dialog = new ReferenceTagsDialog(_services, tiles.Select(t => t.Entry).ToList()) { XamlRoot = XamlRoot };
        await dialog.ShowAsync();
        if (dialog.Changed) await ChangedAsync();
    }

    /// <summary>"Tags ▸": the library's tags, ticked when every chosen reference has it.</summary>
    private MenuFlyoutSubItem TagsMenu(List<ReferenceTile> tiles)
    {
        var menu = new MenuFlyoutSubItem { Text = "Tags" };
        var ids = tiles.Select(t => t.Reference.Id).ToList();
        foreach (var usage in _services.WithStore(s => s.TagsByUsage()))
        {
            var tag = usage.Tag;
            var onAll = tiles.All(t => t.Entry.Tags.Any(x => Ids.Comparer.Equals(x.Id, tag.Id)));
            var item = new ToggleMenuFlyoutItem { Text = tag.Name, IsChecked = onAll, Icon = TagCommands.Dot(tag.Color) };
            item.Click += async (_, _) =>
            {
                _services.WithStore(s => { if (onAll) s.RemoveTag(tag.Id, ids); else s.AddTag(tag.Id, ids); return 0; });
                await ChangedAsync();
            };
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuFlyoutItem { Text = "No Tags", IsEnabled = false });
        return menu;
    }

    // MARK: Moving and copying

    private string? _noticeProjectId;

    /// <summary>"Move to Project ▸" or "Copy to Project ▸", listing the other projects.</summary>
    private MenuFlyoutSubItem TransferMenu(List<ReferenceTile> tiles, TransferMode mode)
    {
        var menu = new MenuFlyoutSubItem { Text = mode == TransferMode.Move ? "Move to Project" : "Copy to Project" };
        var projects = _services.WithStore(s => s.Projects())
            .Where(p => !Ids.Comparer.Equals(p.Id, _project.Id))
            .OrderBy(p => p.Name, NaturalComparer.Instance);
        foreach (var project in projects)
        {
            var item = new MenuFlyoutItem { Text = project.Name };
            item.Click += async (_, _) => await TransferAsync(tiles, project, mode);
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuFlyoutItem { Text = "No Other Projects", IsEnabled = false });
        return menu;
    }

    private async Task TransferAsync(List<ReferenceTile> tiles, Project target, TransferMode mode)
    {
        var ids = tiles.Select(t => t.Reference.Id).ToList();
        TransferResult result;
        try
        {
            result = await _services.WithStoreAsync(s => ReferenceTransfer.Transfer(s, _services.Location, ids, target.Id, mode));
        }
        catch (Exception error) when (error is CaptureException or Microsoft.Data.Sqlite.SqliteException)
        {
            await ShowMessage(mode == TransferMode.Move ? "Couldn't Move" : "Couldn't Copy", error.Message);
            return;
        }
        await ChangedAsync();
        ShowNotice(result.Notice(mode, target.Name), target.Id, result.Transferred.Count > 0);
    }

    /// <summary>"Moved 3 references to F-16C.", with "Show F-16C".</summary>
    private void ShowNotice(string message, string projectId, bool canShow)
    {
        var name = _services.WithStore(s => s.Project(projectId))?.Name ?? "Project";
        _noticeProjectId = projectId;
        Notice.Message = message;
        NoticeAction.Content = $"Show {name}";
        NoticeAction.Visibility = canShow ? Visibility.Visible : Visibility.Collapsed;
        Notice.IsOpen = true;
    }

    private void NoticeAction_Click(object sender, RoutedEventArgs e)
    {
        Notice.IsOpen = false;
        if (_noticeProjectId is { } id) _services.ShowProject?.Invoke(id);
    }

    // MARK: Deleting

    private async Task DeleteAsync(List<ReferenceTile> tiles)
    {
        if (tiles.Count == 0) return;
        var confirm = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = tiles.Count == 1 ? $"Delete “{tiles[0].Title}”?" : $"Delete {tiles.Count:N0} References?",
            Content = new TextBlock
            {
                Text = tiles.Count == 1
                    ? "This removes the reference and its saved copy from BenchBook. This can't be undone."
                    : "This removes the references and their saved copies from BenchBook. This can't be undone.",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        var ids = tiles.Select(t => t.Reference.Id).ToList();
        try
        {
            await _services.WithStoreAsync(s => { ReferenceService.Delete(s, _services.Location, ids); return 0; });
        }
        catch (Microsoft.Data.Sqlite.SqliteException error)
        {
            await ShowMessage("Couldn't Delete", error.Message);
        }
        await ChangedAsync();
    }

    // MARK: Buttons in the empty state

    private async void AddFiles_Click(object sender, RoutedEventArgs e) => await AddFilesAsync();

    private async void NewNote_Click(object sender, RoutedEventArgs e) => await NewNoteAsync();

    private Task ShowMessage(string title, string message) => ReferenceActions.Message(XamlRoot, title, message);
}
