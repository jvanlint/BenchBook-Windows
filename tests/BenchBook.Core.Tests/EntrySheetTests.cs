using BenchBook.Core.Backup;
using BenchBook.Core.BuildPhotos;
using BenchBook.Core.Capture;
using BenchBook.Core.EntrySheets;
using BenchBook.Core.Model;
using BenchBook.Core.Projects;

namespace BenchBook.Core.Tests;

/// <summary>Competition entry sheets, schema 8.0.0 (#11; behaviour.md, "Competition entry sheet").</summary>
public class EntrySheetTests
{
    private static Reference Image(LibrarySnapshot sample) => sample.References.First(r => r.Kind == ReferenceKind.Image);

    [Fact]
    public void StartingASheetUpdatesTheProjectAndHasTheMacsDefaults()
    {
        using var library = new TestLibrary();
        var sample = Sample.Install(library);
        var projectId = sample.Projects[0].Id;
        using var store = library.OpenStore();

        var sheet = EntrySheetService.Start(store, projectId);
        Assert.Equal((EntrySheetClass.Open, false, true, true), (sheet.EntryClass, sheet.BuiltOutOfBox, sheet.ShowsProjectPhoto, sheet.MentionsInstructions));
        Assert.Null(sheet.WorkDone);
        Assert.True(store.Project(projectId)!.UpdatedAt > Sample.Date);
        // Starting again gives the same sheet.
        Assert.Equal(sheet.Id, EntrySheetService.Start(store, projectId).Id);
        Assert.Single(store.ReadSnapshot().EntrySheets);
    }

    [Fact]
    public void AddingPicturesStartsTheSheetAndSkipsWhatItCantShow()
    {
        using var library = new TestLibrary();
        var sample = Sample.Install(library);
        var projectId = sample.Projects[0].Id;
        using var store = library.OpenStore();

        Assert.Equal(1, EntrySheetService.AddBuildPhotos(store, projectId, sample.BuildPhotos));
        Assert.Equal(0, EntrySheetService.AddBuildPhotos(store, projectId, sample.BuildPhotos)); // already on it
        // Only images: the PDF, video and unknown kinds are skipped.
        Assert.Equal(1, EntrySheetService.AddReferences(store, projectId, sample.References));

        var sheet = store.EntrySheet(projectId)!;
        var items = store.EntrySheetItems(sheet.Id);
        Assert.Equal(2, items.Count);
        var photo = items.Single(i => i.BuildPhotoId is not null);
        var image = items.Single(i => i.ReferenceId is not null);
        Assert.Equal((0, 0), (photo.Position, image.Position));
        Assert.Equal(BuildPhotoText.Caption(sample.BuildPhotos[0]), photo.Caption);
        Assert.Equal(Image(sample).Note, image.Caption);
    }

    [Fact]
    public void PicturesFromAnotherProjectArentAdded()
    {
        using var library = new TestLibrary();
        var sample = Sample.Install(library);
        using var store = library.OpenStore();
        var other = ProjectService.Create(store, new ProjectDraft { Name = "Other" }, []);
        Assert.Equal(0, EntrySheetService.AddBuildPhotos(store, other.Id, sample.BuildPhotos));
        Assert.Equal(0, EntrySheetService.AddReferences(store, other.Id, sample.References));
    }

    [Fact]
    public void DeletingAPictureTakesItOffAndDeletingTheProjectDeletesTheSheet()
    {
        using var library = new TestLibrary();
        var sample = Sample.Install(library);
        var project = sample.Projects[0];
        using var store = library.OpenStore();
        EntrySheetService.AddBuildPhotos(store, project.Id, sample.BuildPhotos);
        EntrySheetService.AddReferences(store, project.Id, sample.References);

        ReferenceService.Delete(store, library.Location, [Image(sample).Id]);
        Assert.Single(store.ReadSnapshot().EntrySheetItems);
        BuildPhotoService.Delete(store, library.Location, [sample.BuildPhotos[0].Id]);
        Assert.Empty(store.ReadSnapshot().EntrySheetItems);
        Assert.NotNull(store.EntrySheet(project.Id));

        ProjectService.Delete(store, library.Location, store.Project(project.Id)!);
        Assert.Empty(store.ReadSnapshot().EntrySheets);
    }

    [Fact]
    public void MovingAReferenceTakesItOffTheSheet()
    {
        using var library = new TestLibrary();
        var sample = Sample.Install(library);
        using var store = library.OpenStore();
        EntrySheetService.AddReferences(store, sample.Projects[0].Id, sample.References);
        var other = ProjectService.Create(store, new ProjectDraft { Name = "Other" }, []);
        ReferenceTransfer.Transfer(store, library.Location, [Image(sample).Id], other.Id, TransferMode.Move);
        Assert.Empty(store.ReadSnapshot().EntrySheetItems);
    }

    [Fact]
    public void AnEmptiedWorkDoneListStaysEmptyAndOtherTextGoesMissing()
    {
        using var library = new TestLibrary();
        var sample = Sample.Install(library);
        using var store = library.OpenStore();
        var sheet = EntrySheetService.Start(store, sample.Projects[0].Id);
        sheet.WorkDone = "";
        sheet.Category = "";
        sheet.EntrantName = "Sam";
        sheet.EntryClass = "fromTheFuture";
        Assert.True(EntrySheetService.Save(store, sheet, []));

        var stored = store.EntrySheet(sample.Projects[0].Id)!;
        Assert.Equal("", stored.WorkDone);
        Assert.Null(stored.Category);
        Assert.Equal("fromTheFuture", stored.EntryClass); // unknown classes are kept
        Assert.Equal("Open", EntrySheetRules.ClassName(stored.EntryClass));

        // And through a backup.
        var backup = Path.Combine(library.Root, "b.benchbookbackup");
        BackupWriter.BackUp(store, library.Location, backup, "1.7.0");
        using var to = new TestLibrary();
        var prepared = LibraryRestore.Prepare(backup, to.Location);
        LibraryRestore.Schedule(to.Location, prepared.Manifest, processId: 0);
        LibraryRestore.FinishPending(to.Location, _ => true);
        using var restored = to.OpenStore();
        Assert.Equal("", restored.EntrySheet(sample.Projects[0].Id)!.WorkDone);
    }

    [Fact]
    public void ReorderingRenumbersFromZero()
    {
        using var library = new TestLibrary();
        var sample = Sample.Install(library);
        var projectId = sample.Projects[0].Id;
        using var store = library.OpenStore();
        var second = BuildPhotoForTest(store, library, sample);
        EntrySheetService.AddBuildPhotos(store, projectId, [sample.BuildPhotos[0], second]);
        var sheet = store.EntrySheet(projectId)!;
        var section = EntrySheetRules.InOrder(store.EntrySheetItems(sheet.Id));
        section.Reverse();
        EntrySheetService.Reorder(store, sheet, section);
        var after = EntrySheetRules.InOrder(store.EntrySheetItems(sheet.Id));
        Assert.Equal(second.Id, after[0].BuildPhotoId);
        Assert.Equal([0, 1], after.Select(i => i.Position));
    }

    [Fact]
    public void TheEntrantsNameTravelsOnlyWithPersonalDetails()
    {
        using var from = new TestLibrary();
        var sample = Sample.Install(from);
        var projectId = sample.Projects[0].Id;
        using (var store = from.OpenStore())
        {
            var sheet = EntrySheetService.Start(store, projectId);
            sheet.EntrantName = "Sam Sample";
            EntrySheetService.Save(store, sheet, []);
            EntrySheetService.AddBuildPhotos(store, projectId, sample.BuildPhotos);
            EntrySheetService.AddReferences(store, projectId, sample.References);
        }

        foreach (var personal in new[] { false, true })
        {
            var path = Path.Combine(from.Root, $"{personal}.benchbookproject");
            using (var store = from.OpenStore()) ProjectExporter.Export(store, from.Location, projectId, personal, path, "1.7.0");
            using var to = new TestLibrary();
            var file = ProjectFile.Open(path, to.Location);
            try
            {
                Assert.Equal(personal ? "Sam Sample" : null, file.Records.EntrySheets.Single().EntrantName);
                Assert.Equal(2, file.Records.EntrySheetItems.Count);
                using var store = to.OpenStore();
                ProjectImporter.Import(store, to.Location, file, ProjectImportMode.Add);
                var imported = store.ReadSnapshot();
                Assert.Equal(2, imported.EntrySheetItems.Count);
                Assert.Equal(personal ? "Sam Sample" : null, imported.EntrySheets.Single().EntrantName);
            }
            finally
            {
                file.Discard();
            }
        }
    }

    [Fact]
    public void KeepBothGivesTheCopyItsOwnSheet()
    {
        using var library = new TestLibrary();
        var sample = Sample.Install(library);
        var projectId = sample.Projects[0].Id;
        using (var store = library.OpenStore()) EntrySheetService.AddBuildPhotos(store, projectId, sample.BuildPhotos);
        var path = Path.Combine(library.Root, "p.benchbookproject");
        using (var store = library.OpenStore()) ProjectExporter.Export(store, library.Location, projectId, true, path, "1.7.0");
        var file = ProjectFile.Open(path, library.Location);
        try
        {
            using var store = library.OpenStore();
            ProjectImporter.Import(store, library.Location, file, ProjectImportMode.KeepBoth);
            var snapshot = store.ReadSnapshot();
            Assert.Equal(2, snapshot.EntrySheets.Count);
            Assert.Equal(2, snapshot.EntrySheetItems.Count);
            Assert.Empty(snapshot.FindProblems());
        }
        finally
        {
            file.Discard();
        }
    }

    [Fact]
    public void AProjectFileWithTwoSheetsIsRefused()
    {
        var records = new LibrarySnapshot();
        var project = new Project { Id = Ids.New(), CreatedAt = Sample.Date, UpdatedAt = Sample.Date, Name = "P", Subject = "" };
        records.Projects.Add(project);
        records.EntrySheets.Add(EntrySheetService.NewSheet(project.Id, Sample.Date));
        Assert.True(ProjectFile.IsComplete(records, new HashSet<string>()));
        records.EntrySheets.Add(EntrySheetService.NewSheet(project.Id, Sample.Date));
        Assert.False(ProjectFile.IsComplete(records, new HashSet<string>()));
    }

    [Fact]
    public void AnItemMustShowExactlyOnePicture()
    {
        var records = new LibrarySnapshot();
        var project = new Project { Id = Ids.New(), CreatedAt = Sample.Date, UpdatedAt = Sample.Date, Name = "P", Subject = "" };
        records.Projects.Add(project);
        var sheet = EntrySheetService.NewSheet(project.Id, Sample.Date);
        records.EntrySheets.Add(sheet);
        records.EntrySheetItems.Add(new EntrySheetItem { Id = Ids.New(), CreatedAt = Sample.Date, UpdatedAt = Sample.Date, EntrySheetId = sheet.Id, Position = 0 });
        Assert.Contains(records.FindProblems(), p => p.Contains("one build photo or one reference"));
    }

    [Fact]
    public void TheWorkDoneListIsMadeFromThePartsInUse()
    {
        AftermarketItem Part(string name, string status, string type, string? material = null, string? number = null, string manufacturer = "Eduard", bool owned = true) => new()
        {
            Id = Ids.New(), CreatedAt = Sample.Date, UpdatedAt = Sample.Date, ProjectId = "P",
            ProductName = name, Manufacturer = manufacturer, ProductNumber = number, Type = type, Material = material, Status = status, Owned = owned,
        };
        Kit KitNamed(string name, int minutes) => new()
        {
            Id = Ids.New(), CreatedAt = Sample.Date.AddMinutes(minutes), UpdatedAt = Sample.Date, Brand = "Tamiya", Name = name, Scale = "1:48",
            Owned = true, Status = KitStatus.Wip, ForSale = false,
        };
        var parts = new[]
        {
            // Owned parts that are WIP or Built, by name (#119).
            Part("Cockpit set", "wip", "interior", "photoEtch", "FE1234"),
            Part("Wheels", "built", "wheels", "resin"),
            Part("Pitot", "wip", "other", "brass", manufacturer: ""),
            Part("Decals", "wip", "decals", owned: false),
            Part("Masks", "bnib", "masks"),
            Part("Thing", "wip", "other"),
        };
        Assert.Equal(
            "• Eduard Cockpit set (FE1234) · Cockpit and interior, Photo-etch\n" +
            "• Pitot · Brass\n" +
            "• Eduard Thing\n" +
            "• Eduard Wheels · Wheels, Resin",
            EntrySheetRules.SuggestedWorkDone([KitNamed("Mosquito", 0)], parts));
        Assert.StartsWith(
            "• Parts from Tamiya 1:48 Mosquito\n• Parts from Tamiya 1:48 Spitfire\n• Eduard Cockpit",
            EntrySheetRules.SuggestedWorkDone([KitNamed("Spitfire", 5), KitNamed("Mosquito", 0)], parts));
        Assert.Equal("", EntrySheetRules.SuggestedWorkDone([], []));
    }

    [Fact]
    public void ThePrintedSheetHasTheProjectsKitsPicturesAndNotes()
    {
        using var library = new TestLibrary();
        var sample = Sample.Install(library);
        var project = sample.Projects[0];
        using var store = library.OpenStore();
        EntrySheetService.AddBuildPhotos(store, project.Id, sample.BuildPhotos);
        EntrySheetService.AddReferences(store, project.Id, sample.References);
        store.SetProjectPhoto(project.Id, sample.BuildPhotos[0].Id);
        var sheet = store.EntrySheet(project.Id)!;
        sheet.Category = " A12 ";
        sheet.EntrantName = "";
        EntrySheetService.Save(store, sheet, []);

        var content = EntrySheetContent.Make(store, library.Location, project.Id)!;
        Assert.Equal(project.Name, content.ModelName); // Blank uses the project's name.
        var kit = Assert.Single(content.Kits); // Only this project's kits.
        Assert.Equal(new EntrySheetContent.KitDetails("Tamiya", "F-16CJ Fighting Falcon", "1:48", "61098"), kit);
        Assert.Equal(("Open", "A12", ""), (content.EntryClass, content.Category, content.EntrantName));
        Assert.Equal($"{project.Name} · A12", content.FooterName);

        Assert.NotNull(content.CoverPhoto);
        Assert.Empty(content.CoverPhoto.Notes); // The cover's notes aren't drawn.
        var photo = Assert.Single(content.BuildPhotos);
        Assert.Equal("Gear bay painted", photo.Caption);
        Assert.Equal(new EntrySheetContent.Note(0.4, 0.5, 0.2, 0.1, 1, "Brake lines"), Assert.Single(photo.Notes));
        Assert.True(File.Exists(photo.FilePath));
        var reference = Assert.Single(content.References);
        Assert.Equal(1, Assert.Single(reference.Notes).Number);

        sheet.ShowsProjectPhoto = false;
        EntrySheetService.Save(store, sheet, []);
        Assert.Null(EntrySheetContent.Make(store, library.Location, project.Id)!.CoverPhoto);
    }

    [Fact]
    public void ThePdfIsNamedAfterTheProject() =>
        Assert.Equal("F-16C Viper Entry Sheet.pdf", EntrySheetRules.SuggestedFileName("F-16C Viper"));

    private static BuildPhoto BuildPhotoForTest(Store.LibraryStore store, TestLibrary library, LibrarySnapshot sample)
    {
        var asset = new Asset
        {
            Id = Ids.New(), CreatedAt = Sample.Date, UpdatedAt = Sample.Date, OriginalRelativePath = $"Originals/{Ids.New()}.jpg",
            MimeType = "image/jpeg", ByteCount = Sample.JpegBytes.Length, Sha256 = new string('a', 64),
        };
        library.WriteOriginal(asset, Sample.JpegBytes);
        var photo = new BuildPhoto
        {
            Id = Ids.New(), CreatedAt = Sample.Date.AddMinutes(1), UpdatedAt = Sample.Date, ProjectId = sample.Projects[0].Id,
            AssetId = asset.Id, TakenAt = Sample.Date, Stage = BuildPhotoStage.Wip,
        };
        store.InsertSnapshot(new LibrarySnapshot { Assets = [asset], BuildPhotos = [photo] });
        return photo;
    }
}
