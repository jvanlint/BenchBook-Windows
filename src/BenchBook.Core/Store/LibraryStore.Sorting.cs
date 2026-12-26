using Microsoft.Data.Sqlite;

namespace BenchBook.Core.Store;

/// <summary>
/// Sorting and rearranging references (#116). These arrange the project; they
/// aren't work on the build, so no date changes (behaviour.md, "Sorting references").
/// </summary>
public sealed partial class LibraryStore
{
    /// <summary>Sets how the project's References tab is sorted. False if there's no such project.</summary>
    public bool SetReferenceSort(string projectId, string? sort, bool? ascending)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "UPDATE projects SET referenceSort = $sort, referenceSortAscending = $ascending WHERE id = $id";
        command.Parameters.AddWithValue("$sort", (object?)sort ?? DBNull.Value);
        command.Parameters.AddWithValue("$ascending", ascending is { } a ? (a ? 1L : 0L) : DBNull.Value);
        command.Parameters.AddWithValue("$id", projectId);
        return command.ExecuteNonQuery() == 1;
    }

    /// <summary>
    /// Gives references their places in the custom order and sorts the project
    /// by it, in one save. False if there's no such project.
    /// </summary>
    public bool ArrangeReferences(string projectId, IReadOnlyDictionary<string, int> places)
    {
        var found = false;
        RunInTransaction(t =>
        {
            using var command = _connection.CreateCommand();
            command.Transaction = t;
            command.CommandText = "UPDATE projects SET referenceSort = 'custom', referenceSortAscending = NULL WHERE id = $id";
            command.Parameters.AddWithValue("$id", projectId);
            found = command.ExecuteNonQuery() == 1;
            if (!found) return;
            using var place = _connection.CreateCommand();
            place.Transaction = t;
            place.CommandText = "UPDATE reference_items SET sortIndex = $index WHERE id = $id AND projectId = $project";
            var index = place.Parameters.Add("$index", SqliteType.Integer);
            var id = place.Parameters.Add("$id", SqliteType.Text);
            place.Parameters.AddWithValue("$project", projectId);
            foreach (var (referenceId, value) in places)
            {
                index.Value = value;
                id.Value = referenceId;
                place.ExecuteNonQuery();
            }
        });
        return found;
    }

    /// <summary>Takes a reference out of its project's custom order, as when it moves to another project.</summary>
    internal void ClearSortIndex(SqliteTransaction transaction, string referenceId)
    {
        using var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE reference_items SET sortIndex = NULL WHERE id = $id";
        command.Parameters.AddWithValue("$id", referenceId);
        command.ExecuteNonQuery();
    }
}
