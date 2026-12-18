using BenchBook.Core.Model;

namespace BenchBook.Core.Capture;

/// <summary>
/// The rules for a video's moments (behaviour.md, "Video links"; the Mac's
/// VideoMomentService): points in the video, in seconds from the start.
/// </summary>
public static class VideoMomentService
{
    /// <summary>Moments closer together than this, in seconds, count as the same moment.</summary>
    public const double Tolerance = 1;

    /// <summary>The moment less than <see cref="Tolerance"/> from <paramref name="seconds"/>, other than <paramref name="excludingId"/>.</summary>
    public static VideoMoment? Near(double seconds, IEnumerable<VideoMoment> moments, string? excludingId = null) =>
        moments.FirstOrDefault(m => !Ids.Comparer.Equals(m.Id, excludingId) && Math.Abs(m.OffsetSeconds - seconds) < Tolerance);
}
