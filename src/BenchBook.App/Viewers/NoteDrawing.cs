using BenchBook.App.Services;
using BenchBook.Core.Markups;
using BenchBook.Core.Model;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace BenchBook.App.Viewers;

/// <summary>
/// Draw, and the choice beside it of Box or Oval (screens.md, "Image viewer"
/// and "Compare"; MarkupDrawControls.swift). The choice is kept in Settings,
/// for every image window, and choosing one turns drawing on.
/// </summary>
internal sealed class DrawControls
{
    private readonly AppServices _services;
    private readonly bool _onSelectedImage;

    public DrawControls(AppServices services, bool onSelectedImage)
    {
        _services = services;
        _onSelectedImage = onSelectedImage;
        Box.Icon = new FontIcon { Glyph = "\uE739" };
        Oval.Icon = new FontIcon { Glyph = "\uEA3A" };
        foreach (var (button, shape) in new[] { (Box, NoteShape.Box), (Oval, NoteShape.Oval) })
        {
            ToolTipService.SetToolTip(button, shape == NoteShape.Oval
                ? "Draw ovals. Hold Shift while drawing for a circle."
                : "Draw boxes. Hold Shift while drawing for a square.");
            button.Click += (_, _) => Choose(shape);
        }
        Draw.Click += (_, _) => Changed?.Invoke();
        Show();
    }

    public AppBarToggleButton Draw { get; } = new();
    public AppBarToggleButton Box { get; } = new() { Label = "Box" };
    public AppBarToggleButton Oval { get; } = new() { Label = "Oval" };

    /// <summary>Raised when drawing is turned on or off, or the shape changes.</summary>
    public event Action? Changed;

    public NoteShape Shape => NoteShapes.FromKey(_services.Settings.NoteShape);

    public bool IsDrawing
    {
        get => Draw.IsChecked == true;
        set { Draw.IsChecked = value; Changed?.Invoke(); }
    }

    private void Choose(NoteShape shape)
    {
        if (Shape != shape)
        {
            _services.Settings.NoteShape = NoteShapes.Key(shape);
            _services.SaveSettings();
        }
        Draw.IsChecked = true;
        Show();
        Changed?.Invoke();
    }

    /// <summary>Shows the chosen shape: Draw Box or Draw Oval, and which of the pair is on. Call when another window may have changed it.</summary>
    public void Show()
    {
        var oval = Shape == NoteShape.Oval;
        Box.IsChecked = !oval;
        Oval.IsChecked = oval;
        Draw.Label = oval ? "Draw Oval" : "Draw Box";
        Draw.Icon = new FontIcon { Glyph = oval ? "\uEA3A" : "\uE9A6" };
        var target = _onSelectedImage ? "on the selected image" : "around a feature";
        ToolTipService.SetToolTip(Draw, oval
            ? $"Draw an oval {target}, then describe it (Ctrl+D). Hold Shift for a circle."
            : $"Draw a box {target}, then describe it (Ctrl+D)");
    }
}

/// <summary>Draws a note in its shape, and its number badge, on an overlay in image pixels.</summary>
internal static class NoteDrawing
{
    /// <summary>A box or an oval filling the rectangle.</summary>
    public static Shape Outline(NoteShape shape, PixelRect rect)
    {
        Shape outline = shape == NoteShape.Oval ? new Ellipse() : new Rectangle();
        outline.Width = rect.Width;
        outline.Height = rect.Height;
        Canvas.SetLeft(outline, rect.X);
        Canvas.SetTop(outline, rect.Y);
        return outline;
    }

    /// <summary>
    /// The note's outline, then its badge (and, if selected and an oval, its
    /// bounds dashed, as the handles sit on them). <paramref name="scale"/> is
    /// image pixels per screen unit, so lines and badges keep their size.
    /// </summary>
    public static (Shape Outline, List<UIElement> Above) Note(Markup note, int number, PixelRect rect, double scale, bool selected)
    {
        var shape = NoteShapes.Of(note);
        var color = NamedColors.Color(note.Color) ?? NamedColors.Color("yellow")!.Value;
        var outline = Outline(shape, rect);
        outline.Stroke = new SolidColorBrush(color);
        outline.StrokeThickness = (selected ? 3 : 2) * scale;
        outline.Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(selected ? (byte)40 : (byte)0, color.R, color.G, color.B));

        var above = new List<UIElement>();
        if (selected && shape == NoteShape.Oval)
        {
            var bounds = Outline(NoteShape.Box, rect);
            bounds.Stroke = new SolidColorBrush(Windows.UI.Color.FromArgb(153, color.R, color.G, color.B));
            bounds.StrokeThickness = 1 * scale;
            bounds.StrokeDashArray = [3, 3];
            above.Add(bounds);
        }
        var badge = new Border
        {
            Width = 20, Height = 20, CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(color), BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.White), BorderThickness = new Thickness(1.5),
            Child = new TextBlock
            {
                Text = number.ToString(), FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(note.Color is "yellow" or "green" ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White),
            },
            RenderTransform = new ScaleTransform { ScaleX = scale, ScaleY = scale },
        };
        // Centred on the box's corner, or on the oval's outline towards its top left.
        var (ax, ay) = NoteGeometry.BadgeAnchor(rect, shape);
        Canvas.SetLeft(badge, ax - 10 * scale);
        Canvas.SetTop(badge, ay - 10 * scale);
        above.Add(badge);
        return (outline, above);
    }

    /// <summary>The menu for a note in the Notes list: Change to Oval or Change to Box, then Delete Note….</summary>
    public static MenuFlyout Menu(Markup note, Action<NoteShape> changeShape, Action delete)
    {
        var menu = new MenuFlyout();
        var oval = NoteShapes.Of(note) == NoteShape.Oval;
        var change = new MenuFlyoutItem { Text = oval ? "Change to Box" : "Change to Oval", Icon = new FontIcon { Glyph = oval ? "\uE739" : "\uEA3A" } };
        change.Click += (_, _) => changeShape(oval ? NoteShape.Box : NoteShape.Oval);
        menu.Items.Add(change);
        menu.Items.Add(new MenuFlyoutSeparator());
        var remove = new MenuFlyoutItem { Text = "Delete Note…", Icon = new SymbolIcon(Symbol.Delete) };
        remove.Click += (_, _) => delete();
        menu.Items.Add(remove);
        return menu;
    }

    /// <summary>"The box and its note will be removed…", or the oval.</summary>
    public static string DeleteMessage(Markup note) =>
        $"The {NoteShapes.Word(NoteShapes.Of(note))} and its note will be removed. The image isn't changed.";
}
