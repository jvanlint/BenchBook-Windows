using BenchBook.App.Services;
using BenchBook.Core;
using BenchBook.Core.Kits;
using BenchBook.Core.Paints;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace BenchBook.App.Views;

/// <summary>
/// Shown once for a new, empty library, and from Settings › About: what
/// BenchBook is for, the website's paint lists and Scalemates import to fill
/// the library, then what it now holds (screens.md, "Welcome").
/// </summary>
internal sealed class WelcomeDialog : ContentDialog
{
    private enum Step { Welcome, Paints, Scalemates, Ready }

    /// <summary>What an import did, shown in its row.</summary>
    private sealed record ImportResult(string Title, string FileName, string Details);

    private readonly AppServices _services;
    private readonly ContentPresenter _page = new();
    private readonly Button _back = new() { Content = "Back" };
    private readonly Button _skip = new() { Content = "Skip" };
    private readonly Button _main = new() { Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
    /// <summary>Made when the paint step first shows, so the lists are only fetched then.</summary>
    private PaintListChooser? _chooser;
    private PaintListSummary? _listsAdded;
    private Step _step = Step.Welcome;
    private ImportResult? _kits;
    private ImportResult? _paints;
    /// <summary>Which import's details are open, and an import's failure, shown in the step.</summary>
    private bool _kitsDetails, _paintsDetails;
    private (string Title, string Message)? _failure;
    private bool _busy;

    /// <summary>True once the user has imported something, so the main window can show it.</summary>
    public bool Changed { get; private set; }

    public WelcomeDialog(AppServices services)
    {
        _services = services;
        Resources["ContentDialogMaxWidth"] = 640.0;
        Resources["ContentDialogMaxHeight"] = 760.0;

        var buttons = new Grid { Margin = new Thickness(0, 20, 0, 0) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.Children.Add(_back);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        right.Children.Add(_skip);
        right.Children.Add(_main);
        Grid.SetColumn(right, 2);
        buttons.Children.Add(right);
        _back.Click += (_, _) => { if (!_busy) Go(_step - 1); };
        _skip.Click += (_, _) => { if (!_busy) Go(Step.Scalemates); };
        _main.Click += (_, _) => Next();
        // Not while paints are being added.
        Closing += (_, args) => { if (_busy) args.Cancel = true; };

        var root = new Grid { Width = 560, Height = 560 };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(new ScrollViewer { Content = _page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Grid.SetRow(buttons, 1);
        root.Children.Add(buttons);
        Content = root;

        // Return chooses the step's main button, unless a button has the focus and takes it itself.
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            if (FocusManager.GetFocusedElement(XamlRoot) is ButtonBase or CheckBox) return;
            e.Handled = true;
            if (_main.IsEnabled) Next();
        };
        Go(Step.Welcome);
    }

    private void Go(Step step)
    {
        _step = step;
        _failure = null;
        _back.Visibility = step == Step.Welcome ? Visibility.Collapsed : Visibility.Visible;
        _skip.Visibility = step == Step.Paints ? Visibility.Visible : Visibility.Collapsed;
        if (step == Step.Paints && _chooser is null)
        {
            _chooser = new PaintListChooser(listHeight: 300);
            _chooser.SelectionChanged += (_, _) => UpdateMain();
            // Seeing this step stands in for the Start with a Paint List tip.
            TipViews.MarkSeen(_services, Onboarding.Tips.PaintLists);
        }
        UpdateMain();
        Render();
        _main.Focus(FocusState.Programmatic);
    }

    private void UpdateMain()
    {
        if (_step == Step.Paints && _chooser is not null)
        {
            var paints = _chooser.ChosenPaints;
            _main.Content = _busy ? "Adding Paints…" : _chooser.Chosen.Count == 0 ? "Add Paints" : $"Add {paints:N0} {(paints == 1 ? "Paint" : "Paints")}";
            _main.IsEnabled = !_busy && _chooser.Chosen.Count > 0;
        }
        else
        {
            _main.Content = _step == Step.Ready ? "Start Using BenchBook" : "Continue";
            _main.IsEnabled = true;
        }
        _back.IsEnabled = _skip.IsEnabled = !_busy;
    }

    private void Next()
    {
        if (_busy) return;
        if (_step == Step.Paints) _ = AddPaints();
        else if (_step == Step.Ready) Hide();
        else Go(_step + 1);
    }

    private void Render() => _page.Content = _step switch
    {
        Step.Welcome => WelcomePage(),
        Step.Paints => PaintsPage(),
        Step.Scalemates => ScalematesPage(),
        _ => ReadyPage(),
    };

    // MARK: Steps

    private static StackPanel WelcomePage()
    {
        var page = new StackPanel { Spacing = 20 };
        var icon = new Image
        {
            Source = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "Square44x44Logo.targetsize-256_altform-unplated.png"))),
            Width = 72, Height = 72, HorizontalAlignment = HorizontalAlignment.Center,
        };
        page.Children.Add(icon);
        page.Children.Add(new TextBlock { Text = "Welcome to BenchBook", Style = ThemeStyle("TitleTextBlockStyle"), HorizontalAlignment = HorizontalAlignment.Center });
        page.Children.Add(Feature("\uE8F1", "A Project for Each Build",
            "Keep a build's references, paint, aftermarket parts and build photos together, from first research to the finished model."));
        page.Children.Add(Feature("\uE790", "Your Stash and Paint Rack",
            "Catalogue the kits you own and the paints you have. Paints a project needs that you don't own go on the Shopping List."));
        page.Children.Add(Feature("\uE896", "Research from Anywhere",
            "Drag in images, PDFs and links, or save pages from your browser. Draw boxes on images to note what matters."));
        page.Children.Add(Feature("\uE8A5", "Ready for the Show",
            "Make a competition entry sheet: a PDF with the model, its kits, the work you did and your build photos, to hand in with it."));
        page.Children.Add(Feature("\uE72D", "Projects That Travel",
            "Export a project and open it in BenchBook on another PC or on a Mac."));
        return page;
    }

    private StackPanel PaintsPage()
    {
        var page = Heading("Which Paints Do You Use?",
            "Tick the ranges on your paint rack. BenchBook adds their paints to your catalogue, with codes, names, colour standards and swatches.");
        if (_failure is { } failure)
            page.Children.Add(new InfoBar { Title = failure.Title, Message = failure.Message, Severity = InfoBarSeverity.Error, IsOpen = true, IsClosable = false });
        else if (_listsAdded is { } added)
            page.Children.Add(new InfoBar { Title = "Added Paints", Message = added.Message, Severity = InfoBarSeverity.Success, IsOpen = true, IsClosable = false });
        // The same chooser each time, so its ticks are kept when going Back.
        if (_chooser!.Parent is Panel previous) previous.Children.Remove(_chooser);
        page.Children.Add(_chooser);
        return page;
    }

    private StackPanel ScalematesPage()
    {
        var page = Heading("Already on Scalemates?",
            "If you keep your stash on Scalemates, export it there as a CSV file and import it here. Kits go into your Kits catalogue. Paints are marked as owned, and added if they're new.");
        if (_failure is { } failure)
            page.Children.Add(new InfoBar { Title = failure.Title, Message = failure.Message, Severity = InfoBarSeverity.Error, IsOpen = true, IsClosable = false });
        page.Children.Add(ImportRow("\uE7B8", "Kits", _kits, _kitsDetails, "Import Kits…",
            () => { _kitsDetails = !_kitsDetails; Render(); }, () => ImportKits()));
        page.Children.Add(ImportRow("\uE790", "Paints", _paints, _paintsDetails, "Import Paints…",
            () => { _paintsDetails = !_paintsDetails; Render(); }, () => ImportPaints()));
        return page;
    }

    private StackPanel ReadyPage()
    {
        var page = Heading("You're Ready", null);
        var lines = Onboarding.ReadyLines(_services.WithStore(s => s.Holdings()));
        if (lines.Count == 0)
            page.Children.Add(new TextBlock { Text = "Your library is empty.", TextWrapping = TextWrapping.Wrap });
        else
        {
            page.Children.Add(new TextBlock { Text = "Your library has" });
            var list = new StackPanel { Spacing = 4, Margin = new Thickness(12, 0, 0, 0) };
            foreach (var line in lines) list.Children.Add(new TextBlock { Text = "• " + line });
            page.Children.Add(list);
        }
        page.Children.Add(new TextBlock
        {
            Text = "Start a project for your next build, or browse your kits and paints in the sidebar.",
            TextWrapping = TextWrapping.Wrap, Foreground = Brush("TextFillColorSecondaryBrush"),
        });
        page.Children.Add(FeedbackRow());
        return page;
    }

    /// <summary>
    /// "Questions or ideas?" with Send Feedback…, at the bottom of You're Ready.
    /// A dialog can't open over the welcome, so with no mail app the address
    /// shows here, with Copy.
    /// </summary>
    private StackPanel FeedbackRow()
    {
        var panel = new StackPanel { Spacing = 2, Margin = new Thickness(0, 12, 0, 0) };
        panel.Children.Add(new TextBlock { Text = "Questions or ideas? We'd like to hear them.", TextWrapping = TextWrapping.Wrap });
        var send = new HyperlinkButton { Content = "Send Feedback…", Padding = new Thickness(0) };
        ToolTipService.SetToolTip(send, "Start an email to BenchBook's support, with the app and Windows versions filled in");
        panel.Children.Add(send);
        panel.Children.Add(new TextBlock
        {
            Text = "It's in Settings › About too, whenever you need it.",
            TextWrapping = TextWrapping.Wrap, Foreground = Brush("TextFillColorSecondaryBrush"),
        });
        var copy = new Button { Content = "Copy" };
        copy.Click += (_, _) => Services.Feedback.CopyAddress();
        var noMail = new InfoBar
        {
            Title = Services.Feedback.NoMailAppTitle, Message = Services.Feedback.NoMailAppMessage,
            Severity = InfoBarSeverity.Informational, IsOpen = false, ActionButton = copy, Margin = new Thickness(0, 6, 0, 0),
        };
        panel.Children.Add(noMail);
        send.Click += async (_, _) => noMail.IsOpen = !await Services.Feedback.SendAsync();
        return panel;
    }

    // MARK: Importing

    /// <summary>Adds the ticked ranges' paints, then goes on to Scalemates. A failure stays on this step.</summary>
    private async Task AddPaints()
    {
        if (_chooser is null || _chooser.Chosen.Count == 0) return;
        _busy = true;
        _failure = null;
        UpdateMain();
        try
        {
            _listsAdded = await PaintLists.Add(_services, _chooser.Chosen, App.PaintListFetch);
        }
        catch (Exception error) when (error is PaintListException or PaintImportException or SqliteException or IOException)
        {
            _failure = ("Couldn't Add Paints", error.Message);
            Render();
            return;
        }
        finally
        {
            _busy = false;
            UpdateMain();
        }
        Imported();
        Go(Step.Scalemates);
    }

    private async Task ImportKits()
    {
        if (await ChooseFile() is not { } file) return;
        try
        {
            var text = await Task.Run(() => KitsPage.ReadText(file.Path));
            var summary = await _services.WithStoreAsync(s => KitCsvImporter.Import(s, text));
            var details = string.Join("\n", summary.Lines());
            _kits = new ImportResult(summary.Title, Path.GetFileName(file.Path), details.Length > 0 ? details : summary.Title);
            _kitsDetails = false;
            _failure = null;
            Imported();
        }
        catch (Exception error) when (error is KitImportException or IOException or UnauthorizedAccessException or SqliteException)
        {
            _failure = ("Couldn't Import Kits", error.Message);
        }
        Render();
    }

    private async Task ImportPaints()
    {
        if (await ChooseFile() is not { } file) return;
        try
        {
            var text = await Task.Run(() => KitsPage.ReadText(file.Path));
            var summary = await _services.WithStoreAsync(s => ScalematesPaintImporter.Import(s, text));
            _paints = new ImportResult(summary.Title, Path.GetFileName(file.Path), summary.Message);
            _paintsDetails = false;
            _failure = null;
            Imported();
        }
        catch (Exception error) when (error is PaintImportException or IOException or UnauthorizedAccessException or SqliteException)
        {
            _failure = ("Couldn't Import Paints", error.Message);
        }
        Render();
    }

    private void Imported()
    {
        Changed = true;
        _services.NotifyLibraryChanged();
    }

    private async Task<Microsoft.Windows.Storage.Pickers.PickFileResult?> ChooseFile()
    {
        _busy = true;
        try
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(App.MainWindow!.AppWindow.Id);
            picker.FileTypeFilter.Add(".csv");
            picker.FileTypeFilter.Add(".txt");
            return await picker.PickSingleFileAsync();
        }
        finally
        {
            _busy = false;
        }
    }

    // MARK: Pieces

    /// <summary>A Scalemates import: its icon, "Not imported" or what happened, and its buttons.</summary>
    private static Grid ImportRow(string glyph, string title, ImportResult? result, bool showDetails, string importText, Action toggleDetails, Func<Task> import)
    {
        var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(12), CornerRadius = new CornerRadius(6), Background = Brush("CardBackgroundFillColorDefaultBrush") };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var icon = result is null
            ? new FontIcon { Glyph = glyph, FontSize = 20 }
            : new FontIcon { Glyph = "\uE73E", FontSize = 20, Foreground = new SolidColorBrush(Microsoft.UI.Colors.SeaGreen) };
        icon.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(icon);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        text.Children.Add(new TextBlock { Text = title, Style = ThemeStyle("BodyStrongTextBlockStyle") });
        text.Children.Add(new TextBlock { Text = result?.Title ?? "Not imported", Foreground = Brush("TextFillColorSecondaryBrush"), TextWrapping = TextWrapping.Wrap });
        if (result is not null)
            text.Children.Add(new TextBlock { Text = $"From “{result.FileName}”", Foreground = Brush("TextFillColorSecondaryBrush"), TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(text, 1);
        row.Children.Add(text);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        if (result is not null)
        {
            var details = new Button { Content = showDetails ? "Hide Details" : "Details…" };
            details.Click += (_, _) => toggleDetails();
            buttons.Children.Add(details);
        }
        var run = new Button { Content = result is null ? importText : "Import Again…" };
        run.Click += async (_, _) => await import();
        buttons.Children.Add(run);
        Grid.SetColumn(buttons, 2);
        row.Children.Add(buttons);

        if (result is not null && showDetails)
        {
            var summary = new TextBlock
            {
                Text = result.Details, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
                Foreground = Brush("TextFillColorSecondaryBrush"), Margin = new Thickness(0, 8, 0, 0),
            };
            Grid.SetRow(summary, 1);
            Grid.SetColumn(summary, 1);
            Grid.SetColumnSpan(summary, 2);
            row.Children.Add(summary);
        }
        return row;
    }

    private static StackPanel Heading(string title, string? text)
    {
        var page = new StackPanel { Spacing = 16 };
        page.Children.Add(new TextBlock { Text = title, Style = ThemeStyle("TitleTextBlockStyle") });
        if (text is not null)
            page.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Brush("TextFillColorSecondaryBrush") });
        return page;
    }

    private static Grid Feature(string glyph, string title, string text)
    {
        var row = new Grid { ColumnSpacing = 16 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 24, VerticalAlignment = VerticalAlignment.Top, Foreground = Brush("AccentTextFillColorPrimaryBrush") });
        var words = new StackPanel { Spacing = 2 };
        words.Children.Add(new TextBlock { Text = title, Style = ThemeStyle("BodyStrongTextBlockStyle") });
        words.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Brush("TextFillColorSecondaryBrush") });
        Grid.SetColumn(words, 1);
        row.Children.Add(words);
        return row;
    }

    private static Style ThemeStyle(string key) => (Style)Application.Current.Resources[key];
    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];
}
