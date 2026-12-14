namespace Windspection.Core.Geometry;

/// <summary>
/// CPU reference of what the 360 player shows: a rectilinear (pinhole) view cut out of an
/// equirectangular frame. The player draws the same thing on the GPU; this one is used for
/// finding images ("Clean View"), reports and tests, so every picture matches the screen.
/// Pixels are 32-bit BGRA, rows tightly packed.
/// </summary>
public static class PerspectiveRenderer
{
    public static byte[] Render(ReadOnlySpan<byte> equirect, int srcW, int srcH, ViewDirection view, int outW, int outH)
    {
        var dst = new byte[outW * outH * 4];
        var aspect = (double)outW / outH;
        for (var y = 0; y < outH; y++)
        {
            var sy = (y + 0.5) / outH * 2 - 1;
            for (var x = 0; x < outW; x++)
            {
                var sx = (x + 0.5) / outW * 2 - 1;
                var p = EquirectPoint.FromDirection(view.ScreenToDirection(sx, sy, aspect));
                SampleBilinear(equirect, srcW, srcH, p.U * srcW - 0.5, p.V * srcH - 0.5, dst.AsSpan((y * outW + x) * 4, 4));
            }
        }
        return dst;
    }

    private static void SampleBilinear(ReadOnlySpan<byte> src, int w, int h, double fx, double fy, Span<byte> outPx)
    {
        var x0 = (int)Math.Floor(fx); var y0 = (int)Math.Floor(fy);
        var ax = fx - x0; var ay = fy - y0;
        int Wrap(int x) => ((x % w) + w) % w;            // U wraps around the seam
        int Clamp(int y) => Math.Clamp(y, 0, h - 1);     // V clamps at the poles
        int xa = Wrap(x0), xb = Wrap(x0 + 1), ya = Clamp(y0), yb = Clamp(y0 + 1);
        int iaa = (ya * w + xa) * 4, iba = (ya * w + xb) * 4, iab = (yb * w + xa) * 4, ibb = (yb * w + xb) * 4;
        for (var c = 0; c < 4; c++)
        {
            var top = src[iaa + c] * (1 - ax) + src[iba + c] * ax;
            var bot = src[iab + c] * (1 - ax) + src[ibb + c] * ax;
            outPx[c] = (byte)Math.Round(top * (1 - ay) + bot * ay);
        }
    }

    /// <summary>
    /// Outline of a stored finding rectangle as seen from <paramref name="view"/>: each edge is
    /// followed along the great circle between its corners (that is how a straight screen
    /// line maps onto the sphere), so the drawn box stays on the damage after panning and
    /// zooming. Returns polylines in normalized screen coordinates (−1..1); parts behind the
    /// camera are cut out.
    /// </summary>
    public static List<List<(double Sx, double Sy)>> Outline(EquirectRect rect, ViewDirection view, double aspect, int segmentsPerEdge = 16)
    {
        var corners = rect.Corners.Select(c => c.ToDirection()).ToArray();
        var lines = new List<List<(double, double)>>();
        var current = new List<(double, double)>();
        for (var e = 0; e < 4; e++)
        {
            var a = corners[e]; var b = corners[(e + 1) % 4];
            for (var i = e == 0 ? 0 : 1; i <= segmentsPerEdge; i++)
            {
                var d = Slerp(a, b, (double)i / segmentsPerEdge);
                var s = view.DirectionToScreen(d, aspect);
                if (s is null)
                {
                    if (current.Count > 1) lines.Add(current);
                    current = new List<(double, double)>();
                }
                else current.Add(s.Value);
            }
        }
        if (current.Count > 1) lines.Add(current);
        // Join the last piece to the first when the outline was fully visible end-to-start.
        if (lines.Count > 1 && lines[0].Count > 0 && lines[^1][^1] == lines[0][0])
        {
            lines[^1].AddRange(lines[0].Skip(1));
            lines.RemoveAt(0);
        }
        return lines;
    }

    public static Vec3 Slerp(Vec3 a, Vec3 b, double t)
    {
        a = a.Normalized(); b = b.Normalized();
        var dot = Math.Clamp(a.Dot(b), -1, 1);
        var omega = Math.Acos(dot);
        if (omega < 1e-9) return a;
        var so = Math.Sin(omega);
        return (a * (Math.Sin((1 - t) * omega) / so) + b * (Math.Sin(t * omega) / so)).Normalized();
    }
}
