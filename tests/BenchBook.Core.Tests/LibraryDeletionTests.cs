using System.IO.Compression;
using BenchBook.Core.Backup;
using BenchBook.Core.Settings;
using Microsoft.Data.Sqlite;

namespace BenchBook.Core.Tests;

/// <summary>Delete Library (library-format.md, "Deleting the library"; LibraryDeletionTests.swift; #5).</summary>
public class LibraryDeletionTests
{
    /// <summary>A library with records and files, settings, and a library kept from an earlier restore.</summary>
    private static void Fill(TestLibrary library)
    {
        Sample.Install(library);
        new AppSettings { WelcomeOffered = true, TipsSeen = ["drawBox"] }.Save(library.Location.SettingsPath);
        Directory.CreateDirectory(LibraryRestore.PreviousLibraryPath(library.Location, new DateTime(2026, 11, 1)));
        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public void NothingHappensUnlessScheduled()
    {
        using var library = new TestLibrary();
        Fill(library);
        Assert.Null(LibraryDeletion.FinishPending(library.Location, _ => true));
        using var store = library.OpenStore();
        Assert.Equal(1, store.Contents().Projects);
    }

    [Fact]
    public void AScheduledDeletionLeavesANewEmptyLibraryAndKeepsSettingsAndEarlierLibraries()
    {
        using var library = new TestLibrary();
        Fill(library);
        LibraryDeletion.Schedule(library.Location, processId: 42);
        int? waitedFor = null;

        var outcome = LibraryDeletion.FinishPending(library.Location, id => { waitedFor = id; return true; });

        Assert.IsType<RestoreOutcome.Deleted>(outcome);
        Assert.Equal(42, waitedFor);
        Assert.False(File.Exists(LibraryDeletion.PendingPath(library.Location)));
        Assert.False(Directory.Exists(LibraryDeletion.FreshFolder(library.Location)));
        // The old library waits beside the new one until the new one has opened.
        var aside = LibraryDeletion.AsideFolder(library.Location);
        Assert.True(File.Exists(Path.Combine(aside, "BenchBook.db")));
        Assert.True(Directory.Exists(Path.Combine(aside, "Library", "Originals")));

        using (var store = library.OpenStore())
        {
            Assert.Equal(default, store.Contents());
            Assert.True(store.Holdings().IsEmpty);
        }
        LibraryDeletion.RemoveDeleted(library.Location);
        Assert.False(Directory.Exists(aside));

        var settings = AppSettings.Load(library.Location.SettingsPath);
        Assert.True(settings.WelcomeOffered);
        Assert.Equal(["drawBox"], settings.TipsSeen);
        Assert.Single(LibraryRestore.PreviousLibraries(library.Location));
    }

    [Fact]
    public void AnOpenLibraryIsNeverDeleted()
    {
        using var library = new TestLibrary();
        Fill(library);
        LibraryDeletion.Schedule(library.Location, processId: 42);

        var failed = Assert.IsType<RestoreOutcome.DeleteFailed>(LibraryDeletion.FinishPending(library.Location, _ => false));
        Assert.Contains("still open", failed.Message);
        // Still scheduled, so the next launch finishes it.
        Assert.True(File.Exists(LibraryDeletion.PendingPath(library.Location)));
        using (var store = library.OpenStore())
            Assert.Equal(1, store.Contents().Projects);
        SqliteConnection.ClearAllPools();
        Assert.IsType<RestoreOutcome.Deleted>(LibraryDeletion.FinishPending(library.Location, _ => true));
    }

    [Fact]
    public void ACancelledDeletionDoesNothing()
    {
        using var library = new TestLibrary();
        Fill(library);
        LibraryDeletion.Schedule(library.Location, processId: 42);
        LibraryDeletion.Cancel(library.Location);
        Assert.Null(LibraryDeletion.FinishPending(library.Location, _ => true));
    }

    [Fact]
    public void AFailedMoveIsUndoneAndTheLibraryLeftAsItWas()
    {
        using var library = new TestLibrary();
        Fill(library);
        LibraryDeletion.Schedule(library.Location, processId: 42);
        var moves = 0;

        var outcome = LibraryDeletion.FinishPending(library.Location, _ => true, (from, to) =>
        {
            // The library folder's move fails, after the store has gone aside.
            if (++moves == 2) throw new IOException("The folder is in use.");
            if (Directory.Exists(from)) Directory.Move(from, to);
            else File.Move(from, to);
        });

        var failed = Assert.IsType<RestoreOutcome.DeleteFailed>(outcome);
        Assert.Equal("Your library couldn't be deleted, so it hasn't been changed. The folder is in use.", failed.Message);
        Assert.False(Directory.Exists(LibraryDeletion.AsideFolder(library.Location)));
        Assert.False(Directory.Exists(LibraryDeletion.FreshFolder(library.Location)));
        using var store = library.OpenStore();
        Assert.Equal(1, store.Contents().Projects);
        Assert.True(Directory.Exists(library.Location.OriginalsFolder));
    }

    [Fact]
    public void AnEarlierDeletedLibraryIsNeverOverwritten()
    {
        using var library = new TestLibrary();
        Fill(library);
        var earlier = LibraryDeletion.AsideFolder(library.Location);
        Directory.CreateDirectory(earlier);
        File.WriteAllText(Path.Combine(earlier, "only copy.txt"), "keep");
        LibraryDeletion.Schedule(library.Location, processId: 42);

        var failed = Assert.IsType<RestoreOutcome.DeleteFailed>(LibraryDeletion.FinishPending(library.Location, _ => true));
        Assert.Contains("BenchBook Deleted", failed.Message);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(earlier, "only copy.txt")));
        using var store = library.OpenStore();
        Assert.Equal(1, store.Contents().Projects);
    }

    [Fact]
    public void ADeletedLibraryIsPutBackIfTheNewOneWontOpen()
    {
        using var library = new TestLibrary();
        Fill(library);
        LibraryDeletion.Schedule(library.Location, processId: 42);
        Assert.IsType<RestoreOutcome.Deleted>(LibraryDeletion.FinishPending(library.Location, _ => true));

        var now = new DateTime(2026, 12, 4, 15, 30, 12);
        LibraryDeletion.PutBack(library.Location, now);

        Assert.False(Directory.Exists(LibraryDeletion.AsideFolder(library.Location)));
        var notOpened = LibraryDeletion.NotOpenedFolder(library.Location, now);
        Assert.True(File.Exists(Path.Combine(notOpened, "BenchBook.db")));
        using var store = library.OpenStore();
        Assert.Equal(1, store.Contents().Projects);
        Assert.True(Directory.Exists(library.Location.OriginalsFolder));
    }

    [Fact]
    public void TheWarningListsWhatGoes()
    {
        Assert.Equal(["12 projects", "340 references", "1 kit", "610 paints"], new LibraryContents(12, 340, 1, 610, 0).Lines());
        Assert.Empty(new LibraryContents().Lines());
    }

    [Fact]
    public void ABackupIsCheckedFileByFileWithoutUnpacking()
    {
        using var library = new TestLibrary();
        Sample.Install(library);
        var backup = Path.Combine(library.Root, "Check.benchbookbackup");
        BackupManifest made;
        using (var store = library.OpenStore())
            made = BackupWriter.BackUp(store, library.Location, backup, "0.1.0");
        Assert.Equal(made.CreatedAt, LibraryRestore.Verify(backup).CreatedAt);

        // One file changed after it was written.
        using (var archive = ZipFile.Open(backup, ZipArchiveMode.Update))
        {
            var original = archive.Entries.First(e => e.FullName.StartsWith("Library/Originals/", StringComparison.Ordinal));
            var name = original.FullName;
            original.Delete();
            using var stream = archive.CreateEntry(name).Open();
            stream.Write([1, 2, 3]);
        }
        Assert.Throws<BackupException>(() => LibraryRestore.Verify(backup));
    }
}
