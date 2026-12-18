using System.Text.Json;
using System.Text.Json.Nodes;
using BenchBook.Core.Backup;
using BenchBook.Core.Model;
using BenchBook.Core.Paints;
using BenchBook.Core.Projects;
using BenchBook.Core.Search;
using BenchBook.Core.Store;
using Microsoft.Data.Sqlite;

namespace BenchBook.Core.Tests;

/// <summary>Schema 7.0.0: an aftermarket part's type and material (#2).</summary>
public class SchemaSevenTests
{
    /// <summary>Every type a 6.0.0 library can hold, what it becomes, and an unknown one kept as it is.</summary>
    public static TheoryData<string, string, string?> OldTypes => new()
    {
        { "decals", "decals", null },
        { "masks", "masks", null },
        { "wheels", "wheels", null },
        { "figures", "figures", null },
        { "other", "other", null },
        { "resin", "other", "resin" },
        { "photoEtch", "other", "photoEtch" },
        { "printed3D", "other", "printed3D" },
        { "metal", "other", "metal" },
        { "fromTheFuture", "fromTheFuture", null },
    };

    [Theory]
    [MemberData(nameof(OldTypes))]
    public void AnOlderLibraryJsonSplitsTheType(string old, string type, string? material)
    {
        var library = JsonNode.Parse($$"""{ "schemaVersion": "6.0.0", "aftermarketItems": [ { "id": "A1", "type": "{{old}}" } ] }""")!.AsObject();
        SchemaUpgrades.Upgrade(library);
        var item = library["aftermarketItems"]![0]!.AsObject();
        Assert.Equal(LibrarySnapshot.CurrentSchemaVersion, (string?)library["schemaVersion"]);
        Assert.Equal(type, (string?)item["type"]);
        Assert.Equal(material, (string?)item["material"]);
        Assert.Equal(material is not null, item.ContainsKey("material"));
    }

    [Fact]
    public void ACurrentLibraryJsonKeepsItsTypes()
    {
        // In 7.0.0 a type of "resin" would be from a newer app, so it's kept, not converted.
        var library = JsonNode.Parse("""{ "schemaVersion": "7.0.0", "aftermarketItems": [ { "id": "A1", "type": "resin", "material": "brass" } ] }""")!.AsObject();
        SchemaUpgrades.Upgrade(library);
        Assert.Equal(("resin", "brass"), ((string?)library["aftermarketItems"]![0]!["type"], (string?)library["aftermarketItems"]![0]!["material"]));
    }

    [Fact]
    public void AStoreAtSchemaSixIsUpgradedWithEveryTypeKeepingItsMeaning()
    {
        using var library = new TestLibrary();
        Directory.CreateDirectory(library.Location.AppFolder);
        var olds = OldTypes.Select(row => (string)row.Data.Item1).ToList();
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = library.Location.StorePath, Pooling = false, ForeignKeys = true }.ToString()))
        {
            connection.Open();
            using var transaction = connection.BeginTransaction();
            for (var step = 0; step < 2; step++)
            {
                Execute(connection, transaction, Migrations.Steps[step].Sql);
                Migrations.Steps[step].Code?.Invoke(connection, transaction);
            }
            Execute(connection, transaction, """
                PRAGMA user_version = 2;
                INSERT INTO projects (id, createdAt, updatedAt, name, subject, status)
                    VALUES ('6A1F0C5E-0C9B-4C5E-9B1E-1F0C5E0C9B4C', '2026-11-13T09:41:07.250Z', '2026-11-13T09:41:07.250Z', 'Cobra', 'AH-1W', 'inProgress');
                """);
            for (var i = 0; i < olds.Count; i++)
                Execute(connection, transaction, $"""
                    INSERT INTO aftermarket_items (id, createdAt, updatedAt, projectId, productName, manufacturer, type, status)
                        VALUES ('{i:X8}-0C9B-4C5E-9B1E-1F0C5E0C9B4C', '2026-11-13T09:41:07.250Z', '2026-11-13T09:41:07.250Z',
                        '6A1F0C5E-0C9B-4C5E-9B1E-1F0C5E0C9B4C', '{olds[i]}', '', '{olds[i]}', 'considering');
                    """);
            transaction.Commit();
        }

        using var store = library.OpenStore();
        Assert.Equal(Migrations.Latest, store.SchemaStep);
        var items = store.ReadSnapshot().AftermarketItems.ToDictionary(i => i.ProductName);
        foreach (var row in OldTypes)
        {
            var (old, type, material) = ((string)row.Data.Item1, (string)row.Data.Item2, (string?)row.Data.Item3);
            Assert.Equal((type, material), (items[old].Type, items[old].Material));
        }
        Assert.True(File.Exists(LibraryStore.UpgradeCopyPath(library.Location.StorePath)));
    }

    [Fact]
    public void AnOlderTypeWithAMaterialIsLeftAlone()
    {
        var library = JsonNode.Parse("""{ "schemaVersion": "6.0.0", "aftermarketItems": [ { "id": "A1", "type": "resin", "material": "brass" } ] }""")!.AsObject();
        SchemaUpgrades.Upgrade(library);
        Assert.Equal(("resin", "brass"), ((string?)library["aftermarketItems"]![0]!["type"], (string?)library["aftermarketItems"]![0]!["material"]));
    }

    [Theory]
    [InlineData("6.0.0")]
    [InlineData("7.0.0")]
    public void CockpitFromWindows15BecomesInterior(string version)
    {
        // BenchBook for Windows 1.5.0 wrote "cockpit"; the spec's value is "interior" (#3).
        var library = JsonNode.Parse($$"""{ "schemaVersion": "{{version}}", "aftermarketItems": [ { "id": "A1", "type": "cockpit", "material": "resin" } ] }""")!.AsObject();
        SchemaUpgrades.Upgrade(library);
        Assert.Equal(("interior", "resin"), ((string?)library["aftermarketItems"]![0]!["type"], (string?)library["aftermarketItems"]![0]!["material"]));
        Assert.Equal("Cockpit and interior", AftermarketKinds.TypeName("interior"));
    }

    [Fact]
    public void AStoreFromWindows15HasCockpitTurnedIntoInterior()
    {
        using var library = new TestLibrary();
        Directory.CreateDirectory(library.Location.AppFolder);
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = library.Location.StorePath, Pooling = false, ForeignKeys = true }.ToString()))
        {
            connection.Open();
            using var transaction = connection.BeginTransaction();
            for (var step = 0; step < 3; step++)
            {
                Execute(connection, transaction, Migrations.Steps[step].Sql);
                Migrations.Steps[step].Code?.Invoke(connection, transaction);
            }
            Execute(connection, transaction, """
                PRAGMA user_version = 3;
                INSERT INTO projects (id, createdAt, updatedAt, name, subject, status)
                    VALUES ('6A1F0C5E-0C9B-4C5E-9B1E-1F0C5E0C9B4C', '2026-11-13T09:41:07.250Z', '2026-11-13T09:41:07.250Z', 'Cobra', 'AH-1W', 'inProgress');
                INSERT INTO aftermarket_items (id, createdAt, updatedAt, projectId, productName, manufacturer, type, material, status)
                    VALUES ('00000001-0C9B-4C5E-9B1E-1F0C5E0C9B4C', '2026-11-13T09:41:07.250Z', '2026-11-13T09:41:07.250Z',
                    '6A1F0C5E-0C9B-4C5E-9B1E-1F0C5E0C9B4C', 'Seat and panel', '', 'cockpit', 'resin', 'considering');
                INSERT INTO aftermarket_items (id, createdAt, updatedAt, projectId, productName, manufacturer, type, status)
                    VALUES ('00000002-0C9B-4C5E-9B1E-1F0C5E0C9B4C', '2026-11-13T09:41:07.250Z', '2026-11-13T09:41:07.250Z',
                    '6A1F0C5E-0C9B-4C5E-9B1E-1F0C5E0C9B4C', 'Stars', '', 'decals', 'considering');
                """);
            transaction.Commit();
        }

        using var store = library.OpenStore();
        Assert.Equal(Migrations.Latest, store.SchemaStep);
        var items = store.ReadSnapshot().AftermarketItems.ToDictionary(i => i.ProductName);
        Assert.Equal(("interior", "resin"), (items["Seat and panel"].Type, items["Seat and panel"].Material));
        Assert.Equal(("decals", (string?)null), (items["Stars"].Type, items["Stars"].Material));
    }

    [Fact]
    public void APartCanBeWheelsAndResin()
    {
        using var library = new TestLibrary();
        using var store = library.OpenStore();
        var project = ProjectService.Create(store, new ProjectDraft { Name = "Sherman" });
        var item = AftermarketService.Create(store, project.Id, new AftermarketDraft { ProductName = "Road wheels", Type = "wheels", Material = "resin" });
        var saved = store.ReadSnapshot().AftermarketItems.Single();
        Assert.Equal(("wheels", "resin"), (saved.Type, saved.Material));
        Assert.Equal("Wheels · Resin", AftermarketKinds.Description(saved));

        // None clears it; the list then shows only the part.
        AftermarketService.Update(store, item, AftermarketDraft.From(item) with { Type = "decals", Material = null });
        saved = store.ReadSnapshot().AftermarketItems.Single();
        Assert.Null(saved.Material);
        Assert.Equal("Decals", AftermarketKinds.Description(saved));
    }

    [Fact]
    public void UnknownValuesShowAsOtherAndAreKept()
    {
        var item = new AftermarketItem
        {
            Id = Ids.New(), CreatedAt = Sample.Date, UpdatedAt = Sample.Date, ProjectId = "p", ProductName = "x", Manufacturer = "",
            Type = "hovercraft", Material = "unobtainium", Status = "considering",
        };
        Assert.Equal("Other · Other", AftermarketKinds.Description(item));
        Assert.Equal(("hovercraft", "unobtainium"), (AftermarketDraft.From(item).Type, AftermarketDraft.From(item).Material));
    }

    [Fact]
    public void BackupsWriteAndReadTheMaterial()
    {
        var snapshot = new LibrarySnapshot();
        snapshot.AftermarketItems.Add(new AftermarketItem
        {
            Id = Ids.New(), CreatedAt = Sample.Date, UpdatedAt = Sample.Date, ProjectId = "p", ProductName = "Barrel", Manufacturer = "RB",
            Type = "guns", Material = "brass", Status = "inStash",
        });
        snapshot.AftermarketItems.Add(new AftermarketItem
        {
            Id = Ids.New(), CreatedAt = Sample.Date, UpdatedAt = Sample.Date, ProjectId = "p", ProductName = "Decals", Manufacturer = "",
            Type = "decals", Status = "inStash",
        });
        var json = JsonSerializer.Serialize(snapshot, BackupJson.Options);
        var items = JsonNode.Parse(json)!["aftermarketItems"]!.AsArray();
        Assert.Equal("brass", (string?)items[0]!["material"]);
        // No material is left out, as other empty fields are.
        Assert.False(items[1]!.AsObject().ContainsKey("material"));

        var read = JsonSerializer.Deserialize<LibrarySnapshot>(json, BackupJson.Options)!;
        Assert.Equal(["brass", null], read.AftermarketItems.Select(i => i.Material));
    }

    [Fact]
    public void SearchFindsTheMaterial()
    {
        using var library = new TestLibrary();
        using var store = library.OpenStore();
        var project = ProjectService.Create(store, new ProjectDraft { Name = "Sherman" });
        AftermarketService.Create(store, project.Id, new AftermarketDraft { ProductName = "Road wheels", Type = "wheels", Material = "resin" });
        AftermarketService.Create(store, project.Id, new AftermarketDraft { ProductName = "Stars", Type = "decals" });
        var results = new LibrarySearch(store).Search(new SearchQuery("resin"));
        Assert.Equal(["Road wheels"], results.AftermarketItems.Select(i => i.ProductName));
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
