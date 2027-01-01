using System.Runtime.InteropServices;
using BenchBook.App.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;

namespace BenchBook.App.Views;

/// <summary>
/// The Notes editor (screens.md › Notes editor): notes in Markdown beside a
/// live preview. A dialog can't open over the editor's own dialog, so it's a
/// window owned by the one underneath, which waits for it (#43).
/// </summary>
internal sealed partial class NotesEditorWindow : Window
{
    private readonly TaskCompletionSource<string?> _done = new();
    private readonly MarkdownEditor _editor;
    private readonly nint _owner;
    private string? _saved;

    /// <summary>Opens the editor over the window holding the XAML root. Gives the notes saved, or null for Cancel.</summary>
    public static Task<string?> EditAsync(AppServices services, XamlRoot root, string title, string subtitle, string notes) =>
        new NotesEditorWindow(services, root, title, subtitle, notes)._done.Task;

    private NotesEditorWindow(AppServices services, XamlRoot root, string title, string subtitle, string notes)
    {
        SystemBackdrop = new MicaBackdrop();
        AppWindow.SetIcon(App.IconPath);
        Title = subtitle;
        _editor = new MarkdownEditor(services, notes, "Write your notes…") { PrintHeader = () => (title, subtitle) };

        // The header: what the notes belong to, then the toolbar.
        var names = new StackPanel { Spacing = 1, MinWidth = 140, VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 280 });
        names.Children.Add(new TextBlock { Text = subtitle, Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] });
        var header = new Grid { ColumnSpacing = 16, Padding = new Thickness(20, 10, 20, 10) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.Children.Add(names);
        Grid.SetColumn(_editor.Toolbar, 1);
        header.Children.Add(_editor.Toolbar);

        // The footer: the codes as a reminder, then Cancel and Save.
        var codes = new TextBlock
        {
            Text = "# heading   **bold**   *italic*   ~~strike~~   `code`   [link](url)   - list   1. list   - [ ] task   > quote", FontFamily = NoteText.Monospaced,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"], TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(codes, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        var cancel = new Button { Content = "Cancel", MinWidth = 96 };
        var save = new Button { Content = "Save", MinWidth = 96, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        ToolTipService.SetToolTip(save, "Save (Ctrl+S)");
        cancel.Click += (_, _) => Close();
        save.Click += (_, _) => Save();
        var footer = new Grid { ColumnSpacing = 8, Padding = new Thickness(20, 12, 20, 12) };
        footer.ColumnDefinitions.Add(new ColumnDefinition());
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.Children.Add(codes);
        Grid.SetColumn(cancel, 1);
        footer.Children.Add(cancel);
        Grid.SetColumn(save, 2);
        footer.Children.Add(save);

        var page = new Grid();
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            page.RowDefinitions.Add(new RowDefinition { Height = height });
        page.Children.Add(header);
        page.Children.Add(Divider(1));
        Grid.SetRow(_editor.Panes, 2);
        page.Children.Add(_editor.Panes);
        page.Children.Add(Divider(3));
        Grid.SetRow(footer, 4);
        page.Children.Add(footer);
        Content = page;

        _editor.AddShortcuts(page);
        Shortcut(page, VirtualKey.S, VirtualKeyModifiers.Control, Save);
        Shortcut(page, VirtualKey.Escape, VirtualKeyModifiers.None, Close);

        // Owned by the window underneath, which is disabled until this one closes.
        var ownerId = root.ContentIslandEnvironment.AppWindowId;
        _owner = (nint)Win32Interop.GetWindowFromWindowId(ownerId);
        SetWindowLongPtr((nint)Win32Interop.GetWindowFromWindowId(AppWindow.Id), WindowOwner, _owner);
        var presenter = OverlappedPresenter.Create();
        presenter.IsMinimizable = false;
        presenter.IsModal = true;
        var scale = root.RasterizationScale;
        presenter.PreferredMinimumWidth = (int)(720 * scale);
        presenter.PreferredMinimumHeight = (int)(440 * scale);
        AppWindow.SetPresenter(presenter);
        var size = new SizeInt32((int)(1000 * scale), (int)(640 * scale));
        if (AppWindow.GetFromWindowId(ownerId) is { } owner && DisplayArea.GetFromWindowId(ownerId, DisplayAreaFallback.Nearest) is { } area)
        {
            // Over the middle of the window underneath, kept on its screen.
            var work = area.WorkArea;
            size = new SizeInt32(Math.Min(size.Width, work.Width), Math.Min(size.Height, work.Height));
            var x = Math.Clamp(owner.Position.X + (owner.Size.Width - size.Width) / 2, work.X, work.X + work.Width - size.Width);
            var y = Math.Clamp(owner.Position.Y + (owner.Size.Height - size.Height) / 2, work.Y, work.Y + work.Height - size.Height);
            AppWindow.MoveAndResize(new RectInt32(x, y, size.Width, size.Height));
        }
        else
        {
            AppWindow.Resize(size);
        }

        Closed += (_, _) =>
        {
            _done.TrySetResult(_saved);
            SetForegroundWindow(_owner);
        };
        Activate();
        _editor.Box.Focus(FocusState.Programmatic);
        _editor.Box.Select(_editor.Box.Text.Length, 0);
    }

    private void Save()
    {
        _saved = _editor.Text;
        Close();
    }

    private static Border Divider(int row)
    {
        var divider = new Border { Height = 1, Background = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"] };
        Grid.SetRow(divider, row);
        return divider;
    }

    private static void Shortcut(UIElement scope, VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, args) => { args.Handled = true; action(); };
        scope.KeyboardAccelerators.Add(accelerator);
    }

    private const int WindowOwner = -8; // GWLP_HWNDPARENT

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtr(nint window, int index, nint value);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);
}
