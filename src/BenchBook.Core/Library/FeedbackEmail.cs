namespace BenchBook.Core;

/// <summary>
/// The email Send Feedback in Settings › About starts (behaviour.md,
/// "Feedback"): addressed to support, with two prompts and the app and Windows
/// versions filled in. Nothing else about the user or their library goes in,
/// and they see all of it before sending.
/// </summary>
public static class FeedbackEmail
{
    public const string Address = "support@deadfrogstudios.com";

    /// <param name="appVersion">As Settings › About shows it, e.g. "1.7.0 (123)".</param>
    /// <param name="systemVersion">e.g. "10.0.22635".</param>
    public static Uri Url(string appVersion, string systemVersion)
    {
        var body = string.Join("\n",
            "What happened, or what would you like BenchBook to do?",
            "",
            "",
            "If something went wrong, what did you expect to happen?",
            "",
            "",
            "—",
            $"BenchBook {appVersion}",
            $"Windows {systemVersion}");
        // Escaping everything but unreserved characters keeps &, =, + and line breaks as text.
        return new Uri($"mailto:{Address}?subject={Uri.EscapeDataString("BenchBook Feedback")}&body={Uri.EscapeDataString(body)}");
    }

    /// <summary>This PC's Windows version and build, e.g. "10.0.22635".</summary>
    public static string SystemVersion()
    {
        var version = Environment.OSVersion.Version;
        return $"{version.Major}.{version.Minor}.{version.Build}";
    }
}
