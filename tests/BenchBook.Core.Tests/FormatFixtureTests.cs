using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using BenchBook.Core.Backup;
using BenchBook.Core.Model;
using BenchBook.Core.Projects;

namespace BenchBook.Core.Tests;

/// <summary>
/// The spec's format fixtures (#7; spec/fixtures/format/README.md): a project
/// file and a backup made by the Mac for each schema version, with every record
/// they hold. Reading them here means the two apps can't drift apart on the
/// library format without a test failing.
/// </summary>
public class FormatFixtureTests
{
    private static readonly string Folder = Path.Combine(SpecFixtures.Folder, "format");

    public static TheoryData<string> Sets => [.. Directory.GetDirectories(Folder).Select(Path.GetFileName).OfType<string>().Order()];

    private static string FixturePath(string set, string name) => Path.Combine(Folder, set, name);

    private static JsonObject Expected(string set, string name) =>
        JsonNode.Parse(File.ReadAllText(FixturePath(set, name)))!.AsObject();

    /// <summary>
    /// What a set's records become once read: an older set's are upgraded, as
    /// the app upgrades them when it opens the file (aftermarket parts from
    /// before 13.0.0 are converted, #119). The fixtures hold them as written.
    /// </summary>
    private static JsonObject Upgraded(JsonObject expected)
    {
        var records = expected["records"]!.AsObject();
        var library = new JsonObject { ["schemaVersion"] = (string)expected["schemaVersion"]! };
        foreach (var (table, rows) in records) library[table] = rows!.DeepClone();
        SchemaUpgrades.Upgrade(library);
        foreach (var (table, _) in records.ToList()) records[table] = library[table]!.DeepClone();
        return expected;
    }

    [Fact]
    public void ThereIsASetForTheCurrentSchema() =>
        Assert.True(Directory.Exists(Path.Combine(Folder, LibrarySnapshot.CurrentSchemaVersion)));

    [Theory]
    [MemberData(nameof(Sets))]
    public void TheProjectFileHoldsWhatItShould(string set)
    {
        using var library = new TestLibrary();
        var file = ProjectFile.Open(FixturePath(set, "project.benchbookproject"), library.Location);
        try
        {
            var expected = Expected(set, "project.expected.json");
            Assert.True(file.Manifest.IncludesPersonalDetails);
            Compare(Upgraded(expected), file.Records);
        }
        finally
        {
            file.Discard();
        }
    }

    [Theory]
    [MemberData(nameof(Sets))]
    public void TheProjectFileImportsIntoAnEmptyLibrary(string set)
    {
        using var library = new TestLibrary();
        var file = ProjectFile.Open(FixturePath(set, "project.benchbookproject"), library.Location);
        try
        {
            using var store = library.OpenStore();
            ProjectImporter.Import(store, library.Location, file, ProjectImportMode.Add);
        }
        finally
        {
            file.Discard();
        }
        using (var store = library.OpenStore())
            Compare(Upgraded(Expected(set, "project.expected.json")), store.ReadSnapshot());
        // Every file the records use is there with the right checksum.
        using (var store = library.OpenStore())
            foreach (var asset in store.ReadSnapshot().Assets)
                Assert.Equal(asset.Sha256, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(library.Location.FullPath(asset.OriginalRelativePath)!))));
    }

    [Theory]
    [MemberData(nameof(Sets))]
    public void TheBackupRestoresIntoAnEmptyLibrary(string set)
    {
        using var library = new TestLibrary();
        LibraryRestore.Verify(FixturePath(set, "backup.benchbookbackup"));
        var prepared = LibraryRestore.Prepare(FixturePath(set, "backup.benchbookbackup"), library.Location);
        Assert.False(prepared.SchemaIsNewer);
        LibraryRestore.Schedule(library.Location, prepared.Manifest, processId: 0);
        Assert.IsType<RestoreOutcome.Restored>(LibraryRestore.FinishPending(library.Location, _ => true));
        using var store = library.OpenStore();
        Compare(Upgraded(Expected(set, "backup.expected.json")), store.ReadSnapshot());
    }

    /// <summary>For the current schema: import, export again, and the records and files are the same.</summary>
    [Fact]
    public void TheCurrentProjectFileExportsAgainAsItWas()
    {
        var set = LibrarySnapshot.CurrentSchemaVersion;
        using var library = new TestLibrary();
        var original = FixturePath(set, "project.benchbookproject");
        var file = ProjectFile.Open(original, library.Location);
        string projectId;
        try
        {
            using var store = library.OpenStore();
            projectId = ProjectImporter.Import(store, library.Location, file, ProjectImportMode.Add).ProjectId;
        }
        finally
        {
            file.Discard();
        }

        var again = Path.Combine(library.Root, "again.benchbookproject");
        using (var store = library.OpenStore())
            ProjectExporter.Export(store, library.Location, projectId, includePersonalDetails: true, again, "1.7.0");

        // The records, as the Mac's file holds them.
        var reopened = ProjectFile.Open(again, library.Location);
        try
        {
            Compare(Expected(set, "project.expected.json"), reopened.Records);
        }
        finally
        {
            reopened.Discard();
        }

        // The same files, apart from library.json, whose text may differ in layout.
        static Dictionary<string, string> Files(string path)
        {
            using var zip = ZipFile.OpenRead(path);
            var manifest = JsonNode.Parse(zip.GetEntry("manifest.json")!.Open())!;
            return manifest["files"]!.AsArray()
                .Where(f => (string)f!["path"]! != "library.json")
                .ToDictionary(f => ((string)f!["path"]!).ToUpperInvariant(), f => (string)f!["sha256"]!);
        }
        Assert.Equal(Files(original).OrderBy(p => p.Key), Files(again).OrderBy(p => p.Key));

        using (var zip = ZipFile.OpenRead(again))
        using (var original_ = ZipFile.OpenRead(original))
        {
            var mine = JsonNode.Parse(zip.GetEntry("manifest.json")!.Open())!.AsObject();
            var theirs = JsonNode.Parse(original_.GetEntry("manifest.json")!.Open())!.AsObject();
            foreach (var name in new[] { "format", "kind", "schemaVersion", "includesPersonalDetails", "counts" })
                Assert.True(JsonNode.DeepEquals(theirs[name], mine[name]), $"The manifest's {name} differs.");
        }
    }

    // MARK: Comparing

    /// <summary>
    /// Every table's count, and every record with every field the expected file
    /// lists. A field it doesn't list must be missing. Ids compare without regard
    /// to case, dates as instants to the millisecond, and amounts by value.
    /// </summary>
    private static void Compare(JsonObject expected, LibrarySnapshot snapshot)
    {
        var actual = JsonSerializer.SerializeToNode(snapshot, BackupJson.Options)!.AsObject();
        var counts = expected["counts"]!.AsObject();
        foreach (var (table, value) in actual)
        {
            if (value is not JsonArray rows) continue;
            var count = counts[table] is { } c ? (int)c : 0;
            Assert.True(count == rows.Count, $"{table}: expected {count}, found {rows.Count}.");
        }

        foreach (var (table, expectedRows) in expected["records"]!.AsObject())
        {
            var rows = actual[table]!.AsArray().Select(r => r!.AsObject()).ToDictionary(r => ((string)r["id"]!).ToUpperInvariant());
            foreach (var expectedRow in expectedRows!.AsArray().Select(r => r!.AsObject()))
            {
                var id = ((string)expectedRow["id"]!).ToUpperInvariant();
                Assert.True(rows.TryGetValue(id, out var row), $"{table}: {id} is missing.");
                foreach (var (field, want) in expectedRow)
                    Assert.True(Same(want, row![field]), $"{table} {id}: {field} is {row[field]?.ToJsonString() ?? "missing"}, not {want?.ToJsonString()}.");
                foreach (var (field, have) in row!)
                    Assert.True(expectedRow.ContainsKey(field) || have is null, $"{table} {id}: {field} should be missing, but is {have!.ToJsonString()}.");
            }
        }
    }

    private static bool Same(JsonNode? want, JsonNode? have)
    {
        if (want is null || have is null) return want is null && have is null;
        if (want is JsonArray a && have is JsonArray b) return a.Count == b.Count && a.Zip(b).All(p => Same(p.First, p.Second));
        if (want.GetValueKind() == JsonValueKind.Number || have.GetValueKind() == JsonValueKind.Number)
            // As doubles: 0.1 and 0.10000000000000001 are the same number.
            return double.TryParse(want.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                && double.TryParse(have.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var y) && x == y;
        if (want.GetValueKind() != JsonValueKind.String || have.GetValueKind() != JsonValueKind.String) return JsonNode.DeepEquals(want, have);

        var w = (string)want!;
        var h = (string)have!;
        if (w == h) return true;
        if (Guid.TryParse(w, out var g1) && Guid.TryParse(h, out var g2)) return g1 == g2;
        if (IsoDate.TryRead(w, out var d1) && IsoDate.TryRead(h, out var d2))
            return IsoDate.RoundToMilliseconds(d1) == IsoDate.RoundToMilliseconds(d2);
        // Amounts of money: the Mac writes 42.50 as "42.5".
        return Money.TryRead(w, out var m1) && Money.TryRead(h, out var m2) && m1 == m2;
    }
}
