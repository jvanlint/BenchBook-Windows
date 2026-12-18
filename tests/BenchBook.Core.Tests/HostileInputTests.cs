using System.IO.Compression;
using System.Text;
using BenchBook.Core.Backup;
using BenchBook.Core.Links;
using BenchBook.Core.Paints;

namespace BenchBook.Core.Tests;

/// <summary>
/// Files and pages from elsewhere (#8; library-format.md, "Project file › Limits";
/// behaviour.md, "Webpages" and "Paint CSV"). ZIPs are built byte by byte, so
/// each can break exactly one rule.
/// </summary>
public class HostileInputTests
{
    private sealed class Refused(string why) : Exception(why);

    private static void Check(byte[] zip)
    {
        using var stream = new MemoryStream(zip);
        ZipChecks.CheckLayout(stream, () => new Refused("bad"), name => new Refused("damaged " + name));
        Assert.Equal(0, stream.Position);
    }

    private static string Refuse(byte[] zip) => Assert.Throws<Refused>(() => Check(zip)).Message;

    // MARK: ZIP layout

    [Fact]
    public void AnOrdinaryArchivePasses()
    {
        Check(RawZip.Build([new("a.txt", "hello"u8.ToArray()), new("b.txt", Deflate(new byte[10_000]), Method: 8, Size: 10_000)]));
        Check(RawZip.Build([]));
    }

    [Fact]
    public void ArchivesDotNetWritesPass()
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in new[] { "manifest.json", "Library/Originals/x.png" })
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(new byte[5_000]);
            }
        }
        Check(memory.ToArray());
    }

    [Fact]
    public void EntriesSharingDataAreRefused()
    {
        var zip = RawZip.Build([new("a.txt", "hello"u8.ToArray()), new("b.txt", "world"u8.ToArray())], offsets: [null, 0]);
        Assert.StartsWith("damaged", Refuse(zip));
    }

    [Fact]
    public void ADeflateEntryClaimingTooMuchIsRefused()
    {
        var data = Deflate(new byte[1_000]);
        // At the limit is allowed; one byte over isn't.
        var limit = (long)data.Length * 1_032 + 1_024;
        Check(RawZip.Build([new("a", data, Method: 8, Size: limit)]));
        Assert.Equal("damaged a", Refuse(RawZip.Build([new("a", data, Method: 8, Size: limit + 1)])));
    }

    [Fact]
    public void AStoredEntryWithTwoSizesIsRefused() =>
        Assert.Equal("damaged a", Refuse(RawZip.Build([new("a", "hello"u8.ToArray(), Size: 6)])));

    [Fact]
    public void DataPastTheEndIsRefused() =>
        Assert.Equal("damaged a", Refuse(RawZip.Build([new("a", "hello"u8.ToArray())], offsets: [1_000_000])));

    [Fact]
    public void Zip64FieldsNearTheirLargestValueDontOverflow()
    {
        // The directory says it's at an offset that wraps round when anything is added.
        Assert.Equal("bad", Refuse(RawZip.Build([new("a", "hello"u8.ToArray())], zip64Directory: (1, ulong.MaxValue - 10, 46 + 1))));
        // An entry's offset near the largest value.
        Assert.Equal("damaged a", Refuse(RawZip.Build([new("a", "hello"u8.ToArray())], offsets: [ulong.MaxValue - 2], forceZip64Offsets: true)));
        // A compressed size that would overflow the ratio check.
        Assert.Equal("damaged a", Refuse(RawZip.Build([new("a", "hello"u8.ToArray(), Method: 8, Size: long.MaxValue, Compressed: ulong.MaxValue / 2)], forceZip64Offsets: true)));
    }

    [Fact]
    public void TooManyEntriesAreRefused() =>
        Assert.Equal("bad", Refuse(RawZip.Build([new("a", "hello"u8.ToArray())], zip64Directory: (200_001, null, null))));

    [Fact]
    public void EncryptedEntriesAndOtherMethodsAreRefused()
    {
        Assert.Equal("bad", Refuse(RawZip.Build([new("a", "hello"u8.ToArray(), Flags: 1)])));
        Assert.Equal("bad", Refuse(RawZip.Build([new("a", "hello"u8.ToArray(), Method: 12)])));
    }

    [Theory]
    [InlineData("a/./b")]
    [InlineData("a//b")]
    [InlineData("../a")]
    [InlineData("a\\b")]
    [InlineData("C:x")]
    [InlineData("a\u007Fb")]
    [InlineData("a\nb")]
    public void UnsafeNamesAreRefused(string name) => Assert.False(LibraryPaths.IsSafeRelativePath(name));

    // MARK: Reading entries

    [Fact]
    public void AnEntryLongerThanItSaysIsRefused()
    {
        // The directory says 3 bytes; the data gives 5. .NET stops at the
        // declared size, so what's read doesn't match the checksum.
        var zip = RawZip.Build([new("manifest.json", Deflate("hello"u8.ToArray()), Method: 8, Size: 3, Crc: Crc32.Of("hello"u8))]);
        using var archive = new ZipArchive(new MemoryStream(zip));
        Assert.Throws<Refused>(() => ZipChecks.Read(archive.Entries[0], 1_000, () => new Refused("bad")));
    }

    [Fact]
    public void AWrongChecksumIsRefused()
    {
        var zip = RawZip.Build([new("manifest.json", "hello"u8.ToArray(), Crc: 1234)]);
        using var archive = new ZipArchive(new MemoryStream(zip));
        Assert.Throws<Refused>(() => ZipChecks.Read(archive.Entries[0], 1_000, () => new Refused("bad")));
        Assert.Equal("hello"u8.ToArray(), ZipChecks.Read(new ZipArchive(new MemoryStream(RawZip.Build([new("m", "hello"u8.ToArray())]))).Entries[0], 1_000, () => new Refused("bad")));
    }

    [Fact]
    public void AnOverlappingProjectFileIsDamaged()
    {
        using var library = new TestLibrary();
        var path = Path.Combine(library.Root, "x.benchbookproject");
        File.WriteAllBytes(path, RawZip.Build([new("manifest.json", "{}"u8.ToArray()), new("library.json", "{}"u8.ToArray())], offsets: [null, 0]));
        var error = Assert.Throws<ProjectFileException>(() => ProjectFile.Open(path, library.Location));
        Assert.Equal(ProjectFileException.Damaged("library.json").Message, error.Message);
    }

    [Fact]
    public void AHostileBackupIsntABackup()
    {
        using var library = new TestLibrary();
        var path = Path.Combine(library.Root, "x.benchbookbackup");
        File.WriteAllBytes(path, RawZip.Build([new("manifest.json", "{}"u8.ToArray())], zip64Directory: (300_000, null, null)));
        var error = Assert.Throws<BackupException>(() => LibraryRestore.Prepare(path, library.Location));
        Assert.Equal(BackupException.NotABackup().Message, error.Message);
    }

    // MARK: Web pages

    [Fact]
    public void TitlesAndSiteNamesKeepTheirFirst300Characters()
    {
        var long400 = new string('a', 400);
        var info = PageDetails.Parse($"<head><title>{long400}</title><meta property='og:site_name' content='{long400}'><meta name='description' content='{new string('d', 3_000)}'>", new Uri("https://example.com/"));
        Assert.Equal(300, info.Title!.Length);
        Assert.Equal(300, info.SiteName!.Length);
        Assert.Equal(2_000, info.Description!.Length);
    }

    [Fact]
    public void VideoTitlesAndChannelsKeepTheirFirst300Characters()
    {
        var json = $$"""{"title":"{{new string('t', 400)}}","author_name":"{{new string('c', 400)}}","description":"{{new string('d', 6_000)}}"}""";
        var info = VideoDetails.ParseOEmbed(Encoding.UTF8.GetBytes(json))!;
        Assert.Equal(300, info.Title!.Length);
        Assert.Equal(300, info.Channel!.Length);
        Assert.Equal(5_000, info.Description!.Length);

        var page = VideoDetails.ParseYouTubePage($"<meta name=\"title\" content=\"{new string('t', 400)}\">\"ownerChannelName\":\"{new string('c', 400)}\"");
        Assert.Equal(300, page.Title!.Length);
        Assert.Equal(300, page.Channel!.Length);
    }

    [Fact]
    public void APageIsReadAsUtf8WhateverItDeclares()
    {
        var bytes = Encoding.UTF8.GetBytes("<head><meta charset='iso-8859-1'><title>Café</title>").Concat(new byte[] { 0xFF }).ToArray();
        var info = PageDetails.Parse(LinkFetcher.Text(bytes), new Uri("https://example.com/"));
        Assert.Equal("Café", info.Title);
        Assert.EndsWith("\uFFFD", LinkFetcher.Text(bytes));
    }

    [Fact]
    public void APageWithNoEndToItsHeadIsReadToTheEnd() =>
        Assert.Equal("Kit", PageDetails.Parse("<html><head><body>text<meta property='og:title' content='Kit'>", new Uri("https://example.com/")).Title);

    // MARK: CSV

    [Fact]
    public void AByteOrderMarkIsDroppedOnlyAtTheStart()
    {
        var rows = CsvParser.Parse("\uFEFFName,Code\nA\uFEFF,1");
        Assert.Equal("Name", rows[0].Fields[0]);
        Assert.Equal("A\uFEFF", rows[1].Fields[0]);
    }

    [Fact]
    public void AQuoteThatsNeverClosedRunsToTheEnd()
    {
        var rows = CsvParser.Parse("a,\"b\nc,d\ne");
        Assert.Single(rows);
        Assert.Equal(["a", "b\nc,d\ne"], rows[0].Fields);
    }

    [Fact]
    public void TheresNoLimitOnColumnsOrRows()
    {
        var wide = string.Join(',', Enumerable.Range(0, 5_000));
        var text = wide + "\n" + string.Join('\n', Enumerable.Range(0, 50_000).Select(n => n.ToString()));
        var rows = CsvParser.Parse(text);
        Assert.Equal(5_000, rows[0].Fields.Count);
        Assert.Equal(50_001, rows.Count);
    }

    private static byte[] Deflate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal)) deflate.Write(data);
        return output.ToArray();
    }
}

/// <summary>A ZIP written byte by byte, with any field set wrong on purpose.</summary>
internal static class RawZip
{
    /// <param name="Size">The uncompressed size the directory claims; the data's own length if null.</param>
    /// <param name="Compressed">The compressed size the directory claims; the data's own length if null.</param>
    /// <param name="Crc">The CRC-32 the directory claims; the data's own if null (for stored entries).</param>
    public sealed record Entry(string Name, byte[] Data, ushort Method = 0, long? Size = null, ulong? Compressed = null, uint? Crc = null, ushort Flags = 0);

    /// <param name="offsets">Local header offsets the directory claims, where not null.</param>
    /// <param name="zip64Directory">Adds a ZIP64 end record with these values (count, offset, size), where not null.</param>
    /// <param name="forceZip64Offsets">Puts every entry's sizes and offset in a ZIP64 extra field.</param>
    public static byte[] Build(IReadOnlyList<Entry> entries, ulong?[]? offsets = null,
        (ulong? Count, ulong? Offset, ulong? Size)? zip64Directory = null, bool forceZip64Offsets = false)
    {
        var file = new MemoryStream();
        var writer = new BinaryWriter(file);
        var central = new MemoryStream();
        var c = new BinaryWriter(central);
        for (var i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            var name = Encoding.UTF8.GetBytes(e.Name);
            var crc = e.Crc ?? Crc32.Of(e.Data);
            var size = (ulong)(e.Size ?? e.Data.Length);
            var compressed = e.Compressed ?? (ulong)e.Data.Length;
            var offset = (ulong)file.Position;

            writer.Write(0x04034B50u);
            writer.Write((ushort)20); writer.Write((ushort)(e.Flags | 0x0800)); writer.Write(e.Method);
            writer.Write(0u); // time and date
            writer.Write(crc); writer.Write((uint)e.Data.Length); writer.Write((uint)Math.Min(size, uint.MaxValue - 1));
            writer.Write((ushort)name.Length); writer.Write((ushort)0);
            writer.Write(name); writer.Write(e.Data);

            var claimed = offsets is not null && i < offsets.Length && offsets[i] is { } o ? o : offset;
            var big = forceZip64Offsets || size >= uint.MaxValue || compressed >= uint.MaxValue || claimed >= uint.MaxValue;
            c.Write(0x02014B50u);
            c.Write((ushort)(3 << 8 | 20)); c.Write((ushort)20); c.Write((ushort)(e.Flags | 0x0800)); c.Write(e.Method);
            c.Write(0u);
            c.Write(crc);
            c.Write(big ? uint.MaxValue : (uint)compressed); c.Write(big ? uint.MaxValue : (uint)size);
            c.Write((ushort)name.Length); c.Write((ushort)(big ? 28 : 0)); c.Write((ushort)0);
            c.Write((ushort)0); c.Write((ushort)0); c.Write(0x81A4u << 16);
            c.Write(big ? uint.MaxValue : (uint)claimed);
            c.Write(name);
            if (big)
            {
                c.Write((ushort)1); c.Write((ushort)24);
                c.Write(size); c.Write(compressed); c.Write(claimed);
            }
        }

        var centralOffset = (ulong)file.Position;
        writer.Write(central.ToArray());
        if (zip64Directory is { } z)
        {
            var recordOffset = (ulong)file.Position;
            writer.Write(0x06064B50u); writer.Write(44UL); writer.Write((ushort)45); writer.Write((ushort)45);
            writer.Write(0u); writer.Write(0u);
            writer.Write(z.Count ?? (ulong)entries.Count); writer.Write(z.Count ?? (ulong)entries.Count);
            writer.Write(z.Size ?? (ulong)central.Length); writer.Write(z.Offset ?? centralOffset);
            writer.Write(0x07064B50u); writer.Write(0u); writer.Write(recordOffset); writer.Write(1u);
        }
        var marker = zip64Directory is not null;
        writer.Write(0x06054B50u); writer.Write((ushort)0); writer.Write((ushort)0);
        writer.Write(marker ? (ushort)0xFFFF : (ushort)entries.Count); writer.Write(marker ? (ushort)0xFFFF : (ushort)entries.Count);
        writer.Write(marker ? uint.MaxValue : (uint)central.Length); writer.Write(marker ? uint.MaxValue : (uint)centralOffset);
        writer.Write((ushort)0);
        return file.ToArray();
    }
}
