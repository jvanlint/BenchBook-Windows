using BenchBook.App.Services;
using BenchBook.Core.Capture;
using BenchBook.Core.Links;
using BenchBook.Core.Model;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace BenchBook.App.Views;

/// <summary>
/// Lists a YouTube playlist's videos so the user can choose which to add to
/// the project, each as its own video link (screens.md, "Playlist sheet";
/// PlaylistImportView.swift). Videos already in the project are shown, ticked,
/// but can't be chosen.
/// </summary>
internal sealed class PlaylistDialog : ContentDialog
{
    /// <summary>Posters downloaded at once.</summary>
    private const int PosterDownloads = 4;

    private readonly AppServices _services;
    private readonly Project _project;
    private readonly string _playlistId;
    private readonly TextBlock _subtitle = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Grid _body = new() { Height = 400 };
    private readonly HashSet<string> _chosen = [];
    private readonly List<CheckBox> _boxes = [];
    private readonly CancellationTokenSource _closing = new();
    private VideoPlaylist? _playlist;
    private HashSet<string> _saved = [];
    private bool _failed;

    /// <summary>The videos to add, once the dialog has closed after Add.</summary>
    public IReadOnlyList<PlaylistVideo> Chosen { get; private set; } = [];

    /// <summary>Save Link Instead was chosen.</summary>
    public bool SaveLinkInstead { get; private set; }

    private PlaylistDialog(AppServices services, Project project, string playlistId)
    {
        _services = services;
        _project = project;
        _playlistId = playlistId;
        Title = "YouTube Playlist";
        Resources["ContentDialogMaxWidth"] = 640.0;
        _subtitle.Foreground = Secondary;
        var content = new StackPanel { Spacing = 12, Width = 560 };
        content.Children.Add(_subtitle);
        content.Children.Add(_body);
        Content = content;
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;

        PrimaryButtonClick += (_, _) => Chosen = _playlist?.Videos.Where(v => _chosen.Contains(v.VideoId)).ToList() ?? [];
        SecondaryButtonClick += (_, args) =>
        {
            if (_failed)
            {
                SaveLinkInstead = true;
                return;
            }
            // Select All or Select None keeps the dialog open.
            args.Cancel = true;
            var all = _chosen.Count != _boxes.Count(b => b.IsEnabled);
            foreach (var box in _boxes.Where(b => b.IsEnabled)) box.IsChecked = all;
        };
        Closed += (_, _) => _closing.Cancel();
        Opened += (_, _) => _ = LoadAsync();
        Update();
    }

    /// <summary>
    /// Opens the dialog for each playlist link in turn, then adds what was
    /// chosen and says what happened, as any capture does.
    /// <paramref name="changed"/> runs after each addition.
    /// </summary>
    public static async Task ShowForAsync(AppServices services, XamlRoot root, Project project, IEnumerable<string> links, Func<Task> changed)
    {
        foreach (var link in links)
        {
            if (VideoPlaylist.PlaylistId(link) is not { } id) continue;
            var dialog = new PlaylistDialog(services, project, id) { XamlRoot = root };
            var result = await dialog.ShowAsync();
            IReadOnlyList<CapturedItem> items =
                dialog.SaveLinkInstead ? new CapturedItem[] { new CapturedItem.Link(link) }
                : result == ContentDialogResult.Primary ? dialog.Chosen.Select(v => (CapturedItem)new CapturedItem.Link(v.WatchUrl, v.Title)).ToList()
                : Array.Empty<CapturedItem>();
            if (items.Count == 0) continue;
            var report = await CaptureReader.ImportAsync(services, items, [], project.Id);
            await changed();
            if (report is not null) await ReferenceActions.Message(root, report.Title, report.Message);
        }
    }

    private static Brush Secondary => (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];

    private async Task LoadAsync()
    {
        _failed = false;
        _playlist = null;
        ShowReading();
        Update();
        try
        {
            var references = _services.WithStoreAsync(s => s.ProjectReferences(_project.Id));
            var playlist = await VideoPlaylist.Fetch(_services.Fetcher, _playlistId, _closing.Token);
            var saved = await references;
            _saved = playlist.Videos.Where(v => ReferenceImporter.HasYouTubeVideo(saved, v.VideoId)).Select(v => v.VideoId).ToHashSet();
            _playlist = playlist;
            _chosen.Clear();
            _chosen.UnionWith(playlist.Videos.Select(v => v.VideoId).Where(id => !_saved.Contains(id)));
            ShowList(playlist);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (LinkNotFoundException)
        {
            ShowFailure("The playlist is private, empty or no longer on YouTube.");
        }
        catch (LinkUnavailableException)
        {
            ShowFailure("BenchBook couldn't reach YouTube, or YouTube changed its page. Check that you're online and try again.");
        }
        Update();
    }

    private void ShowReading()
    {
        var panel = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new ProgressRing { IsActive = true });
        panel.Children.Add(new TextBlock { Text = "Reading the playlist…", HorizontalAlignment = HorizontalAlignment.Center });
        Show(panel);
    }

    private void ShowFailure(string message)
    {
        _failed = true;
        var panel = new StackPanel { Spacing = 8, MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new FontIcon { Glyph = "\uE7BA", FontSize = 32, Foreground = Secondary });
        panel.Children.Add(new TextBlock
        {
            Text = "Couldn't Read the Playlist",
            Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Foreground = Secondary });
        var retry = new Button { Content = "Try Again", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        retry.Click += (_, _) => _ = LoadAsync();
        panel.Children.Add(retry);
        Show(panel);
    }

    private void ShowList(VideoPlaylist playlist)
    {
        _boxes.Clear();
        var rows = new StackPanel { Spacing = 4, Padding = new Thickness(0, 0, 16, 0) };
        var posters = new List<(PlaylistVideo Video, Image Image)>();
        foreach (var video in playlist.Videos)
        {
            var isSaved = _saved.Contains(video.VideoId);
            var image = new Image { Stretch = Stretch.UniformToFill, Width = 96, Height = 54 };
            posters.Add((video, image));
            var poster = new Border
            {
                Width = 96, Height = 54, CornerRadius = new CornerRadius(4),
                Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                Child = image,
                Opacity = isSaved ? 0.5 : 1,
            };
            var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = video.Title ?? video.VideoId, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = Details(video, isSaved), Foreground = Secondary, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 });
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(poster);
            Grid.SetColumn(text, 1);
            row.Children.Add(text);

            var box = new CheckBox
            {
                Content = row,
                IsChecked = isSaved || _chosen.Contains(video.VideoId),
                IsEnabled = !isSaved,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, video.Title ?? video.VideoId);
            var id = video.VideoId;
            box.Checked += (_, _) => { _chosen.Add(id); Update(); };
            box.Unchecked += (_, _) => { _chosen.Remove(id); Update(); };
            _boxes.Add(box);
            rows.Children.Add(box);
        }
        Show(new ScrollViewer { Content = rows });
        _ = LoadPostersAsync(posters);
    }

    /// <summary>Downloads the posters a few at a time, as the link details do: public addresses only, with the honest User-Agent.</summary>
    private async Task LoadPostersAsync(List<(PlaylistVideo Video, Image Image)> posters)
    {
        using var gate = new SemaphoreSlim(PosterDownloads);
        var token = _closing.Token;
        await Task.WhenAll(posters.Select(async poster =>
        {
            try
            {
                await gate.WaitAsync(token);
                FetchedResponse response;
                try
                {
                    response = await _services.Fetcher.Get(poster.Video.PosterUrl, "image/*", FetchRules.Video, youTubeConsent: true, cancellation: token);
                }
                finally
                {
                    gate.Release();
                }
                if (response.Status != 200 || response.Body.Length == 0) return;
                var bitmap = new BitmapImage { DecodePixelWidth = 192 };
                using var stream = new MemoryStream(response.Body).AsRandomAccessStream();
                await bitmap.SetSourceAsync(stream);
                poster.Image.Source = bitmap;
            }
            catch (Exception error) when (error is OperationCanceledException or LinkUnavailableException or System.Runtime.InteropServices.COMException)
            {
                // No poster, then: the grey square stays.
            }
        }));
    }

    private void Show(UIElement element)
    {
        _body.Children.Clear();
        _body.Children.Add(element);
    }

    private void Update()
    {
        if (_playlist is { } playlist)
        {
            Title = playlist.Title ?? "YouTube Playlist";
            var parts = new List<string> { playlist.Videos.Count == 1 ? "1 video" : $"{playlist.Videos.Count:N0} videos" };
            if (_saved.Count > 0) parts.Add($"{_saved.Count:N0} already in this project");
            if (playlist.HasMore) parts.Add($"YouTube lists only the first {playlist.Videos.Count:N0}");
            _subtitle.Text = string.Join(" · ", parts);
        }
        else
        {
            _subtitle.Text = $"Add Videos to “{_project.Name}”";
        }
        PrimaryButtonText = _chosen.Count == 1 ? "Add 1 Video" : $"Add {_chosen.Count:N0} Videos";
        IsPrimaryButtonEnabled = _playlist is not null && _chosen.Count > 0;
        var addable = _boxes.Count(b => b.IsEnabled);
        SecondaryButtonText = _failed ? "Save Link Instead"
            : _playlist is null ? ""
            : _chosen.Count == addable ? "Select None" : "Select All";
        IsSecondaryButtonEnabled = _failed || addable > 0;
    }

    private static string Details(PlaylistVideo video, bool isSaved)
    {
        var parts = new List<string>();
        if (isSaved) parts.Add("Already in this project");
        if (video.Channel is { } channel) parts.Add(channel);
        if (video.DurationSeconds is { } seconds) parts.Add(VideoLink.Format(seconds));
        return string.Join(" · ", parts);
    }
}
