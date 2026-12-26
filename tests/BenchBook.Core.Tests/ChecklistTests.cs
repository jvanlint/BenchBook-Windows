using BenchBook.Core.Model;
using BenchBook.Core.Projects;
using BenchBook.Core.Store;

namespace BenchBook.Core.Tests;

/// <summary>A project's checklist (#120, ChecklistServiceTests.swift on the Mac).</summary>
public sealed class ChecklistTests : IDisposable
{
    private readonly TestLibrary _library = new();
    private readonly LibraryStore _store;
    private readonly Project _project;

    public ChecklistTests()
    {
        _store = _library.OpenStore();
        _project = ProjectService.Create(_store, new ProjectDraft { Name = "F-16" });
    }

    public void Dispose()
    {
        _store.Dispose();
        _library.Dispose();
    }

    private List<ChecklistItem> Items => Checklist.Of(_store, _project.Id);
    private List<string> Texts => Items.Select(i => i.Text).ToList();

    private List<ChecklistItem> Add(params string[] texts) =>
        texts.Select(t => Checklist.Add(_store, _project.Id, t)).OfType<ChecklistItem>().ToList();

    [Fact]
    public void ItemsAreAddedAtTheEndAsOneTrimmedLine()
    {
        Add("  Research paint ", "Check\naftermarket", "   ");
        Assert.Equal(["Research paint", "Check aftermarket"], Texts);
        Assert.Equal([0, 1], Items.Select(i => i.SortIndex));
        var item = Checklist.Add(_store, _project.Id, new string('x', 600))!;
        Assert.Equal(Checklist.MaximumLength, item.Text.Length);
        Checklist.SetDone(_store, item, true);
        Assert.Equal("1 of 3 done", Checklist.Progress(Items));
    }

    [Fact]
    public void TickingAndEditingCountAsWorkOnTheProject()
    {
        var item = Add("Research paint")[0];
        var old = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var project = _store.Project(_project.Id)!;
        project.UpdatedAt = old;
        _store.UpdateProject(project);
        Checklist.SetDone(_store, item, true);
        Assert.True(Items[0].Done);
        Assert.Equal(0, _store.OpenChecklistCount(_project.Id));
        Assert.True(_store.Project(_project.Id)!.UpdatedAt > old);
        Checklist.SetText(_store, item, " Research XF-1 ");
        Assert.Equal("Research XF-1", Items[0].Text);
    }

    [Fact]
    public void ClearingAnItemsTextDeletesIt()
    {
        var item = Add("Research paint")[0];
        Checklist.SetText(_store, item, "  ");
        Assert.Empty(Items);
    }

    [Fact]
    public void MovingRenumbersTheList()
    {
        Add("A", "B", "C", "D");
        // Drag A to after C, as a list does: A's offset to before D's.
        Checklist.Move(_store, _project.Id, [0], 3, Items);
        Assert.Equal(["B", "C", "A", "D"], Texts);
        Assert.Equal([0, 1, 2, 3], Items.Select(i => i.SortIndex));
        Checklist.Move(_store, _project.Id, [3], 0, Items);
        Assert.Equal(["D", "B", "C", "A"], Texts);
    }

    [Fact]
    public void MovingWithTickedItemsHiddenKeepsThemInPlace()
    {
        var items = Add("A", "B", "C", "D");
        Checklist.SetDone(_store, items[1], true);
        var shown = Items.Where(i => !i.Done).ToList(); // A, C, D
        // Drag D to the top of what's shown.
        Checklist.Move(_store, _project.Id, [2], 0, shown);
        Assert.Equal(["D", "B", "A", "C"], Texts);
    }

    [Fact]
    public void DeletingTheProjectDeletesItsChecklist()
    {
        Add("A", "B");
        ProjectService.Delete(_store, _library.Location, _store.Project(_project.Id)!);
        Assert.Empty(_store.ReadSnapshot().ChecklistItems);
    }

    [Fact]
    public void SearchFindsItemsInListOrderUnderTheirProject()
    {
        Add("Research paint", "Check aftermarket seats", "Order paint");
        var results = new Search.LibrarySearch(_store).Search(new Search.SearchQuery("paint"));
        var group = Assert.Single(results.ReferenceGroups);
        Assert.Equal(["Research paint", "Order paint"], group.Checklist.Select(i => i.Text));
        Assert.Equal(2, results.ChecklistCount);
        // Checklist items have no tags.
        Assert.Equal(0, new Search.LibrarySearch(_store).Search(new Search.SearchQuery("paint", ["wip"])).ChecklistCount);
    }
}
