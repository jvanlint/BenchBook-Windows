using Microsoft.UI.Dispatching;

namespace BenchBook.App;

/// <summary>
/// BenchBook's own Main, in place of the one XAML generates
/// (DISABLE_XAML_GENERATED_MAIN), so the browser helper can answer Firefox, Edge and Chrome
/// before WinUI starts, and without a window.
/// </summary>
public static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (Browser.BrowserHost.IsBrowserLaunch(args)) return Browser.BrowserHost.Run();

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Microsoft.UI.Xaml.Application.Start(callback =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App();
        });
        return 0;
    }
}
