using System.IO.Compression;
using System.Security.Cryptography;

namespace BenchBook.Core.Backup;

/// <summary>
/// Checks shared by restoring a backup and importing a project file, which use
/// the same ZIP layout (library-format.md, "Format 2 backup file" and "Project file").
/// Each takes the error to throw, so each file type keeps its own messages.
/// </summary>
internal static class ZipChecks
{
    // Unix file types in the high half of a ZIP entry's external attributes.
    private const int UnixTypeMask = 0xF000;
    private const int UnixDirectory = 0x4000;
    private const int UnixRegular = 0x8000;

    public static readonly byte[] ZipSignature = [0x50, 0x4B, 0x03, 0x04];

    // library-format.md, "Project file › Limits". Backups are read the same way.
    public const int MaxEntries = 200_000;
    public const long MaxDirectorySize = 64L << 20;
    /// <summary>Deflate can't shrink data more than about 1,032 times.</summary>
    public const ulong MaxDeflateRatio = 1_032;

    /// <summary>
    /// Reads the archive's own directory before <see cref="ZipArchive"/> does,
    /// and refuses anything outside the limits: too many entries or too big a
    /// directory, an offset or size outside the file, entries sharing data, a
    /// Deflate entry claiming more than it could hold, an encrypted entry or a
    /// method other than stored and Deflate. Sizes are checked by subtracting
    /// from the file's size, so a field near its largest value can't overflow.
    /// Leaves the stream at the start.
    /// </summary>
    public static void CheckLayout(Stream stream, Func<Exception> bad, Func<string, Exception> damaged)
    {
        try
        {
            CheckLayoutCore(stream, bad, damaged);
        }
        finally
        {
            stream.Position = 0;
        }
    }

    private static void CheckLayoutCore(Stream stream, Func<Exception> bad, Func<string, Exception> damaged)
    {
        var fileSize = (ulong)stream.Length;

        // The end record is in the last 22 bytes, plus up to 64 KB of comment.
        var tailSize = (int)Math.Min(fileSize, 22 + 0xFFFF);
        var tail = ReadAt(stream, fileSize - (ulong)tailSize, tailSize) ?? throw bad();
        var endIndex = -1;
        for (var i = tail.Length - 22; i >= 0; i--)
            if (Le32(tail, i) == 0x06054B50) { endIndex = i; break; }
        if (endIndex < 0) throw bad();
        if (Le16(tail, endIndex + 4) != 0 || Le16(tail, endIndex + 6) != 0) throw bad(); // multi-part

        ulong count = Le16(tail, endIndex + 10);
        ulong centralSize = Le32(tail, endIndex + 12);
        ulong centralOffset = Le32(tail, endIndex + 16);
        var endOffset = fileSize - (ulong)tailSize + (ulong)endIndex;
        if (count == 0xFFFF || centralSize == 0xFFFFFFFF || centralOffset == 0xFFFFFFFF)
        {
            if (endOffset < 20) throw bad();
            var locator = ReadAt(stream, endOffset - 20, 20);
            if (locator is null || Le32(locator, 0) != 0x07064B50) throw bad();
            var recordOffset = Le64(locator, 8);
            if (recordOffset > fileSize || fileSize - recordOffset < 56) throw bad();
            var record = ReadAt(stream, recordOffset, 56);
            if (record is null || Le32(record, 0) != 0x06064B50) throw bad();
            count = Le64(record, 32);
            centralSize = Le64(record, 40);
            centralOffset = Le64(record, 48);
        }
        if (count > MaxEntries || centralOffset > fileSize || centralSize > fileSize - centralOffset || centralSize > (ulong)MaxDirectorySize)
            throw bad();

        var directory = ReadAt(stream, centralOffset, (int)centralSize) ?? throw bad();
        var entries = new List<(string Name, ulong Offset, ulong Compressed)>((int)count);
        var position = 0;
        for (ulong n = 0; n < count; n++)
        {
            if (position + 46 > directory.Length || Le32(directory, position) != 0x02014B50) throw bad();
            var flags = Le16(directory, position + 8);
            var method = Le16(directory, position + 10);
            ulong compressed = Le32(directory, position + 20);
            ulong uncompressed = Le32(directory, position + 24);
            var nameLength = Le16(directory, position + 28);
            var extraLength = Le16(directory, position + 30);
            var commentLength = Le16(directory, position + 32);
            ulong offset = Le32(directory, position + 42);
            var nameStart = position + 46;
            if (nameStart + nameLength + extraLength + commentLength > directory.Length) throw bad();
            var name = System.Text.Encoding.UTF8.GetString(directory, nameStart, nameLength);

            // ZIP64 sizes and offset, in that order, for the fields set to all ones.
            var extra = nameStart + nameLength;
            var extraEnd = extra + extraLength;
            while (extra + 4 <= extraEnd)
            {
                var id = Le16(directory, extra);
                var size = Le16(directory, extra + 2);
                var field = extra + 4;
                if (id == 0x0001)
                {
                    if (uncompressed == 0xFFFFFFFF && field + 8 <= extraEnd) { uncompressed = Le64(directory, field); field += 8; }
                    if (compressed == 0xFFFFFFFF && field + 8 <= extraEnd) { compressed = Le64(directory, field); field += 8; }
                    if (offset == 0xFFFFFFFF && field + 8 <= extraEnd) offset = Le64(directory, field);
                }
                extra += 4 + size;
            }
            position = extraEnd + commentLength;

            if ((flags & 0x0001) != 0 || method is not (0 or 8)) throw bad(); // encrypted, or an unknown method
            var sizesFit = method == 8
                ? compressed <= (ulong.MaxValue - 1_024) / MaxDeflateRatio && uncompressed <= compressed * MaxDeflateRatio + 1_024
                : compressed == uncompressed;
            if (offset >= fileSize || compressed > fileSize - offset || !sizesFit) throw damaged(name);
            entries.Add((name, offset, compressed));
        }

        // Each entry's data is its own: entries sharing bytes could expand a
        // small file without limit. 30 bytes is the shortest local header.
        entries.Sort((a, b) => a.Offset.CompareTo(b.Offset));
        for (var i = 0; i + 1 < entries.Count; i++)
        {
            var (_, offset, compressed) = entries[i];
            var next = entries[i + 1];
            // offset + 30 + compressed > next.Offset, without adding past the largest value.
            if (next.Offset < offset || next.Offset - offset < 30 || next.Offset - offset - 30 < compressed) throw damaged(next.Name);
        }
    }

    private static byte[]? ReadAt(Stream stream, ulong offset, int count)
    {
        stream.Position = (long)offset;
        var buffer = new byte[count];
        return stream.ReadAtLeast(buffer, count, throwOnEndOfStream: false) == count ? buffer : null;
    }

    private static ushort Le16(byte[] data, int at) => System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));
    private static uint Le32(byte[] data, int at) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));
    private static ulong Le64(byte[] data, int at) => System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(at));

    /// <summary>
    /// Every entry must be a plain file, or one of the library's folders, with a
    /// safe name, not encrypted, and no two may have the same name ignoring case.
    /// Returns the files by name.
    /// </summary>
    public static Dictionary<string, ZipArchiveEntry> Files(ZipArchive archive, Func<Exception> bad)
    {
        var files = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName;
            var unixType = (entry.ExternalAttributes >> 16) & UnixTypeMask;
            var isFolder = name.EndsWith('/');
            if (unixType != 0 && unixType != (isFolder ? UnixDirectory : UnixRegular)) throw bad();
            if (entry.IsEncrypted) throw bad();

            var path = isFolder ? name[..^1] : name;
            if (!LibraryPaths.IsSafeRelativePath(path)) throw bad();
            if (isFolder)
            {
                if (path is not ("Library" or "Library/Originals" or "Library/Posters") || !folders.Add(path)) throw bad();
                continue;
            }
            if (!files.TryAdd(name, entry)) throw bad();
        }
        return files;
    }

    /// <summary>library.json, or one file directly in Library/Originals or Library/Posters.</summary>
    public static bool IsFilePath(string path)
    {
        if (path == BackupWriter.LibraryJsonName) return true;
        if (!LibraryPaths.IsSafeRelativePath(path)) return false;
        foreach (var folder in new[] { "Library/Originals/", "Library/Posters/" })
        {
            if (!path.StartsWith(folder, StringComparison.Ordinal)) continue;
            var name = path[folder.Length..];
            return name.Length > 0 && !name.Contains('/') && !name.StartsWith('.');
        }
        return false;
    }

    public static bool IsSha256(string? text) =>
        text is { Length: 64 } && text.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    /// <summary>A small entry such as manifest.json, refused if it's longer than <paramref name="limit"/>.</summary>
    public static byte[] Read(ZipArchiveEntry entry, long limit, Func<Exception> bad)
    {
        if (entry.Length > limit) throw bad();
        try
        {
            using var input = entry.Open();
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            var crc = new Crc32();
            long total = 0;
            int read;
            while ((read = input.Read(chunk)) > 0)
            {
                total += read;
                if (total > limit || total > entry.Length) throw bad();
                crc.Append(chunk.AsSpan(0, read));
                buffer.Write(chunk, 0, read);
            }
            if (total != entry.Length || crc.Value != entry.Crc32) throw bad();
            return buffer.ToArray();
        }
        catch (InvalidDataException)
        {
            throw bad();
        }
    }

    /// <summary>Unpacks one file, stopping as soon as it's longer than the manifest says, and checks its hash.</summary>
    public static void Extract(ZipArchiveEntry entry, BackupFile file, string destination, Func<string, Exception> damaged)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
        Copy(entry, file, output, damaged);
    }

    /// <summary>Checks one file's size and hash against the manifest without unpacking it.</summary>
    public static void Check(ZipArchiveEntry entry, BackupFile file, Func<string, Exception> damaged) =>
        Copy(entry, file, Stream.Null, damaged);

    private static void Copy(ZipArchiveEntry entry, BackupFile file, Stream output, Func<string, Exception> damaged)
    {
        try
        {
            using var input = entry.Open();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var crc = new Crc32();
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = input.Read(buffer)) > 0)
            {
                total += read;
                // Stop as soon as it's longer than the manifest or the archive's directory says.
                if (total > file.Size || total > entry.Length) throw damaged(file.Path);
                hash.AppendData(buffer, 0, read);
                crc.Append(buffer.AsSpan(0, read));
                output.Write(buffer, 0, read);
            }
            if (total != file.Size || total != entry.Length || crc.Value != entry.Crc32
                || Convert.ToHexStringLower(hash.GetHashAndReset()) != file.Sha256)
                throw damaged(file.Path);
        }
        catch (InvalidDataException)
        {
            // Bad compressed data, or a method other than stored and Deflate.
            throw damaged(file.Path);
        }
    }
}
