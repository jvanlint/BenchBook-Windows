using BenchBook.App.Services;
using BenchBook.Core.Capture;
using BenchBook.Core.Model;
using BenchBook.Core.Store;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace BenchBook.App.Views;

/// <summary>Details of any reference except notes (screens.md, "Reference details").</summary>
public sealed partial class ReferenceDetailsDialog : ContentDialog
{
    private readonly AppServices _services;
    private ReferenceEntry _entry;
    private readonly NotesField _note;

    public ReferenceDetailsDialog(AppServices services, ReferenceEntry entry)
    {
        _services = services;
        _entry = entry;
        InitializeComponent();

        var reference = entry.Reference;
        TitleBox.Text = reference.Title ?? "";
        TitleBox.PlaceholderText = ReferenceText.FallbackTitle(entry with { Reference = WithoutTitle(reference) });
        TagsBox.Text = string.Join(", ", entry.Tags.Select(t => t.Name));
        _note = new NotesField(services, "Note", "Reference Note",
            () => TitleBox.Text.Trim() is { Length: > 0 } title ? title : TitleBox.PlaceholderText, reference.Note);
        NoteHost.Child = _note;

        if (reference.Kind == ReferenceKind.TextSnippet && reference.Text is { } text)
        {
            TextSection.Visibility = Visibility.Visible;
            CapturedText.Text = text;
        }
        if (reference.Kind is ReferenceKind.VideoLink or ReferenceKind.Webpage) ShowLink(reference);
        if (reference.Kind == ReferenceKind.VideoLink) ShowMoments();
        ShowInformation();
    }

    private static Reference WithoutTitle(Reference reference) => new()
    {
        Id = reference.Id, CreatedAt = reference.CreatedAt, UpdatedAt = reference.UpdatedAt, ProjectId = reference.ProjectId,
        Kind = reference.Kind, CapturedAt = reference.CapturedAt, Text = reference.Text, SourcePageUrl = reference.SourcePageUrl,
    };

    private void ShowLink(Reference reference)
    {
        LinkSection.Visibility = Visibility.Visible;
        var isVideo = reference.Kind == ReferenceKind.VideoLink;
        LinkHeader.Text = isVideo ? "Video" : "Webpage";
        ToolTipService.SetToolTip(RefreshButton, isVideo ? "Fetch the video's details and poster again" : "Fetch the page's preview image and details again");
        LinkStatus.Visibility = Visibility.Collapsed;
        Poster.Visibility = Visibility.Collapsed;
        DescriptionExpander.Visibility = Visibility.Collapsed;
        var fetched = isVideo ? reference.VideoInfoFetchedAt : reference.LinkPreviewFetchedAt;
        if (fetched is null)
        {
            LinkStatus.Text = isVideo
                ? "Video details haven't been fetched yet. BenchBook tries again when it's online."
                : "The page's preview hasn't been fetched yet. BenchBook tries again when it's online.";
            LinkStatus.Visibility = Visibility.Visible;
        }

        var poster = _services.Location.PosterPath(reference.Id);
        if (File.Exists(poster)) _ = LoadPoster(poster);
        else if (!isVideo && fetched is not null && reference.LinkSiteName is null && reference.LinkDescription is null)
        {
            LinkStatus.Text = "This page doesn't offer a preview.";
            LinkStatus.Visibility = Visibility.Visible;
        }

        var rows = new List<(string, UIElement)>();
        if (isVideo)
        {
            if (reference.VideoChannel is { } channel)
                rows.Add(("Channel", reference.VideoChannelUrl is { } url ? Link(channel, url) : Text(channel)));
            if (reference.VideoDurationSeconds is { } seconds) rows.Add(("Length", Text(VideoLink.Format(seconds))));
            if (reference.VideoPublishedAt is { } published) rows.Add(("Published", Text(published.ToLocalTime().ToString("d MMMM yyyy"))));
        }
        else if (reference.LinkSiteName is { } site)
        {
            rows.Add(("Site", Text(site)));
        }
        Fill(LinkRows, rows);

        var description = isVideo ? reference.VideoDescription : reference.LinkDescription;
        if (description is not null)
        {
            DescriptionText.Text = description;
            DescriptionExpander.Visibility = Visibility.Visible;
            DescriptionExpander.IsExpanded = !isVideo;
        }
    }

    private async Task LoadPoster(string path)
    {
        try
        {
            var bitmap = new BitmapImage();
            using (var stream = File.OpenRead(path)) await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
            var icon = bitmap.PixelWidth == bitmap.PixelHeight && bitmap.PixelWidth <= 256;
            Poster.Source = bitmap;
            Poster.MaxHeight = icon ? 64 : 200;
            Poster.Visibility = Visibility.Visible;
        }
        catch (Exception)
        {
            // A damaged poster isn't shown.
        }
    }

    /// <summary>True once a moment was added, edited or deleted. Those save straight away, so Cancel doesn't undo them.</summary>
    public bool MomentsChanged { get; private set; }

    /// <summary>Every video's moments, sorted by time, with Add Moment… (screens.md, "Reference details").</summary>
    private void ShowMoments()
    {
        MomentsSection.Visibility = Visibility.Visible;
        MomentLinks.Children.Clear();
        // Chapters that would make new moments are offered in place of the empty hint.
        var chapters = VideoMomentService.NewChapters(_entry).Count;
        ChaptersRow.Visibility = chapters > 0 ? Visibility.Visible : Visibility.Collapsed;
        ChaptersText.Text = chapters == 1
            ? "The description lists 1 chapter that isn't a moment yet."
            : $"The description lists {chapters:N0} chapters that aren't moments yet.";
        MomentsHint.Visibility = chapters == 0 && _entry.Moments.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var moment in _entry.Moments.OrderBy(m => m.OffsetSeconds)) MomentLinks.Children.Add(MomentRow(moment));
    }

    private Grid MomentRow(VideoMoment moment)
    {
        var time = VideoLink.Format(moment.OffsetSeconds);
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var digits = new TextBlock { Text = time };
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(digits, Microsoft.UI.Xaml.FontNumeralAlignment.Tabular);
        var open = Link(time, VideoLink.PlaybackUrl(_entry.Reference.SourcePageUrl ?? "", moment.OffsetSeconds));
        open.Content = digits;
        open.VerticalAlignment = VerticalAlignment.Top;
        ToolTipService.SetToolTip(open, $"Open the video at {time}");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(open, $"Open the video at {time}");
        row.Children.Add(open);

        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        if (moment.Title is { } title) words.Children.Add(Text(title));
        if (moment.Note is { } note)
        {
            var noteText = Text(note);
            noteText.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
            words.Children.Add(noteText);
        }
        Grid.SetColumn(words, 1);
        row.Children.Add(words);

        var more = new Button
        {
            Content = new FontIcon { Glyph = "\uE712", FontSize = 14 }, VerticalAlignment = VerticalAlignment.Top,
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
        };
        ToolTipService.SetToolTip(more, "Edit or delete this moment");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(more, $"Edit or delete the moment at {time}");
        MenuFlyout Menu()
        {
            var menu = new MenuFlyout();
            var edit = new MenuFlyoutItem { Text = "Edit Moment…", Icon = new SymbolIcon(Symbol.Edit) };
            edit.Click += (_, _) => ShowMomentEditor(more, moment);
            var delete = new MenuFlyoutItem { Text = "Delete Moment…", Icon = new SymbolIcon(Symbol.Delete) };
            delete.Click += (_, _) => ConfirmDelete(more, moment);
            menu.Items.Add(edit);
            menu.Items.Add(delete);
            return menu;
        }
        more.Flyout = Menu();
        row.ContextFlyout = Menu();
        Grid.SetColumn(more, 2);
        row.Children.Add(more);
        return row;
    }

    private void AddMoment_Click(object sender, RoutedEventArgs e) => ShowMomentEditor(AddMomentButton, null);

    private void AddChapters_Click(object sender, RoutedEventArgs e)
    {
        ChaptersError.Visibility = Visibility.Collapsed;
        var id = _entry.Reference.Id;
        try
        {
            _services.WithStore(s => VideoMomentService.AddChapters(s, s.ReferenceEntries(new[] { id }).Single()));
        }
        catch (SqliteException error)
        {
            ChaptersError.Text = $"Couldn't add the chapters. {error.Message}";
            ChaptersError.Visibility = Visibility.Visible;
            return;
        }
        MomentsSaved();
    }

    private const string TimeHint = "Minutes and seconds, such as 12:34, or hours too, such as 1:02:03.";

    /// <summary>
    /// "New Moment" or "Edit Moment": Time, Title and Note. A flyout, since a
    /// dialog can't open over this one. Saves straight away.
    /// </summary>
    private void ShowMomentEditor(FrameworkElement anchor, VideoMoment? moment)
    {
        var flyout = new Flyout();
        var time = new TextBox { Header = "Time", PlaceholderText = "1:23", Text = moment is null ? "" : VideoLink.Format(moment.OffsetSeconds) };
        var title = new TextBox { Header = "Title", PlaceholderText = "Optional", Text = moment?.Title ?? "" };
        var footer = new TextBlock { Text = TimeHint, TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] };
        var secondary = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        footer.Foreground = secondary;
        var note = new TextBox
        {
            Header = "Note", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Text = moment?.Note ?? "",
            MinHeight = 76, MaxHeight = 140, HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(note, ScrollBarVisibility.Auto);
        var save = new Button
        {
            Content = moment is null ? "Add" : "Save", Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            IsEnabled = time.Text.Trim().Length > 0,
        };
        var cancel = new Button { Content = "Cancel" };
        cancel.Click += (_, _) => flyout.Hide();
        time.TextChanged += (_, _) =>
        {
            save.IsEnabled = time.Text.Trim().Length > 0;
            footer.Text = TimeHint;
            footer.Foreground = secondary;
        };

        void Save()
        {
            if (time.Text.Trim().Length == 0) return;
            var id = _entry.Reference.Id;
            try
            {
                _services.WithStore(s =>
                {
                    var video = s.ReferenceEntries(new[] { id }).Single();
                    if (moment is null) VideoMomentService.Add(s, video, time.Text, title.Text, note.Text);
                    else if (video.Moments.FirstOrDefault(m => m.Id == moment.Id) is { } current)
                        VideoMomentService.Update(s, video, current, time.Text, title.Text, note.Text);
                    return 0;
                });
            }
            catch (Exception error) when (error is VideoMomentException or SqliteException)
            {
                footer.Text = error is SqliteException ? $"Couldn't save the moment. {error.Message}" : error.Message;
                footer.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
                return;
            }
            flyout.Hide();
            MomentsSaved();
        }
        save.Click += (_, _) => Save();
        foreach (var box in new[] { time, title })
            box.KeyDown += (_, e) =>
            {
                if (e.Key != Windows.System.VirtualKey.Enter) return;
                e.Handled = true;
                Save();
            };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        var panel = new StackPanel { Spacing = 10, Width = 320 };
        panel.Children.Add(new TextBlock { Text = moment is null ? "New Moment" : "Edit Moment", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
        panel.Children.Add(time);
        panel.Children.Add(title);
        panel.Children.Add(footer);
        panel.Children.Add(note);
        panel.Children.Add(buttons);
        flyout.Content = panel;
        flyout.ShowAt(anchor);
    }

    /// <summary>Asks before deleting a moment, in a flyout since a dialog can't open over this one.</summary>
    private void ConfirmDelete(FrameworkElement anchor, VideoMoment moment)
    {
        var flyout = new Flyout();
        var panel = new StackPanel { Spacing = 10, MaxWidth = 320 };
        panel.Children.Add(new TextBlock
        {
            Text = $"Delete the moment at {VideoLink.Format(moment.OffsetSeconds)}?", TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
        });
        panel.Children.Add(new TextBlock { Text = "Its title and note are deleted too. This can't be undone.", TextWrapping = TextWrapping.Wrap });
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"] };
        panel.Children.Add(error);
        var cancel = new Button { Content = "Cancel" };
        cancel.Click += (_, _) => flyout.Hide();
        var delete = new Button { Content = "Delete" };
        delete.Click += (_, _) =>
        {
            try
            {
                _services.WithStore(s => { VideoMomentService.Delete(s, moment); return 0; });
            }
            catch (SqliteException failure)
            {
                error.Text = $"Couldn't delete the moment. {failure.Message}";
                error.Visibility = Visibility.Visible;
                return;
            }
            flyout.Hide();
            MomentsSaved();
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(delete);
        panel.Children.Add(buttons);
        flyout.Content = panel;
        flyout.ShowAt(anchor);
    }

    /// <summary>Shows the moments as saved. What's typed in the dialog stays; Save then writes onto the fresh record.</summary>
    private void MomentsSaved()
    {
        MomentsChanged = true;
        var id = _entry.Reference.Id;
        if (_services.WithStore(s => s.ReferenceEntries(new[] { id })).FirstOrDefault() is { } fresh) _entry = fresh;
        ShowMoments();
    }

    private void ShowInformation()
    {
        var reference = _entry.Reference;
        var asset = _entry.Asset;
        var rows = new List<(string, UIElement)>
        {
            ("Type", Text(ReferenceText.KindName(reference.Kind))),
            ("Added", Text(Words.DateAndTime(reference.CapturedAt))),
        };
        if (Uri.TryCreate(reference.SourcePageUrl, UriKind.Absolute, out var source))
            rows.Add(("Source", Link(source.Host, source.AbsoluteUri)));
        if (Uri.TryCreate(reference.OriginalResourceUrl, UriKind.Absolute, out var original))
            rows.Add(("Original File", Link(Uri.UnescapeDataString(original.Segments.LastOrDefault()?.Trim('/') ?? original.Host), original.AbsoluteUri)));
        if (asset?.OriginalFilename is { } name) rows.Add(("File Name", Text(name)));
        if (asset is not null) rows.Add(("Size", Text(Shell.FormatBytes(asset.ByteCount))));
        if (asset is { PixelWidth: { } w, PixelHeight: { } h }) rows.Add(("Dimensions", Text($"{w:N0} × {h:N0}")));
        Fill(InfoRows, rows);
    }

    private static void Fill(Grid grid, List<(string Label, UIElement Value)> rows)
    {
        grid.Children.Clear();
        grid.RowDefinitions.Clear();
        grid.ColumnDefinitions.Clear();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < rows.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = rows[i].Label, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] };
            Grid.SetRow(label, i);
            Grid.SetRow((FrameworkElement)rows[i].Value, i);
            Grid.SetColumn((FrameworkElement)rows[i].Value, 1);
            grid.Children.Add(label);
            grid.Children.Add(rows[i].Value);
        }
    }

    private static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };

    private static HyperlinkButton Link(string text, string url) => new()
    {
        Content = text,
        NavigateUri = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri : null,
        Padding = new Thickness(0),
    };

    /// <summary>Fetches the details again, even when automatic fetching is off, then shows them.</summary>
    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshButton.IsEnabled = false;
        Fetching.Visibility = Visibility.Visible;
        Fetching.IsActive = true;
        var id = _entry.Reference.Id;
        var titleBefore = _entry.Reference.Title ?? "";
        try
        {
            if (await Task.Run(() => _services.Links.Refresh(id)))
            {
                _services.NotifyLibraryChanged();
                if (_services.WithStore(s => s.ReferenceEntries(new[] { id })).FirstOrDefault() is { } fresh)
                {
                    // Keep anything already typed, but show a fetched title if the field wasn't changed.
                    if (TitleBox.Text == titleBefore) TitleBox.Text = fresh.Reference.Title ?? "";
                    // Saving the dialog then writes onto the fresh record, not the old details.
                    _entry = fresh;
                    ShowLink(fresh.Reference);
                    if (fresh.Reference.Kind == ReferenceKind.VideoLink) ShowMoments(); // A new description may list chapters.
                }
            }
            else if (_entry.Reference.Kind == ReferenceKind.VideoLink ? _entry.Reference.VideoInfoFetchedAt is null : _entry.Reference.LinkPreviewFetchedAt is null)
            {
                LinkStatus.Text = "BenchBook couldn't reach the site. It tries again when it's online.";
                LinkStatus.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            Fetching.IsActive = false;
            Fetching.Visibility = Visibility.Collapsed;
            RefreshButton.IsEnabled = true;
        }
    }

    private void Save_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        try
        {
            _services.WithStore(s =>
            {
                ReferenceService.UpdateDetails(s, _entry.Reference, TitleBox.Text, _note.Text, TagsBox.Text);
                return 0;
            });
        }
        catch (Exception error) when (error is CaptureException or SqliteException)
        {
            args.Cancel = true;
            ErrorText.Text = $"Couldn't Save Reference. {error.Message}";
            ErrorText.Visibility = Visibility.Visible;
        }
    }
}
