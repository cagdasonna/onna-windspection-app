using Windspection.Core.Domain;
using Windspection.Core.Geometry;
using Windspection.Core.Measurement;
using Windspection.Core.Review;
using Xunit;

public class ReviewTests
{
    private const double Aspect = 16.0 / 9.0;

    [Fact]
    public void Drawn_rectangle_outline_comes_back_to_the_same_screen_corners()
    {
        var view = new ViewDirection(-36, -25, 70);
        var rect = EquirectRect.FromScreen(view, Aspect, -0.4, -0.2, 0.3, 0.5);
        var lines = PerspectiveRenderer.Outline(rect, view, Aspect);
        Assert.Single(lines);
        var pts = lines[0];
        Assert.Equal(4 * 16 + 1, pts.Count);
        void Near((double X, double Y) p, double x, double y) { Assert.InRange(p.X, x - 1e-6, x + 1e-6); Assert.InRange(p.Y, y - 1e-6, y + 1e-6); }
        Near(pts[0], -0.4, -0.2);
        Near(pts[16], 0.3, -0.2);
        Near(pts[32], 0.3, 0.5);
        Near(pts[48], -0.4, 0.5);
        // a screen edge is a great circle, so the midpoints stay on the straight screen edge
        Assert.All(pts.Take(17), p => Assert.InRange(p.Sy, -0.2 - 1e-6, -0.2 + 1e-6));
        Assert.InRange(pts[8].Sx, -0.4, 0.3);
    }

    [Fact]
    public void Outline_after_panning_keeps_the_box_on_the_same_place_of_the_sphere()
    {
        var drawnFrom = new ViewDirection(10, 5, 60);
        var rect = EquirectRect.FromScreen(drawnFrom, Aspect, -0.1, -0.1, 0.1, 0.1);
        var other = new ViewDirection(25, -10, 100);
        var centre = other.DirectionToScreen(rect.CenterDirection(), Aspect)!.Value;
        var pts = PerspectiveRenderer.Outline(rect, other, Aspect).Single();
        Assert.InRange(pts.Average(p => p.Sx), centre.Sx - 0.02, centre.Sx + 0.02);
        Assert.InRange(pts.Average(p => p.Sy), centre.Sy - 0.02, centre.Sy + 0.02);
    }

    [Fact]
    public void Outline_is_cut_where_the_box_goes_behind_the_camera()
    {
        var rect = EquirectRect.FromScreen(new ViewDirection(0, 0, 90), Aspect, -0.5, -0.5, 0.5, 0.5);
        Assert.Empty(PerspectiveRenderer.Outline(rect, new ViewDirection(180, 0, 90), Aspect));
        var side = PerspectiveRenderer.Outline(rect, new ViewDirection(80, 0, 120), Aspect);
        Assert.NotEmpty(side);
        Assert.All(side.SelectMany(l => l), p => Assert.True(double.IsFinite(p.Sx)));
    }

    [Fact]
    public void Renderer_puts_the_view_centre_at_the_screen_centre()
    {
        // 360×180 equirect where each pixel's blue channel = column, green = row
        const int w = 360, h = 180;
        var src = new byte[w * h * 4];
        for (var y = 0; y < h; y++) for (var x = 0; x < w; x++)
        { var i = (y * w + x) * 4; src[i] = (byte)(x * 255 / w); src[i + 1] = (byte)(y * 255 / h); src[i + 3] = 255; }
        var view = new ViewDirection(-90, 30, 60);  // looking left and up
        var outW = 64; var outH = 36;
        var img = PerspectiveRenderer.Render(src, w, h, view, outW, outH);
        var c = ((outH / 2) * outW + outW / 2) * 4;
        var expect = EquirectPoint.FromAngles(-90, 30);   // u=0.25, v=1/3
        Assert.InRange(img[c], expect.U * 255 - 4, expect.U * 255 + 4);
        Assert.InRange(img[c + 1], expect.V * 255 - 4, expect.V * 255 + 4);
    }

    [Fact]
    public void Finding_takes_the_lcd_reading_through_the_master_offset()
    {
        var rec = new Recording { MasterOffsetSeconds = 16.38 };
        var curve = new DistanceCurve(new[]
        {
            new DistanceSample { TimeSeconds = 136.1, DistanceM = 37.75, Source = DistanceSource.LcdOcr },
            new DistanceSample { TimeSeconds = 140.1, DistanceM = 39.40, Source = DistanceSource.LcdOcr },
        });
        var type = FindingCatalog.Find("KREMA")!;
        var view = new ViewDirection(0, 60, 90);
        var rect = EquirectRect.FromScreen(view, Aspect, -0.1, -0.1, 0.1, 0.1);

        var exact = FindingFactory.Create(rec, Guid.Empty, type, view, rect, 120.0, curve, Array.Empty<Finding>());
        Assert.Equal(37.75, exact.DistanceFromRootM);
        Assert.Equal(MeasurementMethod.LcdOcr, exact.DistanceMethod);
        Assert.Equal(SurfaceZone.Ceiling, exact.Surface);
        Assert.Equal(type.Title + " 1", exact.Title);

        var between = FindingFactory.Create(rec, Guid.Empty, type, view, rect, 122.0, curve, new[] { exact });
        Assert.Equal(MeasurementMethod.Interpolated, between.DistanceMethod);
        Assert.Equal(2, between.Number);

        var outside = FindingFactory.Create(rec, Guid.Empty, type, view, rect, 10.0, curve, Array.Empty<Finding>());
        Assert.Equal(MeasurementMethod.None, outside.DistanceMethod);
    }
}

public class FfmpegHeaderTests
{
    [Fact]
    public void Parses_studio_8k_hevc_header()
    {
        const string s = """
          Duration: 00:04:49.06, start: 0.000000, bitrate: 120217 kb/s
          Stream #0:0[0x1](und): Video: hevc (Main) (hvc1 / 0x31637668), yuv420p(tv, bt709), 7680x3840, 120215 kb/s, 29.97 fps, 29.97 tbr, 30k tbn (default)
            Side data:
          Stream #0:1[0x2](und): Audio: aac (LC) (mp4a / 0x6134706D), 48000 Hz, stereo, fltp, 125 kb/s (default)
        """;
        var h = Windspection.Core.Insta360.FfmpegHeader.Parse(s)!;
        Assert.Equal(7680, h.Width); Assert.Equal(3840, h.Height);
        Assert.Equal(29.97, h.Fps, 2); Assert.Equal(289.06, h.DurationSeconds, 2);
    }
}

public class LcdOcrTests
{
    private static Windspection.Core.Domain.DistanceSample S(double t, double m) => new() { TimeSeconds = t, DistanceM = m };

    [Fact]
    public void Embedded_digit_bank_loads()
    {
        var bank = Windspection.Core.Measurement.LcdDigitBank.Default();
        Assert.Equal(440, bank.Reference.Width);
        Assert.True(bank.Samples.Count >= 10);
    }

    [Fact]
    public void Glare_island_that_the_robot_could_not_drive_to_is_dropped()
    {
        var s = new List<Windspection.Core.Domain.DistanceSample>();
        for (var t = 10.0; t < 20; t += 0.5) s.Add(S(t, 54.5));                 // blown-out display at start
        for (var t = 45.0; t < 120; t += 0.5) s.Add(S(t, 2 + (t - 45) * 0.4));  // real drive
        s.Add(S(80, 3.0));                                                        // single misread
        var kept = Windspection.Core.Measurement.LcdReader.DrivableIslands(s);
        Assert.DoesNotContain(kept, x => x.DistanceM > 40);
        Assert.DoesNotContain(kept, x => x.TimeSeconds == 80 && x.DistanceM == 3.0);
        Assert.True(kept.Count >= 140);
    }

    [Fact]
    public void Audio_offset_is_found()
    {
        var rnd = new Random(1);
        var lens = Enumerable.Range(0, 4000 * 100).Select(_ => (short)0).ToArray();
        for (var i = 0; i < lens.Length; i += 400) { var amp = rnd.Next(0, 20000); for (var j = 0; j < 400 && i + j < lens.Length; j++) lens[i + j] = (short)(j % 2 == 0 ? amp : -amp); }
        var master = lens.Skip(4000 * 16 + 1600).Take(4000 * 70).ToArray();     // Studio trimmed 16.4 s
        Assert.Equal(16.4, Windspection.Core.Measurement.AudioSync.MasterOffsetSeconds(master, lens, 4000), 1);
    }
}

public class MotionStereoTests
{
    [Fact]
    public void Triangulates_a_wall_point_from_straight_motion_and_flips_a_backwards_axis()
    {
        var axis = new Windspection.Core.Geometry.Vec3(0, 0, 1);
        var point = new Windspection.Core.Geometry.Vec3(0.5, 0.1, 0.2);    // 0.55 m to the side
        var dirs = Enumerable.Range(0, 9).Select(k => new Windspection.Core.Geometry.Vec3(point.X, point.Y, point.Z - 0.04 * k).Normalized()).ToList();
        var tri = Windspection.Core.Measurement.MotionStereo.Triangulate(dirs, axis * -1, 0.04)!.Value;   // tunnel end found the other way round
        Assert.Equal(point.Length, tri.RangeM, 3);
        Assert.True(tri.Axis.Z > 0);
        Assert.True(tri.SpreadPercent < 1);
    }

    [Fact]
    public void Size_splits_into_across_and_along_the_blade()
    {
        var view = new Windspection.Core.Geometry.ViewDirection(90, 0, 20);   // looking at the right wall
        var rect = Windspection.Core.Geometry.EquirectRect.FromScreen(view, 1.0, -0.5, -0.25, 0.5, 0.25);
        var (w, l) = Windspection.Core.Measurement.MotionStereo.Size(rect, 1.0, new Windspection.Core.Geometry.Vec3(0, 0, 1));
        Assert.InRange(l, w * 1.7, w * 2.3);   // screen-horizontal edge runs along the blade axis
    }
}

public class LcdFilterTests
{
    private static Windspection.Core.Domain.DistanceSample S(double t, double m) =>
        new() { TimeSeconds = t, DistanceM = m, Confidence = 0.95, Source = Windspection.Core.Domain.DistanceSource.LcdOcr };

    [Fact]
    public void Decimal_swap_is_dropped_but_steady_drive_is_kept()
    {
        // robot at 0.25 m/s; at 45 s the blurred "2.93" was read as "2.03"
        var s = Enumerable.Range(0, 13).Select(i => S(42 + i * 0.5, 2.2 + 0.125 * i)).ToList();
        s[6] = S(45, 2.03);
        var kept = Windspection.Core.Measurement.LcdReader.DropLocalOutliers(s);
        Assert.Equal(12, kept.Count);
        Assert.DoesNotContain(kept, k => k.TimeSeconds == 45);
    }
}
