using BenchBook.App.Services;
using BenchBook.Core.Model;
using BenchBook.Core.Projects;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace BenchBook.App.Views;

/// <summary>
/// A project's checklist (screens.md, "Checklist panel", #120): a pane on the
/// right of the project page that stays open across the tabs. Each change saves.
/// </summary>
internal sealed partial class ChecklistPanel : UserControl
{
    private readonly AppServices _services;
    private readonly string _projectId;
    private readonly ListView _list = new()
    {
        SelectionMode = ListViewSelectionMode.Extended, CanReorderItems = true, AllowDrop = true, CanDragItems = true,
    };
    private readonly TextBox _add = new() { PlaceholderText = "Add an Item", MaxLength = Checklist.MaximumLength };
    private readonly CheckBox _hideTicked = new() { Content = "Hide Ticked", MinWidth = 0 };
    private readonly TextBlock _progress = new()
    {
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"], VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly StackPanel _empty = new() { Spacing = 6, Margin = new Thickness(4, 12, 4, 12) };
    private List<ChecklistItem> _items = [];
    private List<ChecklistItem> _shown = [];

    /// <summary>The number of items still to do changed, for the Checklist button.</summary>
    public event EventHandler<int>? OpenCountChanged;

    public ChecklistPanel(AppServices services, string projectId)
    {
        _services = services;
        _projectId = projectId;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_list, "Checklist");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_add, "Add an item to the checklist");
        ToolTipService.SetToolTip(_add, "Type something to check or do, then press Enter");

        _add.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            AddItem();
        };
        _hideTicked.IsChecked = services.Settings.ChecklistHidesTicked;
        _hideTicked.Click += (_, _) =>
        {
            services.Settings.ChecklistHidesTicked = _hideTicked.IsChecked == true;
            services.SaveSettings();
            Fill();
        };
        _list.DragItemsCompleted += (_, args) =>
        {
            if (args.DropResult == Windows.ApplicationModel.DataTransfer.DataPackageOperation.None) return;
            var order = _list.Items.OfType<FrameworkElement>().Select(e => e.Tag).OfType<ChecklistItem>().ToList();
            Change(s => Checklist.Arrange(s, _projectId, _shown, order));
        };
        _list.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Delete || e.OriginalSource is TextBox) return;
            var selected = Selected();
            if (selected.Count == 0) return;
            e.Handled = true;
            Change(s => Checklist.Delete(s, selected));
        };
        _list.ContextRequested += List_ContextRequested;

        var title = new TextBlock { Text = "Checklist", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], Margin = new Thickness(4, 0, 0, 0) };
        var footer = new Grid { ColumnSpacing = 8 };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.Children.Add(_hideTicked);
        _progress.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(_progress, 1);
        footer.Children.Add(_progress);

        var root = new Grid { RowSpacing = 8, Padding = new Thickness(12, 16, 12, 12) };
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            root.RowDefinitions.Add(new RowDefinition { Height = height });
        root.Children.Add(title);
        Grid.SetRow(_empty, 1);
        root.Children.Add(_empty);
        Grid.SetRow(_list, 2);
        root.Children.Add(_list);
        Grid.SetRow(_add, 3);
        root.Children.Add(_add);
        Grid.SetRow(footer, 4);
        root.Children.Add(footer);
        Content = new Border
        {
            Child = root, BorderThickness = new Thickness(1, 0, 0, 0),
            BorderBrush = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"],
            Background = (Brush)Application.Current.Resources["LayerFillColorDefaultBrush"],
        };
        Reload();
    }

    /// <summary>Reads the checklist again, as after a change elsewhere.</summary>
    public void Reload()
    {
        _items = _services.WithStore(s => Checklist.Of(s, _projectId));
        Fill();
    }

    public void FocusAddField() => _add.Focus(FocusState.Programmatic);

    private void Fill()
    {
        var hide = _hideTicked.IsChecked == true;
        _shown = hide ? _items.Where(i => !i.Done).ToList() : _items;
        _list.Items.Clear();
        foreach (var item in _shown) _list.Items.Add(Row(item));
        _progress.Text = _items.Count > 0 ? Checklist.Progress(_items) : "";

        _empty.Children.Clear();
        if (_items.Count == 0)
            Empty("No Items", "Things to check or do for this project, such as researching paint or aftermarket.");
        else if (_shown.Count == 0)
            Empty("All Done", "Every item is ticked. Turn off Hide Ticked to see them.");
        _empty.Visibility = _empty.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        OpenCountChanged?.Invoke(this, _items.Count(i => !i.Done));
    }

    private void Empty(string heading, string text)
    {
        _empty.Children.Add(new TextBlock { Text = heading, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
        _empty.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] });
    }

    /// <summary>A tick box and the text, which is edited in place when clicked. Ticked items are struck through and dimmed.</summary>
    private Grid Row(ChecklistItem item)
    {
        var row = new Grid { ColumnSpacing = 4, Tag = item, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var tick = new CheckBox { IsChecked = item.Done, MinWidth = 0, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tick, item.Text);
        tick.Click += (_, _) => Change(s => Checklist.SetDone(s, item, tick.IsChecked == true));
        row.Children.Add(tick);

        var text = new TextBlock
        {
            Text = item.Text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(0, 6, 0, 6),
            TextDecorations = item.Done ? Windows.UI.Text.TextDecorations.Strikethrough : Windows.UI.Text.TextDecorations.None,
            Foreground = (Brush)Application.Current.Resources[item.Done ? "TextFillColorTertiaryBrush" : "TextFillColorPrimaryBrush"],
        };
        var field = new TextBox { Text = item.Text, MaxLength = Checklist.MaximumLength, Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(field, "Checklist item");
        var editing = false;
        void Finish(bool save)
        {
            if (!editing) return;
            editing = false;
            field.Visibility = Visibility.Collapsed;
            text.Visibility = Visibility.Visible;
            if (save && field.Text != item.Text) Change(s => Checklist.SetText(s, item, field.Text));
        }
        text.Tapped += (_, e) =>
        {
            e.Handled = true;
            editing = true;
            field.Text = item.Text;
            text.Visibility = Visibility.Collapsed;
            field.Visibility = Visibility.Visible;
            field.Focus(FocusState.Programmatic);
            field.SelectionStart = field.Text.Length;
        };
        field.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter) { e.Handled = true; Finish(save: true); _list.Focus(FocusState.Programmatic); }
            else if (e.Key == VirtualKey.Escape) { e.Handled = true; Finish(save: false); _list.Focus(FocusState.Programmatic); }
        };
        field.LostFocus += (_, _) => Finish(save: true);
        Grid.SetColumn(text, 1);
        Grid.SetColumn(field, 1);
        row.Children.Add(text);
        row.Children.Add(field);
        ToolTipService.SetToolTip(text, "Click to edit. Clearing the text deletes the item.");
        return row;
    }

    private List<ChecklistItem> Selected() =>
        _list.SelectedItems.OfType<FrameworkElement>().Select(e => e.Tag).OfType<ChecklistItem>().ToList();

    /// <summary>Right-click: Tick (or Untick), Delete.</summary>
    private void List_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        var element = args.OriginalSource as DependencyObject;
        while (element is not null && element is not FrameworkElement { Tag: ChecklistItem }) element = VisualTreeHelper.GetParent(element);
        if (element is not FrameworkElement { Tag: ChecklistItem item } target || args.OriginalSource is TextBox) return;
        args.Handled = true;
        var selected = Selected();
        var items = selected.Any(i => Ids.Comparer.Equals(i.Id, item.Id)) ? selected : [item];
        var menu = new MenuFlyout();
        var allDone = items.All(i => i.Done);
        var tick = new MenuFlyoutItem { Text = allDone ? "Untick" : "Tick" };
        tick.Click += (_, _) => Change(s => { foreach (var i in items) Checklist.SetDone(s, i, !allDone); });
        menu.Items.Add(tick);
        var delete = new MenuFlyoutItem { Text = "Delete", Icon = new SymbolIcon(Symbol.Delete) };
        delete.Click += (_, _) => Change(s => Checklist.Delete(s, items));
        menu.Items.Add(delete);
        if (args.TryGetPosition(sender, out var point)) menu.ShowAt(sender, new FlyoutShowOptions { Position = point });
        else menu.ShowAt(target);
    }

    private void AddItem()
    {
        var text = _add.Text;
        if (Checklist.Cleaned(text) is null) return;
        _add.Text = "";
        Change(s => Checklist.Add(s, _projectId, text));
        // The field stays ready for the next item, even after the sidebar catches up.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _add.Focus(FocusState.Programmatic));
    }

    /// <summary>Saves a change, then shows the list again. Changes count as work on the project, so the sidebar follows.</summary>
    private async void Change(Action<Core.Store.LibraryStore> change)
    {
        try
        {
            _services.WithStore(s => { change(s); return 0; });
        }
        catch (Exception error) when (error is ProjectException or Microsoft.Data.Sqlite.SqliteException)
        {
            await new ContentDialog { Title = "Couldn't Change the Checklist", Content = error.Message, CloseButtonText = "OK", XamlRoot = XamlRoot }.ShowAsync();
        }
        Reload();
        _changing = true;
        _services.NotifyLibraryChanged();
        _changing = false;
    }

    private bool _changing;

    /// <summary>True while this panel's own change is being announced, so it needn't reload again.</summary>
    public bool IsChanging => _changing;
}
