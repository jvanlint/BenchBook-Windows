using BenchBook.Core.Backup;
using BenchBook.Core.Capture;
using BenchBook.Core.Model;
using BenchBook.Core.Store;

namespace BenchBook.Core.Tests;

/// <summary>An image reference as the project photo (behaviour.md, "Build photos"; library-format.md, projects).</summary>
public class ProjectPhotoTests
{
    private static (LibrarySnapshot Sample, Project Project, Reference Image, Reference Pdf) Setup(TestLibrary library)
    {
        var sample = Sample.Install(library);
        var project = sample.Projects[0];
        var image = sample.References.First(r => r.Kind == ReferenceKind.Image && r.AssetId is not null);
        var pdf = sample.References.First(r => r.Kind == ReferenceKind.Pdf);
        return (sample, project, image, pdf);
    }

    [Fact]
    public void AnImageReferenceCanBeTheProjectPhoto()
    {
        using var library = new TestLibrary();
        var (_, project, image, pdf) = Setup(library);
        using var store = library.OpenStore();

        store.SetProjectPhoto(project.Id, image.Id);
        var photo = store.ProjectPhoto(project.Id);
        Assert.NotNull(photo);
        Assert.Null(photo.Photo);
        Assert.Equal(image.Id, photo.Reference!.Reference.Id);
        Assert.Equal(image.AssetId, photo.Asset!.Id);

        // Anything else shows no photo.
        store.SetProjectPhoto(project.Id, pdf.Id);
        Assert.Null(store.ProjectPhoto(project.Id));
        Assert.False(ProjectPhotoEntry.CanBe(pdf));
    }

    [Fact]
    public void DeletingOrMovingItClearsIt()
    {
        using var library = new TestLibrary();
        var (_, project, image, _) = Setup(library);
        using var store = library.OpenStore();
        var other = new Project { Id = Ids.New(), CreatedAt = Sample.Date, UpdatedAt = Sample.Date, Name = "Other", Subject = "" };
        store.InsertSnapshot(new LibrarySnapshot { Projects = [other] });

        store.SetProjectPhoto(project.Id, image.Id);
        ReferenceTransfer.Transfer(store, library.Location, [image.Id], other.Id, TransferMode.Move);
        Assert.Null(store.Project(project.Id)!.ProjectPhotoId);
        Assert.Null(store.Project(other.Id)!.ProjectPhotoId);

        store.SetProjectPhoto(other.Id, image.Id);
        Assert.NotNull(store.ProjectPhoto(other.Id));
        store.DeleteReferences([image.Id]);
        Assert.Null(store.Project(other.Id)!.ProjectPhotoId);
    }

    [Fact]
    public void ACopyIsntTheProjectPhoto()
    {
        using var library = new TestLibrary();
        var (_, project, image, _) = Setup(library);
        using var store = library.OpenStore();
        var other = new Project { Id = Ids.New(), CreatedAt = Sample.Date, UpdatedAt = Sample.Date, Name = "Other", Subject = "" };
        store.InsertSnapshot(new LibrarySnapshot { Projects = [other] });

        store.SetProjectPhoto(project.Id, image.Id);
        ReferenceTransfer.Transfer(store, library.Location, [image.Id], other.Id, TransferMode.Copy);
        Assert.Equal(image.Id, store.Project(project.Id)!.ProjectPhotoId);
        Assert.Null(store.Project(other.Id)!.ProjectPhotoId);
    }

    [Fact]
    public void AProjectFileCarriesItBothWays()
    {
        using var from = new TestLibrary();
        var (_, project, image, _) = Setup(from);
        var path = Path.Combine(from.Root, "photo.benchbookproject");
        using (var store = from.OpenStore())
        {
            store.SetProjectPhoto(project.Id, image.Id);
            ProjectExporter.Export(store, from.Location, project.Id, false, path, "1.7.5");
        }

        using var to = new TestLibrary();
        var file = ProjectFile.Open(path, to.Location);
        try
        {
            Assert.Equal(image.Id, file.Project.ProjectPhotoId);
            using var store = to.OpenStore();
            ProjectImporter.Import(store, to.Location, file, ProjectImportMode.Add);
            Assert.Equal(image.Id, store.ProjectPhoto(project.Id)?.Reference?.Reference.Id);
        }
        finally
        {
            file.Discard();
        }

        // Keep Both gives the copy its own references, and its photo is the copy's.
        var again = ProjectFile.Open(path, to.Location);
        try
        {
            using var store = to.OpenStore();
            var copy = ProjectImporter.Import(store, to.Location, again, ProjectImportMode.KeepBoth);
            var photo = store.ProjectPhoto(copy.ProjectId)?.Reference;
            Assert.NotNull(photo);
            Assert.NotEqual(image.Id, photo.Reference.Id);
            Assert.Equal(copy.ProjectId, photo.Reference.ProjectId);
        }
        finally
        {
            again.Discard();
        }
    }

    [Fact]
    public void AProjectFileLeavesOutAPhotoThatCantBeOne()
    {
        using var from = new TestLibrary();
        var (_, project, _, pdf) = Setup(from);
        var path = Path.Combine(from.Root, "pdf.benchbookproject");
        using (var store = from.OpenStore())
        {
            store.SetProjectPhoto(project.Id, pdf.Id);
            ProjectExporter.Export(store, from.Location, project.Id, false, path, "1.7.5");
        }
        using var to = new TestLibrary();
        var file = ProjectFile.Open(path, to.Location);
        try
        {
            Assert.Null(file.Project.ProjectPhotoId);
        }
        finally
        {
            file.Discard();
        }
    }
}
