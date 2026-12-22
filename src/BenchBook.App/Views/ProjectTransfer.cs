using BenchBook.App.Services;
using BenchBook.App.ViewModels;
using BenchBook.Core.Backup;
using BenchBook.Core.Model;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BenchBook.App.Views;

/// <summary>
/// Export Project… and Import Project… (screens.md, "Export and import a project").
/// The dialogs say what the Mac's do, with Show in Explorer for Show in Finder.
/// </summary>
internal static class ProjectTransfer
{
    public const string FileTypeName = "BenchBook project";

    public static async Task ExportAsync(XamlRoot root, AppServices services, Project project)
    {
        var include = new CheckBox { Content = "Include kit prices, paint ownership and your name", IsChecked = false };
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(include);
        panel.Children.Add(new TextBlock
        {
            Text = "The project is saved with its references, notes, tags, build photos, paint list, aftermarket parts, kits, entry sheet and files, in one file BenchBook on a Mac or a Windows PC can import. Leave these out when sharing it with someone else. Your name is the entrant's name on the entry sheet.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        });
        var ask = new ContentDialog
        {
            XamlRoot = root,
            Title = $"Export “{project.Name}”",
            Content = panel,
            PrimaryButtonText = "Export…",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await ask.ShowAsync() != ContentDialogResult.Primary) return;
        var personal = include.IsChecked == true;

        var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(App.MainWindow!.AppWindow.Id)
        {
            SuggestedFileName = Path.GetFileNameWithoutExtension(ProjectExporter.SuggestedFileName(project.Name)),
            DefaultFileExtension = ProjectExporter.Extension,
        };
        picker.FileTypeChoices.Add(FileTypeName, [ProjectExporter.Extension]);
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        var destination = file.Path;

        try
        {
            var library = await services.WithStoreAsync(s => s.ReadSnapshot());
            var version = SettingsViewModel.AppVersion();
            // The store isn't held while the files are copied into the project file.
            await WithSpinner(root, $"Exporting “{project.Name}”…", () =>
                Task.Run(() => ProjectExporter.Export(library, services.Location, project.Id, personal, destination, version)));
        }
        catch (Exception error) when (error is ProjectFileException or IOException or UnauthorizedAccessException or SqliteException)
        {
            await ReferenceActions.Message(root, "Couldn't Export Project", error.Message);
            return;
        }

        var done = new ContentDialog
        {
            XamlRoot = root,
            Title = "Project Exported",
            Content = new TextBlock
            {
                Text = $"“{project.Name}” is saved in “{Path.GetFileName(destination)}”. BenchBook on a Mac can import it with File › Import Project…, and BenchBook on a Windows PC with Import Project… on the + beside Projects.",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "Show in Explorer",
            CloseButtonText = "OK",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await done.ShowAsync() == ContentDialogResult.Primary) Shell.ShowInExplorer(destination);
    }

    /// <summary>What to do with a file whose project is already in the library.</summary>
    private enum Choice { Replace, KeepBoth, Skip }

    /// <summary>
    /// Asks for project files and adds their projects to the library, one after another,
    /// each in its own save, so a file that can't be imported doesn't undo the others
    /// (behaviour.md, "Exporting and importing a project"). <paramref name="select"/>
    /// shows the first imported project.
    /// </summary>
    public static async Task ImportAsync(XamlRoot root, AppServices services, Action<string> select)
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(App.MainWindow!.AppWindow.Id);
        picker.FileTypeFilter.Add(ProjectExporter.Extension);
        var picked = await picker.PickMultipleFilesAsync();
        if (picked is null || picked.Count == 0) return;
        var paths = picked.Select(p => p.Path).ToList();
        var several = paths.Count > 1;

        var report = new ProjectImportReport();
        Choice? remembered = null;
        var spinner = new Spinner(root);
        try
        {
            for (var index = 0; index < paths.Count; index++)
            {
                var path = paths[index];
                var name = Path.GetFileName(path);
                var progress = several ? $"Importing {index + 1} of {paths.Count}…" : null;
                ProjectFile file;
                try
                {
                    spinner.Show(progress ?? "Checking the project file…");
                    file = await Task.Run(() => ProjectFile.Open(path, services.Location));
                }
                catch (Exception error) when (error is ProjectFileException or IOException or UnauthorizedAccessException)
                {
                    report.Failed.Add((name, error.Message));
                    continue;
                }

                try
                {
                    var mode = ProjectImportMode.Add;
                    // A second file of the same project finds the first one's import here.
                    if (services.WithStore(s => ProjectImporter.ExistingProject(s, file)) is { } existing)
                    {
                        var choice = remembered;
                        if (choice is null)
                        {
                            await spinner.HideAsync();
                            var (answer, forRest) = await AskAsync(root, existing.Name, several, more: index < paths.Count - 1);
                            // Cancel leaves out this file and the rest; projects already imported stay.
                            if (answer is null) break;
                            if (forRest) remembered = answer;
                            choice = answer;
                        }
                        if (choice == Choice.Skip)
                        {
                            report.Skipped.Add(file.Project.Name);
                            continue;
                        }
                        mode = choice == Choice.Replace ? ProjectImportMode.Replace : ProjectImportMode.KeepBoth;
                    }

                    var counts = file.Manifest.Counts;
                    spinner.Show(progress ?? $"Importing “{file.Project.Name}”…");
                    var summary = await services.WithStoreAsync(s => ProjectImporter.Import(s, services.Location, file, mode));
                    report.Imported.Add((summary, counts));
                }
                catch (Exception error) when (error is ProjectFileException or IOException or UnauthorizedAccessException or SqliteException or InvalidOperationException)
                {
                    report.Failed.Add((name, error.Message));
                }
                finally
                {
                    file.Discard();
                }
            }
        }
        finally
        {
            await spinner.HideAsync();
        }

        if (report.Imported.Count > 0)
        {
            services.NotifyLibraryChanged();
            select(report.FirstProjectId!);
        }
        if (report.Notice(several) is { } notice) await ReferenceActions.Message(root, notice.Title, notice.Message);
    }

    /// <summary>
    /// Replace, Keep Both or (importing several) Skip for a project already in the
    /// library, with "Do this for the rest" while more files are left. Null for Cancel.
    /// </summary>
    private static async Task<(Choice? Answer, bool ForRest)> AskAsync(XamlRoot root, string existingName, bool several, bool more)
    {
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock
        {
            Text = "Replace it with the version in the file, or keep both? Replacing loses any changes made to it since the file was exported.",
            TextWrapping = TextWrapping.Wrap,
        });
        var forRest = new CheckBox { Content = "Do this for the rest" };
        if (more) panel.Children.Add(forRest);
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = $"“{existingName}” Is Already in Your Library",
            Content = panel,
            PrimaryButtonText = "Replace",
            SecondaryButtonText = "Keep Both",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        // A dialog has three buttons, so Skip sits under the message.
        var skipped = false;
        if (several)
        {
            var skip = new Button { Content = "Skip", HorizontalAlignment = HorizontalAlignment.Right };
            skip.Click += (_, _) => { skipped = true; dialog.Hide(); };
            if (more)
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                panel.Children.Remove(forRest);
                row.Children.Add(forRest);
                Grid.SetColumn(skip, 1);
                row.Children.Add(skip);
                panel.Children.Add(row);
            }
            else
            {
                panel.Children.Add(skip);
            }
        }
        var result = await dialog.ShowAsync();
        Choice? answer = skipped ? Choice.Skip : result switch
        {
            ContentDialogResult.Primary => Choice.Replace,
            ContentDialogResult.Secondary => Choice.KeepBoth,
            _ => null,
        };
        return (answer, forRest.IsChecked == true);
    }

    /// <summary>
    /// A spinner that stays up across several steps, so importing several files doesn't
    /// flicker. It can't be dismissed, and it's hidden while a question is asked, as only
    /// one dialog can show at a time.
    /// </summary>
    private sealed class Spinner(XamlRoot root)
    {
        private ContentDialog? _dialog;
        private TextBlock? _text;
        private Task? _shown;
        private bool _finished;

        public void Show(string text)
        {
            if (_dialog is not null)
            {
                _text!.Text = text;
                return;
            }
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
            panel.Children.Add(new ProgressRing { IsActive = true, Width = 32, Height = 32 });
            _text = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 360 };
            panel.Children.Add(_text);
            _dialog = new ContentDialog { XamlRoot = root, Content = panel };
            _finished = false;
            _dialog.Closing += (_, args) => args.Cancel = !_finished;
            _shown = _dialog.ShowAsync().AsTask();
        }

        public async Task HideAsync()
        {
            if (_dialog is null) return;
            _finished = true;
            _dialog.Hide();
            await _shown!;
            _dialog = null;
            _shown = null;
        }
    }

    /// <summary>Shows a spinner while the work runs. It can't be dismissed: the work finishes either way.</summary>
    private static async Task<T> WithSpinner<T>(XamlRoot root, string text, Func<Task<T>> work)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        panel.Children.Add(new ProgressRing { IsActive = true, Width = 32, Height = 32 });
        panel.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 360 });
        var dialog = new ContentDialog { XamlRoot = root, Content = panel };
        var finished = false;
        dialog.Closing += (_, args) => args.Cancel = !finished;
        var shown = dialog.ShowAsync();
        try
        {
            return await work();
        }
        finally
        {
            finished = true;
            dialog.Hide();
            await shown;
        }
    }
}
