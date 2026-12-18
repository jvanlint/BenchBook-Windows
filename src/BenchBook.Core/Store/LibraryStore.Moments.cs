using BenchBook.Core.Model;

namespace BenchBook.Core.Store;

/// <summary>A video's moments: points in it, each with an optional title and note.</summary>
public sealed partial class LibraryStore
{
    /// <summary>
    /// Adds a moment to a saved video, and any tags by name to the video (its
    /// own tags stay). Updates the video and its project. All or nothing.
    /// </summary>
    public void InsertVideoMoment(VideoMoment moment, IEnumerable<string>? tagNames = null)
    {
        using var transaction = _connection.BeginTransaction();
        VideoMomentsTable.InsertAll(_connection, transaction, [moment]);
        foreach (var name in tagNames ?? [])
        {
            var clean = TagNames.CollapseWhitespace(name);
            if (clean.Length > 0) Link(TagFor(clean, transaction).Id, [moment.ReferenceId], transaction);
        }
        Touch("reference_items", moment.ReferenceId, transaction);
        TouchReferenceProjects(transaction, [moment.ReferenceId]);
        transaction.Commit();
    }

    /// <summary>Writes a moment's time, title and note, and updates its video and project.</summary>
    public void UpdateVideoMoment(VideoMoment moment)
    {
        using var transaction = _connection.BeginTransaction();
        VideoMomentsTable.Update(_connection, moment, transaction);
        Touch("reference_items", moment.ReferenceId, transaction);
        TouchReferenceProjects(transaction, [moment.ReferenceId]);
        transaction.Commit();
    }

    /// <summary>Deletes a moment, with its title and note, and updates its video and project.</summary>
    public void DeleteVideoMoment(VideoMoment moment)
    {
        using var transaction = _connection.BeginTransaction();
        Run("DELETE FROM video_moments WHERE id = $id", transaction, ("$id", moment.Id));
        Touch("reference_items", moment.ReferenceId, transaction);
        TouchReferenceProjects(transaction, [moment.ReferenceId]);
        transaction.Commit();
    }
}
