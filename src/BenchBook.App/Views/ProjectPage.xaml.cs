using BenchBook.App.Services;
using BenchBook.Core.Model;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;

namespace BenchBook.App.Views;

/// <summary>What the project page needs: the library, the project, and the window's project commands.</summary>
internal sealed record ProjectPageArgs(AppServices Services, Project Project, Func<Project, Task> Edit, Func<Project, Task> Delete, Func<Project, Task> Export);

/// <summary>A project's header and its Kits, References, Paint, Aftermarket and Build Photos tabs.</summary>
public sealed partial class ProjectPage : Page
{
    private ProjectPageArgs? _args;
    private ProjectPaintView? _paint;
    private ProjectAftermarketView? _aftermarket;
    private ProjectKitsView? _kits;
    private BuildPhotosView? _photos;
    private WorkspaceStatusBar? _status;

    public ProjectPage()
    {
        InitializeComponent();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        _args = (ProjectPageArgs)e.Parameter;
        var project = _args.Project;
        NameText.Text = project.Name;
        ToolTipService.SetToolTip(NameText, project.Name);
        ShowSummary();
        StatusIcon.Glyph = Words.StatusGlyph(project.Status);
        _ = ShowProjectPhoto();
        ShowEntrySheetButton();
        _args.Services.EntrySheetStarted += EntrySheetStarted;
        _args.Services.LibraryChanged += LibraryChanged;
        StatusHost.Content = _status = new WorkspaceStatusBar(_args.Services, project.Id);
        ShowChecklist(_args.Services.Settings.ShowsChecklist);
        ShowStatus();
        await References.ShowAsync(_args.Services, project);
    }

    /// <summary>The status bar follows the tab that's shown.</summary>
    private void ShowStatus() =>
        _status?.Show(Tabs.SelectedItem == ReferencesTab ? References : OtherTab.Content as IWorkspaceStatus);

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        if (_args is null) return;
        _args.Services.EntrySheetStarted -= EntrySheetStarted;
        _args.Services.LibraryChanged -= LibraryChanged;
        _status?.Show(null);
    }

    /// <summary>The project photo may have been set, deleted or moved, in References or elsewhere. The checklist may have come in with an import.</summary>
    private void LibraryChanged(object? sender, EventArgs e)
    {
        _ = ShowProjectPhoto();
        if (_checklist is { IsChanging: false }) _checklist.Reload();
        else if (_checklist is null) ShowChecklistCount();
    }

    // MARK: Checklist (#120)

    private ChecklistPanel? _checklist;

    private void Checklist_Click(object sender, RoutedEventArgs e)
    {
        if (_args is null) return;
        var show = ChecklistButton.IsChecked == true;
        _args.Services.Settings.ShowsChecklist = show;
        _args.Services.SaveSettings();
        ShowChecklist(show);
        if (show) _checklist?.FocusAddField();
    }

    /// <summary>Shows or hides the Checklist panel. Whether it shows is one setting for every project.</summary>
    public void ShowChecklist(bool show)
    {
        if (_args is null) return;
        if (show && _checklist is null)
        {
            _checklist = new ChecklistPanel(_args.Services, _args.Project.Id);
            _checklist.OpenCountChanged += (_, count) => ShowChecklistCount(count);
            ChecklistHost.Content = _checklist;
        }
        ChecklistButton.IsChecked = show;
        ChecklistHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(ChecklistButton, (show ? "Hide Checklist" : "Show Checklist") + " (Ctrl+Shift+K)");
        if (_checklist is null) ShowChecklistCount();
    }

    /// <summary>The button shows how many items are still to do, as "Checklist (3)".</summary>
    private void ShowChecklistCount(int? count = null)
    {
        if (_args is null) return;
        var projectId = _args.Project.Id;
        var open = count ?? _args.Services.WithStore(s => s.OpenChecklistCount(projectId));
        ChecklistButton.Label = open > 0 ? $"Checklist ({open:N0})" : "Checklist";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ChecklistButton, open > 0 ? $"Checklist, {open:N0} to do" : "Checklist");
    }

    private void EntrySheetStarted(object? sender, string projectId)
    {
        if (_args is not null && Ids.Comparer.Equals(projectId, _args.Project.Id)) ShowEntrySheetButton();
    }

    /// <summary>The header's Entry Sheet button shows once the project has a sheet.</summary>
    private void ShowEntrySheetButton()
    {
        if (_args is null) return;
        var projectId = _args.Project.Id;
        var has = _args.Services.WithStore(s => s.EntrySheet(projectId) is not null);
        EntrySheetButton.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
    }

    private void EntrySheet_Click(object sender, RoutedEventArgs e)
    {
        if (_args is not null) Viewers.EntrySheetWindow.Show(_args.Services, _args.Project.Id);
    }

    /// <summary>A part shown from elsewhere, e.g. search: show the Aftermarket tab.</summary>
    public void ShowAftermarket() => Tabs.SelectedItem = AftermarketTab;

    /// <summary>A build photo opened from elsewhere, e.g. search: show Build Photos, with it selected.</summary>
    public void RevealBuildPhoto(string photoId)
    {
        Tabs.SelectedItem = BuildPhotosTab;
        _photos?.Reveal(photoId);
    }

    private Core.Store.ProjectPhotoEntry? _projectPhoto;

    /// <summary>The project photo, small, in the header; nothing when none is set.</summary>
    private async Task ShowProjectPhoto()
    {
        if (_args is null) return;
        var services = _args.Services;
        var projectId = _args.Project.Id;
        _projectPhoto = services.WithStore(s => s.ProjectPhoto(projectId));
        ProjectPhotoButton.Visibility = _projectPhoto is null ? Visibility.Collapsed : Visibility.Visible;
        ProjectPhotoImage.Source = null;
        if (_projectPhoto?.Asset is not { } asset || await services.Thumbnails.PathFor(asset) is not { } path) return;
        try
        {
            var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelWidth = 104, DecodePixelType = Microsoft.UI.Xaml.Media.Imaging.DecodePixelType.Physical };
            using (var stream = File.OpenRead(path)) await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
            ProjectPhotoImage.Source = bitmap;
        }
        catch (Exception)
        {
            // Without a thumbnail the button stays empty.
        }
    }

    private void ProjectPhoto_Click(object sender, RoutedEventArgs e)
    {
        if (_args is not null && _projectPhoto is { } photo) Viewers.ImageViewerWindow.Show(_args.Services, new Viewers.ViewerImage(photo.Reference, photo.Photo));
    }

    /// <summary>"Italeri · 1:72 · AH-1W · In Progress": it follows the project's kits.</summary>
    private void ShowSummary()
    {
        if (_args is null) return;
        var project = _args.Project;
        var summary = Words.ProjectSummary(project, _args.Services.WithStore(s => s.ProjectKits(project.Id)));
        SummaryText.Text = summary.Length > 0 ? $"{summary} · {Words.StatusName(project.Status)}" : Words.StatusName(project.Status);
    }

    /// <summary>The name always keeps this much width; the command bar gets what's left.</summary>
    private const double NameMinimumWidth = 260;

    private void Header_SizeChanged(object sender, SizeChangedEventArgs e) =>
        Commands.MaxWidth = Math.Max(48, e.NewSize.Width - NameMinimumWidth - Header.ColumnSpacing);

    private void Tabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var references = sender.SelectedItem == ReferencesTab;
        var photos = sender.SelectedItem == BuildPhotosTab;
        References.Visibility = references ? Visibility.Visible : Visibility.Collapsed;
        // In Build Photos, Add Files and New Note are replaced by Add Photos.
        AddFilesButton.Visibility = references ? Visibility.Visible : Visibility.Collapsed;
        NewNoteButton.Visibility = references ? Visibility.Visible : Visibility.Collapsed;
        AddPhotosButton.Visibility = photos ? Visibility.Visible : Visibility.Collapsed;
        OtherTab.Visibility = references ? Visibility.Collapsed : Visibility.Visible;
        if (_args is null || references)
        {
            ShowStatus();
            return;
        }
        // Each tab is made the first time it's shown.
        OtherTab.Content = sender.SelectedItem == KitsTab
            ? _kits ??= new ProjectKitsView(_args.Services, _args.Project, ShowSummary)
            : sender.SelectedItem == PaintTab
                ? _paint ??= new ProjectPaintView(_args.Services, _args.Project)
                : sender.SelectedItem == AftermarketTab
                    ? _aftermarket ??= new ProjectAftermarketView(_args.Services, _args.Project)
                    : _photos ??= new BuildPhotosView(_args.Services, _args.Project, () => _ = ShowProjectPhoto(), () => Tabs.SelectedItem = ReferencesTab);
        ShowStatus();
    }

    // Kits, References, Paint, Aftermarket, Build Photos: Ctrl+1 to Ctrl+5, as the Mac's ⌘1 to ⌘5.
    private void Tab1_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => Select(KitsTab, args);
    private void Tab2_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => Select(ReferencesTab, args);
    private void Tab3_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => Select(PaintTab, args);
    private void Tab4_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => Select(AftermarketTab, args);
    private void Tab5_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => Select(BuildPhotosTab, args);

    private void Select(SelectorBarItem tab, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        Tabs.SelectedItem = tab;
    }

    private async void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        // Ctrl+O in Build Photos adds photos there.
        if (Tabs.SelectedItem == BuildPhotosTab && _photos is not null) { await _photos.AddPhotosAsync(); return; }
        Tabs.SelectedItem = ReferencesTab;
        await References.AddFilesAsync();
    }

    private async void AddPhotos_Click(object sender, RoutedEventArgs e)
    {
        if (_photos is not null) await _photos.AddPhotosAsync();
    }

    private async void NewNote_Click(object sender, RoutedEventArgs e)
    {
        Tabs.SelectedItem = ReferencesTab;
        await References.NewNoteAsync();
    }

    private async void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (_args is not null) await _args.Edit(_args.Project);
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_args is not null) await _args.Export(_args.Project);
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_args is not null) await _args.Delete(_args.Project);
    }
}
