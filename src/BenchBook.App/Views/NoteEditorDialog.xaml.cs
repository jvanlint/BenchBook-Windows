using BenchBook.App.Services;
using BenchBook.Core.Capture;
using BenchBook.Core.Store;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BenchBook.App.Views;

/// <summary>"New Note" or "Edit Note" (screens.md, "Note editor").</summary>
public sealed partial class NoteEditorDialog : ContentDialog
{
    private readonly AppServices _services;
    private readonly string _projectId;
    private readonly ReferenceEntry? _entry;
    private readonly MarkdownEditor _editor;

    public NoteEditorDialog(AppServices services, string projectId, ReferenceEntry? entry)
    {
        _services = services;
        _projectId = projectId;
        _entry = entry;
        InitializeComponent();
        _editor = new MarkdownEditor(services, entry?.Reference.Text ?? "", "Write your note…");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_editor.Box, "Note");
        ToolbarHost.Child = _editor.Toolbar;
        PanesHost.Child = _editor.Panes;
        _editor.AddShortcuts(Fields);
        // A written note prints headed by its title, "Note" when it has none (#45).
        _editor.PrintHeader = () => TitleBox.Text.Trim() is { Length: > 0 } title ? (title, "Note") : ("Note", null);
        _editor.TextChanged += UpdateCanSave;
        Title = entry is null ? "New Note" : "Edit Note";
        PrimaryButtonText = entry is null ? "Add Note" : "Save";
        if (entry is not null)
        {
            TitleBox.Text = entry.Reference.Title ?? "";
            TagsBox.Text = string.Join(", ", entry.Tags.Select(t => t.Name));
        }
        UpdateCanSave();
        Opened += (_, _) => (entry is null ? (Control)_editor.Box : TitleBox).Focus(FocusState.Programmatic);
    }

    private void Changed(object sender, TextChangedEventArgs e) => UpdateCanSave();

    private void UpdateCanSave() =>
        IsPrimaryButtonEnabled = TitleBox.Text.Trim().Length > 0 || _editor.Box.Text.Trim().Length > 0;

    private void Save_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        // A TextBox gives line breaks as \r; store them as \n, as the Mac does.
        var text = _editor.Text;
        try
        {
            _services.WithStore(store =>
            {
                if (_entry is null) ReferenceService.CreateNote(store, _projectId, TitleBox.Text, text, TagsBox.Text);
                else ReferenceService.UpdateNote(store, _entry.Reference, TitleBox.Text, text, TagsBox.Text);
                return 0;
            });
        }
        catch (Exception error) when (error is CaptureException or SqliteException)
        {
            args.Cancel = true;
            ErrorText.Text = $"Couldn't Save Note. {error.Message}";
            ErrorText.Visibility = Visibility.Visible;
        }
    }
}
