using Windspection.Core.Domain;
using Windspection.Core.Insta360;

namespace Windspection.Core.Import;

/// <summary>A proposed link between a camera recording and a planned run (turbine/blade/section).</summary>
public sealed record MatchProposal(RecordingFileSet Files, PlannedRun? Run, TimeSpan? Offset, MatchConfidence Confidence);

public enum MatchConfidence { None, Low, High }

/// <summary>
/// Matches camera recordings to the inspection plan by start time. The Portal inspection list
/// stores each blade-section run's start (e.g. Akyel-1 T2 A LE 2026/11/14 09:49), and the
/// camera file name carries its own start (VID_20261114_094920_…), so most matches are exact
/// to within a minute. The user confirms or corrects every proposal on the matching screen.
/// </summary>
public static class RecordingMatcher
{
    /// <param name="tolerance">Largest allowed gap between plan time and file time.</param>
    /// <param name="cameraClockOffset">Known camera clock error (camera − real), if any.</param>
    public static IReadOnlyList<MatchProposal> Match(
        IReadOnlyList<RecordingFileSet> files,
        IReadOnlyList<PlannedRun> plan,
        TimeSpan? tolerance = null,
        TimeSpan? cameraClockOffset = null)
    {
        var tol = tolerance ?? TimeSpan.FromMinutes(10);
        var offset = cameraClockOffset ?? TimeSpan.Zero;

        // All candidate pairs within tolerance, best (smallest gap) first; greedy one-to-one.
        var pairs = (from f in files
                     from p in plan
                     where p.StartLocal is not null
                     let gap = (f.RecordedAtLocal - offset) - p.StartLocal!.Value
                     where gap.Duration() <= tol
                     orderby gap.Duration()
                     select (f, p, gap)).ToList();

        var usedFiles = new HashSet<RecordingFileSet>();
        var usedRuns = new HashSet<PlannedRun>();
        var result = new Dictionary<RecordingFileSet, MatchProposal>();
        foreach (var (f, p, gap) in pairs)
        {
            if (usedFiles.Contains(f) || usedRuns.Contains(p)) continue;
            usedFiles.Add(f); usedRuns.Add(p);
            // Plan times are typed by the field team to the minute and can lag a few minutes.
            var conf = gap.Duration() <= TimeSpan.FromMinutes(5) ? MatchConfidence.High : MatchConfidence.Low;
            result[f] = new MatchProposal(f, p, gap, conf);
        }
        return files.Select(f => result.TryGetValue(f, out var m) ? m : new MatchProposal(f, null, null, MatchConfidence.None)).ToList();
    }

    /// <summary>
    /// Estimates a constant camera clock error from already-matched pairs (median gap), so the
    /// next SD card from the same camera matches better.
    /// </summary>
    public static TimeSpan EstimateClockOffset(IEnumerable<MatchProposal> confirmed)
    {
        var gaps = confirmed.Where(m => m.Offset is not null).Select(m => m.Offset!.Value.Ticks).OrderBy(t => t).ToList();
        return gaps.Count == 0 ? TimeSpan.Zero : TimeSpan.FromTicks(gaps[gaps.Count / 2]);
    }
}
