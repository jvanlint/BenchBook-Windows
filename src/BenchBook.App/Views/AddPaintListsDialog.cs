using BenchBook.App.Services;
using BenchBook.Core.Paints;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BenchBook.App.Views;

/// <summary>
/// Paints › Add Paint Lists…: tick ranges from the website's lists and add
/// their paints (screens.md, "Add paint lists"). A failure stays in the dialog.
/// </summary>
internal sealed class AddPaintListsDialog : ContentDialog
{
    private readonly AppServices _services;
    private readonly PaintListChooser _chooser = new(listHeight: 380);
    private readonly InfoBar _failure = new() { Title = "Couldn't Add Paints", Severity = InfoBarSeverity.Error, IsClosable = false };
    private bool _busy;

    /// <summary>What was added, once the dialog has closed after adding.</summary>
    public PaintListSummary? Summary { get; private set; }

    public AddPaintListsDialog(AppServices services)
    {
        _services = services;
        Title = "Add Paint Lists";
        Resources["ContentDialogMaxWidth"] = 640.0;
        var content = new StackPanel { Spacing = 12, Width = 560 };
        content.Children.Add(_failure);
        content.Children.Add(_chooser);
        Content = content;
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;
        _chooser.SelectionChanged += (_, _) => UpdateButton();
        UpdateButton();
        PrimaryButtonClick += (sender, args) =>
        {
            // The dialog stays open while the lists download, and if adding fails.
            args.Cancel = true;
            _ = AddAsync();
        };
        Closing += (_, args) => { if (_busy) args.Cancel = true; };
    }

    private void UpdateButton()
    {
        var paints = _chooser.ChosenPaints;
        PrimaryButtonText = _busy ? "Adding Paints…" : _chooser.Chosen.Count == 0 ? "Add Paints" : $"Add {paints:N0} {(paints == 1 ? "Paint" : "Paints")}";
        IsPrimaryButtonEnabled = !_busy && _chooser.Chosen.Count > 0;
    }

    private async Task AddAsync()
    {
        if (_busy) return;
        _busy = true;
        _failure.IsOpen = false;
        UpdateButton();
        try
        {
            Summary = await PaintLists.Add(_services, _chooser.Chosen, App.PaintListFetch);
        }
        catch (Exception error) when (error is PaintListException or PaintImportException or SqliteException or IOException)
        {
            _failure.Message = error.Message;
            _failure.IsOpen = true;
            return;
        }
        finally
        {
            _busy = false;
            UpdateButton();
        }
        Hide();
    }
}
