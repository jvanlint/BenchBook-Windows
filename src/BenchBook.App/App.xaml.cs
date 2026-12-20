using System.Diagnostics;
using BenchBook.App.Services;
using BenchBook.Core;
using BenchBook.Core.Backup;
using BenchBook.Core.Store;
using BenchBook.Core.Updates;
using Microsoft.UI.Xaml;

namespace BenchBook.App;

public partial class App : Application
{
    private Window? _window;
    /// <summary>Held while this library is open, so the browser helper doesn't start a second BenchBook.</summary>
    private static Mutex? _running;

    public App()
    {
        InitializeComponent();
        // An error nothing caught is written to a log and the app carries on,
        // so a problem doesn't lose the user's work and can be traced afterwards.
        UnhandledException += (_, e) =>
        {
            LogError(e.Exception);
            e.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            LogError(e.Exception);
            e.SetObserved();
        };
    }

    /// <summary>%LOCALAPPDATA%\BenchBook\Logs\Errors.log. It stays on this PC and is never sent anywhere.</summary>
    public static string ErrorLogPath => Path.Combine(Location.AppFolder, "Logs", "Errors.log");

    /// <summary>
    /// Where the library is: %LOCALAPPDATA%\BenchBook. A Debug build started with
    /// <c>-BenchBookLibrary &lt;folder&gt;</c> uses that folder instead, with its own
    /// settings, so a change can be tried on a new or test library without
    /// touching the real one.
    /// </summary>
    public static LibraryLocation Location { get; } = ChooseLocation();

    /// <summary>
    /// The website's paint lists manifest. A Debug build started with
    /// <c>-BenchBookPaintListsURL &lt;address or file&gt;</c> reads another one
    /// (behaviour.md, "Paint lists").
    /// </summary>
    public static Uri PaintListsUrl { get; } = ChoosePaintListsUrl();

    /// <summary>Fetches the paint lists: HTTPS only, from the manifest's own host. Debug builds can also read files.</summary>
#if DEBUG
    public static BenchBook.Core.Paints.PaintLists.Fetch PaintListFetch { get; } = BenchBook.Core.Paints.PaintLists.WebFetch(allowFiles: true);
#else
    public static BenchBook.Core.Paints.PaintLists.Fetch PaintListFetch { get; } = BenchBook.Core.Paints.PaintLists.WebFetch();
#endif

    private static Uri ChoosePaintListsUrl()
    {
#if DEBUG
        var arguments = Environment.GetCommandLineArgs();
        var index = Array.IndexOf(arguments, "-BenchBookPaintListsURL");
        if (index >= 0 && index + 1 < arguments.Length && Uri.TryCreate(arguments[index + 1], UriKind.Absolute, out var url))
            return url;
#endif
        return BenchBook.Core.Paints.PaintLists.DefaultManifestUrl;
    }

    private static LibraryLocation ChooseLocation()
    {
#if DEBUG
        var arguments = Environment.GetCommandLineArgs();
        var index = Array.IndexOf(arguments, "-BenchBookLibrary");
        if (index >= 0 && index + 1 < arguments.Length && arguments[index + 1].Trim().Length > 0)
            return new LibraryLocation(arguments[index + 1]);
#endif
        return LibraryLocation.Default();
    }

    public static void LogError(Exception error)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ErrorLogPath)!);
            File.AppendAllText(ErrorLogPath, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} BenchBook {Environment.Version}{Environment.NewLine}{error}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception)
        {
            // Nowhere to write: nothing more can be done.
        }
    }

    /// <summary>The running app's library, or null when it couldn't be opened.</summary>
    public static AppServices? Services { get; private set; }

    public static Window? MainWindow => (Current as App)?._window;

    /// <summary>The icon for every window's title bar, next to BenchBook.exe whether or not it's packaged.</summary>
    public static string IconPath { get; } = Path.Combine(AppContext.BaseDirectory, "Assets", "BenchBook.ico");

    /// <summary>Imports what the share window sends, and publishes the projects it lists.</summary>
    internal static Share.ShareInbox? Inbox { get; private set; }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Started by Install Update from the new version's unpacked folder: this
        // process only swaps the folders, opens the new version and exits.
        var commandLine = Environment.GetCommandLineArgs();
        var install = Array.IndexOf(commandLine, UpdateInstaller.InstallArgument);
        if (install >= 0 && install + 1 < commandLine.Length)
        {
            InstallUpdate(commandLine[install + 1]);
            return;
        }

        // Chosen in the Windows share sheet: this process only shows the share window.
        // It doesn't open the library or finish a restore; the running app imports what it sends.
        var activation = Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs();
        if (activation.Kind == Microsoft.Windows.AppLifecycle.ExtendedActivationKind.ShareTarget
            && activation.Data is Windows.ApplicationModel.Activation.ShareTargetActivatedEventArgs share)
        {
            _window = new Share.ShareWindow(share.ShareOperation);
            _window.Closed += (_, _) => Exit();
            _window.Activate();
            return;
        }

        var location = Location;

        // A restore scheduled by the last run finishes now, before the store opens.
        RestoreOutcome? outcome;
        try
        {
            outcome = LibraryRestore.FinishPending(location, WaitForExit);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            outcome = new RestoreOutcome.Failed($"The backup couldn't be restored, so your library hasn't been changed. {error.Message}");
        }

        // So is a deletion: the library is moved aside and a new, empty store put in its place.
        RestoreOutcome? deletion;
        try
        {
            deletion = LibraryDeletion.FinishPending(location, WaitForExit);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            deletion = new RestoreOutcome.DeleteFailed($"Your library couldn't be deleted, so it hasn't been changed. {error.Message}");
        }
        outcome ??= deletion;

        LibraryStore store;
        try
        {
            store = LibraryStore.Open(location.StorePath);
        }
        catch (StoreOpenException error)
        {
            // A new, empty library that won't open gives way to the one it replaced.
            if (deletion is RestoreOutcome.Deleted && PutBackDeletedLibrary(location) is { } restored)
            {
                store = restored;
                outcome = new RestoreOutcome.DeleteFailed($"BenchBook couldn't open a new, empty library, so your library has been put back as it was. {error.Message}");
            }
            else
            {
                _window = new LibraryErrorWindow(location, error.Message);
                _window.Activate();
                return;
            }
        }
        // The new library has opened, so the old one can go, at this launch only.
        if (outcome is RestoreOutcome.Deleted) _ = Task.Run(() => LibraryDeletion.RemoveDeleted(location));

        // What the last update left is removed; a failure is reported once the window shows.
        UpdateResult? update;
        try
        {
            update = UpdateInstaller.FinishPending(location);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            update = null;
        }

        _running = new Mutex(false, Browser.BrowserHost.RunningName(location));
        // Browsers find the helper through the registry. A development package can't be
        // started from a browser, and a test library isn't where the helper looks.
        if (!AppUpdates.IsPackaged && string.Equals(location.AppFolder, LibraryLocation.Default().AppFolder, StringComparison.OrdinalIgnoreCase))
            _ = Task.Run(() => Browser.BrowserHost.Register(location));

        Services = new AppServices(location, store);
        var main = new MainWindow(Services, outcome);
        _window = main;
        Services.Updates = new AppUpdates(Services, () => main.Content?.XamlRoot, main.DispatcherQueue);
        main.Updated = update;
        Inbox = new Share.ShareInbox(Services, main.DispatcherQueue);
        Inbox.Reported += async (_, report) => await main.ShowReport(report);
        _window.Closed += (_, _) =>
        {
            Inbox?.Dispose();
            Services?.Dispose();
        };
        _window.Activate();
        // Started by the browser helper: the browser stays in front and shows what was saved.
        if (commandLine.Contains(Browser.BrowserHost.BackgroundArgument) && main.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
            presenter.Minimize(false);
        // Shared items waiting from while BenchBook was closed are added now.
        Inbox.Start();

        // Leftovers from interrupted work are removed at launch, as on the Mac.
        _ = Services.WithStoreAsync(s => LibraryMaintenance.CleanUp(s, location));
        // Links that have never had their details fetched get them when BenchBook opens.
        var services = Services;
        _ = Task.Run(() => services.FetchLinkDetails(services.Links.Missing()));
    }

    /// <summary>Puts a library deleted at this launch back, and opens it. Null if that didn't work either.</summary>
    private static LibraryStore? PutBackDeletedLibrary(LibraryLocation location)
    {
        try
        {
            LibraryDeletion.PutBack(location, DateTime.Now);
            return LibraryStore.Open(location.StorePath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or StoreOpenException)
        {
            LogError(error);
            return null;
        }
    }

    private void InstallUpdate(string planPath)
    {
        var start = UpdateInstaller.Install(planPath, Location, WaitForExit);
        try
        {
            var exe = Path.Combine(start, UpdateInstaller.ExeName);
            if (File.Exists(exe)) Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = start });
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            LogError(error);
        }
        Exit();
    }

    /// <summary>Waits up to 30 seconds for the BenchBook that scheduled a restore or an update to close.</summary>
    private static bool WaitForExit(int processId)
    {
        if (processId == Environment.ProcessId) return true;
        try
        {
            using var process = Process.GetProcessById(processId);
            // The id may have been reused by an unrelated program.
            if (!string.Equals(process.ProcessName, Process.GetCurrentProcess().ProcessName, StringComparison.OrdinalIgnoreCase))
                return true;
            return process.WaitForExit(TimeSpan.FromSeconds(30));
        }
        catch (ArgumentException)
        {
            return true; // Not running.
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }
}
