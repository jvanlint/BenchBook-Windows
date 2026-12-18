using BenchBook.Core.Model;
using BenchBook.Core.Store;

namespace BenchBook.Core.Capture;

/// <summary>A typed moment that can't be saved, with the message to show under the field.</summary>
public sealed class VideoMomentException(string message) : Exception(message);

/// <summary>
/// Adding, editing and deleting a video's moments (behaviour.md, "Video
/// links", Moments; the Mac's VideoMomentService): points in the video, in
/// whole seconds from the start, each with an optional title and note.
/// </summary>
public static class VideoMomentService
{
    /// <summary>Moments closer together than this, in seconds, count as the same moment.</summary>
    public const double Tolerance = 1;

    /// <summary>The moment less than <see cref="Tolerance"/> from <paramref name="seconds"/>, other than <paramref name="excludingId"/>.</summary>
    public static VideoMoment? Near(double seconds, IEnumerable<VideoMoment> moments, string? excludingId = null) =>
        moments.FirstOrDefault(m => !Ids.Comparer.Equals(m.Id, excludingId) && Math.Abs(m.OffsetSeconds - seconds) < Tolerance);

    /// <summary>
    /// Reads a typed time ("83", "83s", "1m23s", "1:23", "1:02:03") and checks
    /// it against the video, as whole seconds. Throws <see cref="VideoMomentException"/>.
    /// </summary>
    public static double ValidatedTime(string text, double? videoLength, IEnumerable<VideoMoment> moments, string? excludingId = null)
    {
        var trimmed = text.Trim();
        if (VideoLink.ParseTimestamp(trimmed) is not { } parsed || !double.IsFinite(parsed))
            throw new VideoMomentException(trimmed.Length == 0
                ? "Enter a time, such as 1:23 or 1:02:03."
                : $"“{trimmed}” isn't a time. Enter one such as 1:23 or 1:02:03.");
        var seconds = Math.Floor(parsed);
        if (videoLength is > 0 and var length && seconds > length)
            throw new VideoMomentException($"The video is only {VideoLink.Format(length)} long.");
        if (Near(seconds, moments, excludingId) is not null)
            throw new VideoMomentException($"This video already has a moment at {VideoLink.Format(seconds)}.");
        return seconds;
    }

    private static string? Clean(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>Adds a moment to the video. Throws <see cref="VideoMomentException"/> or SqliteException.</summary>
    public static VideoMoment Add(LibraryStore store, ReferenceEntry video, string time, string title, string note)
    {
        var seconds = ValidatedTime(time, video.Reference.VideoDurationSeconds, video.Moments);
        var now = IsoDate.Now();
        var moment = new VideoMoment
        {
            Id = Ids.New(), CreatedAt = now, UpdatedAt = now, ReferenceId = video.Reference.Id,
            OffsetSeconds = seconds, Title = Clean(title), Note = Clean(note),
        };
        store.InsertVideoMoment(moment);
        return moment;
    }

    /// <summary>Changes a moment's time, title and note. Throws <see cref="VideoMomentException"/> or SqliteException.</summary>
    public static void Update(LibraryStore store, ReferenceEntry video, VideoMoment moment, string time, string title, string note)
    {
        var seconds = ValidatedTime(time, video.Reference.VideoDurationSeconds, video.Moments, moment.Id);
        moment.OffsetSeconds = seconds;
        moment.Title = Clean(title);
        moment.Note = Clean(note);
        moment.UpdatedAt = IsoDate.Now();
        store.UpdateVideoMoment(moment);
    }

    public static void Delete(LibraryStore store, VideoMoment moment) => store.DeleteVideoMoment(moment);

    /// <summary>
    /// The chapters in a video's description that would make new moments: not
    /// the one at 0:00, where the video starts anyway, none past its end, and
    /// none less than a second from a moment it has. YouTube only, as Vimeo
    /// descriptions aren't fetched.
    /// </summary>
    public static List<VideoChapters.Chapter> NewChapters(ReferenceEntry video)
    {
        if (video.Reference.Kind != ReferenceKind.VideoLink || video.Reference.VideoDescription is not { } description) return [];
        var length = video.Reference.VideoDurationSeconds is > 0 and var known ? known : (double?)null;
        return VideoChapters.Parse(description)
            .Where(c => c.Seconds > 0 && (length is null || c.Seconds <= length) && Near(c.Seconds, video.Moments) is null)
            .ToList();
    }

    /// <summary>Adds a titled moment for each of <see cref="NewChapters"/>, in one save. Returns how many.</summary>
    public static int AddChapters(LibraryStore store, ReferenceEntry video)
    {
        var chapters = NewChapters(video);
        if (chapters.Count == 0) return 0;
        var now = IsoDate.Now();
        store.InsertVideoMoments(chapters.Select(c => new VideoMoment
        {
            Id = Ids.New(), CreatedAt = now, UpdatedAt = now, ReferenceId = video.Reference.Id, OffsetSeconds = c.Seconds, Title = c.Title,
        }).ToList());
        return chapters.Count;
    }
}
