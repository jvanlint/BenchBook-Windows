using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices.WindowsRuntime;
using BenchBook.App.Services;
using BenchBook.App.Views;
using BenchBook.Core;
using BenchBook.Core.BuildPhotos;
using BenchBook.Core.EntrySheets;
using BenchBook.Core.Model;
using BenchBook.Core.Store;
using BenchBook.Pdf;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace BenchBook.App.Viewers;

/// <summary>
/// A project's competition entry sheet (screens.md, "Entry sheet window"): the
/// form on the left, the PDF as it will print on the right, and Export PDF….
/// One window per project.
/// </summary>
internal sealed partial class EntrySheetWindow : Window
{
    private static readonly Dictionary<string, EntrySheetWindow> Open = new(Ids.Comparer);

    /// <summary>Opens the project's entry sheet window, or brings it forward.</summary>
    public static void Show(AppServices services, string projectId)
    {
        if (Open.TryGetValue(projectId, out var window))
        {
            window.Reload();
            WindowFrames.Present(window);
            return;
        }
        if (services.WithStore(s => s.Project(projectId)) is null) return;
        WindowFrames.Present(new EntrySheetWindow(services, projectId));
    }

    /// <summary>Closes the window of a project that's been deleted.</summary>
    public static void CloseFor(string projectId)
    {
        if (!Open.TryGetValue(projectId, out var window)) return;
        window._gone = true;
        window.Close();
    }

    /// <summary>
    /// Adds build photos, or image references, to the project's sheet, starting
    /// it if needed, and brings the window forward. Throws SqliteException.
    /// </summary>
    public static void Add(AppServices services, string projectId, IReadOnlyList<BuildPhoto>? photos, IReadOnlyList<Reference>? references)
    {
        if (Open.TryGetValue(projectId, out var window)) window.SaveNow();
        var started = services.WithStore(s =>
        {
            var had = s.EntrySheet(projectId) is not null;
            if (photos is not null) EntrySheetService.AddBuildPhotos(s, projectId, photos);
            if (references is not null) EntrySheetService.AddReferences(s, projectId, references);
            return !had;
        });
        if (started) services.NotifyEntrySheetStarted(projectId);
        Show(services, projectId);
    }

    private readonly AppServices _services;
    private readonly string _projectId;
    private readonly DispatcherQueueTimer _saveTimer;
    private readonly HashSet<EntrySheetItem> _changedItems = [];
    private readonly ConcurrentDictionary<string, SheetImage?> _images = new(StringComparer.OrdinalIgnoreCase);
    private readonly (double Width, double Height) _paper = DefaultPaper.Size();
    private readonly AppBarButton _export;
    private readonly ContentControl _body = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch, IsTabStop = false };
    private readonly StackPanel _pages = new() { Spacing = 16, Padding = new Thickness(24) };

    private Project _project;
    private EntrySheet? _sheet;
    private List<EntrySheetItem> _items = [];
    private bool _dirty;
    private bool _gone;
    private int _previewVersion;

    private EntrySheetWindow(AppServices services, string projectId)
    {
        _services = services;
        _projectId = projectId;
        _project = services.WithStore(s => s.Project(projectId))!;
        Open[projectId] = this;

        SystemBackdrop = new MicaBackdrop();
        AppWindow.SetIcon(App.IconPath);
        WindowFrames.Restore(this, services, "entrySheet", 1200, 860);
        Closed += (_, _) =>
        {
            if (!_gone) SaveNow();
            Open.Remove(projectId);
            WindowFrames.Save(this, services, "entrySheet");
        };
        Activated += (_, args) =>
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated) Reload();
        };

        _saveTimer = DispatcherQueue.CreateTimer();
        _saveTimer.Interval = TimeSpan.FromMilliseconds(600);
        _saveTimer.IsRepeating = false;
        _saveTimer.Tick += (_, _) => SaveNow();

        _export = new AppBarButton { Label = "Export PDF…", Icon = new FontIcon { Glyph = "\uEDE1" } };
        ToolTipService.SetToolTip(_export, "Export PDF (Ctrl+E)");
        _export.KeyboardAccelerators.Add(new KeyboardAccelerator { Key = Windows.System.VirtualKey.E, Modifiers = Windows.System.VirtualKeyModifiers.Control });
        _export.Click += async (_, _) => await ExportAsync();
        var commands = new CommandBar { DefaultLabelPosition = CommandBarDefaultLabelPosition.Right, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), HorizontalAlignment = HorizontalAlignment.Right };
        commands.PrimaryCommands.Add(_export);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(commands);
        Grid.SetRow(_body, 1);
        root.Children.Add(_body);
        Content = root;

        Load();
        Build();
    }

    // MARK: Data

    private void Load()
    {
        var (project, sheet, items) = _services.WithStore(s =>
        {
            var sheet = s.EntrySheet(_projectId);
            return (s.Project(_projectId), sheet, sheet is null ? [] : s.EntrySheetItems(sheet.Id));
        });
        if (project is not null) _project = project;
        _sheet = sheet;
        _items = items;
        Title = $"{_project.Name} — Entry Sheet";
    }

    /// <summary>Catches up with changes made elsewhere, e.g. pictures added or deleted, or the project renamed.</summary>
    private void Reload()
    {
        if (_gone) return;
        SaveNow();
        var hadSheet = _sheet is not null;
        var before = string.Join(",", _items.Select(i => $"{i.Id}:{i.Position}"));
        var photoBefore = _project.ProjectPhotoId;
        var nameBefore = _project.Name;
        var (sheet, items) = (_sheet, _items);
        Load();
        var after = string.Join(",", _items.Select(i => $"{i.Id}:{i.Position}"));
        if (hadSheet != (_sheet is not null) || before != after || photoBefore != _project.ProjectPhotoId || nameBefore != _project.Name) Build();
        else if (sheet is not null && _sheet is not null) (_sheet, _items) = (sheet, items); // The form edits these.
    }

    private IEnumerable<EntrySheetItem> Section(bool photos) =>
        EntrySheetRules.InOrder(_items.Where(i => (i.BuildPhotoId is not null) == photos));

    /// <summary>Marks the sheet changed: it's saved once typing pauses, and the PDF redrawn.</summary>
    private void Changed()
    {
        _dirty = true;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SaveNow()
    {
        _saveTimer.Stop();
        if (!_dirty || _sheet is null || _gone) return;
        _dirty = false;
        try
        {
            var changed = _changedItems.ToList();
            _changedItems.Clear();
            _services.WithStore(s => EntrySheetService.Save(s, _sheet, changed));
        }
        catch (SqliteException error)
        {
            _ = Message("Couldn't Save Entry Sheet", error.Message);
        }
        _ = RefreshPreviewAsync();
    }

    private async Task Message(string title, string text)
    {
        if (Content?.XamlRoot is { } root) await ReferenceActions.Message(root, title, text);
    }

    // MARK: Layout

    private void Build()
    {
        if (_sheet is null)
        {
            _export.IsEnabled = false;
            _body.Content = EmptyState();
            return;
        }
        _export.IsEnabled = true;

        var grid = new Grid();
        var formColumn = new ColumnDefinition { Width = new GridLength(440), MinWidth = 320 };
        grid.ColumnDefinitions.Add(formColumn);
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 240 });

        var form = new ScrollViewer { Content = Form(_sheet), Padding = new Thickness(24, 0, 20, 24) };
        grid.Children.Add(form);

        var splitter = new SplitterHandle(formColumn, grid);
        Grid.SetColumn(splitter, 1);
        grid.Children.Add(splitter);

        // The page list outlives each redraw of the form: take it out of the last
        // preview first, as an element can only have one parent.
        if (_pages.Parent is ScrollViewer previous) previous.Content = null;
        var preview = new ScrollViewer
        {
            Content = _pages,
            Background = (Brush)Application.Current.Resources["LayerFillColorDefaultBrush"],
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(preview, "Entry sheet PDF");
        Grid.SetColumn(preview, 2);
        grid.Children.Add(preview);

        _body.Content = grid;
        _ = RefreshPreviewAsync();
    }

    private UIElement EmptyState()
    {
        var panel = new StackPanel { Spacing = 12, MaxWidth = 440, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new TextBlock { Text = "No Entry Sheet", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], HorizontalAlignment = HorizontalAlignment.Center });
        panel.Children.Add(new TextBlock
        {
            Text = "Make a PDF to hand in with this model at a competition: a cover sheet, the work done with build photos, and the references for its colour scheme.",
            TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        });
        var start = new Button { Content = "Start Entry Sheet", HorizontalAlignment = HorizontalAlignment.Center, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        start.Click += async (_, _) =>
        {
            try
            {
                _services.WithStore(s => EntrySheetService.Start(s, _projectId));
            }
            catch (Exception error) when (error is SqliteException or InvalidOperationException)
            {
                await Message("Couldn't Start Entry Sheet", error.Message);
                return;
            }
            _services.NotifyEntrySheetStarted(_projectId);
            Load();
            Build();
        };
        panel.Children.Add(start);
        return panel;
    }

    private static TextBlock Heading(string text) => new()
    {
        Text = text, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], Margin = new Thickness(0, 20, 0, 0),
    };

    private static TextBlock Footnote(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
    };

    /// <summary>
    /// A text field. WinUI can report a change for the text it was given, so
    /// only text that differs from what's stored counts as an edit.
    /// </summary>
    private TextBox Field(string header, Func<string?> get, string placeholder, Action<string> set, bool multiline = false)
    {
        var box = new TextBox { Header = header, PlaceholderText = placeholder };
        if (multiline)
        {
            // Before Text: a TextBox keeps only the first line of text set while it's single-line.
            box.AcceptsReturn = true;
            box.TextWrapping = TextWrapping.Wrap;
            box.MinHeight = 96;
        }
        box.Text = get() ?? "";
        box.TextChanged += (_, _) =>
        {
            var text = Lines(box.Text);
            if (text == (get() ?? "")) return;
            set(text);
            Changed();
        };
        return box;
    }

    /// <summary>A text box's text with "\n" line breaks, as stored. WinUI's TextBox gives "\r".</summary>
    private static string Lines(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    private StackPanel Form(EntrySheet sheet)
    {
        var form = new StackPanel { Spacing = 12, Margin = new Thickness(0, 0, 0, 12) };

        // Cover
        form.Children.Add(Heading("Cover"));
        form.Children.Add(Field("Model name", () => sheet.ModelName, _project.Name, t => sheet.ModelName = t));
        var entryClass = new ComboBox { Header = "Class", Items = { "Open", "Out of Box" }, MinWidth = 200 };
        entryClass.SelectedIndex = sheet.EntryClass == EntrySheetClass.OutOfBox ? 1 : 0;
        entryClass.SelectionChanged += (_, _) =>
        {
            var chosen = entryClass.SelectedIndex == 1 ? EntrySheetClass.OutOfBox : EntrySheetClass.Open;
            if (EntrySheetRules.ClassName(sheet.EntryClass) == EntrySheetRules.ClassName(chosen)) return;
            sheet.EntryClass = chosen;
            Changed();
        };
        form.Children.Add(entryClass);
        form.Children.Add(Field("Category", () => sheet.Category, "The show's category code", t => sheet.Category = t));
        form.Children.Add(Field("Entry number", () => sheet.EntryNumber, "", t => sheet.EntryNumber = t));
        form.Children.Add(Field("Entrant's name", () => sheet.EntrantName, "Optional", t => sheet.EntrantName = t));
        // A build photo, or an image reference with its file.
        var hasPhoto = _services.WithStore(st => st.ProjectPhoto(_project.Id)) is not null;
        var showPhoto = new CheckBox { Content = "Show the project photo", IsChecked = sheet.ShowsProjectPhoto, IsEnabled = hasPhoto };
        showPhoto.Click += (_, _) => { sheet.ShowsProjectPhoto = showPhoto.IsChecked == true; Changed(); };
        form.Children.Add(showPhoto);
        form.Children.Add(Field("About the model", () => sheet.History, "The subject, its history, or why you built it", t => sheet.History = t, multiline: true));
        var instructions = new CheckBox { Content = "Say the kit's instructions are enclosed", IsChecked = sheet.MentionsInstructions };
        instructions.Click += (_, _) => { sheet.MentionsInstructions = instructions.IsChecked == true; Changed(); };
        form.Children.Add(instructions);
        var hasKits = _services.WithStore(s => s.ProjectKits(_projectId).Count > 0);
        form.Children.Add(Footnote(hasKits
            ? "The manufacturer, kit name, scale and kit number come from the project's Kits tab."
            : "Add the kit in the Kits tab to print its manufacturer, name, scale and number."));
        form.Children.Add(Footnote("Leave the entrant's name blank for shows that judge entries without names."));
        if (!hasPhoto) form.Children.Add(Footnote("Choose a project photo in Build Photos to show it on the cover."));

        // Work Done
        form.Children.Add(Heading("Work Done"));
        var outOfBox = new CheckBox { Content = "Built out of the box", IsChecked = sheet.BuiltOutOfBox };
        form.Children.Add(outOfBox);
        var suggested = SuggestedWorkDone();
        var workDone = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 120,
            Header = "Work done", Text = sheet.WorkDone ?? suggested, PlaceholderText = "Changes and additions to the kit, one per line",
        };
        var fillIn = new Button { Content = "Fill In from Project" };
        void ShowWorkDone()
        {
            workDone.Visibility = sheet.BuiltOutOfBox ? Visibility.Collapsed : Visibility.Visible;
            fillIn.Visibility = sheet.BuiltOutOfBox || sheet.WorkDone is null ? Visibility.Collapsed : Visibility.Visible;
        }
        workDone.TextChanged += (_, _) =>
        {
            // Until the user edits it, the list is made from the project and nothing is stored.
            var text = Lines(workDone.Text);
            if (text == (sheet.WorkDone ?? suggested)) return;
            sheet.WorkDone = text;
            ShowWorkDone();
            Changed();
        };
        fillIn.Click += (_, _) =>
        {
            suggested = SuggestedWorkDone();
            sheet.WorkDone = null;
            workDone.Text = suggested;
            ShowWorkDone();
            Changed();
        };
        outOfBox.Click += (_, _) => { sheet.BuiltOutOfBox = outOfBox.IsChecked == true; ShowWorkDone(); Changed(); };
        ShowWorkDone();
        form.Children.Add(workDone);
        form.Children.Add(fillIn);
        form.Children.Add(Pictures(photos: true));
        var addPhotos = new Button { Content = "Add Build Photos…" };
        addPhotos.Click += async (_, _) => await ChooseAsync(photos: true);
        form.Children.Add(addPhotos);

        // Colour Scheme and Markings
        form.Children.Add(Heading("Colour Scheme and Markings"));
        form.Children.Add(Field("Finish", () => sheet.FinishNotes, "Why the model is finished as it is", t => sheet.FinishNotes = t, multiline: true));
        form.Children.Add(Pictures(photos: false));
        var addReferences = new Button { Content = "Add Reference Images…" };
        addReferences.Click += async (_, _) => await ChooseAsync(photos: false);
        form.Children.Add(addReferences);
        return form;
    }

    private string SuggestedWorkDone() => _services.WithStore(s =>
        EntrySheetRules.SuggestedWorkDone(s.ProjectKits(_projectId), s.AftermarketItems(_projectId)));

    // MARK: Pictures

    /// <summary>A section's chosen pictures: drag to reorder, or right-click.</summary>
    private ListView Pictures(bool photos)
    {
        var rows = new ObservableCollection<ListViewItem>();
        var list = new ListView
        {
            ItemsSource = rows, SelectionMode = ListViewSelectionMode.None,
            CanReorderItems = true, CanDragItems = true, AllowDrop = true,
        };
        var section = Section(photos).ToList();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(list, photos ? "Build photos on the entry sheet" : "Reference images on the entry sheet");

        var assets = _services.WithStore(s => photos
            ? s.BuildPhotoEntries(section.Select(i => i.BuildPhotoId!)).ToDictionary(e => e.Photo.Id, e => e.Asset, Ids.Comparer)
            : s.ReferenceEntries(section.Select(i => i.ReferenceId!)).ToDictionary(e => e.Reference.Id, e => e.Asset, Ids.Comparer));

        void Move(EntrySheetItem item, int by)
        {
            var order = Section(photos).ToList();
            var index = order.IndexOf(item);
            if (index < 0 || index + by < 0 || index + by >= order.Count) return;
            order.RemoveAt(index);
            order.Insert(index + by, item);
            Reorder(order);
            Build();
        }

        foreach (var item in section)
        {
            var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var thumbnail = new Image { Width = 64, Height = 48, Stretch = Stretch.UniformToFill };
            if (assets.GetValueOrDefault(item.BuildPhotoId ?? item.ReferenceId!) is { } asset) _ = ShowThumbnail(thumbnail, asset);
            row.Children.Add(new Border { Child = thumbnail, CornerRadius = new CornerRadius(4), Width = 64, Height = 48, VerticalAlignment = VerticalAlignment.Center });

            // A reference's caption starts as its note, which can have several lines.
            var caption = new TextBox
            {
                AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                Text = item.Caption ?? "", PlaceholderText = "Caption", VerticalAlignment = VerticalAlignment.Center,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(caption, "Caption");
            caption.TextChanged += (_, _) =>
            {
                var text = Lines(caption.Text);
                if (text == (item.Caption ?? "")) return;
                item.Caption = text;
                _changedItems.Add(item);
                Changed();
            };
            Grid.SetColumn(caption, 1);
            row.Children.Add(caption);

            var remove = new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }, VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(remove, "Remove from Entry Sheet");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remove, "Remove from Entry Sheet");
            remove.Click += async (_, _) => await RemoveAsync(item);
            Grid.SetColumn(remove, 2);
            row.Children.Add(remove);

            var menu = new MenuFlyout();
            var up = new MenuFlyoutItem { Text = "Move Up", IsEnabled = item != section[0] };
            up.Click += (_, _) => Move(item, -1);
            var down = new MenuFlyoutItem { Text = "Move Down", IsEnabled = item != section[^1] };
            down.Click += (_, _) => Move(item, 1);
            var removeItem = new MenuFlyoutItem { Text = "Remove from Entry Sheet", Icon = new SymbolIcon(Symbol.Delete) };
            removeItem.Click += async (_, _) => await RemoveAsync(item);
            menu.Items.Add(up);
            menu.Items.Add(down);
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(removeItem);

            rows.Add(new ListViewItem { Content = row, Tag = item, ContextFlyout = menu, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(4, 0, 4, 0) });
        }

        list.DragItemsCompleted += (_, args) =>
        {
            if (args.DropResult != Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move) return;
            Reorder(rows.Select(r => (EntrySheetItem)r.Tag).ToList());
            Build();
        };
        list.Visibility = section.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        return list;
    }

    private async Task ShowThumbnail(Image image, Asset asset)
    {
        if (await _services.Thumbnails.PathFor(asset) is not { } path) return;
        image.Source = new BitmapImage(new Uri(path)) { DecodePixelWidth = 128, DecodePixelType = DecodePixelType.Physical };
    }

    private void Reorder(List<EntrySheetItem> order)
    {
        if (_sheet is null) return;
        SaveNow();
        try
        {
            _services.WithStore(s => { EntrySheetService.Reorder(s, _sheet, order); return 0; });
        }
        catch (SqliteException error)
        {
            _ = Message("Couldn't Save Entry Sheet", error.Message);
        }
        Load();
    }

    private async Task RemoveAsync(EntrySheetItem item)
    {
        if (_sheet is null) return;
        SaveNow();
        try
        {
            _services.WithStore(s => { EntrySheetService.Remove(s, _sheet, item); return 0; });
        }
        catch (SqliteException error)
        {
            await Message("Couldn't Save Entry Sheet", error.Message);
        }
        Load();
        Build();
    }

    /// <summary>
    /// Add Build Photos… or Add Reference Images…: the project's photos in gallery
    /// order, or its image references newest first. Those already on the sheet
    /// are ticked and can't be chosen again.
    /// </summary>
    private async Task ChooseAsync(bool photos)
    {
        SaveNow();
        var onSheet = new HashSet<string>(_items.Select(i => i.BuildPhotoId ?? i.ReferenceId!), Ids.Comparer);
        var choices = _services.WithStore(s => photos
            ? BuildPhotoText.GalleryOrder(s.ProjectBuildPhotos(_projectId), e => e.Photo).Select(e => (Id: e.Photo.Id, e.Asset, Record: (object)e.Photo)).ToList()
            : s.ProjectReferences(_projectId).Where(e => EntrySheetRules.CanShow(e.Reference))
                .OrderByDescending(e => e.Reference.CreatedAt).Select(e => (Id: e.Reference.Id, e.Asset, Record: (object)e.Reference)).ToList());

        var grid = new GridView { SelectionMode = ListViewSelectionMode.Multiple, MaxHeight = 460, MinWidth = 520 };
        var noun = photos ? "build photos" : "image references";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grid, $"The project's {noun}");
        var items = new List<(GridViewItem Item, object Record)>();
        foreach (var (id, asset, record) in choices)
        {
            var image = new Image { Width = 120, Height = 90, Stretch = Stretch.UniformToFill };
            if (asset is not null) _ = ShowThumbnail(image, asset);
            var item = new GridViewItem { Content = image, IsEnabled = !onSheet.Contains(id) };
            if (record is BuildPhoto photo) Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, BuildPhotoText.Caption(photo) ?? "Build photo");
            else if (record is Reference reference) Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, reference.Title ?? "Image");
            grid.Items.Add(item);
            items.Add((item, record));
        }
        foreach (var (item, _) in items.Where(i => !i.Item.IsEnabled)) grid.SelectedItems.Add(item);

        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = photos ? "Add Build Photos" : "Add Reference Images",
            Content = choices.Count == 0
                ? new TextBlock { Text = photos ? "This project has no build photos yet." : "This project has no image references yet.", TextWrapping = TextWrapping.Wrap }
                : grid,
            PrimaryButtonText = "Add",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };
        grid.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = items.Any(i => i.Item.IsEnabled && i.Item.IsSelected);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var chosen = items.Where(i => i.Item.IsEnabled && i.Item.IsSelected).Select(i => i.Record).ToList();
        try
        {
            _services.WithStore(s => photos
                ? EntrySheetService.AddBuildPhotos(s, _projectId, chosen.Cast<BuildPhoto>())
                : EntrySheetService.AddReferences(s, _projectId, chosen.Cast<Reference>()));
        }
        catch (SqliteException error)
        {
            await Message("Couldn't Save Entry Sheet", error.Message);
        }
        Load();
        Build();
    }

    // MARK: The PDF

    private static SheetFonts? _fonts;

    private static SheetFonts Fonts()
    {
        if (_fonts is not null) return _fonts;
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        byte[]? Read(string name)
        {
            var path = Path.Combine(folder, name);
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        var regular = Read("segoeui.ttf") ?? Read("arial.ttf") ?? throw new FileNotFoundException("The system font Segoe UI is missing.");
        return _fonts = new SheetFonts(regular, Read("seguisb.ttf"), Read("segoeuib.ttf"), Read("segoeuii.ttf"));
    }

    private static readonly TextBlock MeasureBlock = new() { FontFamily = new FontFamily("Segoe UI") };

    /// <summary>A line's width in Segoe UI, in points. Text layout belongs to the window's thread.</summary>
    private static double Measure(string text, double size, FontFace face)
    {
        MeasureBlock.Text = text;
        MeasureBlock.FontSize = size;
        MeasureBlock.FontWeight = face switch { FontFace.Bold => FontWeights.Bold, FontFace.Semibold => FontWeights.SemiBold, _ => FontWeights.Normal };
        MeasureBlock.FontStyle = face == FontFace.Italic ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal;
        MeasureBlock.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return MeasureBlock.DesiredSize.Width;
    }

    /// <summary>The PDF as it is now. Pictures are prepared off the UI thread first.</summary>
    private async Task<byte[]?> MakePdfAsync()
    {
        if (_sheet is null) return null;
        var sheet = _sheet;
        var content = _services.WithStore(s => EntrySheetContent.Make(s, _services.Location, _project, sheet, _items));
        var paths = new[] { content.CoverPhoto }.Concat(content.BuildPhotos).Concat(content.References)
            .Where(p => p is not null).Select(p => p!.FilePath).Where(p => !_images.ContainsKey(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (paths.Count > 0) await Task.Run(() => { foreach (var path in paths) _images[path] = SheetImages.Load(path); });
        var fonts = await Task.Run(Fonts);
        return EntrySheetPdf.Make(content, _paper.Width, _paper.Height, fonts, Measure, path => _images.GetValueOrDefault(path));
    }

    private const int PreviewPixels = 1240;

    private async Task RefreshPreviewAsync()
    {
        if (_sheet is null) return;
        var version = ++_previewVersion;
        List<(byte[] Pixels, int Width, int Height)> pages;
        try
        {
            if (await MakePdfAsync() is not { } data || version != _previewVersion) return;
            pages = await Task.Run(() =>
            {
                using var pdf = PdfDocument.Open(data);
                return pdf.Pages.Select(page =>
                {
                    var height = (int)Math.Round(PreviewPixels * page.ShownHeight / page.ShownWidth);
                    return (pdf.Render(page.Index, PreviewPixels, height), PreviewPixels, height);
                }).ToList();
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PdfOpenException or DllNotFoundException or SqliteException)
        {
            if (version != _previewVersion) return;
            _pages.Children.Clear();
            _pages.Children.Add(new TextBlock { Text = $"The PDF couldn't be drawn. {error.Message}", TextWrapping = TextWrapping.Wrap });
            return;
        }
        if (version != _previewVersion) return;

        _pages.Children.Clear();
        for (var i = 0; i < pages.Count; i++)
        {
            var (pixels, width, height) = pages[i];
            var bitmap = new WriteableBitmap(width, height);
            using (var stream = bitmap.PixelBuffer.AsStream()) await stream.WriteAsync(pixels);
            bitmap.Invalidate();
            var image = new Image { Source = bitmap, Stretch = Stretch.Uniform };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(image, $"Page {i + 1} of {pages.Count}");
            _pages.Children.Add(new Border
            {
                Child = image, Background = new SolidColorBrush(Microsoft.UI.Colors.White), MaxWidth = 900,
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"], BorderThickness = new Thickness(1),
            });
        }
    }

    private async Task ExportAsync()
    {
        if (_sheet is null) return;
        SaveNow();
        var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(AppWindow.Id)
        {
            SuggestedFileName = Path.GetFileNameWithoutExtension(EntrySheetRules.SuggestedFileName(_project.Name)),
            DefaultFileExtension = ".pdf",
        };
        picker.FileTypeChoices.Add("PDF", [".pdf"]);
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        try
        {
            if (await MakePdfAsync() is { } data) await File.WriteAllBytesAsync(file.Path, data);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PdfOpenException or DllNotFoundException or SqliteException)
        {
            await Message("Something Went Wrong", $"The PDF couldn't be saved. {error.Message}");
        }
    }

    /// <summary>The bar between the form and the PDF: drag it to resize the two sides.</summary>
    private sealed partial class SplitterHandle : Grid
    {
        public SplitterHandle(ColumnDefinition column, Grid owner)
        {
            Width = 6;
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
            Children.Add(new Border
            {
                Width = 1, HorizontalAlignment = HorizontalAlignment.Center,
                Background = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"],
            });
            double? start = null;
            double startWidth = 0;
            PointerPressed += (_, e) =>
            {
                start = e.GetCurrentPoint(owner).Position.X;
                startWidth = column.ActualWidth;
                CapturePointer(e.Pointer);
            };
            PointerMoved += (_, e) =>
            {
                if (start is not { } from) return;
                var width = Math.Clamp(startWidth + e.GetCurrentPoint(owner).Position.X - from, column.MinWidth, Math.Max(column.MinWidth, owner.ActualWidth - 240 - Width));
                column.Width = new GridLength(width);
            };
            PointerReleased += (_, e) => { start = null; ReleasePointerCapture(e.Pointer); };
            PointerCaptureLost += (_, _) => start = null;
        }
    }
}
