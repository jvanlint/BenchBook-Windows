using BenchBook.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace BenchBook.App.Views;

/// <summary>
/// Notes in an editor (screens.md, notes fields): the notes formatted, cut off
/// at 280 px and selectable, or "No notes"; then Add Notes… or Edit Notes…,
/// which opens the Notes editor. Saving there only changes the field; the
/// editor underneath still needs its own Save (#43).
/// </summary>
internal sealed class NotesField : StackPanel
{
    private readonly AppServices _services;
    private readonly string _subtitle;
    private readonly Func<string> _title;
    // Long notes are cut off here; Edit Notes… shows them all.
    private readonly Border _notes = new() { MaxHeight = 280 };
    private readonly TextBlock _none = new() { Text = "No notes" };
    private readonly Button _edit = new();
    private string _text = "";

    /// <param name="header">Notes, or Note for a reference.</param>
    /// <param name="subtitle">What kind of notes, in the editor: Project Notes, Kit Notes and so on.</param>
    /// <param name="title">What the notes belong to, in the editor, e.g. the project's name.</param>
    public NotesField(AppServices services, string header, string subtitle, Func<string> title, string? notes)
    {
        _services = services;
        _subtitle = subtitle;
        _title = title;
        Spacing = 8;
        _none.Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"];
        Children.Add(new TextBlock { Text = header });
        Children.Add(_notes);
        Children.Add(_none);
        Children.Add(_edit);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_notes, header);
        _edit.Click += async (_, _) => await EditAsync();
        Text = notes ?? "";
    }

    /// <summary>The notes, with line breaks as \n.</summary>
    public string Text
    {
        get => _text;
        set
        {
            _text = value.Replace("\r\n", "\n").Replace('\r', '\n');
            var empty = string.IsNullOrWhiteSpace(_text);
            _notes.Child = empty ? null : NoteText.View(_text);
            _notes.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            _none.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            _edit.Content = empty ? "Add Notes…" : "Edit Notes…";
        }
    }

    public event Action? Changed;

    private async Task EditAsync()
    {
        if (XamlRoot is null) return;
        var title = _title().Trim();
        if (await NotesEditorWindow.EditAsync(_services, XamlRoot, title, _subtitle, _text) is not { } saved) return;
        Text = saved;
        Changed?.Invoke();
    }
}
