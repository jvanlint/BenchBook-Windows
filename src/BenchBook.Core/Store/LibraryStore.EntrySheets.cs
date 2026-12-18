using BenchBook.Core.Model;
using Microsoft.Data.Sqlite;

namespace BenchBook.Core.Store;

/// <summary>
/// Competition entry sheets, schema 8.0.0 (#11). Every change to a sheet or
/// its pictures marks its project as updated, as any edit to a project does.
/// </summary>
public sealed partial class LibraryStore
{
    /// <summary>The project's entry sheet, if it has one.</summary>
    public EntrySheet? EntrySheet(string projectId) =>
        EntrySheetsTable.ReadWhere(_connection, "projectId = $id", ("$id", projectId)).FirstOrDefault();

    /// <summary>The sheet's pictures, in no particular order.</summary>
    public List<EntrySheetItem> EntrySheetItems(string sheetId) =>
        EntrySheetItemsTable.ReadWhere(_connection, "entrySheetId = $id", ("$id", sheetId));

    /// <summary>The ids of projects that have an entry sheet.</summary>
    public HashSet<string> ProjectsWithEntrySheets() => Strings("SELECT projectId FROM entry_sheets");

    /// <summary>
    /// Adds a sheet and any pictures, or the pictures alone when the sheet is
    /// already stored. One save.
    /// </summary>
    public void InsertEntrySheet(EntrySheet? sheet, IReadOnlyCollection<EntrySheetItem> items, string projectId) => RunInTransaction(t =>
    {
        if (sheet is not null) EntrySheetsTable.InsertAll(_connection, t, [sheet]);
        EntrySheetItemsTable.InsertAll(_connection, t, items);
        TouchProjects(t, [projectId]);
    });

    /// <summary>Writes the sheet's fields, and any pictures' captions and positions. False if the sheet is gone.</summary>
    public bool UpdateEntrySheet(EntrySheet sheet, IReadOnlyCollection<EntrySheetItem> items)
    {
        var updated = false;
        RunInTransaction(t =>
        {
            updated = EntrySheetsTable.Update(_connection, sheet, t);
            if (!updated) return;
            foreach (var item in items) EntrySheetItemsTable.Update(_connection, item, t);
            TouchProjects(t, [sheet.ProjectId]);
        });
        return updated;
    }

    /// <summary>Takes pictures off a sheet.</summary>
    public void DeleteEntrySheetItems(IReadOnlyCollection<string> itemIds, string projectId) => RunInTransaction(t =>
    {
        foreach (var id in itemIds) Run("DELETE FROM entry_sheet_items WHERE id = $id", t, ("$id", id));
        TouchProjects(t, [projectId]);
    });

    /// <summary>
    /// A sheet shows only its own project's pictures, so a reference moved to
    /// another project leaves the sheet it was on.
    /// </summary>
    internal void TakeReferenceOffEntrySheets(SqliteTransaction transaction, string referenceId) =>
        Run("DELETE FROM entry_sheet_items WHERE referenceId = $id", transaction, ("$id", referenceId));
}
