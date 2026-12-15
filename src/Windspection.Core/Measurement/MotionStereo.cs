using Windspection.Core.Geometry;

namespace Windspection.Core.Measurement;

/// <summary>Size of a finding estimated from the robot's own motion.</summary>
public sealed record SizeEstimate(double RangeM, double WidthMm, double LengthMm, double MatchScore, double SpreadPercent);

/// <summary>
/// Measures how far a finding is from the camera without a depth sensor: the robot drives
/// straight along the blade and the display tells how far, so the same spot seen from a few
/// positions a few centimetres apart can be triangulated. With the distance known, the
/// rectangle's angular size becomes millimetres.
///
/// Steps: <see cref="TravelAxis"/> finds the blade axis (the dark end of the tunnel),
/// <see cref="Track"/> follows the rectangle's centre through the next frames,
/// <see cref="Triangulate"/> intersects the viewing rays.
/// </summary>
public static class MotionStereo
{
    private const int PatchView = 160, PatchHfov = 30, Template = 64;

    /// <summary>
    /// Blade axis: the darkest spot near the horizon of an equirect frame (gray, any size)
    /// — the tunnel towards the tip or the root. The sign is fixed later by the track.
    /// </summary>
    public static Vec3 TravelAxis(GrayImage equirect)
    {
        // average into 72×36 cells (5°), then a 3×3 box blur; search ±35° around the horizon
        const int cw = 72, ch = 36;
        var cells = new double[cw, ch]; var counts = new int[cw, ch];
        for (var y = 0; y < equirect.Height; y++)
            for (var x = 0; x < equirect.Width; x++)
            {
                int cx = x * cw / equirect.Width, cy = y * ch / equirect.Height;
                cells[cx, cy] += equirect[x, y]; counts[cx, cy]++;
            }
        var best = (X: 0, Y: 0, V: double.MaxValue);
        for (var cy = 11; cy <= 24; cy++)
            for (var cx = 0; cx < cw; cx++)
            {
                double s = 0; var n = 0;
                for (var dy = -1; dy <= 1; dy++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        int xx = (cx + dx + cw) % cw, yy = cy + dy;
                        if (counts[xx, yy] == 0) continue;
                        s += cells[xx, yy] / counts[xx, yy]; n++;
                    }
                if (n > 0 && s / n < best.V) best = (cx, cy, s / n);
            }
        return new EquirectPoint((best.X + 0.5) / cw, (best.Y + 0.5) / ch).ToDirection();
    }

    /// <summary>
    /// Follows a spot through consecutive equirect frames (gray). Each step renders a small
    /// perspective view around the last position and finds the previous patch in it, so the
    /// fisheye-like stretching of the equirect frame does not disturb the match.
    /// Returns one direction per frame and the weakest match score.
    /// </summary>
    public static (List<Vec3> Directions, double MinScore) Track(IReadOnlyList<GrayImage> frames, Vec3 start)
    {
        var dirs = new List<Vec3> { start.Normalized() };
        var view = ViewFor(start);
        var tpl = Crop(RenderGray(frames[0], view), PatchView / 2, PatchView / 2);
        var minScore = 1.0;
        for (var k = 1; k < frames.Count; k++)
        {
            var img = RenderGray(frames[k], view);
            var (x, y, score) = MatchBest(img, tpl);
            minScore = Math.Min(minScore, score);
            var sx = (x + 0.5) / PatchView * 2 - 1; var sy = (y + 0.5) / PatchView * 2 - 1;
            var d = view.ScreenToDirection(sx, sy, 1.0);
            dirs.Add(d);
            view = ViewFor(d);
            tpl = Crop(RenderGray(frames[k], view), PatchView / 2, PatchView / 2);
        }
        return (dirs, minScore);
    }

    /// <summary>
    /// Point closest to all rays from camera positions axis·step·k along directions[k].
    /// Flips the axis if the spot moves the wrong way (we were looking at the other tunnel end).
    /// Returns the range from the first camera position and the spread of pairwise ranges (%).
    /// </summary>
    public static (double RangeM, double SpreadPercent, Vec3 Axis)? Triangulate(IReadOnlyList<Vec3> dirs, Vec3 axis, double stepM)
    {
        if (dirs.Count < 3 || stepM <= 0) return null;
        axis = axis.Normalized();
        // Moving towards the axis direction, every fixed point moves away from it.
        if (Vec3.AngleDeg(dirs[^1], axis) < Vec3.AngleDeg(dirs[0], axis)) axis = axis * -1;

        var ranges = new List<double>();
        var a1 = Vec3.AngleDeg(dirs[0], axis) * Math.PI / 180;
        for (var k = 1; k < dirs.Count; k++)
        {
            var a2 = Vec3.AngleDeg(dirs[k], axis) * Math.PI / 180;
            if (a2 - a1 < 0.2 * Math.PI / 180) continue;             // not enough parallax yet
            ranges.Add(stepM * k * Math.Sin(a2) / Math.Sin(a2 - a1)); // law of sines
        }
        if (ranges.Count < 2) return null;
        ranges.Sort();
        var median = ranges[ranges.Count / 2];
        var spread = (ranges[^1] - ranges[0]) / median * 100;
        return (median, spread, axis);
    }

    /// <summary>
    /// Width (across the blade) and length (along the blade) of a rectangle at a known range.
    /// The corners are put on a sphere of that radius and measured along/across the axis.
    /// </summary>
    public static (double WidthMm, double LengthMm) Size(EquirectRect rect, double rangeM, Vec3 axis)
    {
        axis = axis.Normalized();
        var pts = rect.Corners.Select(c => c.ToDirection() * rangeM).ToArray();
        double along0 = double.MaxValue, along1 = double.MinValue;
        foreach (var p in pts) { var a = p.Dot(axis); along0 = Math.Min(along0, a); along1 = Math.Max(along1, a); }
        double across = 0;
        for (var i = 0; i < 4; i++)
            for (var j = i + 1; j < 4; j++)
            {
                var d = new Vec3(pts[i].X - pts[j].X, pts[i].Y - pts[j].Y, pts[i].Z - pts[j].Z);
                var perp = d + axis * -d.Dot(axis);
                across = Math.Max(across, perp.Length);
            }
        return (across * 1000, (along1 - along0) * 1000);
    }

    /// <summary>
    /// Least-squares point closest to the rays from camera positions axis·step·k along dirs[k].
    /// Returns the point (first camera at the origin) and the RMS distance of the rays from it.
    /// </summary>
    public static (Vec3 Point, double RmsM) Intersect(IReadOnlyList<Vec3> dirs, Vec3 axis, double stepM)
    {
        var a = new double[3, 3]; var b = new double[3];
        for (var k = 0; k < dirs.Count; k++)
        {
            var d = dirs[k].Normalized(); var c = axis * (stepM * k);
            double[] dv = { d.X, d.Y, d.Z }, cv = { c.X, c.Y, c.Z };
            for (var i = 0; i < 3; i++)
                for (var j = 0; j < 3; j++)
                {
                    var m = (i == j ? 1 : 0) - dv[i] * dv[j];
                    a[i, j] += m; b[i] += m * cv[j];
                }
        }
        var p = Solve3(a, b);
        if (p is null) return (new Vec3(0, 0, 0), double.MaxValue);
        var point = new Vec3(p[0], p[1], p[2]);
        double sum = 0;
        for (var k = 0; k < dirs.Count; k++)
        {
            var d = dirs[k].Normalized(); var r = point + axis * (-stepM * k);
            var perp = r + d * -r.Dot(d);
            sum += perp.Dot(perp);
        }
        return (point, Math.Sqrt(sum / dirs.Count));
    }

    private static double[]? Solve3(double[,] m, double[] v)
    {
        double Det(double[,] x) =>
            x[0, 0] * (x[1, 1] * x[2, 2] - x[1, 2] * x[2, 1]) - x[0, 1] * (x[1, 0] * x[2, 2] - x[1, 2] * x[2, 0]) + x[0, 2] * (x[1, 0] * x[2, 1] - x[1, 1] * x[2, 0]);
        var det = Det(m);
        if (Math.Abs(det) < 1e-12) return null;
        var r = new double[3];
        for (var c = 0; c < 3; c++)
        {
            var t = (double[,])m.Clone();
            for (var i = 0; i < 3; i++) t[i, c] = v[i];
            r[c] = Det(t) / det;
        }
        return r;
    }

    /// <summary>
    /// Refines the travel axis: the direction (within ±12° of the first guess) for which the
    /// rays of all tracked points meet best. A small axis error is the main source of a
    /// systematic size error, so this matters more than adding frames.
    /// </summary>
    public static Vec3 RefineAxis(IReadOnlyList<IReadOnlyList<Vec3>> tracks, Vec3 axis, double stepM)
    {
        axis = axis.Normalized();
        // orthonormal basis around the axis
        var helper = Math.Abs(axis.Y) < 0.9 ? new Vec3(0, 1, 0) : new Vec3(1, 0, 0);
        var e1 = Cross(axis, helper).Normalized(); var e2 = Cross(axis, e1).Normalized();
        double Cost(Vec3 ax) => tracks.Sum(t => { var (p, rms) = Intersect(t, ax, stepM); return rms / Math.Max(p.Length, 0.05); });
        var best = axis; var bestCost = Cost(axis);
        foreach (var stepDeg in new[] { 3.0, 1.0, 0.25 })
        {
            var center = best;
            for (var i = -4; i <= 4; i++)
                for (var j = -4; j <= 4; j++)
                {
                    double ai = i * stepDeg * Math.PI / 180, aj = j * stepDeg * Math.PI / 180;
                    if (Vec3.AngleDeg(center + e1 * Math.Tan(ai) + e2 * Math.Tan(aj), axis) > 12) continue;
                    var cand = (center + e1 * Math.Tan(ai) + e2 * Math.Tan(aj)).Normalized();
                    var c = Cost(cand);
                    if (c < bestCost) { bestCost = c; best = cand; }
                }
        }
        return best;
    }

    private static Vec3 Cross(Vec3 a, Vec3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    /// <summary>
    /// Full estimate: follows the rectangle's four corners and centre, refines the blade axis,
    /// puts each corner in 3D and measures the edges directly (works on sloped surfaces too).
    /// The spread is how much the size changes between using the first half of the frames
    /// and all of them — a direct check of the result's stability.
    /// Falls back to centre range + angular size when corners cannot be followed.
    /// </summary>
    public static SizeEstimate? Estimate(IReadOnlyList<GrayImage> frames, EquirectRect rect, double stepM)
    {
        if (frames.Count < 4) return null;
        var axis = TravelAxis(frames[0]);
        var (center, cScore) = Track(frames, rect.CenterDirection());
        if (cScore < 0.75) return null;
        // fix the sign: points move away from the direction of travel
        if (Vec3.AngleDeg(center[^1], axis) < Vec3.AngleDeg(center[0], axis)) axis = axis * -1;

        var corners = rect.Corners.Select(c => Track(frames, c.ToDirection())).ToList();
        var good = corners.All(c => c.MinScore >= 0.75);
        var tracks = new List<IReadOnlyList<Vec3>> { center };
        if (good) tracks.AddRange(corners.Select(c => (IReadOnlyList<Vec3>)c.Directions));
        axis = RefineAxis(tracks, axis, stepM);

        (double W, double L, double R) Measure(int n)
        {
            List<Vec3> Take(IReadOnlyList<Vec3> d) => d.Take(n).ToList();
            var (cp, _) = Intersect(Take(center), axis, stepM);
            if (!good)
            {
                var (w0, l0) = Size(rect, cp.Length, axis);
                return (w0, l0, cp.Length);
            }
            var pts = corners.Select(c => Intersect(Take(c.Directions), axis, stepM).Point).ToArray();
            double along0 = pts.Min(p => p.Dot(axis)), along1 = pts.Max(p => p.Dot(axis));
            double across = 0;
            for (var i = 0; i < 4; i++)
                for (var j = i + 1; j < 4; j++)
                {
                    var d = new Vec3(pts[i].X - pts[j].X, pts[i].Y - pts[j].Y, pts[i].Z - pts[j].Z);
                    across = Math.Max(across, (d + axis * -d.Dot(axis)).Length);
                }
            var (ws, ls) = Size(rect, cp.Length, axis);
            // A corner that slid onto the wrong texture shows up as a size far from what the
            // centre range and the drawn angles allow; then trust the centre only.
            static bool Off(double a, double b) => a > 2 * b + 20 || b > 2 * a + 20;
            if (Off(across * 1000, ws) || Off((along1 - along0) * 1000, ls)) return (ws, ls, cp.Length);
            return (across * 1000, (along1 - along0) * 1000, cp.Length);
        }

        var all = Measure(frames.Count);
        var half = Measure(Math.Max(4, frames.Count / 2 + 1));
        var spread = 100 * Math.Max(Math.Abs(all.W - half.W) / Math.Max(all.W, 1), Math.Abs(all.L - half.L) / Math.Max(all.L, 1));
        var score = good ? Math.Min(cScore, corners.Min(c => c.MinScore)) : cScore;
        return new SizeEstimate(all.R, all.W, all.L, score, spread);
    }

    // ---- helpers ----------------------------------------------------------------------------

    private static ViewDirection ViewFor(Vec3 d)
    {
        var p = EquirectPoint.FromDirection(d);
        return new ViewDirection(p.YawDeg, p.PitchDeg, PatchHfov);
    }

    public static GrayImage RenderGray(GrayImage eq, ViewDirection view, int size = PatchView)
    {
        var px = new byte[size * size];
        for (var y = 0; y < size; y++)
        {
            var sy = (y + 0.5) / size * 2 - 1;
            for (var x = 0; x < size; x++)
            {
                var sx = (x + 0.5) / size * 2 - 1;
                var p = EquirectPoint.FromDirection(view.ScreenToDirection(sx, sy, 1.0));
                double fx = p.U * eq.Width - 0.5, fy = p.V * eq.Height - 0.5;
                int x0 = (int)Math.Floor(fx), y0 = (int)Math.Floor(fy);
                double ax = fx - x0, ay = fy - y0;
                int xa = ((x0 % eq.Width) + eq.Width) % eq.Width, xb = (xa + 1) % eq.Width;
                int ya = Math.Clamp(y0, 0, eq.Height - 1), yb = Math.Clamp(y0 + 1, 0, eq.Height - 1);
                var v = (eq[xa, ya] * (1 - ax) + eq[xb, ya] * ax) * (1 - ay) + (eq[xa, yb] * (1 - ax) + eq[xb, yb] * ax) * ay;
                px[y * size + x] = (byte)Math.Round(v);
            }
        }
        return new GrayImage(size, size, px);
    }

    private static float[] Crop(GrayImage im, int cx, int cy)
    {
        var t = new float[Template * Template];
        for (var y = 0; y < Template; y++)
            for (var x = 0; x < Template; x++)
                t[y * Template + x] = im[cx - Template / 2 + x, cy - Template / 2 + y];
        return t;
    }

    /// <summary>Best normalized cross-correlation position (centre of the template) in the image.</summary>
    private static (double X, double Y, double Score) MatchBest(GrayImage im, float[] tpl)
    {
        const int n = Template * Template;
        var mean = tpl.Average();
        var tz = tpl.Select(v => v - mean).ToArray();
        var tn = Math.Sqrt(tz.Sum(v => (double)v * v));
        if (tn < 1e-6) return (im.Width / 2.0, im.Height / 2.0, 0);
        var best = (X: 0.0, Y: 0.0, S: double.MinValue);
        for (var oy = 0; oy <= im.Height - Template; oy++)
            for (var ox = 0; ox <= im.Width - Template; ox++)
            {
                double s = 0, ss = 0, st = 0;
                for (var y = 0; y < Template; y++)
                {
                    var row = (oy + y) * im.Width + ox; var trow = y * Template;
                    for (var x = 0; x < Template; x++)
                    {
                        double v = im.Pixels[row + x];
                        s += v; ss += v * v; st += v * tz[trow + x];
                    }
                }
                var var = ss - s * s / n;
                if (var < 1e-6) continue;
                var r = st / (Math.Sqrt(var) * tn);
                if (r > best.S) best = (ox + Template / 2.0, oy + Template / 2.0, r);
            }
        return best;
    }
}
