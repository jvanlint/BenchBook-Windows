using BenchBook.App.Services;
using BenchBook.Core.Capture;
using BenchBook.Core.Kits;
using BenchBook.Core.Model;
using BenchBook.Core.Paints;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace BenchBook.App.Views;

/// <summary>"New Part" or "Edit Part", laid out like the kit editor (screens.md, "Aftermarket editor", #119).</summary>
internal sealed class AftermarketEditorDialog : ContentDialog
{
    private readonly AppServices _services;
    private readonly Project? _project;
    private readonly AftermarketItem? _item;
    private readonly List<AftermarketItem> _others;
    private readonly TextBox _brand = new() { Header = "Brand", PlaceholderText = "e.g. Eduard" };
    private readonly TextBox _name = new() { Header = "Name", PlaceholderText = "e.g. F-16C seatbelts STEEL" };
    private readonly TextBox _scale = new() { Header = "Scale", PlaceholderText = "e.g. 48 or 1:48" };
    private readonly TextBox _number = new() { Header = "Number", PlaceholderText = "Optional" };
    private readonly TextBlock _copies = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly ComboBox _type = new() { Header = "Type", MinWidth = 200 };
    private readonly ComboBox _material = new() { Header = "Material", MinWidth = 200 };
    private readonly TextBlock _materialFooter = new() { Text = "Decals have no material.", TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _fits = new() { Header = "Fits", PlaceholderText = "e.g. Tamiya F-16C" };
    private readonly CheckBox _owned = new() { Content = "Owned" };
    private readonly ComboBox _status = new() { Header = "Status", MinWidth = 200 };
    private readonly TextBlock _statusFooter = new() { Text = "Parts you don't own yet have no status.", TextWrapping = TextWrapping.Wrap };
    private readonly RatingControl _rating = new() { MaxRating = 5, IsClearEnabled = true, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _url = new() { Header = "Product Page", PlaceholderText = "https://…" };
    private readonly TextBlock _urlError = new() { Text = "Enter a web address, such as hannants.co.uk/product/…", Visibility = Visibility.Collapsed };
    private readonly TextBox _pricePaid = new() { Header = "Price Paid" };
    private readonly CheckBox _forSale = new() { Content = "For Sale" };
    private readonly TextBox _salePrice = new() { Header = "Sale Price", PlaceholderText = "Optional" };
    private readonly TextBlock _priceError = new() { Text = "Enter prices as numbers, such as 18.50.", Visibility = Visibility.Collapsed };
    private readonly TextBox _notes = new() { Header = "Notes", PlaceholderText = "Optional", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64 };
    private readonly PictureWell _picture;
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private string? _unknownType;
    private string? _unknownMaterial;

    /// <param name="project">For a new part: the project it's added to, if any. It starts fitting the project's first kit.</param>
    public AftermarketEditorDialog(AppServices services, AftermarketItem? item, Project? project = null)
    {
        _services = services;
        _project = project;
        _item = item;
        _others = services.WithStore(s => s.AllAftermarketItems());
        Title = item is null ? "New Part" : "Edit Part";
        PrimaryButtonText = "Save";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;
        var critical = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
        var secondary = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        var caption = (Style)Application.Current.Resources["CaptionTextBlockStyle"];
        foreach (var block in new[] { _urlError, _priceError }) { block.Foreground = critical; block.Style = caption; }
        _error.Foreground = critical;
        foreach (var block in new[] { _copies, _statusFooter, _materialFooter }) { block.Foreground = secondary; block.Style = caption; }

        foreach (var type in AftermarketKinds.Types) _type.Items.Add(AftermarketKinds.TypeName(type));
        // "None" first, for masks and the like.
        _material.Items.Add("None");
        foreach (var material in AftermarketKinds.Materials) _material.Items.Add(AftermarketKinds.MaterialName(material));
        foreach (var status in KitStatus.All)
        {
            var option = new ComboBoxItem { Content = KitText.StatusName(status), Tag = status };
            ToolTipService.SetToolTip(option, KitText.LongName(status));
            _status.Items.Add(option);
        }
        _pricePaid.PlaceholderText = $"e.g. {KitPrice.Display(18.50m)}";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_rating, "Rating");
        ToolTipService.SetToolTip(_rating, "Click a star to rate the part, or the same star again to clear it");

        var draft = item is not null
            ? AftermarketDraft.From(item)
            : project is not null ? AftermarketDraft.For(services.WithStore(s => s.ProjectKits(project.Id))) : new AftermarketDraft();
        _brand.Text = draft.Manufacturer;
        _name.Text = draft.ProductName;
        _scale.Text = draft.Scale;
        ScaleField.Attach(_scale);
        _number.Text = draft.ProductNumber;
        _fits.Text = draft.Fits;
        _owned.IsChecked = draft.Owned;
        _status.SelectedIndex = KitStatus.All.ToList().IndexOf(draft.Status);
        _rating.Value = draft.Stars ?? -1;
        _url.Text = draft.ProductUrl;
        _pricePaid.Text = draft.PricePaid;
        _forSale.IsChecked = draft.ForSale;
        _salePrice.Text = draft.SalePrice;
        _notes.Text = draft.Notes;
        // A type or material this version doesn't know is kept unless it's changed.
        _unknownType = AftermarketKinds.Types.Contains(draft.Type) ? null : draft.Type;
        _unknownMaterial = draft.Material is null || AftermarketKinds.Materials.Contains(draft.Material) ? null : draft.Material;
        _type.SelectedIndex = Math.Max(0, AftermarketKinds.Types.ToList().IndexOf(_unknownType is null ? draft.Type : "other"));
        _material.SelectedIndex = draft.Material is null ? 0 : 1 + AftermarketKinds.Materials.ToList().IndexOf(_unknownMaterial is null ? draft.Material : "other");
        _type.SelectionChanged += (_, _) =>
        {
            _unknownType = null;
            // Choosing decals clears the material.
            if (AftermarketKinds.IsDecals(SelectedType)) { _unknownMaterial = null; _material.SelectedIndex = 0; }
            UpdateState();
        };
        _material.SelectionChanged += (_, _) => _unknownMaterial = null;

        _picture = new PictureWell(services, () => Draft.ParsedUrl is { } url ? new Uri(url) : null, "Picture of the part", item?.ImageAssetId);
        _picture.Problem += ShowError;
        // Dropping a link on the picture fills in the product page if it's empty.
        _picture.LinkDropped += url => { if (_url.Text.Trim().Length == 0) _url.Text = url.AbsoluteUri; };

        foreach (var box in new[] { _brand, _name, _scale, _number, _url, _pricePaid, _salePrice }) box.TextChanged += (_, _) => UpdateState();
        _owned.Click += (_, _) => UpdateState();
        _forSale.Click += (_, _) => UpdateState();

        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.Children.Add(_scale);
        Grid.SetColumn(_number, 1);
        row.Children.Add(_number);

        var ratingPanel = new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "Rating" }, _rating } };
        var panel = new StackPanel { Spacing = 12, MinWidth = 460 };
        foreach (var child in new UIElement[]
                 {
                     _brand, _name, row, _copies,
                     _type, _material, _materialFooter, _fits,
                     _owned, _status, _statusFooter, ratingPanel,
                     _url, _urlError,
                     _pricePaid, _forSale, _salePrice, _priceError,
                     _picture, _notes, _error,
                 })
            panel.Children.Add(child);
        Content = new ScrollViewer { Content = panel, MaxHeight = 620 };

        PrimaryButtonClick += Save_Click;
        Opened += (_, _) => _brand.Focus(FocusState.Programmatic);
        UpdateState();
    }

    /// <summary>The part saved, once the dialog closes with Save.</summary>
    public AftermarketItem? Saved { get; private set; }

    private string SelectedType => _unknownType ?? AftermarketKinds.Types[Math.Max(0, _type.SelectedIndex)];

    private AftermarketDraft Draft => new()
    {
        Manufacturer = _brand.Text, ProductName = _name.Text, Scale = _scale.Text, ProductNumber = _number.Text,
        Type = SelectedType,
        Material = _unknownMaterial ?? (_material.SelectedIndex > 0 ? AftermarketKinds.Materials[_material.SelectedIndex - 1] : null),
        Fits = _fits.Text,
        Owned = _owned.IsChecked == true,
        Status = (_status.SelectedItem as ComboBoxItem)?.Tag as string ?? KitStatus.Bnib,
        Stars = _rating.Value is >= 1 and <= 5 ? (int)Math.Round(_rating.Value) : null,
        ProductUrl = _url.Text, PricePaid = _pricePaid.Text, ForSale = _forSale.IsChecked == true, SalePrice = _salePrice.Text,
        Notes = _notes.Text.Replace("\r\n", "\n").Replace('\r', '\n'),
    };

    private void UpdateState()
    {
        var draft = Draft;
        IsPrimaryButtonEnabled = draft.IsValid;
        _urlError.Visibility = draft.HasValidUrl ? Visibility.Collapsed : Visibility.Visible;
        _priceError.Visibility = draft.HasValidPricePaid && draft.HasValidSalePrice ? Visibility.Collapsed : Visibility.Visible;
        var decals = AftermarketKinds.IsDecals(draft.Type);
        _material.IsEnabled = !decals;
        _materialFooter.Visibility = decals ? Visibility.Visible : Visibility.Collapsed;
        _status.IsEnabled = draft.Owned;
        _statusFooter.Visibility = draft.Owned ? Visibility.Collapsed : Visibility.Visible;
        _salePrice.IsEnabled = draft.ForSale;
        _picture?.UpdatePage();

        // Same part: a note, never a reason not to save.
        var message = AftermarketService.CopiesMessage(AftermarketService.Copies(_others, draft, _item).Count, editing: _item is not null);
        _copies.Text = message ?? "";
        _copies.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowError(string message)
    {
        _error.Text = message;
        _error.Visibility = Visibility.Visible;
    }

    private void Save_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var draft = Draft;
        try
        {
            var item = _services.WithStore(s => _item is null
                ? AftermarketService.Create(s, draft, _project)
                : AftermarketService.Update(s, _item, draft));
            if (_picture.PendingImage is { } path)
                AftermarketService.SetImage(_services, _services.Location, item, path, _picture.PendingName ?? Path.GetFileName(path), Thumbnails.PdfHasPages);
            else if (_picture.RemovePicture)
                _services.WithStore(s => { AftermarketService.RemoveImage(s, _services.Location, item); return 0; });
            Saved = item;
        }
        catch (Exception error) when (error is AftermarketException or KitException or CaptureException or SqliteException or IOException or UnauthorizedAccessException)
        {
            args.Cancel = true;
            ShowError($"Couldn't Save Part. {error.Message}");
        }
    }
}
