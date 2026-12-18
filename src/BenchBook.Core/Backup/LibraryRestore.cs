using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using BenchBook.Core.Model;
using BenchBook.Core.Store;
using Microsoft.Data.Sqlite;

namespace BenchBook.Core.Backup;

/// <summary>A backup that has been checked and unpacked, ready to swap in at the next launch.</summary>
public sealed record PreparedRestore(BackupManifest Manifest, bool SchemaIsNewer);

/// <summary>What the launch that finished a restore tells the user.</summary>
public abstract record RestoreOutcome
{
    /// <summary>Restored. <paramref name="PreviousLibrary"/> is null when there was no library before.</summary>
    public sealed record Restored(DateTimeOffset BackupDate, string? PreviousLibrary) : RestoreOutcome;

    public sealed record Failed(string Message) : RestoreOutcome;

    /// <summary>The library was deleted and a new, empty one opened (Delete Library).</summary>
    public sealed record Deleted : RestoreOutcome;

    /// <summary>Deleting the library didn't happen, or was undone; the library is as it was.</summary>
    public sealed record DeleteFailed(string Message) : RestoreOutcome;
}

/// <summary>
/// Restoring replaces the whole library, so it happens in two parts: the backup
/// is unpacked and checked while BenchBook runs (<see cref="Prepare"/>), then the
/// libraries are swapped at the next launch, before the store opens
/// (<see cref="FinishPending"/>). See library-format.md, "Restoring a backup".
/// </summary>
public static class LibraryRestore
{
    private const long ManifestLimit = 64L * 1024 * 1024;
    private const string PreviousPrefix = "BenchBook Before Restore ";

    public static string StagingFolder(LibraryLocation location) => Path.Combine(location.AppFolder, "BenchBook Restore");

    private static string PendingPath(LibraryLocation location) => Path.Combine(StagingFolder(location), "pending.json");

    // MARK: Check

    /// <summary>
    /// Checks the backup and unpacks it beside the store, building a new store
    /// from its records. The current library isn't touched. Throws a
    /// <see cref="BackupException"/> saying what's wrong.
    /// </summary>
    public static PreparedRestore Prepare(string archivePath, LibraryLocation location, CancellationToken cancellation = default)
    {
        var staging = StagingFolder(location);
        BackupWriter.TryDeleteFolder(staging);
        try
        {
            Directory.CreateDirectory(staging);
            var prepared = Unpack(archivePath, staging, cancellation);
            return prepared;
        }
        catch
        {
            BackupWriter.TryDeleteFolder(staging);
            throw;
        }
    }

    private static PreparedRestore Unpack(string archivePath, string staging, CancellationToken cancellation)
    {
        using var stream = OpenBackup(archivePath);
        ZipArchive archive;
        try
        {
            archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (InvalidDataException error)
        {
            throw BackupException.NotABackup(error);
        }

        using (archive)
        {
            var (manifest, entries, listed) = CheckedEntries(archive);
            foreach (var file in manifest.Files)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!entries.TryGetValue(file.Path, out var entry)) throw BackupException.Damaged(file.Path);
                ZipChecks.Extract(entry, file, Path.Combine(staging, file.Path.Replace('/', Path.DirectorySeparatorChar)), BackupException.Damaged);
            }

            var snapshot = ReadLibrary(Path.Combine(staging, BackupWriter.LibraryJsonName));
            var schemaIsNewer = CheckSchemaVersion(snapshot.SchemaVersion);
            snapshot.Tidy();
            var problems = snapshot.FindProblems();
            if (problems.Count > 0)
                throw new BackupException($"This backup can't be restored because its records don't fit together: {problems[0]} Your library hasn't been changed.");
            foreach (var asset in snapshot.Assets)
                if (!listed.ContainsKey(BackupWriter.LibraryPrefix + asset.OriginalRelativePath))
                    throw BackupException.Damaged(BackupWriter.LibraryPrefix + asset.OriginalRelativePath);

            Directory.CreateDirectory(Path.Combine(staging, "Library", "Originals"));
            Directory.CreateDirectory(Path.Combine(staging, "Library", "Posters"));
            try
            {
                LibraryStore.Create(Path.Combine(staging, LibraryLocation.StoreFileName), snapshot);
            }
            catch (Exception error) when (error is SqliteException or StoreOpenException)
            {
                throw new BackupException($"BenchBook couldn't build a library from the backup ({error.Message}). Your library hasn't been changed.", error);
            }
            return new PreparedRestore(manifest, schemaIsNewer);
        }
    }

    /// <summary>
    /// Reads a backup back and checks every file against its manifest, as the
    /// first step of a restore does, without unpacking it or building a store.
    /// Delete Library uses it to check the backup it just made. Throws a
    /// <see cref="BackupException"/> saying what's wrong.
    /// </summary>
    public static BackupManifest Verify(string archivePath, CancellationToken cancellation = default)
    {
        using var stream = OpenBackup(archivePath);
        ZipArchive archive;
        try
        {
            archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (InvalidDataException error)
        {
            throw BackupException.NotABackup(error);
        }
        using (archive)
        {
            var (manifest, entries, _) = CheckedEntries(archive);
            foreach (var file in manifest.Files)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!entries.TryGetValue(file.Path, out var entry)) throw BackupException.Damaged(file.Path);
                ZipChecks.Check(entry, file, BackupException.Damaged);
            }
            return manifest;
        }
    }

    /// <summary>The manifest and the archive's files, which must be exactly the ones the manifest lists.</summary>
    private static (BackupManifest Manifest, Dictionary<string, ZipArchiveEntry> Entries, Dictionary<string, BackupFile> Listed) CheckedEntries(ZipArchive archive)
    {
        var entries = ZipChecks.Files(archive, () => BackupException.NotABackup());
        if (!entries.TryGetValue(BackupWriter.ManifestName, out var manifestEntry)) throw BackupException.NotABackup();
        var manifest = ReadManifest(manifestEntry);

        var listed = new Dictionary<string, BackupFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest.Files)
        {
            if (!ZipChecks.IsFilePath(file.Path) || file.Size < 0 || !ZipChecks.IsSha256(file.Sha256) || !listed.TryAdd(file.Path, file))
                throw BackupException.NotABackup();
        }
        if (!listed.ContainsKey(BackupWriter.LibraryJsonName)) throw BackupException.NotABackup();
        foreach (var name in entries.Keys)
            if (name != BackupWriter.ManifestName && !listed.ContainsKey(name)) throw BackupException.Damaged(name);
        return (manifest, entries, listed);
    }

    private static FileStream OpenBackup(string archivePath)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new BackupException($"The backup couldn't be opened ({error.Message}).", error);
        }

        // A ZIP file starts with "PK\3\4". Anything else is a format 1 backup from a Mac.
        Span<byte> start = stackalloc byte[4];
        var read = stream.ReadAtLeast(start, 4, throwOnEndOfStream: false);
        stream.Position = 0;
        if (read == 4 && start.SequenceEqual(ZipChecks.ZipSignature))
        {
            try
            {
                ZipChecks.CheckLayout(stream, () => BackupException.NotABackup(), BackupException.Damaged);
            }
            catch
            {
                stream.Dispose();
                throw;
            }
            return stream;
        }
        stream.Dispose();
        throw read == 0 ? BackupException.NotABackup() : BackupException.FormatOne();
    }

    private static BackupManifest ReadManifest(ZipArchiveEntry entry)
    {
        var bytes = ZipChecks.Read(entry, ManifestLimit, () => BackupException.NotABackup());

        // Read the format on its own first, so a newer layout gets the right message.
        try
        {
            using var document = JsonDocument.Parse(bytes);
            if (!document.RootElement.TryGetProperty("format", out var format) || !format.TryGetInt32(out var number) || number < 1)
                throw BackupException.NotABackup();
            if (number > BackupManifest.CurrentFormat) throw BackupException.NewerFormat();
            // A project file has the same layout, but restoring it would replace the library with one project.
            if (document.RootElement.TryGetProperty("kind", out var kind) && kind.ValueKind == JsonValueKind.String && kind.GetString() == ProjectFileManifest.ProjectKind)
                throw BackupException.ProjectFile();
            return JsonSerializer.Deserialize<BackupManifest>(bytes, BackupJson.Options) ?? throw BackupException.NotABackup();
        }
        catch (JsonException error)
        {
            throw BackupException.NotABackup(error);
        }
    }

    /// <summary>
    /// The records, with an older schema brought up to date first, e.g. a 1.0.0
    /// project's kit details moved into its notes (library-format.md, "Compatibility").
    /// </summary>
    internal static LibrarySnapshot ReadLibrary(string path)
    {
        try
        {
            using var input = File.OpenRead(path);
            if (System.Text.Json.Nodes.JsonNode.Parse(input) is not System.Text.Json.Nodes.JsonObject library) throw BackupException.NotABackup();
            SchemaUpgrades.Upgrade(library);
            return library.Deserialize<LibrarySnapshot>(BackupJson.Options) ?? throw BackupException.NotABackup();
        }
        catch (JsonException error)
        {
            throw new BackupException($"This backup's records couldn't be read ({error.Message}). Your library hasn't been changed.", error);
        }
    }

    /// <summary>True if the backup's data model is newer than this app's, which may lose fields it doesn't know.</summary>
    internal static bool CheckSchemaVersion(string? version)
    {
        if (!TryParseVersion(version, out var theirs)) throw BackupException.NotABackup();
        TryParseVersion(LibrarySnapshot.CurrentSchemaVersion, out var ours);
        if (theirs.Major > ours.Major) throw BackupException.NewerFormat();
        return theirs > ours;
    }

    internal static bool TryParseVersion(string? text, out Version version)
    {
        version = new Version(0, 0, 0);
        if (text is null) return false;
        var parts = text.Split('.');
        if (parts.Length != 3) return false;
        var numbers = new int[3];
        for (var i = 0; i < 3; i++)
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i])) return false;
        version = new Version(numbers[0], numbers[1], numbers[2]);
        return true;
    }

    // MARK: Schedule

    private sealed record Pending(int ProcessId, DateTimeOffset BackupDate);

    /// <summary>Restores the prepared backup at the next launch, once process <paramref name="processId"/> has quit.</summary>
    public static void Schedule(LibraryLocation location, BackupManifest manifest, int processId)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(new Pending(processId, manifest.CreatedAt), BackupJson.Options);
        File.WriteAllBytes(PendingPath(location), json);
    }

    /// <summary>Forgets a prepared backup that won't be restored.</summary>
    public static void Discard(LibraryLocation location) => BackupWriter.TryDeleteFolder(StagingFolder(location));

    // MARK: Swap

    /// <summary>
    /// At launch, before the store opens: swaps in a scheduled backup. The
    /// current library is kept beside it, or left as it was if any step fails.
    /// <paramref name="waitForExit"/> waits for a process id to quit and says whether it did.
    /// </summary>
    public static RestoreOutcome? FinishPending(LibraryLocation location, Func<int, bool> waitForExit, DateTime? now = null)
    {
        var staging = StagingFolder(location);
        if (!Directory.Exists(staging)) return null;

        Pending? pending = null;
        try
        {
            pending = JsonSerializer.Deserialize<Pending>(File.ReadAllBytes(PendingPath(location)), BackupJson.Options);
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        if (pending is null)
        {
            // Unpacked but never confirmed, e.g. BenchBook closed while asking.
            Discard(location);
            return null;
        }

        // Never swap under a BenchBook that still has the library open; try again next launch.
        if (!waitForExit(pending.ProcessId))
            return new RestoreOutcome.Failed("Another BenchBook was still open, so the backup hasn't been restored yet. Close BenchBook and open it again to finish.");

        var previous = PreviousLibraryPath(location, now ?? DateTime.Now);
        try
        {
            Swap(location, staging, previous);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (Directory.Exists(previous) && !Directory.EnumerateFileSystemEntries(previous).Any())
                BackupWriter.TryDeleteFolder(previous);
            Discard(location);
            return new RestoreOutcome.Failed($"The backup couldn't be restored, so your library hasn't been changed. {error.Message}");
        }

        Discard(location);
        var kept = Directory.Exists(previous) ? previous : null;
        return new RestoreOutcome.Restored(pending.BackupDate, kept);
    }

    /// <summary>
    /// Moves the current store and library into <paramref name="previous"/>, then
    /// the staged ones into place. If any move fails, every move so far is undone, in reverse.
    /// </summary>
    internal static void Swap(LibraryLocation location, string staging, string previous, Action<string, string>? moveForTests = null)
    {
        var move = moveForTests ?? MoveEntry;
        var done = new Stack<(string From, string To)>();
        void Move(string from, string to)
        {
            move(from, to);
            done.Push((from, to));
        }

        var stagedStore = Path.Combine(staging, LibraryLocation.StoreFileName);
        var stagedLibrary = Path.Combine(staging, "Library");
        if (!File.Exists(stagedStore) || !Directory.Exists(stagedLibrary))
            throw new IOException("The unpacked backup is incomplete.");

        var current = location.StoreFiles.Where(File.Exists).ToList();
        var hasLibrary = Directory.Exists(location.LibraryRoot);
        try
        {
            if (current.Count > 0 || hasLibrary) Directory.CreateDirectory(previous);
            foreach (var file in current) Move(file, Path.Combine(previous, Path.GetFileName(file)));
            if (hasLibrary) Move(location.LibraryRoot, Path.Combine(previous, "Library"));
            Move(stagedStore, location.StorePath);
            Move(stagedLibrary, location.LibraryRoot);
        }
        catch
        {
            while (done.Count > 0)
            {
                var (from, to) = done.Pop();
                try { MoveEntry(to, from); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            throw;
        }
    }

    private static void MoveEntry(string from, string to)
    {
        if (Directory.Exists(from)) Directory.Move(from, to);
        else File.Move(from, to);
    }

    // MARK: Earlier libraries

    /// <summary>e.g. "BenchBook Before Restore 2026-11-10 15.30.12", beside the store.</summary>
    public static string PreviousLibraryPath(LibraryLocation location, DateTime localNow) =>
        Path.Combine(location.AppFolder, PreviousPrefix + localNow.ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture));

    /// <summary>Libraries kept from before a restore, newest first.</summary>
    public static List<string> PreviousLibraries(LibraryLocation location)
    {
        if (!Directory.Exists(location.AppFolder)) return [];
        return Directory.EnumerateDirectories(location.AppFolder, PreviousPrefix + "*")
            .OrderByDescending(p => Path.GetFileName(p), StringComparer.Ordinal)
            .ToList();
    }
}
