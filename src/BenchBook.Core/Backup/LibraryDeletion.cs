using System.Globalization;
using System.Text.Json;
using BenchBook.Core.Model;
using BenchBook.Core.Store;
using Microsoft.Data.Sqlite;

namespace BenchBook.Core.Backup;

/// <summary>What Delete Library removes, for its warning.</summary>
public readonly record struct LibraryContents(long Projects, long References, long Kits, long Paints, long Tags)
{
    /// <summary>"12 projects", "340 references" and so on, leaving out what's zero.</summary>
    public List<string> Lines()
    {
        static string Count(long n, string one, string many) => $"{n:N0} {(n == 1 ? one : many)}";
        return new[]
        {
            (Projects, "project", "projects"), (References, "reference", "references"), (Kits, "kit", "kits"),
            (Paints, "paint", "paints"), (Tags, "tag", "tags"),
        }.Where(c => c.Item1 > 0).Select(c => Count(c.Item1, c.Item2, c.Item3)).ToList();
    }
}

/// <summary>
/// Deleting the library, like restoring one, happens at the next launch,
/// before the store opens: the store and files are moved aside, a new, empty
/// store is put in place, and the old library is removed only once the new
/// one has opened. If a move fails, every move is undone and the library is
/// left as it was (library-format.md, "Deleting the library").
/// </summary>
public static class LibraryDeletion
{
    private sealed record Pending(int ProcessId);

    /// <summary>"BenchBook Delete.json" beside the store.</summary>
    public static string PendingPath(LibraryLocation location) => Path.Combine(location.AppFolder, "BenchBook Delete.json");

    /// <summary>"BenchBook New", where the empty store is made before it's moved into place.</summary>
    public static string FreshFolder(LibraryLocation location) => Path.Combine(location.AppFolder, "BenchBook New");

    /// <summary>"BenchBook Deleted", removed once the new library has opened.</summary>
    public static string AsideFolder(LibraryLocation location) => Path.Combine(location.AppFolder, "BenchBook Deleted");

    /// <summary>e.g. "BenchBook Not Opened 2026-12-04 15.30.12", for whatever was in the way when putting a library back.</summary>
    public static string NotOpenedFolder(LibraryLocation location, DateTime localNow) =>
        Path.Combine(location.AppFolder, "BenchBook Not Opened " + localNow.ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture));

    /// <summary>Deletes the library at the next launch, once process <paramref name="processId"/> has quit.</summary>
    public static void Schedule(LibraryLocation location, int processId) =>
        File.WriteAllBytes(PendingPath(location), JsonSerializer.SerializeToUtf8Bytes(new Pending(processId), BackupJson.Options));

    /// <summary>Forgets a deletion that won't happen.</summary>
    public static void Cancel(LibraryLocation location)
    {
        try { File.Delete(PendingPath(location)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// At launch, before the store opens: moves a library scheduled for deletion
    /// aside and puts a new, empty store in its place. Null when nothing was
    /// scheduled. <paramref name="waitForExit"/> waits for a process id to quit
    /// and says whether it did.
    /// </summary>
    public static RestoreOutcome? FinishPending(LibraryLocation location, Func<int, bool> waitForExit, Action<string, string>? moveForTests = null)
    {
        var pendingPath = PendingPath(location);
        if (!File.Exists(pendingPath)) return null;
        Pending? pending = null;
        try
        {
            pending = JsonSerializer.Deserialize<Pending>(File.ReadAllBytes(pendingPath), BackupJson.Options);
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        if (pending is null)
        {
            Cancel(location);
            return null;
        }

        // Never move the library from under a BenchBook that still has it open; try again next launch.
        if (!waitForExit(pending.ProcessId))
            return new RestoreOutcome.DeleteFailed("Another BenchBook was still open, so your library hasn't been deleted yet. Close BenchBook and open it again to finish.");
        Cancel(location);

        // Never overwrite a library deleted earlier that hasn't been removed: it may be the only copy.
        var aside = AsideFolder(location);
        if (Directory.Exists(aside) || File.Exists(aside))
            return new RestoreOutcome.DeleteFailed($"A library deleted earlier is still in “{Path.GetFileName(aside)}” beside this one, so this one hasn't been deleted. Move that folder somewhere else, or to the Recycle Bin, and try again.");

        var move = moveForTests ?? MoveEntry;
        var fresh = FreshFolder(location);
        var done = new Stack<(string From, string To)>();
        void Move(string from, string to)
        {
            move(from, to);
            done.Push((from, to));
        }
        try
        {
            // The new store is made complete off to the side first, then moved in,
            // so nothing that opens the library meanwhile finds no store.
            BackupWriter.TryDeleteFolder(fresh);
            Directory.CreateDirectory(fresh);
            var freshStore = Path.Combine(fresh, LibraryLocation.StoreFileName);
            LibraryStore.Create(freshStore, new LibrarySnapshot());
            SqliteConnection.ClearAllPools();

            Directory.CreateDirectory(aside);
            foreach (var file in location.StoreFiles.Where(File.Exists)) Move(file, Path.Combine(aside, Path.GetFileName(file)));
            if (Directory.Exists(location.LibraryRoot)) Move(location.LibraryRoot, Path.Combine(aside, "Library"));
            foreach (var file in location.StoreFiles)
            {
                var staged = Path.Combine(fresh, Path.GetFileName(file));
                if (File.Exists(staged)) Move(staged, file);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SqliteException or StoreOpenException)
        {
            while (done.Count > 0)
            {
                var (from, to) = done.Pop();
                try { MoveEntry(to, from); }
                catch (Exception undo) when (undo is IOException or UnauthorizedAccessException) { }
            }
            if (Directory.Exists(aside) && !Directory.EnumerateFileSystemEntries(aside).Any()) BackupWriter.TryDeleteFolder(aside);
            BackupWriter.TryDeleteFolder(fresh);
            return new RestoreOutcome.DeleteFailed($"Your library couldn't be deleted, so it hasn't been changed. {error.Message}");
        }
        BackupWriter.TryDeleteFolder(fresh);
        return new RestoreOutcome.Deleted();
    }

    /// <summary>Once the new library has opened, at the same launch: removes the old one for good.</summary>
    public static void RemoveDeleted(LibraryLocation location) => BackupWriter.TryDeleteFolder(AsideFolder(location));

    /// <summary>
    /// If the new library won't open, puts the deleted one back. Whatever is in
    /// the way is moved into a dated "BenchBook Not Opened" folder, not deleted.
    /// </summary>
    public static void PutBack(LibraryLocation location, DateTime localNow)
    {
        var aside = AsideFolder(location);
        var notOpened = NotOpenedFolder(location, localNow);
        var done = new Stack<(string From, string To)>();
        void Move(string from, string to)
        {
            MoveEntry(from, to);
            done.Push((from, to));
        }
        try
        {
            var inTheWay = location.StoreFiles.Where(File.Exists).ToList();
            var libraryInTheWay = Directory.Exists(location.LibraryRoot);
            if (inTheWay.Count > 0 || libraryInTheWay) Directory.CreateDirectory(notOpened);
            foreach (var file in inTheWay) Move(file, Path.Combine(notOpened, Path.GetFileName(file)));
            if (libraryInTheWay) Move(location.LibraryRoot, Path.Combine(notOpened, "Library"));
            foreach (var item in Directory.EnumerateFileSystemEntries(aside).ToList())
                Move(item, Path.Combine(location.AppFolder, Path.GetFileName(item)));
            Directory.Delete(aside);
        }
        catch
        {
            while (done.Count > 0)
            {
                var (from, to) = done.Pop();
                try { MoveEntry(to, from); }
                catch (Exception undo) when (undo is IOException or UnauthorizedAccessException) { }
            }
            throw;
        }
    }

    private static void MoveEntry(string from, string to)
    {
        if (Directory.Exists(from)) Directory.Move(from, to);
        else File.Move(from, to);
    }
}
