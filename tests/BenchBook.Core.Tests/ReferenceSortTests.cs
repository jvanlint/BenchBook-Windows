using BenchBook.Core.Capture;
using BenchBook.Core.Model;
using BenchBook.Core.Projects;
using BenchBook.Core.Store;

namespace BenchBook.Core.Tests;

/// <summary>Sorting references by name, date added or a custom order (#116, ReferenceSortTests.swift on the Mac).</summary>
public sealed class ReferenceSortTests : IDisposable
{
    private readonly TestLibrary _library = new();
    private readonly LibraryStore _store;
    private readonly Project _project;
    private readonly List<string> _refs;

    /// <summary>Four notes, added a day apart: "Decal 10", "decal 2", "Canopy", "Wheels".</summary>
    public ReferenceSortTests()
    {
        _store = _library.OpenStore();
        _project = ProjectService.Create(_store, new ProjectDraft { Name = "F-16" });
        var start = new DateTimeOffset(2027, 1, 15, 8, 0, 0, TimeSpan.Zero);
        _refs = new[] { "Decal 10", "decal 2", "Canopy", "Wheels" }.Select((title, index) =>
        {
            var note = ReferenceService.CreateNote(_store, _project.Id, title, "x", "");
            note.CapturedAt = start.AddDays(index);
            _store.UpdateReference(note, userEdit: false);
            return note.Id;
        }).ToList();
    }

    public void Dispose()
    {
        _store.Dispose();
        _library.Dispose();
    }

    private Project Stored => _store.Project(_project.Id)!;

    private List<string> Titles(string sort, bool ascending) =>
        ReferenceOrder.Sorted(_store.ProjectReferences(_project.Id), sort, ascending).Select(ReferenceText.FallbackTitle).ToList();

    private void Place(int reference, int index) => _store.ArrangeReferences(_project.Id, new Dictionary<string, int> { [_refs[reference]] = index });

    [Fact]
    public void NewProjectsSortByDateAddedNewestFirst()
    {
        Assert.Equal(ReferenceSort.DateAdded, ReferenceSort.Of(Stored));
        Assert.False(ReferenceSort.IsAscending(Stored));
        Assert.Equal(["Wheels", "Canopy", "decal 2", "Decal 10"], Titles(ReferenceSort.DateAdded, false));
        Assert.Equal(["Decal 10", "decal 2", "Canopy", "Wheels"], Titles(ReferenceSort.DateAdded, true));
    }

    [Fact]
    public void NamesSortAsExplorerDoes()
    {
        Assert.Equal(["Canopy", "decal 2", "Decal 10", "Wheels"], Titles(ReferenceSort.Name, true));
        Assert.Equal(["Wheels", "Decal 10", "decal 2", "Canopy"], Titles(ReferenceSort.Name, false));
    }

    [Fact]
    public void UnplacedReferencesFollowThePlacedOnesOldestFirst()
    {
        Place(3, 0);
        Place(1, 1);
        Assert.Equal(["Wheels", "decal 2", "Decal 10", "Canopy"], Titles(ReferenceSort.Custom, false));
    }

    [Fact]
    public void TheViewersFollowTheProjectsSort()
    {
        List<string> InProject() => ReferenceOrder.InProject(_store, _project.Id).Select(ReferenceText.FallbackTitle).ToList();
        Assert.Equal(["Wheels", "Canopy", "decal 2", "Decal 10"], InProject());
        ProjectService.SetReferenceSort(_store, Stored, ReferenceSort.Name);
        Assert.Equal(["Canopy", "decal 2", "Decal 10", "Wheels"], InProject());
        ProjectService.SetReferencesAscending(_store, Stored, false);
        Assert.Equal(["Wheels", "Decal 10", "decal 2", "Canopy"], InProject());
        Place(3, 0);
        Place(0, 1);
        Assert.Equal(ReferenceSort.Custom, ReferenceSort.Of(Stored));
        Assert.Equal(["Wheels", "Decal 10"], InProject().Take(2));
    }

    [Fact]
    public void ChoosingASortStartsInItsOwnDirection()
    {
        var project = Stored;
        var updated = project.UpdatedAt;
        ProjectService.SetReferenceSort(_store, project, ReferenceSort.Name);
        Assert.Equal(("name", (bool?)null), (Stored.ReferenceSort, Stored.ReferenceSortAscending));
        Assert.True(ReferenceSort.IsAscending(Stored));
        ProjectService.SetReferencesAscending(_store, project, false);
        Assert.False(Stored.ReferenceSortAscending);
        // Choosing the same sort again keeps its direction.
        ProjectService.SetReferenceSort(_store, project, ReferenceSort.Name);
        Assert.False(ReferenceSort.IsAscending(Stored));
        ProjectService.SetReferenceSort(_store, project, ReferenceSort.DateAdded);
        Assert.Equal(((string?)null, (bool?)null), (Stored.ReferenceSort, Stored.ReferenceSortAscending));
        // Arranging isn't work on the build.
        Assert.Equal(updated, Stored.UpdatedAt);
    }

    [Fact]
    public void ArrangingNumbersEveryReferenceAndSortsByCustom()
    {
        var updated = Stored.UpdatedAt;
        ProjectService.ArrangeReferences(_store, Stored, [_refs[2], _refs[0]]);
        Assert.Equal(ReferenceSort.Custom, ReferenceSort.Of(Stored));
        // The two left out follow in their old custom order: oldest added first.
        Assert.Equal(["Canopy", "Decal 10", "decal 2", "Wheels"], Titles(ReferenceSort.Custom, true));
        Assert.Equal([1, 2, 0, 3], _refs.Select(id => _store.ReferenceEntries([id])[0].Reference.SortIndex));
        Assert.Equal(updated, Stored.UpdatedAt);
    }

    [Fact]
    public void EditingAReferenceOrProjectKeepsTheOrder()
    {
        // A copy read before rearranging doesn't put back the old places or sort.
        var note = _store.ReferenceEntries([_refs[0]])[0].Reference;
        var project = Stored;
        ProjectService.ArrangeReferences(_store, project, [_refs[3], _refs[0]]);
        note.Title = "Decal sheet";
        _store.UpdateReference(note);
        ProjectService.Update(_store, Stored, ProjectDraft.From(Stored) with { Subject = "Viper" });
        _store.UpdateProject(project);
        Assert.Equal(1, _store.ReferenceEntries([_refs[0]])[0].Reference.SortIndex);
        Assert.Equal(ReferenceSort.Custom, Stored.ReferenceSort);
    }

    [Fact]
    public void MovedTilesLandBesideTheTarget()
    {
        string[] order = ["a", "b", "c", "d", "e"];
        Assert.Equal(["b", "c", "a", "d", "e"], ReferenceOrder.Moving(["a"], "c", after: true, order));
        Assert.Equal(["b", "d", "a", "c", "e"], ReferenceOrder.Moving(["d", "b"], "a", after: false, order));
        // Dropped on itself, or where it already is: nothing changes.
        Assert.Null(ReferenceOrder.Moving(["b"], "b", after: false, order));
        Assert.Null(ReferenceOrder.Moving(["b"], "c", after: false, order));
        // While filtered, hidden c stays put between the visible ones.
        Assert.Equal(["a", "b", "e", "c", "d"], ReferenceOrder.Moving(["e"], "b", after: true, order));
    }

    [Fact]
    public void MoveToStartAndEndUseTheVisibleTiles()
    {
        string[] order = ["a", "b", "c", "d"];
        Assert.Equal(["c", "a", "b", "d"], ReferenceOrder.Moving(["c"], toEnd: false, order, order));
        Assert.Equal(["b", "c", "d", "a"], ReferenceOrder.Moving(["a"], toEnd: true, order, order));
        // Filtered to b and d: Move to Start puts d before b, after hidden a.
        Assert.Equal(["a", "d", "b", "c"], ReferenceOrder.Moving(["d"], toEnd: false, ["b", "d"], order));
        Assert.Null(ReferenceOrder.Moving(["a", "b", "c", "d"], toEnd: true, order, order));
    }

    [Fact]
    public void AMovedReferenceJoinsTheEndOfItsNewProject()
    {
        Place(0, 0);
        var other = ProjectService.Create(_store, new ProjectDraft { Name = "Spitfire" });
        ReferenceTransfer.Transfer(_store, _library.Location, [_refs[0]], other.Id, TransferMode.Move);
        Assert.Null(_store.ReferenceEntries([_refs[0]])[0].Reference.SortIndex);
    }
}
