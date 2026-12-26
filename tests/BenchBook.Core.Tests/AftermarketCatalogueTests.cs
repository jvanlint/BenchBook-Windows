using System.Text.Json.Nodes;
using BenchBook.Core.Backup;
using BenchBook.Core.Kits;
using BenchBook.Core.Model;
using BenchBook.Core.Paints;
using BenchBook.Core.Projects;
using BenchBook.Core.Store;
using Microsoft.Data.Sqlite;

namespace BenchBook.Core.Tests;

/// <summary>The Aftermarket catalogue, schema 13.0.0 (#39, Mac #119).</summary>
public class AftermarketCatalogueTests
{
    // MARK: Upgrading from schema 12

    /// <summary>behaviour.md, "Upgrading from schema 12": each old status and what it becomes.</summary>
    [Theory]
    [InlineData("considering", false, "bnib", null, false)]
    [InlineData("ordered", false, "bnib", "Ordered", false)]
    [InlineData("inStash", true, "bnib", null, false)]
    [InlineData("using", true, "wip", null, false)]
    [InlineData("used", true, "built", null, false)]
    [InlineData("notUsing", true, "bnib", "Not used for Cobra", true)]
    public void EachOldStatusConverts(string old, bool owned, string status, string? note, bool leaves)
    {
        var converted = AftermarketUpgrade.Convert(old, "48, Tamiya F-16C", null, "Cobra")!;
        Assert.Equal((owned, status, "1:48", "Tamiya F-16C", note, leaves),
            (converted.Owned, converted.Status, converted.Scale, converted.Fits, converted.Notes, converted.LeavesProject));
    }

    [Fact]
    public void NotesLinesGoAtTheEndAndKitStatusesAreLeftAlone()
    {
        Assert.Equal("Check the fit.\nOrdered", AftermarketUpgrade.Convert("ordered", null, "Check the fit. ", "P")!.Notes);
        // A 13.0.0 status, or one from a newer app, isn't an old status.
        Assert.Null(AftermarketUpgrade.Convert("wip", "1:48", null, "P"));
        Assert.Null(AftermarketUpgrade.Convert("fromTheFuture", "1:48", null, "P"));
        // Text with no scale is all Fits.
        Assert.Equal((null, "Tamiya F-16C"), (AftermarketUpgrade.Convert("inStash", "Tamiya F-16C", null, null)!.Scale, AftermarketUpgrade.Convert("inStash", "Tamiya F-16C", null, null)!.Fits));
    }

    [Fact]
    public void AnOlderLibraryJsonIsConverted()
    {
        var library = JsonNode.Parse("""
            {
              "schemaVersion": "12.0.0",
              "projects": [ { "id": "P1", "name": "Cobra" } ],
              "aftermarketItems": [
                { "id": "A1", "projectId": "P1", "type": "seats", "status": "using", "scaleCompatibility": "1/48 Tamiya F-16C" },
                { "id": "A2", "projectId": "P1", "type": "masks", "status": "notUsing", "notes": "Too big." }
              ]
            }
            """)!.AsObject();
        SchemaUpgrades.Upgrade(library);
        var seat = library["aftermarketItems"]![0]!.AsObject();
        Assert.Equal((true, "wip", "1:48", "Tamiya F-16C", "P1"),
            ((bool)seat["owned"]!, (string?)seat["status"], (string?)seat["scale"], (string?)seat["fits"], (string?)seat["projectId"]));
        Assert.False(seat.ContainsKey("scaleCompatibility"));
        var masks = library["aftermarketItems"]![1]!.AsObject();
        Assert.False(masks.ContainsKey("projectId"));
        Assert.Equal("Too big.\nNot used for Cobra", (string?)masks["notes"]);
    }

    [Fact]
    public void AStoreAtSchemaTwelveIsCopiedAndConverted()
    {
        using var library = new TestLibrary();
        Directory.CreateDirectory(library.Location.AppFolder);
        const string project = "6A1F0C5E-0C9B-4C5E-9B1E-1F0C5E0C9B4C";
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = library.Location.StorePath, Pooling = false, ForeignKeys = true }.ToString()))
        {
            connection.Open();
            using var transaction = connection.BeginTransaction();
            for (var step = 0; step < 8; step++)
            {
                Execute(connection, transaction, Migrations.Steps[step].Sql);
                Migrations.Steps[step].Code?.Invoke(connection, transaction);
            }
            Execute(connection, transaction, $"""
                PRAGMA user_version = 8;
                INSERT INTO projects (id, createdAt, updatedAt, name, subject, status)
                    VALUES ('{project}', '2026-11-13T09:41:07.250Z', '2026-11-13T09:41:07.250Z', 'Cobra', 'AH-1W', 'inProgress');
                INSERT INTO aftermarket_items (id, createdAt, updatedAt, projectId, productName, manufacturer, type, status, scaleCompatibility, notes)
                    VALUES ('00000001-0C9B-4C5E-9B1E-1F0C5E0C9B4C', '2026-11-13T09:41:07.250Z', '2026-11-13T09:41:07.250Z',
                    '{project}', 'Seat', 'Aires', 'seats', 'ordered', '48, Tamiya F-16C', 'From Hannants'),
                    ('00000002-0C9B-4C5E-9B1E-1F0C5E0C9B4C', '2026-11-13T09:41:07.250Z', '2026-11-13T09:41:07.250Z',
                    '{project}', 'Masks', 'Eduard', 'masks', 'notUsing', NULL, NULL);
                """);
            transaction.Commit();
        }

        using var store = library.OpenStore();
        Assert.Equal(Migrations.Latest, store.SchemaStep);
        Assert.True(File.Exists(LibraryStore.UpgradeCopyPath(library.Location.StorePath)));
        var items = store.AllAftermarketItems().ToDictionary(i => i.ProductName);
        var seat = items["Seat"];
        Assert.Equal((false, "bnib", "1:48", "Tamiya F-16C", "From Hannants\nOrdered", project),
            (seat.Owned, seat.Status, seat.Scale, seat.Fits, seat.Notes, seat.ProjectId));
        Assert.Null(seat.ScaleCompatibility);
        // Dates don't change.
        Assert.Equal(DateTimeOffset.Parse("2026-11-13T09:41:07.250Z"), seat.UpdatedAt);
        Assert.Null(items["Masks"].ProjectId);
        Assert.Equal("Not used for Cobra", items["Masks"].Notes);

        // Deleting the project now leaves its parts in the catalogue.
        ProjectService.Delete(store, library.Location, store.Project(project)!);
        Assert.Equal(2, store.AllAftermarketItems().Count);
    }

    // MARK: Parts in projects

    [Fact]
    public void StatusFollowsTheProjectAndNeededPartsAreOnTheShoppingList()
    {
        using var library = new TestLibrary();
        using var store = library.OpenStore();
        var project = ProjectService.Create(store, new ProjectDraft { Name = "F-16C" });
        var seat = AftermarketService.Create(store, new AftermarketDraft { ProductName = "Seat", Manufacturer = "Aires", Type = "seats" }, project);
        var decals = AftermarketService.Create(store, new AftermarketDraft { ProductName = "Decals", Manufacturer = "Two Bobs", Owned = false }, project);
        AftermarketService.Create(store, new AftermarketDraft { ProductName = "Spare", Manufacturer = "Eduard", Owned = false });

        var list = new ShoppingList(store);
        Assert.Equal(["Decals"], list.Parts.Select(p => p.Part.ProductName));
        Assert.Equal(1, list.BadgeCount);
        Assert.Equal("1 aftermarket part", list.Summary);
        Assert.Contains("Aftermarket\n☐ Two Bobs Decals\n    F-16C", list.Text("26 December 2026"));

        project = ProjectService.SetStatus(store, project, ProjectStatus.InProgress);
        Assert.Equal(KitStatus.Wip, store.AftermarketItem(seat.Id)!.Status);
        // Parts that aren't owned don't follow.
        Assert.Equal(KitStatus.Bnib, store.AftermarketItem(decals.Id)!.Status);

        AftermarketService.MarkBought(store, [store.AftermarketItem(decals.Id)!]);
        Assert.Empty(new ShoppingList(store).Parts);

        project = ProjectService.SetStatus(store, project, ProjectStatus.Completed);
        Assert.Equal(KitStatus.Built, store.AftermarketItem(seat.Id)!.Status);
    }

    [Fact]
    public void AddingAndRemovingMovesPartsAndTouchesTheirProjects()
    {
        using var library = new TestLibrary();
        using var store = library.OpenStore();
        var first = ProjectService.Create(store, new ProjectDraft { Name = "One", Status = ProjectStatus.InProgress });
        var second = ProjectService.Create(store, new ProjectDraft { Name = "Two" });
        var part = AftermarketService.Create(store, new AftermarketDraft { ProductName = "Wheels", Manufacturer = "Res-Kit", Type = "wheels" });
        Assert.Single(AftermarketService.Unallocated(store));

        AftermarketService.Add(store, [part], first);
        Assert.Equal((first.Id, KitStatus.Wip), (store.AftermarketItem(part.Id)!.ProjectId, store.AftermarketItem(part.Id)!.Status));
        Assert.Empty(AftermarketService.Unallocated(store));

        // Move to Project: one step.
        var before = store.Project(first.Id)!.UpdatedAt;
        AftermarketService.Add(store, [store.AftermarketItem(part.Id)!], second);
        Assert.Equal(second.Id, store.AftermarketItem(part.Id)!.ProjectId);
        Assert.True(store.Project(first.Id)!.UpdatedAt >= before);

        AftermarketService.Remove(store, [store.AftermarketItem(part.Id)!]);
        Assert.Null(store.AftermarketItem(part.Id)!.ProjectId);
        Assert.Equal(KitStatus.Wip, store.AftermarketItem(part.Id)!.Status);
    }

    [Fact]
    public void ANewPartFitsTheProjectsFirstKitAndCopiesKeepTheDetails()
    {
        using var library = new TestLibrary();
        using var store = library.OpenStore();
        var kit = KitService.Create(store, new KitDraft { Brand = "Tamiya", Name = "F-16C", Scale = "48" });
        var draft = AftermarketDraft.For([kit]);
        Assert.Equal(("1:48", "Tamiya F-16C"), (draft.Scale, draft.Fits));

        // Choosing decals clears the material.
        var part = AftermarketService.Create(store, draft with { ProductName = "Stencils", Manufacturer = "Two Bobs", ProductNumber = "48-200", Type = "decals", Material = "resin", PricePaid = "12.50", Stars = 4 });
        Assert.Null(part.Material);
        var copy = AftermarketService.AddCopy(store, part);
        Assert.Equal(("Stencils", "1:48", "Tamiya F-16C", true, KitStatus.Bnib, null, null), (copy.ProductName, copy.Scale, copy.Fits, copy.Owned, copy.Status, copy.PricePaid, copy.Rating));
        // The same part: brand, number and scale.
        Assert.Equal([copy.Id], AftermarketService.Copies(store.AllAftermarketItems(), AftermarketDraft.From(part), part).Select(i => i.Id));
    }

    [Fact]
    public void TheFilterShowsByTypeStatusAndOwnership()
    {
        var projects = new Dictionary<string, Project>(Ids.Comparer);
        AftermarketItem Part(string type, bool owned, string status = KitStatus.Bnib) => new()
        {
            Id = Ids.New(), CreatedAt = Sample.Date, UpdatedAt = Sample.Date, ProductName = "x", Manufacturer = "Eduard",
            Type = type, Owned = owned, Status = status,
        };
        Assert.True(new AftermarketFilter { Type = "other" }.Includes(Part("fromTheFuture", true), projects));
        Assert.False(new AftermarketFilter { Status = KitStatus.Bnib }.Includes(Part("decals", false), projects));
        Assert.True(new AftermarketFilter { Ownership = KitFilter.NotOwned }.Includes(Part("decals", false), projects));
        Assert.True(new AftermarketFilter { Ownership = KitFilter.Unallocated }.Includes(Part("decals", true), projects));
        Assert.Equal("All Parts", AftermarketFilter.OwnershipName(KitFilter.All));
    }

    // MARK: CSV

    [Theory]
    [InlineData("Eduard 3D decals instrument panel", "decals3D")]
    [InlineData("Seat belts STEEL", "seats")]
    [InlineData("F-16C landing gear", "undercarriage")]
    [InlineData("Pitot tube", "airframe")]
    [InlineData("Resin wheels", "wheels")]
    [InlineData("Cockpit set", "interior")]
    [InlineData("Spitfire Mk.IX conversion", "conversion")]
    [InlineData("Something else", null)]
    public void ATypeIsGuessedFromTheTitle(string title, string? type) => Assert.Equal(type, AftermarketKinds.GuessType(title));

    [Theory]
    [InlineData("Resin wheels", "resin")]
    [InlineData("Photo-Etch seat belts", "photoEtch")]
    [InlineData("F-16C PE set", "photoEtch")]
    [InlineData("3D printed exhaust", "printed3D")]
    [InlineData("Brass barrel", "brass")]
    [InlineData("Metal undercarriage", "metal")]
    [InlineData("Peter's seat", null)]
    public void AMaterialIsGuessedFromTheTitle(string title, string? material) => Assert.Equal(material, AftermarketKinds.GuessMaterial(title));

    [Fact]
    public void ABenchBookAftermarketFileReadsBackUnchanged()
    {
        using var library = new TestLibrary();
        using var store = library.OpenStore();
        var project = ProjectService.Create(store, new ProjectDraft { Name = "F-16C" });
        AftermarketService.Create(store, new AftermarketDraft
        {
            ProductName = "Seat, \"ACES II\"", Manufacturer = "Aires", ProductNumber = "4561", Type = "seats", Material = "resin",
            Scale = "1:48", Fits = "Tamiya F-16C", PricePaid = "18.50", Stars = 5, ForSale = true, SalePrice = "20", Notes = "Spare",
        }, project);
        AftermarketService.Create(store, new AftermarketDraft { ProductName = "Stencils", Manufacturer = "Two Bobs", Type = "decals", Owned = false });

        var csv = AftermarketCsvExporter.Csv(store.AllAftermarketItems(), includeNotes: true);
        var lines = csv.Split("\r\n");
        Assert.Equal("BenchBook ID,Brand,Title,Scale,Number,Type,Part Type,Material,Fits,Price,Link,Owned,Status,Rating,For Sale,Sale Price,Notes", lines[0]);
        Assert.EndsWith(",Aires,\"Seat, \"\"ACES II\"\"\",1:48,4561,Aftermarket,Seats,Resin,Tamiya F-16C,18.50,,Yes,BNIB,5,Yes,20.00,Spare", lines[1]);
        Assert.EndsWith(",Two Bobs,Stencils,,,Aftermarket,Decals,,,,,,BNIB,,,,", lines[2]);
        Assert.Equal("BenchBook Aftermarket 2026-12-26.csv", AftermarketCsvExporter.FileName(new DateTime(2026, 12, 26)));

        var again = KitCsvImporter.Import(store, csv);
        Assert.Equal((0, 0, 2, 0), (again.PartsAdded, again.PartsUpdated, again.PartsUnchanged, again.Added));
        Assert.Equal("No Parts Added", again.Title);

        // Into another library, every field comes back.
        using var other = new TestLibrary();
        using var otherStore = other.OpenStore();
        var summary = KitCsvImporter.Import(otherStore, csv);
        Assert.Equal("Added 2 Parts", summary.Title);
        var seat = otherStore.AllAftermarketItems().Single(i => i.Manufacturer == "Aires");
        Assert.Equal(("seats", "resin", "1:48", "Tamiya F-16C", 18.50m, 5, true, 20m, "Spare", (string?)null),
            (seat.Type, seat.Material, seat.Scale, seat.Fits, seat.PricePaid, seat.Rating, seat.ForSale, seat.SalePrice, seat.Notes, seat.ProjectId));
        Assert.False(otherStore.AllAftermarketItems().Single(i => i.Manufacturer == "Two Bobs").Owned);
    }

    [Fact]
    public void UnknownPartTypesAndMaterialsAreReported()
    {
        using var library = new TestLibrary();
        using var store = library.OpenStore();
        var summary = KitCsvImporter.Import(store, """
            BenchBook ID,Brand,Title,Type,Part Type,Material
            ,Eduard,Thing,Aftermarket,Hovercraft,Unobtainium
            ,Eduard,Other thing,Aftermarket,,
            ,Eduard,,Aftermarket,Seats,
            ,Tamiya,F-16C,Static model kits,,
            ,Osprey,A book,Books,,
            """);
        Assert.Contains("Line 2: “Hovercraft” isn't a part type, so it's Other.", summary.Problems);
        Assert.Contains("Line 2: “Unobtainium” isn't a material, so it was left out.", summary.Problems);
        Assert.Contains("Line 4: a part needs a brand and a name.", summary.Problems);
        var parts = store.AllAftermarketItems().ToDictionary(i => i.ProductName);
        Assert.Equal(("other", (string?)null), (parts["Thing"].Type, parts["Thing"].Material));
        // An empty Part Type in a file of parts is a detail set for a new part.
        Assert.Equal("detailSet", parts["Other thing"].Type);
        Assert.Equal((1, 2), (summary.Added, summary.PartsAdded));
        Assert.Contains("Skipped 1 row for things other than kits and aftermarket parts: Books 1.", summary.Lines());
        Assert.Contains("Kits: 1 added, 0 updated, 0 already in your catalogue.", summary.Lines());
    }

    // MARK: Project files

    [Fact]
    public void AProjectFileMatchesPartsLikeKitsAndLeavesOutPricesWithoutPersonalDetails()
    {
        using var library = new TestLibrary();
        string path;
        string partId;
        using (var store = library.OpenStore())
        {
            var project = ProjectService.Create(store, new ProjectDraft { Name = "F-16C" });
            partId = AftermarketService.Create(store, new AftermarketDraft { ProductName = "Seat", Manufacturer = "Aires", PricePaid = "18.50", ForSale = true }, project).Id;
            path = Path.Combine(library.Root, "f16.benchbookproject");
            ProjectExporter.Export(store, library.Location, project.Id, includePersonalDetails: false, path, "1.9.0");

            // The file's part is already in this library, in another project: it stays there.
            var other = ProjectService.Create(store, new ProjectDraft { Name = "Other" });
            AftermarketService.Add(store, [store.AftermarketItem(partId)!], other);
        }

        using (var store = library.OpenStore())
        {
            var file = ProjectFile.Open(path, library.Location);
            Assert.Equal((null, null, false), (file.Records.AftermarketItems[0].PricePaid, file.Records.AftermarketItems[0].SalePrice, file.Records.AftermarketItems[0].ForSale));
            ProjectImportSummary summary;
            try { summary = ProjectImporter.Import(store, library.Location, file, ProjectImportMode.KeepBoth); }
            finally { file.Discard(); }
            Assert.Equal((0, 0), (summary.PartsAdded, summary.PartsMatched));
            Assert.Equal(["Aires Seat"], summary.PartsInOtherProjects);
            Assert.Single(store.AllAftermarketItems());
        }

        // Into an empty library, it's added to the catalogue and the project.
        using var empty = new TestLibrary();
        using var emptyStore = empty.OpenStore();
        var opened = ProjectFile.Open(path, empty.Location);
        try
        {
            var summary = ProjectImporter.Import(emptyStore, empty.Location, opened, ProjectImportMode.Add);
            Assert.Equal(1, summary.PartsAdded);
            Assert.Equal(summary.ProjectId, emptyStore.AllAftermarketItems().Single().ProjectId);
        }
        finally
        {
            opened.Discard();
        }
    }

    [Fact]
    public void TheDeletionMessageFollowsTheSpec()
    {
        using var library = new TestLibrary();
        using var store = library.OpenStore();
        var one = AftermarketService.Create(store, new AftermarketDraft { ProductName = "F-16C seatbelts STEEL", Manufacturer = "Eduard" });
        var two = AftermarketService.Create(store, new AftermarketDraft { ProductName = "Wheels", Manufacturer = "Reskit" });
        var (title, message) = AftermarketService.DeletionMessage([one]);
        Assert.Equal("Delete “Eduard F-16C seatbelts STEEL”?", title);
        Assert.Equal("They're removed from the catalogue and any project using them, with their pictures. This can't be undone.", message);
        Assert.Equal("Delete 2 Parts?", AftermarketService.DeletionMessage([one, two]).Title);
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
