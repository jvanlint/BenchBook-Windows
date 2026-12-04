using BenchBook.App.Services;
using BenchBook.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BenchBook.App.Views;

/// <summary>
/// The tips, each shown once as a TeachingTip when it becomes useful, and gone
/// for good once the user closes it (behaviour.md, "Getting started").
/// </summary>
internal static class TipViews
{
    private static readonly Dictionary<string, (string Title, string Text, string Glyph)> Texts = new()
    {
        [Onboarding.Tips.AddResearch] = ("Add Research from Anywhere",
            "Drag images, PDFs or links onto any project in the sidebar to add them there, even when it isn't the one you're looking at.", "\uE896"),
        [Onboarding.Tips.TagReferences] = ("Tag Your References",
            "Tags find references across all your projects. Drag references onto a tag in the sidebar, or choose Edit Tags (Ctrl+T).", "\uE8EC"),
        [Onboarding.Tips.DrawBox] = ("Describe What You See",
            "Draw a box around a feature, such as a panel line or a weathering pattern, then write a note about it.", "\uE9A6"),
        [Onboarding.Tips.PaintsToBuy] = ("Paints to Buy",
            "Paints this project needs that you don't own go on the Shopping List in the sidebar.", "\uE7BF"),
        [Onboarding.Tips.PaintLists] = ("Start with a Paint List",
            "Add the ranges you use from BenchBook's paint lists, with codes, names, colour standards and swatches.", "\uE790"),
    };

    /// <summary>A tip's button, such as Add Paint Lists…, by tip.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TeachingTip, Action> Actions = new();

    /// <summary>
    /// A tip to put in a panel of the screen it belongs to. When the user closes
    /// it, it's recorded and <paramref name="closed"/> runs; closing it in code,
    /// such as when the screen goes away, doesn't count.
    /// </summary>
    public static TeachingTip Create(AppServices services, Action? closed = null)
    {
        var tip = new TeachingTip { IsLightDismissEnabled = false };
        tip.Closed += (_, e) =>
        {
            if (e.Reason == TeachingTipCloseReason.Programmatic || tip.Tag is not string id) return;
            MarkSeen(services, id);
            closed?.Invoke();
        };
        // Choosing the tip's button also puts it away for good.
        tip.ActionButtonClick += (_, _) =>
        {
            if (tip.Tag is string id) MarkSeen(services, id);
            Hide(tip);
            if (Actions.TryGetValue(tip, out var action)) action();
        };
        return tip;
    }

    /// <summary>Records a tip as seen, so it doesn't show again.</summary>
    public static void MarkSeen(AppServices services, string id)
    {
        if (services.Settings.TipsSeen.Contains(id)) return;
        services.Settings.TipsSeen.Add(id);
        services.SaveSettings();
    }

    /// <summary>Gives the tip a button, such as Add Paint Lists….</summary>
    public static void SetAction(TeachingTip tip, string text, Action action)
    {
        tip.ActionButtonContent = text;
        Actions.AddOrUpdate(tip, action);
    }

    public static bool Seen(AppServices services, string id) => services.Settings.TipsSeen.Contains(id);

    /// <summary>Opens the tip pointing at <paramref name="target"/>, unless the user has closed it before.</summary>
    public static void Show(AppServices services, TeachingTip tip, string id, FrameworkElement target, TeachingTipPlacementMode placement)
    {
        if (Seen(services, id)) return;
        if (tip.IsOpen && tip.Tag as string == id && ReferenceEquals(tip.Target, target)) return;
        var (title, text, glyph) = Texts[id];
        tip.IsOpen = false;
        tip.Tag = id;
        tip.Title = title;
        tip.Subtitle = text;
        tip.IconSource = new FontIconSource { Glyph = glyph };
        tip.Target = target;
        tip.PreferredPlacement = placement;
        // A tip opens only once its target is on screen.
        if (target.IsLoaded) tip.IsOpen = true;
        else
        {
            void Opened(object sender, RoutedEventArgs e)
            {
                target.Loaded -= Opened;
                if (tip.Tag as string == id && !Seen(services, id)) tip.IsOpen = true;
            }
            target.Loaded += Opened;
        }
    }

    /// <summary>Closes the tip without recording it, e.g. when what it points at has gone.</summary>
    public static void Hide(TeachingTip tip)
    {
        tip.Tag = null;
        tip.IsOpen = false;
    }
}
