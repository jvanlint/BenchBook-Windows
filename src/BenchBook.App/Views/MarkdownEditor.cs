using BenchBook.App.Services;
using BenchBook.Core.Library;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace BenchBook.App.Views;

/// <summary>
/// The Markdown toolbar and panes shared by the Notes editor and the Note
/// editor (screens.md › Notes editor): Bold, Italic, Strikethrough, Inline
/// Code and Link (#43); Heading, the lists, Quote, Code Block, Table and
/// Horizontal Rule (#44); Edit, Split and Preview, then Print… (#45); and the
/// Markdown beside the formatted note, which scrolls with it in Split. The
/// choice of panes is remembered.
/// </summary>
internal sealed class MarkdownEditor
{
    private readonly AppServices _services;
    private readonly List<Control> _formats = [];
    private readonly SelectorBar _modes = new();
    private readonly Grid _panes = new();
    private readonly FrameworkElement _markdownPane, _divider, _previewPane;
    private readonly ScrollViewer _previewScroller = new();
    private readonly Border _preview = new();
    private readonly TextBlock _nothing = new() { Text = "Nothing to preview" };
    private readonly Button _print;
    private ScrollViewer? _markdownScroller;

    public MarkdownEditor(AppServices services, string text, string prompt)
    {
        _services = services;
        Box = new TextBox
        {
            // AcceptsReturn first: a TextBox keeps only the first line of text set while it's single-line.
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Text = text, PlaceholderText = prompt,
            FontFamily = NoteText.Monospaced, VerticalAlignment = VerticalAlignment.Stretch,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(Box, ScrollBarVisibility.Auto);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Box, "Notes");
        _nothing.Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"];

        // The toolbar: the inline group, the block group, then Edit, Split, Preview and Print… on the right.
        var inline = Group();
        inline.Children.Add(FormatButton(MarkdownNotes.Format.Bold, "Bold", Icon("\uE8DD"), "Ctrl+B"));
        inline.Children.Add(FormatButton(MarkdownNotes.Format.Italic, "Italic", Icon("\uE8DB"), "Ctrl+I"));
        // Fluent has no strikethrough icon, so it's a struck S in the system font.
        inline.Children.Add(FormatButton(MarkdownNotes.Format.Strikethrough, "Strikethrough",
            new TextBlock { Text = "S", FontSize = 15, TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough, HorizontalAlignment = HorizontalAlignment.Center }, "Ctrl+Shift+X"));
        inline.Children.Add(FormatButton(MarkdownNotes.Format.Code, "Inline Code", Label("</>", NoteText.Monospaced, 12), "Ctrl+E"));
        inline.Children.Add(FormatButton(MarkdownNotes.Format.Link, "Link", Icon("\uE71B"), "Ctrl+K"));

        var blocks = Group();
        blocks.Children.Add(HeadingButton());
        blocks.Children.Add(BlockButton(MarkdownNotes.BlockFormat.BulletedList, "Bulleted List", Icon("\uE8FD")));
        // Nor has it numbered list or quote icons: the marks themselves, in the system font.
        blocks.Children.Add(BlockButton(MarkdownNotes.BlockFormat.NumberedList, "Numbered List", Label("1.", null, 14)));
        blocks.Children.Add(BlockButton(MarkdownNotes.BlockFormat.TaskList, "Task List", Icon("\uE9D5")));
        blocks.Children.Add(BlockButton(MarkdownNotes.BlockFormat.Quote, "Quote", Label("\u201C", null, 22)));
        blocks.Children.Add(BlockButton(MarkdownNotes.BlockFormat.CodeBlock, "Code Block", Icon("\uE943")));
        blocks.Children.Add(BlockButton(MarkdownNotes.BlockFormat.Table, "Table", Icon("\uE80A")));
        blocks.Children.Add(BlockButton(MarkdownNotes.BlockFormat.Rule, "Horizontal Rule", Icon("\uE738")));

        foreach (var (key, title) in new[] { ("edit", "Edit"), ("split", "Split"), ("preview", "Preview") })
            _modes.Items.Add(new SelectorBarItem { Text = title, Tag = key });
        _modes.VerticalAlignment = VerticalAlignment.Center;
        _print = new Button { Content = Icon("\uE749"), Width = 36, Height = 32, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(_print, "Print the note as the preview shows it (Ctrl+P)");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_print, "Print…");
        _print.Click += async (_, _) => await PrintAsync();

        var toolbar = new Grid { ColumnSpacing = 12 };
        foreach (var width in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        toolbar.Children.Add(inline);
        Grid.SetColumn(blocks, 1);
        toolbar.Children.Add(blocks);
        Grid.SetColumn(_modes, 3);
        toolbar.Children.Add(_modes);
        Grid.SetColumn(_print, 4);
        toolbar.Children.Add(_print);
        Toolbar = toolbar;

        // The panes: the Markdown, a divider and the formatted note.
        _markdownPane = Pane("Markdown", Box, "LayerFillColorDefaultBrush");
        _divider = new Border { Width = 1, Background = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"] };
        _previewScroller.Content = new Grid { Children = { _preview, _nothing } };
        _previewPane = Pane("Preview", _previewScroller, "CardBackgroundFillColorDefaultBrush");
        foreach (var width in new[] { new GridLength(1, GridUnitType.Star), GridLength.Auto, new GridLength(1, GridUnitType.Star) })
            _panes.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        _panes.Children.Add(_markdownPane);
        Grid.SetColumn(_divider, 1);
        _panes.Children.Add(_divider);
        Grid.SetColumn(_previewPane, 2);
        _panes.Children.Add(_previewPane);
        Panes = _panes;

        // In Split, the Preview follows the Markdown as it scrolls. One way only.
        Box.Loaded += (_, _) =>
        {
            if (_markdownScroller is not null) return;
            _markdownScroller = Descendant<ScrollViewer>(Box);
            if (_markdownScroller is not null) _markdownScroller.ViewChanged += (_, _) => FollowMarkdown();
        };
        _preview.SizeChanged += (_, _) => FollowMarkdown();

        Box.TextChanged += (_, _) => { UpdatePreview(); TextChanged?.Invoke(); };
        _modes.SelectionChanged += (_, _) =>
        {
            if (_modes.SelectedItem?.Tag is not string mode) return;
            Show(mode);
            if (_services.Settings.NotesEditorMode == mode) return;
            _services.Settings.NotesEditorMode = mode;
            _services.SaveSettings();
        };
        var remembered = services.Settings.NotesEditorMode;
        _modes.SelectedItem = _modes.Items.FirstOrDefault(i => i.Tag as string == remembered) ?? _modes.Items[1];
        Show(_modes.SelectedItem.Tag as string ?? "split");
        UpdatePreview();
    }

    /// <summary>The Markdown as typed. Line breaks come back as \r from a TextBox.</summary>
    public TextBox Box { get; }

    public FrameworkElement Toolbar { get; }

    public FrameworkElement Panes { get; }

    /// <summary>The notes, with line breaks as \n, as they're stored.</summary>
    public string Text => Box.Text.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>What heads the printed note: what the notes belong to, and the kind of notes.</summary>
    public Func<(string Title, string? Subtitle)> PrintHeader { get; set; } = () => ("Note", null);

    public event Action? TextChanged;

    /// <summary>The formatting and Print shortcuts, for key presses anywhere inside the scope.</summary>
    public void AddShortcuts(UIElement scope)
    {
        Add(VirtualKey.B, VirtualKeyModifiers.Control, () => Apply(MarkdownNotes.Format.Bold));
        Add(VirtualKey.I, VirtualKeyModifiers.Control, () => Apply(MarkdownNotes.Format.Italic));
        Add(VirtualKey.X, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => Apply(MarkdownNotes.Format.Strikethrough));
        Add(VirtualKey.E, VirtualKeyModifiers.Control, () => Apply(MarkdownNotes.Format.Code));
        Add(VirtualKey.K, VirtualKeyModifiers.Control, () => Apply(MarkdownNotes.Format.Link));
        var headingKeys = new[] { VirtualKey.Number1, VirtualKey.Number2, VirtualKey.Number3 };
        var headings = new[] { MarkdownNotes.BlockFormat.Heading1, MarkdownNotes.BlockFormat.Heading2, MarkdownNotes.BlockFormat.Heading3 };
        for (var i = 0; i < 3; i++)
        {
            var format = headings[i];
            Add(headingKeys[i], VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, () => Apply(format));
        }
        scope.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;

        var print = new KeyboardAccelerator { Key = VirtualKey.P, Modifiers = VirtualKeyModifiers.Control };
        print.Invoked += async (_, args) =>
        {
            args.Handled = true;
            if (_print.IsEnabled) await PrintAsync();
        };
        scope.KeyboardAccelerators.Add(print);

        void Add(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
        {
            var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            accelerator.Invoked += (_, args) =>
            {
                args.Handled = true;
                if (Mode != "preview") action();
            };
            scope.KeyboardAccelerators.Add(accelerator);
        }
    }

    private string Mode => _modes.SelectedItem?.Tag as string ?? "split";

    private static StackPanel Group() => new() { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };

    private static FontIcon Icon(string glyph) => new() { Glyph = glyph, FontSize = 15 };

    private static TextBlock Label(string text, FontFamily? font, double size)
    {
        var label = new TextBlock { Text = text, FontSize = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (font is not null) label.FontFamily = font;
        return label;
    }

    private Button ToolButton(string title, object content, string? shortcut)
    {
        var button = new Button { Content = content, Width = 32, Height = 32, Padding = new Thickness(0) };
        ToolTipService.SetToolTip(button, shortcut is null ? title : $"{title} ({shortcut})");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, title);
        _formats.Add(button);
        return button;
    }

    private Button FormatButton(MarkdownNotes.Format format, string title, object content, string shortcut)
    {
        var button = ToolButton(title, content, shortcut);
        button.Click += (_, _) => Apply(format);
        return button;
    }

    private Button BlockButton(MarkdownNotes.BlockFormat format, string title, object content)
    {
        var button = ToolButton(title, content, null);
        button.Click += (_, _) => Apply(format);
        return button;
    }

    /// <summary>Heading: a menu of Heading 1, 2 and 3.</summary>
    private DropDownButton HeadingButton()
    {
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        var formats = new[] { MarkdownNotes.BlockFormat.Heading1, MarkdownNotes.BlockFormat.Heading2, MarkdownNotes.BlockFormat.Heading3 };
        for (var i = 0; i < formats.Length; i++)
        {
            var format = formats[i];
            var item = new MenuFlyoutItem { Text = $"Heading {i + 1}", KeyboardAcceleratorTextOverride = $"Ctrl+Alt+{i + 1}" };
            item.Click += (_, _) => Apply(format);
            menu.Items.Add(item);
        }
        var button = new DropDownButton { Content = Icon("\uE8D2"), Height = 32, Padding = new Thickness(8, 0, 6, 0), Flyout = menu };
        ToolTipService.SetToolTip(button, "Heading");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Heading");
        _formats.Add(button);
        return button;
    }

    /// <summary>Puts the format round the selection, then selects the words, or a link's address.</summary>
    private void Apply(MarkdownNotes.Format format)
    {
        var (text, start, length) = MarkdownNotes.Apply(format, Box.Text, Box.SelectionStart, Box.SelectionLength, MarkdownNotes.Placeholder(format));
        Show(text, start, length);
    }

    /// <summary>Works on the lines the selection touches, then selects them, or the placeholder to type over.</summary>
    private void Apply(MarkdownNotes.BlockFormat format)
    {
        // The TextBox's line breaks are \r, one character each, so offsets stay the same as \n.
        var source = Box.Text.Replace('\r', '\n');
        var (text, start, length) = MarkdownNotes.Apply(format, source, Box.SelectionStart, Box.SelectionLength, MarkdownNotes.Placeholder(format));
        Show(text, start, length);
    }

    private void Show(string text, int start, int length)
    {
        Box.Text = text;
        Box.Focus(FocusState.Programmatic);
        Box.Select(start, length);
    }

    private async Task PrintAsync()
    {
        if (Box.XamlRoot is not { } root || string.IsNullOrWhiteSpace(Box.Text)) return;
        var (title, subtitle) = PrintHeader();
        if (await NotesPrinter.PrintAsync(root, Text, title, subtitle) is { } error)
        {
            var flyout = new Flyout { Content = new TextBlock { Text = error, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 } };
            flyout.ShowAt(_print);
        }
    }

    private void Show(string mode)
    {
        _markdownPane.Visibility = mode == "preview" ? Visibility.Collapsed : Visibility.Visible;
        _previewPane.Visibility = mode == "edit" ? Visibility.Collapsed : Visibility.Visible;
        _divider.Visibility = mode == "split" ? Visibility.Visible : Visibility.Collapsed;
        _panes.ColumnDefinitions[0].Width = mode == "preview" ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        _panes.ColumnDefinitions[2].Width = mode == "edit" ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        foreach (var control in _formats) control.IsEnabled = mode != "preview";
        FollowMarkdown();
    }

    private void UpdatePreview()
    {
        var empty = string.IsNullOrWhiteSpace(Box.Text);
        _preview.Child = empty ? null : NoteText.View(Text);
        _nothing.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        _print.IsEnabled = !empty;
    }

    /// <summary>Scrolls the Preview the same fraction of the way down as the Markdown.</summary>
    private void FollowMarkdown()
    {
        if (Mode != "split" || _markdownScroller is not { } markdown) return;
        var fraction = markdown.ScrollableHeight > 0 ? markdown.VerticalOffset / markdown.ScrollableHeight : 0;
        _previewScroller.ChangeView(null, fraction * _previewScroller.ScrollableHeight, null, true);
    }

    private static T? Descendant<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found) return found;
            if (Descendant<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    /// <summary>A pane with its small caption above.</summary>
    private static Grid Pane(string caption, FrameworkElement content, string background)
    {
        var pane = new Grid { RowSpacing = 8, Padding = new Thickness(20, 12, 20, 12), Background = (Brush)Application.Current.Resources[background] };
        pane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        pane.RowDefinitions.Add(new RowDefinition());
        var label = new TextBlock
        {
            Text = caption, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], FontWeight = Microsoft.UI.Text.FontWeights.Medium,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(label, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        pane.Children.Add(label);
        Grid.SetRow(content, 1);
        pane.Children.Add(content);
        return pane;
    }
}
