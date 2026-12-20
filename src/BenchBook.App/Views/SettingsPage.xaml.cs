using BenchBook.App.Services;
using BenchBook.App.ViewModels;
using BenchBook.Core.Backup;
using BenchBook.Core.Model;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.Storage.Pickers;

namespace BenchBook.App.Views;

/// <summary>Small functions for x:Bind.</summary>
public static class XamlHelpers
{
    public static bool IsSet(string? text) => !string.IsNullOrEmpty(text);
    public static bool Not(bool value) => !value;
}

public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        InitializeComponent();
    }

    public SettingsViewModel ViewModel { get; private set; } = null!;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = new SettingsViewModel((AppServices)e.Parameter);
        foreach (var status in ProjectStatus.All)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new FontIcon { Glyph = Words.StatusGlyph(status), FontSize = 14 });
            row.Children.Add(new TextBlock { Text = Words.StatusName(status) });
            StatusBox.Items.Add(row);
        }
        Bindings.Update();
        if (ViewModel.Services.Updates is { } updates) updates.BusyChanged += Updates_BusyChanged;
        await ViewModel.MeasureAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        if (ViewModel.Services.Updates is { } updates) updates.BusyChanged -= Updates_BusyChanged;
        base.OnNavigatedFrom(e);
    }

    // The daily check or the second launch's question can change these while the page shows.
    private void Updates_BusyChanged(object? sender, EventArgs e) => ViewModel.RefreshUpdates();

    /// <summary>The signed extension, attached to every release (build\Release.ps1).</summary>
    internal static readonly Uri FirefoxExtensionUrl = new("https://github.com/jvanlint/BenchBook-Windows/releases/latest/download/BenchBook-Firefox.xpi");

    /// <summary>The extension's page in the Edge Add-ons store, by its id there (BrowserHost.ChromiumExtensionIds).</summary>
    internal static readonly Uri EdgeExtensionUrl = new($"https://microsoftedge.microsoft.com/addons/detail/{Browser.BrowserHost.EdgeExtensionId}");

    private async void EdgeExtension_Click(object sender, RoutedEventArgs e) =>
        await Windows.System.Launcher.LaunchUriAsync(EdgeExtensionUrl);

    private async void FirefoxExtension_Click(object sender, RoutedEventArgs e) =>
        await Windows.System.Launcher.LaunchUriAsync(FirefoxExtensionUrl);

    private async void CheckNow_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Services.Updates is { } updates) await updates.CheckNowAsync();
    }

    private static Microsoft.UI.WindowId WindowId => App.MainWindow!.AppWindow.Id;

    private void ShowLibrary_Click(object sender, RoutedEventArgs e) => Shell.OpenFolder(ViewModel.LibraryPath);

    private async void Welcome_Click(object sender, RoutedEventArgs e)
    {
        if (App.Services?.ShowWelcome is { } show) await show();
    }

    /// <summary>Opens a new email in the user's mail app. With none, says so and offers to copy the address.</summary>
    private async void SendFeedback_Click(object sender, RoutedEventArgs e)
    {
        if (await Services.Feedback.SendAsync()) return;
        var result = await new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = Services.Feedback.NoMailAppTitle,
            Content = new TextBlock { Text = Services.Feedback.NoMailAppMessage, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
            PrimaryButtonText = "Copy",
            CloseButtonText = "OK",
            DefaultButton = ContentDialogButton.Close,
        }.ShowAsync();
        if (result == ContentDialogResult.Primary) Services.Feedback.CopyAddress();
    }

    private async void CleanUp_Click(object sender, RoutedEventArgs e) => await ViewModel.CleanUpAsync();

    private async void ClearThumbnails_Click(object sender, RoutedEventArgs e) => await ViewModel.ClearThumbnailsAsync();

    // MARK: Back up

    private async void BackUp_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileSavePicker(WindowId)
        {
            SuggestedFileName = Path.GetFileNameWithoutExtension(BackupWriter.SuggestedFileName(DateTime.Now)),
            DefaultFileExtension = ".benchbookbackup",
        };
        picker.FileTypeChoices.Add("BenchBook Backup", [".benchbookbackup"]);
        var result = await picker.PickSaveFileAsync();
        if (result is null) return;

        if (await ViewModel.BackUpAsync(result.Path) is { } error)
            await ShowError(error);
    }

    // MARK: Restore

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker(WindowId);
        picker.FileTypeFilter.Add(".benchbookbackup");
        var result = await picker.PickSingleFileAsync();
        if (result is null) return;

        PreparedRestore prepared;
        try
        {
            prepared = await ViewModel.PrepareRestoreAsync(result.Path);
        }
        catch (BackupException error)
        {
            await ShowError(error.Message);
            return;
        }

        var confirm = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = ViewModel.RestoreTitle(prepared),
            Content = new TextBlock { Text = await ViewModel.RestoreMessageAsync(prepared), TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = "Restore and Reopen",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary)
        {
            ViewModel.DiscardRestore();
            return;
        }

        try
        {
            ViewModel.ScheduleRestore(prepared);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ViewModel.DiscardRestore();
            await ShowError(error.Message);
            return;
        }

        // Close the store so its files can be moved, then reopen to finish.
        ViewModel.Services.Dispose();
        var failure = AppInstance.Restart("");
        await ShowError($"BenchBook couldn't reopen itself ({failure}). Close BenchBook and open it again to finish restoring.");
    }

    // MARK: Delete Library

    private async void DeleteLibrary_Click(object sender, RoutedEventArgs e)
    {
        var (contents, bytes) = await ViewModel.DeletionDetailsAsync();
        var warning = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Delete Your Library?",
            Content = new ScrollViewer { Content = new TextBlock { Text = ViewModel.DeletionWarning(contents, bytes), TextWrapping = TextWrapping.Wrap } },
            PrimaryButtonText = "Back Up and Delete…",
            SecondaryButtonText = "Delete Without Backup",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        switch (await warning.ShowAsync())
        {
            case ContentDialogResult.Primary:
                await BackUpAndDelete();
                break;
            case ContentDialogResult.Secondary:
                var confirm = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    Title = "Delete Without a Backup?",
                    Content = new TextBlock { Text = ViewModel.NoBackupWarning(), TextWrapping = TextWrapping.Wrap },
                    PrimaryButtonText = "Delete Library",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close,
                };
                if (await confirm.ShowAsync() == ContentDialogResult.Primary) await DeleteAndReopen(null);
                break;
        }
    }

    /// <summary>Asks where to save, backs up, checks the backup, and deletes only if that all worked.</summary>
    private async Task BackUpAndDelete()
    {
        var picker = new FileSavePicker(WindowId)
        {
            SuggestedFileName = Path.GetFileNameWithoutExtension(BackupWriter.SuggestedFileName(DateTime.Now)),
            DefaultFileExtension = ".benchbookbackup",
        };
        picker.FileTypeChoices.Add("BenchBook Backup", [".benchbookbackup"]);
        var result = await picker.PickSaveFileAsync();
        if (result is null) return;

        var status = new TextBlock { Text = "Backing up…" };
        var bar = new ProgressBar { Maximum = 100, Width = 360 };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(status);
        panel.Children.Add(bar);
        var working = new ContentDialog { XamlRoot = XamlRoot, Title = "Deleting Library", Content = panel };
        var canClose = false;
        working.Closing += (_, args) => { if (!canClose) args.Cancel = true; };
        _ = working.ShowAsync();

        var error = await ViewModel.BackUpBeforeDeletingAsync(result.Path, new Progress<double>(v => bar.Value = v * 100), () =>
        {
            status.Text = "Checking the backup…";
            bar.IsIndeterminate = true;
        });
        if (error is not null)
        {
            canClose = true;
            working.Hide();
            await ShowMessage("Couldn't Delete Library", $"The backup didn't finish, so your library hasn't been deleted. {error}");
            return;
        }
        status.Text = "Reopening BenchBook…";
        await DeleteAndReopen(() => { canClose = true; working.Hide(); });
    }

    /// <summary>Schedules the deletion, closes the store and restarts, so the next launch finishes it.</summary>
    private async Task DeleteAndReopen(Action? closeProgress)
    {
        try
        {
            ViewModel.ScheduleDeletion();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            closeProgress?.Invoke();
            await ShowMessage("Couldn't Delete Library", $"Your library hasn't been changed. {error.Message}");
            return;
        }
        // Close the store so its files can be moved, then reopen to finish.
        ViewModel.Services.Dispose();
        var failure = AppInstance.Restart("");
        closeProgress?.Invoke();
        await ShowError($"BenchBook couldn't reopen itself ({failure}). Close BenchBook and open it again to finish deleting your library.");
    }

    private async Task ShowMessage(string title, string message)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = "OK",
        };
        await dialog.ShowAsync();
    }

    // MARK: Earlier libraries

    private void ShowPrevious_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string path) Shell.ShowInExplorer(path);
    }

    private async void RecyclePrevious_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string path) return;
        var confirm = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"Move “{Path.GetFileName(path)}” to the Recycle Bin?",
            Content = new TextBlock { Text = "It's no longer needed once you're sure the restored library has everything.", TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = "Move to Recycle Bin",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        try
        {
            await Task.Run(() => Shell.MoveToRecycleBin(path));
        }
        catch (IOException error)
        {
            await ShowError(error.Message);
        }
        ViewModel.ListPreviousLibraries();
    }

    private async Task ShowError(string message)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Something Went Wrong",
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = "OK",
        };
        await dialog.ShowAsync();
    }
}
