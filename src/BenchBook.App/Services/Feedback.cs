using BenchBook.Core;
using Windows.ApplicationModel.DataTransfer;

namespace BenchBook.App.Services;

/// <summary>
/// Send Feedback, from Settings › About and the welcome (behaviour.md,
/// "Feedback"): a new email in the user's mail app, which they see in full
/// before sending.
/// </summary>
internal static class Feedback
{
    public const string NoMailAppTitle = "No Mail App";

    public static string NoMailAppMessage => $"Windows doesn't have an app for email set up. You can write to {FeedbackEmail.Address} instead.";

    /// <summary>Opens the email. False when there's no mail app to open it.</summary>
    public static async Task<bool> SendAsync() =>
        await Windows.System.Launcher.LaunchUriAsync(FeedbackEmail.Url(ViewModels.SettingsViewModel.AppVersion(), FeedbackEmail.SystemVersion()));

    /// <summary>Puts the address on the clipboard.</summary>
    public static void CopyAddress()
    {
        var package = new DataPackage();
        package.SetText(FeedbackEmail.Address);
        Clipboard.SetContent(package);
    }
}
