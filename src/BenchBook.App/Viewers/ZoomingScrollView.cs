using Microsoft.UI.Xaml.Controls;

namespace BenchBook.App.Viewers;

/// <summary>
/// The scrolling view the image viewer and Compare zoom in (#48). It's WinUI's
/// ScrollView, which zooms around a point in one step; ScrollViewer could only
/// zoom and then scroll, so each step showed a frame in the wrong place.
/// </summary>
internal static class ZoomingScrollView
{
    public static ScrollView Create() => new()
    {
        ContentOrientation = ScrollingContentOrientation.Both,
        ZoomMode = ScrollingZoomMode.Enabled,
        MinZoomFactor = 0.1,
        MaxZoomFactor = 16,
        HorizontalScrollMode = ScrollingScrollMode.Enabled,
        VerticalScrollMode = ScrollingScrollMode.Enabled,
        HorizontalScrollBarVisibility = ScrollingScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollingScrollBarVisibility.Auto,
        // The wheel zooms, which the viewers do themselves around the pointer.
        IgnoredInputKinds = ScrollingInputKinds.MouseWheel,
        IsTabStop = true,
    };

    /// <summary>Scrolls straight there, without an animation.</summary>
    public static ScrollingScrollOptions AtOnce => new(ScrollingAnimationMode.Disabled, ScrollingSnapPointsMode.Ignore);

    /// <summary>Zooms straight there, without an animation.</summary>
    public static ScrollingZoomOptions ZoomAtOnce => new(ScrollingAnimationMode.Disabled, ScrollingSnapPointsMode.Ignore);
}
