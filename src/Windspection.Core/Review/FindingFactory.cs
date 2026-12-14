using Windspection.Core.Domain;
using Windspection.Core.Geometry;
using Windspection.Core.Measurement;

namespace Windspection.Core.Review;

/// <summary>
/// Turns a rectangle the reviewer drew on the 360 view into a draft finding: position, time,
/// surface, distance from the root and title/description, so that usually only the type and
/// CAT have to be chosen.
/// </summary>
public static class FindingFactory
{
    /// <summary>
    /// Distance from the root is taken only from a real reading within this many seconds of the
    /// finding (team rule: the LCD value, not an estimate). Further away it is interpolated and
    /// marked as such, so the reviewer checks it.
    /// </summary>
    public const double ExactReadingWindowSeconds = 0.5;

    public static Finding Create(
        Recording recording,
        Guid bladeSectionId,
        FindingType type,
        ViewDirection view,
        EquirectRect rect,
        double videoTimeSeconds,
        DistanceCurve? curve,
        IEnumerable<Finding> existingInSection)
    {
        var number = FindingCatalog.NextNumber(existingInSection, type.Code);
        var f = new Finding
        {
            RecordingId = recording.Id,
            BladeSectionId = bladeSectionId,
            FindingTypeCode = type.Code,
            Number = number,
            Title = FindingCatalog.TitleFor(type, number),
            Severity = type.DefaultSeverity,
            VideoTimeSeconds = videoTimeSeconds,
            View = view,
            Rect = rect,
            Surface = SurfaceClassifier.Classify(rect.CenterDirection()),
        };

        // The curve is read from the lens file, whose clock runs MasterOffsetSeconds ahead of the master.
        var d = curve?.At(LensTime(recording, videoTimeSeconds), ExactReadingWindowSeconds);
        if (d is { } dist)
        {
            f.DistanceFromRootM = Math.Round(dist.DistanceM, 2);
            f.DistanceMethod = dist.Method;
        }
        else
        {
            f.DistanceMethod = MeasurementMethod.None;   // reviewer types it in
        }

        f.Description = FindingCatalog.Describe(type, f);
        return f;
    }

    /// <summary>
    /// Converts a time in the stitched master to the lens file's time, where the LCD is read.
    /// </summary>
    public static double LensTime(Recording r, double masterTimeSeconds) => masterTimeSeconds + r.MasterOffsetSeconds;
}
