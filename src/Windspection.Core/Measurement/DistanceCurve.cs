using Windspection.Core.Domain;

namespace Windspection.Core.Measurement;

/// <summary>
/// Time → distance-from-root curve for one recording, built from robot LCD readings (OCR),
/// a robot log or manual entries. Used to fill a finding's distance the moment it is drawn.
/// </summary>
public sealed class DistanceCurve
{
    private readonly List<DistanceSample> _samples;

    public DistanceCurve(IEnumerable<DistanceSample> samples)
    {
        _samples = samples.OrderBy(s => s.TimeSeconds).ToList();
    }

    public IReadOnlyList<DistanceSample> Samples => _samples;

    /// <summary>
    /// Distance at <paramref name="timeSeconds"/>. Exact reading if one exists within
    /// <paramref name="snapSeconds"/>, otherwise linear interpolation between the neighbours.
    /// Returns null outside the sampled range: the app then asks the user instead of guessing.
    /// </summary>
    public (double DistanceM, MeasurementMethod Method)? At(double timeSeconds, double snapSeconds = 0.25)
    {
        if (_samples.Count == 0) return null;
        DistanceSample? nearest = null;
        foreach (var s in _samples)
            if (nearest is null || Math.Abs(s.TimeSeconds - timeSeconds) < Math.Abs(nearest.TimeSeconds - timeSeconds)) nearest = s;
        if (nearest is not null && Math.Abs(nearest.TimeSeconds - timeSeconds) <= snapSeconds)
            return (nearest.DistanceM, MethodFor(nearest.Source));

        var after = _samples.FirstOrDefault(s => s.TimeSeconds >= timeSeconds);
        var before = _samples.LastOrDefault(s => s.TimeSeconds <= timeSeconds);
        if (before is null || after is null) return null;
        var t = (timeSeconds - before.TimeSeconds) / (after.TimeSeconds - before.TimeSeconds);
        return (before.DistanceM + t * (after.DistanceM - before.DistanceM), MeasurementMethod.Interpolated);
    }

    /// <summary>Robot speed (m/s, always positive) around a time, from a straight-line fit of the readings within ±window.</summary>
    public double? SpeedAt(double timeSeconds, double windowSeconds = 5)
    {
        var w = _samples.Where(s => Math.Abs(s.TimeSeconds - timeSeconds) <= windowSeconds).ToList();
        if (w.Count < 4) return null;
        double mt = w.Average(s => s.TimeSeconds), md = w.Average(s => s.DistanceM);
        double num = w.Sum(s => (s.TimeSeconds - mt) * (s.DistanceM - md)), den = w.Sum(s => (s.TimeSeconds - mt) * (s.TimeSeconds - mt));
        if (den < 1e-9) return null;
        var v = Math.Abs(num / den);
        return v < 0.02 ? null : v;   // standing still: no baseline, no triangulation
    }

    private static MeasurementMethod MethodFor(DistanceSource s) => s switch
    {
        DistanceSource.LcdOcr => MeasurementMethod.LcdOcr,
        DistanceSource.RobotLog => MeasurementMethod.RobotLog,
        DistanceSource.Manual => MeasurementMethod.Manual,
        _ => MeasurementMethod.LcdOcr,
    };

    /// <summary>
    /// Cleans raw OCR readings: drops low-confidence values and isolated jumps that a robot
    /// cannot make (faster than <paramref name="maxSpeedMps"/> compared with both neighbours).
    /// Forward and return legs are both kept: the robot really drives back to the root.
    /// </summary>
    public static List<DistanceSample> Clean(IEnumerable<DistanceSample> raw, double minConfidence = 0.6, double maxSpeedMps = 1.0)
    {
        var s = raw.Where(x => x.Confidence is null || x.Confidence >= minConfidence).OrderBy(x => x.TimeSeconds).ToList();
        var keep = new List<DistanceSample>();
        for (var i = 0; i < s.Count; i++)
        {
            bool Plausible(DistanceSample a, DistanceSample b)
            {
                var dt = Math.Abs(b.TimeSeconds - a.TimeSeconds);
                return Math.Abs(b.DistanceM - a.DistanceM) <= maxSpeedMps * Math.Max(dt, 0.5);
            }
            var prevOk = i == 0 || Plausible(s[i - 1], s[i]);
            var nextOk = i == s.Count - 1 || Plausible(s[i], s[i + 1]);
            if (prevOk || nextOk) keep.Add(s[i]);
        }
        return keep;
    }
}
