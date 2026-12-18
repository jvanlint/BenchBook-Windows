namespace BenchBook.Core.Tests;

/// <summary>Send Feedback (#10; behaviour.md, "Feedback").</summary>
public class FeedbackEmailTests
{
    [Fact]
    public void TheEmailHasThePromptsAndVersionsAndNothingElse()
    {
        var url = FeedbackEmail.Url("1.7.0 (123)", "10.0.22635");
        Assert.Equal("mailto", url.Scheme);
        var text = url.OriginalString;
        Assert.StartsWith("mailto:support@deadfrogstudios.com?subject=BenchBook%20Feedback&body=", text);

        var body = Uri.UnescapeDataString(text[(text.IndexOf("&body=", StringComparison.Ordinal) + 6)..]);
        Assert.Equal(
            "What happened, or what would you like BenchBook to do?\n\n\n" +
            "If something went wrong, what did you expect to happen?\n\n\n" +
            "—\nBenchBook 1.7.0 (123)\nWindows 10.0.22635",
            body);
    }

    [Fact]
    public void SymbolsInTheTextStayText()
    {
        var text = FeedbackEmail.Url("1.0 & more=2+3", "10.0.1").OriginalString;
        Assert.Contains("1.0%20%26%20more%3D2%2B3", text);
        Assert.DoesNotContain("\n", text);
    }

    [Fact]
    public void TheSystemVersionHasTheBuildNumber() =>
        Assert.Equal(3, FeedbackEmail.SystemVersion().Split('.').Length);
}
