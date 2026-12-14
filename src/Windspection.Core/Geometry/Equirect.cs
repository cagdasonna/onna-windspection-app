namespace Windspection.Core.Geometry;

/// <summary>
/// Conventions used everywhere in the app:
/// <list type="bullet">
/// <item>Equirectangular point (U, V) is normalized to 0..1, independent of video resolution.
/// U = 0.5 is straight ahead (robot travel direction after direction lock), U grows to the right.
/// V = 0 is straight up, V = 1 straight down.</item>
/// <item>Yaw in degrees, −180..180, positive to the right. Pitch in degrees, −90..90, positive up.</item>
/// <item>Direction vectors: +Z forward, +X right, +Y up (unit length).</item>
/// </list>
/// </summary>
public readonly record struct EquirectPoint(double U, double V)
{
    public static EquirectPoint FromAngles(double yawDeg, double pitchDeg)
    {
        var u = yawDeg / 360.0 + 0.5;
        u -= Math.Floor(u);
        var v = 0.5 - pitchDeg / 180.0;
        return new EquirectPoint(u, Math.Clamp(v, 0, 1));
    }

    public double YawDeg => (U - 0.5) * 360.0;
    public double PitchDeg => (0.5 - V) * 180.0;

    public Vec3 ToDirection() => Vec3.FromAngles(YawDeg, PitchDeg);

    public static EquirectPoint FromDirection(Vec3 d)
    {
        d = d.Normalized();
        var yaw = Math.Atan2(d.X, d.Z) * 180.0 / Math.PI;
        var pitch = Math.Asin(Math.Clamp(d.Y, -1, 1)) * 180.0 / Math.PI;
        return FromAngles(yaw, pitch);
    }

    /// <summary>Pixel position in a frame of the given size (e.g. 6144×3072 master or 3840×1920 copy).</summary>
    public (double X, double Y) ToPixel(int width, int height) => (U * width, V * height);

    public static EquirectPoint FromPixel(double x, double y, int width, int height) => new(x / width, y / height);
}

public readonly record struct Vec3(double X, double Y, double Z)
{
    public static Vec3 FromAngles(double yawDeg, double pitchDeg)
    {
        var y = yawDeg * Math.PI / 180.0;
        var p = pitchDeg * Math.PI / 180.0;
        return new Vec3(Math.Cos(p) * Math.Sin(y), Math.Sin(p), Math.Cos(p) * Math.Cos(y));
    }

    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
    public Vec3 Normalized() { var l = Length; return l == 0 ? this : new Vec3(X / l, Y / l, Z / l); }
    public double Dot(Vec3 o) => X * o.X + Y * o.Y + Z * o.Z;
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator *(Vec3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    /// <summary>Angle between two directions in degrees.</summary>
    public static double AngleDeg(Vec3 a, Vec3 b) =>
        Math.Acos(Math.Clamp(a.Normalized().Dot(b.Normalized()), -1, 1)) * 180.0 / Math.PI;
}

/// <summary>The viewer's camera when a finding was drawn: where it looked and how wide.</summary>
public readonly record struct ViewDirection(double YawDeg, double PitchDeg, double HorizontalFovDeg)
{
    /// <summary>
    /// Turns a point on the perspective screen into a direction in the 360 sphere.
    /// sx, sy are normalized screen coordinates: −1 (left/top) .. +1 (right/bottom).
    /// </summary>
    public Vec3 ScreenToDirection(double sx, double sy, double aspect)
    {
        var tanH = Math.Tan(HorizontalFovDeg * Math.PI / 360.0);
        var tanV = tanH / aspect;
        var cam = new Vec3(sx * tanH, -sy * tanV, 1.0).Normalized();
        return Rotate(cam);
    }

    /// <summary>Projects a sphere direction onto the screen; null when it is behind the camera.</summary>
    public (double Sx, double Sy)? DirectionToScreen(Vec3 dir, double aspect)
    {
        var c = Unrotate(dir.Normalized());
        if (c.Z <= 1e-9) return null;
        var tanH = Math.Tan(HorizontalFovDeg * Math.PI / 360.0);
        var tanV = tanH / aspect;
        return (c.X / c.Z / tanH, -c.Y / c.Z / tanV);
    }

    // camera → world: pitch about X (positive looks up), then yaw about Y (positive turns right)
    private Vec3 Rotate(Vec3 v)
    {
        var p = PitchDeg * Math.PI / 180.0;
        var y = YawDeg * Math.PI / 180.0;
        var v1 = new Vec3(v.X, v.Y * Math.Cos(p) + v.Z * Math.Sin(p), -v.Y * Math.Sin(p) + v.Z * Math.Cos(p));
        return new Vec3(v1.X * Math.Cos(y) + v1.Z * Math.Sin(y), v1.Y, -v1.X * Math.Sin(y) + v1.Z * Math.Cos(y));
    }

    private Vec3 Unrotate(Vec3 v)
    {
        var p = PitchDeg * Math.PI / 180.0;
        var y = YawDeg * Math.PI / 180.0;
        var v1 = new Vec3(v.X * Math.Cos(y) - v.Z * Math.Sin(y), v.Y, v.X * Math.Sin(y) + v.Z * Math.Cos(y));
        return new Vec3(v1.X, v1.Y * Math.Cos(p) - v1.Z * Math.Sin(p), v1.Y * Math.Sin(p) + v1.Z * Math.Cos(p));
    }
}

/// <summary>
/// A rectangle drawn on the perspective view, stored as its four corners on the sphere
/// (top-left, top-right, bottom-right, bottom-left). On the equirect frame this is a curved
/// quad, so the corners — not an axis-aligned box — are the source of truth.
/// </summary>
public readonly record struct EquirectRect(EquirectPoint TopLeft, EquirectPoint TopRight, EquirectPoint BottomRight, EquirectPoint BottomLeft)
{
    public static EquirectRect FromScreen(ViewDirection view, double aspect, double x0, double y0, double x1, double y1)
    {
        var (l, r) = (Math.Min(x0, x1), Math.Max(x0, x1));
        var (t, b) = (Math.Min(y0, y1), Math.Max(y0, y1));
        EquirectPoint P(double sx, double sy) => EquirectPoint.FromDirection(view.ScreenToDirection(sx, sy, aspect));
        return new EquirectRect(P(l, t), P(r, t), P(r, b), P(l, b));
    }

    public IEnumerable<EquirectPoint> Corners { get { yield return TopLeft; yield return TopRight; yield return BottomRight; yield return BottomLeft; } }

    /// <summary>Direction of the rectangle's centre (mean of the corner directions).</summary>
    public Vec3 CenterDirection()
    {
        var sum = new Vec3(0, 0, 0);
        foreach (var c in Corners) sum += c.ToDirection();
        return sum.Normalized();
    }

    public EquirectPoint Center => EquirectPoint.FromDirection(CenterDirection());

    /// <summary>Angular width (mean of top and bottom edges) and height (mean of side edges), degrees.</summary>
    public (double WidthDeg, double HeightDeg) AngularSize()
    {
        double A(EquirectPoint a, EquirectPoint b) => Vec3.AngleDeg(a.ToDirection(), b.ToDirection());
        return ((A(TopLeft, TopRight) + A(BottomLeft, BottomRight)) / 2, (A(TopLeft, BottomLeft) + A(TopRight, BottomRight)) / 2);
    }

    /// <summary>Axis-aligned pixel box in a frame, for crops and for systems that want a plain box. Handles the 0/1 seam.</summary>
    public (double X, double Y, double W, double H) PixelBounds(int width, int height)
    {
        var us = Corners.Select(c => c.U).ToArray();
        var vs = Corners.Select(c => c.V).ToArray();
        // If the quad crosses the seam, shift small U values by +1 before taking min/max.
        if (us.Max() - us.Min() > 0.5) us = us.Select(u => u < 0.5 ? u + 1 : u).ToArray();
        var x = us.Min() * width;
        var w = (us.Max() - us.Min()) * width;
        var y = vs.Min() * height;
        var h = (vs.Max() - vs.Min()) * height;
        return (x % width, y, w, h);
    }
}

/// <summary>Which wall of the blade chamber a direction points at, relative to robot travel.</summary>
public enum SurfaceZone { Forward, Backward, Ceiling, Floor, RightWall, LeftWall }

public static class SurfaceClassifier
{
    public static SurfaceZone Classify(Vec3 d)
    {
        d = d.Normalized();
        var ax = Math.Abs(d.X); var ay = Math.Abs(d.Y); var az = Math.Abs(d.Z);
        if (ay >= ax && ay >= az) return d.Y > 0 ? SurfaceZone.Ceiling : SurfaceZone.Floor;
        if (ax >= az) return d.X > 0 ? SurfaceZone.RightWall : SurfaceZone.LeftWall;
        return d.Z > 0 ? SurfaceZone.Forward : SurfaceZone.Backward;
    }

    /// <summary>House wording used in finding descriptions.</summary>
    public static string Turkish(this SurfaceZone z) => z switch
    {
        SurfaceZone.Forward => "ileri",
        SurfaceZone.Backward => "geri",
        SurfaceZone.Ceiling => "tavan",
        SurfaceZone.Floor => "taban",
        SurfaceZone.RightWall => "sağ duvar",
        SurfaceZone.LeftWall => "sol duvar",
        _ => "",
    };
}

/// <summary>Turns angular sizes into millimetres when the distance from the camera to the wall is known.</summary>
public static class SizeEstimator
{
    /// <summary>Chord length of an angle seen from <paramref name="rangeMm"/> away: 2·R·sin(θ/2).</summary>
    public static double ChordMm(double angleDeg, double rangeMm) => 2 * rangeMm * Math.Sin(angleDeg * Math.PI / 360.0);
}
