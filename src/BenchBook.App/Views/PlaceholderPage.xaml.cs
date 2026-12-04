using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace BenchBook.App.Views;

/// <summary>An empty state, or a screen from a later phase, with buttons for what to do.</summary>
public sealed record Placeholder(string Title, string Subtitle, string? Body = null, (string Label, Action Run)[]? Actions = null);

public sealed partial class PlaceholderPage : Page
{
    public PlaceholderPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is not Placeholder placeholder) return;
        TitleText.Text = placeholder.Title;
        SubtitleText.Text = placeholder.Subtitle;
        SubtitleText.Visibility = placeholder.Subtitle.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        BodyText.Text = placeholder.Body ?? "";
        BodyText.Visibility = placeholder.Body is null ? Visibility.Collapsed : Visibility.Visible;
        ActionButtons.Children.Clear();
        foreach (var (label, run) in placeholder.Actions ?? [])
        {
            var button = new Button { Content = label };
            if (ActionButtons.Children.Count == 0) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            button.Click += (_, _) => run();
            ActionButtons.Children.Add(button);
        }
        ActionButtons.Visibility = ActionButtons.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
