using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using BenchBook.Core;
using BenchBook.Core.Capture;
using Microsoft.Win32;

namespace BenchBook.App.Browser;

/// <summary>
/// BenchBook's side of the browser extension. Firefox, Edge and Chrome start BenchBook.exe as
/// its native messaging helper, which answers the extension through its input
/// and output and exits; it never opens the library or shows a window. The
/// running app imports what it leaves in the inbox, as the Mac's Safari
/// extension does (behaviour.md › Browser extension).
/// </summary>
internal static partial class BrowserHost
{
    /// <summary>The helper's name, as the extension asks for it. Lower case, as Chrome and Edge require.</summary>
    public const string HostName = "com.jasonvanlint.benchbook";

    /// <summary>The Firefox extension's id (extension\manifest.json).</summary>
    public const string FirefoxExtensionId = "benchbook@jvanlint.github.io";

    /// <summary>The extension's id in the Edge Add-ons store (its CRX ID in Partner Center).</summary>
    public const string EdgeExtensionId = "lbofbmlblpmhaffbaeneknlkapablabh";

    /// <summary>The extension's id in the Chrome Web Store (its Item ID in the Developer Dashboard).</summary>
    public const string ChromeExtensionId = "gighofjknfcpdgcamokkabidfkgobigk";

    /// <summary>
    /// The Edge and Chrome extension's ids: the Edge Add-ons store's, the Chrome Web Store's, and the
    /// test copy's, fixed by the public key in extension\chromium\test-key.txt.
    /// </summary>
    public static readonly string[] ChromiumExtensionIds = [EdgeExtensionId, ChromeExtensionId, "dgfhafdhlhjcjelmfhppkpoahcmniinm"];

    /// <summary>Where Edge and Chrome look for the current user's helpers.</summary>
    private static readonly string[] ChromiumRegistryKeys =
    [
        @"Software\Microsoft\Edge\NativeMessagingHosts",
        @"Software\Google\Chrome\NativeMessagingHosts",
    ];

    /// <summary>Started by BenchBook's helper: open minimised, so the browser stays in front.</summary>
    public const string BackgroundArgument = "--in-background";

    /// <summary>
    /// Firefox starts the helper with its manifest's path and the extension's id;
    /// Chrome and Edge with the extension's origin.
    /// </summary>
    public static bool IsBrowserLaunch(string[] args) =>
        args.Any(a => a == FirefoxExtensionId || a.StartsWith("chrome-extension://", StringComparison.Ordinal));

    /// <summary>Held while BenchBook is open on this library, so the helper knows whether to start it.</summary>
    public static string RunningName(LibraryLocation location) =>
        $@"Local\BenchBook {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(location.AppFolder.ToUpperInvariant())))[..16]}";

    public static int Run()
    {
        var location = LibraryLocation.Default();
        var service = new BrowserCaptureService(
            new CaptureInbox(location.InboxFolder),
            new CaptureResultStore(location.CaptureResultsFolder),
            location.ShareProjectsPath,
            () => StartApp(location));
        try
        {
            using var input = Console.OpenStandardInput();
            using var output = Console.OpenStandardOutput();
            NativeMessaging.ServeAsync(input, output, message => service.RespondAsync(message)).GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The browser went away; there's no one to tell.
            return 1;
        }
    }

    /// <summary>Starts BenchBook in the background, unless it's already open, so it imports straight away.</summary>
    private static void StartApp(LibraryLocation location)
    {
        if (Mutex.TryOpenExisting(RunningName(location), out var running))
        {
            running.Dispose();
            return;
        }
        if (Environment.ProcessPath is not { } exe) return;
        // The browser may end its helper's processes with it, so BenchBook leaves that group
        // when it's allowed to. If not, it starts in it and still imports what was sent.
        if (!StartOutsideJob(exe, BackgroundArgument))
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, BackgroundArgument) { UseShellExecute = false })?.Dispose(); }
            catch (System.ComponentModel.Win32Exception) { }
        }
    }

    /// <summary>
    /// Tells Firefox, Edge and Chrome where the helper is: manifests in %LOCALAPPDATA%\BenchBook\Browser,
    /// named in the current user's registry, so it needs no administrator rights.
    /// Done at each launch, as an update or a moved folder changes the path.
    /// </summary>
    public static void Register(LibraryLocation location)
    {
        if (Environment.ProcessPath is not { } exe) return;
        try
        {
            Directory.CreateDirectory(location.BrowserFolder);
            var firefox = WriteManifest(location, "firefox", exe, "allowed_extensions", [FirefoxExtensionId]);
            Name(@"Software\Mozilla\NativeMessagingHosts", firefox);
            var chromium = WriteManifest(location, "chromium", exe, "allowed_origins", [.. ChromiumExtensionIds.Select(id => $"chrome-extension://{id}/")]);
            foreach (var key in ChromiumRegistryKeys) Name(key, chromium);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            App.LogError(error);
        }
    }

    private static string WriteManifest(LibraryLocation location, string browser, string exe, string allowedName, string[] allowed)
    {
        var path = Path.Combine(location.BrowserFolder, $"{HostName}.{browser}.json");
        var manifest = new JsonObject
        {
            ["name"] = HostName,
            ["description"] = "BenchBook",
            ["path"] = exe,
            ["type"] = "stdio",
            [allowedName] = new JsonArray([.. allowed.Select(a => (JsonNode)a)]),
        }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        if (!File.Exists(path) || File.ReadAllText(path) != manifest) File.WriteAllText(path, manifest);
        return path;
    }

    private static void Name(string browserKey, string manifestPath)
    {
        using var key = Registry.CurrentUser.CreateSubKey($@"{browserKey}\{HostName}");
        if (key.GetValue(null) as string != manifestPath) key.SetValue(null, manifestPath);
    }

    private static bool StartOutsideJob(string exe, string argument)
    {
        const uint CreateBreakawayFromJob = 0x01000000;
        var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
        var commandLine = $"\"{exe}\" {argument}\0".ToCharArray();
        if (!CreateProcessW(exe, commandLine, IntPtr.Zero, IntPtr.Zero, false, CreateBreakawayFromJob, IntPtr.Zero, Path.GetDirectoryName(exe), ref startup, out var info))
            return false;
        CloseHandle(info.Process);
        CloseHandle(info.Thread);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2;
        public IntPtr Reserved3, StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateProcessW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcessW(string application, [In] char[] commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, IntPtr environment, string? directory, ref StartupInfo startup, out ProcessInformation info);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);
}
