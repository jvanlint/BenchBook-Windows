using BenchBook.Core.Model;

namespace BenchBook.Core.Store;

/// <summary>A project's checklist (#120). Every change counts as work on the project.</summary>
public sealed partial class LibraryStore
{
    public List<ChecklistItem> ChecklistItems(string projectId) =>
        ChecklistTable.ReadWhere(_connection, "projectId = $id", ("$id", projectId));

    /// <summary>How many items each project still has to do, for the Checklist button.</summary>
    public int OpenChecklistCount(string projectId)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM checklist_items WHERE projectId = $id AND done = 0";
        command.Parameters.AddWithValue("$id", projectId);
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    public void InsertChecklistItem(ChecklistItem item) => RunInTransaction(t =>
    {
        ChecklistTable.InsertAll(_connection, t, [item]);
        TouchProjects(t, [item.ProjectId]);
    });

    /// <summary>Writes the items, and dates their project. False if any no longer exists.</summary>
    public bool UpdateChecklistItems(IReadOnlyCollection<ChecklistItem> items)
    {
        if (items.Count == 0) return true;
        var found = true;
        RunInTransaction(t =>
        {
            foreach (var item in items) found &= ChecklistTable.Update(_connection, item, t);
            TouchProjects(t, items.Select(i => i.ProjectId).Distinct(Ids.Comparer).ToList());
        });
        return found;
    }

    public void DeleteChecklistItems(IReadOnlyCollection<ChecklistItem> items) => RunInTransaction(t =>
    {
        foreach (var item in items) Run("DELETE FROM checklist_items WHERE id = $id", t, ("$id", item.Id));
        TouchProjects(t, items.Select(i => i.ProjectId).Distinct(Ids.Comparer).ToList());
    });
}
