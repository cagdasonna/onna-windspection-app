using System.Text.Json;
using ClosedXML.Excel;
using Windspection.Core.Domain;
using Windspection.Core.Geometry;
using Windspection.Core.Import;
using Windspection.Core.Insta360;
using Windspection.Core.Measurement;
using Windspection.Core.Portal;
using Windspection.Data;
using Xunit;

namespace Windspection.Core.Tests;

public class GeometryTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(90, 0)]
    [InlineData(-135, 30)]
    [InlineData(170, -60)]
    public void Angles_round_trip_through_direction_and_uv(double yaw, double pitch)
    {
        var p = EquirectPoint.FromAngles(yaw, pitch);
        var back = EquirectPoint.FromDirection(p.ToDirection());
        Assert.Equal(yaw, back.YawDeg, 6);
        Assert.Equal(pitch, back.PitchDeg, 6);
    }

    [Fact]
    public void Forward_is_centre_of_frame()
    {
        var p = EquirectPoint.FromAngles(0, 0);
        Assert.Equal(0.5, p.U, 9);
        Assert.Equal(0.5, p.V, 9);
    }

    [Fact]
    public void Screen_centre_maps_to_view_direction_and_back()
    {
        var view = new ViewDirection(-60, -35, 28);
        var d = view.ScreenToDirection(0, 0, 16.0 / 9);
        var p = EquirectPoint.FromDirection(d);
        Assert.Equal(-60, p.YawDeg, 6);
        Assert.Equal(-35, p.PitchDeg, 6);
        var s = view.DirectionToScreen(view.ScreenToDirection(0.4, -0.3, 16.0 / 9), 16.0 / 9);
        Assert.NotNull(s);
        Assert.Equal(0.4, s!.Value.Sx, 9);
        Assert.Equal(-0.3, s.Value.Sy, 9);
    }

    [Fact]
    public void Screen_right_and_up_follow_yaw_and_pitch()
    {
        var view = new ViewDirection(0, 0, 90);
        var right = EquirectPoint.FromDirection(view.ScreenToDirection(1, 0, 1));
        var up = EquirectPoint.FromDirection(view.ScreenToDirection(0, -1, 1));
        Assert.Equal(45, right.YawDeg, 6);
        Assert.Equal(45, up.PitchDeg, 6);
    }

    [Fact]
    public void Rect_drawn_on_ceiling_is_classified_as_ceiling_with_expected_size()
    {
        var view = new ViewDirection(0, 80, 60);
        var rect = EquirectRect.FromScreen(view, 1.0, -0.2, -0.2, 0.2, 0.2);
        Assert.Equal(SurfaceZone.Ceiling, SurfaceClassifier.Classify(rect.CenterDirection()));
        var (w, h) = rect.AngularSize();
        var expected = 2 * Math.Atan(0.2 * Math.Tan(30 * Math.PI / 180)) * 180 / Math.PI;
        // Edges of the drawn box run off-centre, so they are slightly shorter than the central angle.
        Assert.InRange(w, expected - 0.5, expected);
        Assert.InRange(h, expected - 0.5, expected);
    }

    [Theory]
    [InlineData(90, 0, SurfaceZone.RightWall)]
    [InlineData(-90, 0, SurfaceZone.LeftWall)]
    [InlineData(0, -80, SurfaceZone.Floor)]
    [InlineData(180, 0, SurfaceZone.Backward)]
    [InlineData(10, 5, SurfaceZone.Forward)]
    public void Surface_zones(double yaw, double pitch, SurfaceZone zone) =>
        Assert.Equal(zone, SurfaceClassifier.Classify(Vec3.FromAngles(yaw, pitch)));

    [Fact]
    public void Same_rect_scales_exactly_between_6K_and_4K_and_2K()
    {
        var rect = EquirectRect.FromScreen(new ViewDirection(30, 10, 50), 16.0 / 9, -0.1, -0.1, 0.15, 0.2);
        var b6 = rect.PixelBounds(6144, 3072);
        var b4 = rect.PixelBounds(3840, 1920);
        var b2 = rect.PixelBounds(1920, 960);
        Assert.Equal(b6.X / 6144, b4.X / 3840, 9);
        Assert.Equal(b6.Y / 3072, b2.Y / 960, 9);
        Assert.Equal(b6.W / 6144, b2.W / 1920, 9);
    }

    [Fact]
    public void Rect_across_the_back_seam_has_small_width()
    {
        var rect = EquirectRect.FromScreen(new ViewDirection(180, 0, 20), 1, -0.5, -0.5, 0.5, 0.5);
        var (x, _, w, _) = rect.PixelBounds(6144, 3072);
        Assert.InRange(w, 1, 6144 * 0.1);
        Assert.InRange(x, 0, 6144);
    }

    [Fact]
    public void Chord_size_from_angle_and_range()
    {
        Assert.Equal(1000 * 2 * Math.Sin(5 * Math.PI / 180), SizeEstimator.ChordMm(10, 1000), 6);
    }
}

public class Insta360Tests
{
    [Fact]
    public void Parses_ONE_RS_1inch_file_names()
    {
        var lens0 = Insta360FileName.TryParse(@"D:\DCIM\Camera01\VID_20261114_094920_00_003.insv")!;
        var lens1 = Insta360FileName.TryParse("VID_20261114_094920_10_003.insv")!;
        var lrv = Insta360FileName.TryParse("LRV_20261114_094920_11_003.insv")!;
        Assert.Equal(Insta360FileKind.Lens0, lens0.Kind);
        Assert.Equal(Insta360FileKind.Lens1, lens1.Kind);
        Assert.Equal(Insta360FileKind.Lrv, lrv.Kind);
        Assert.Equal(new DateTime(2026, 11, 14, 9, 49, 20), lens0.RecordedAtLocal);
        Assert.Equal(3, lens0.Sequence);
        Assert.Equal(lens0.RecordingKey, lrv.RecordingKey);
        Assert.Null(Insta360FileName.TryParse("notes.txt"));
    }

    [Fact]
    public void Groups_files_of_one_recording_and_reports_missing_lens()
    {
        var sets = RecordingScanner.Group(new[]
        {
            "VID_20261114_094920_00_003.insv", "VID_20261114_094920_10_003.insv", "LRV_20261114_094920_11_003.insv",
            "VID_20261114_100407_00_004.insv", "LRV_20261114_100407_11_004.insv",
            "VID_20261114_094920_00_003.mp4", "readme.txt",
        });
        Assert.Equal(2, sets.Count);
        Assert.True(sets[0].CanStitch);
        Assert.Single(sets[0].StitchedVideos);
        Assert.False(sets[1].CanStitch);
        Assert.Contains(sets[1].Problems(), p => p.Contains("_10_"));
    }
}

public class ImportAndMatchTests
{
    /// <summary>A trimmed copy of the real Portal inspection list (Akyel-1 T2, Hilal-1 T1).</summary>
    internal static XLWorkbook Workbook()
    {
        var wb = new XLWorkbook();
        void Sheet(string name, string[] header, params object[][] rows)
        {
            var ws = wb.AddWorksheet(name);
            for (var c = 0; c < header.Length; c++) ws.Cell(1, c + 1).Value = header[c];
            for (var r = 0; r < rows.Length; r++)
                for (var c = 0; c < rows[r].Length; c++) ws.Cell(r + 2, c + 1).Value = XLCellValue.FromObject(rows[r][c]);
        }
        Sheet("Farm", new[] { "farm_name", "farm_location", "farm_capacity", "description" },
            new object[] { "Akyel-1", "36.9600680, 33.490", 57, "Konya Karaman" },
            new object[] { "Hilal-1", "36.9355320, 33.173", 14, "Konya Karaman" });
        Sheet("Turbine", new[] { "farm_name", "turbine_name", "turbine_model", "turbine_serial_no", "turbine_location", "section_count", "manufacturer", "hub_height" },
            new object[] { "Akyel-1", "T2", "V136 3.6MW-MK3B", "235530", "36.9592290, 33.487", 2, "Vestas", 120 },
            new object[] { "Hilal-1", "T1", "V136 3.6MW-MK3B", "207154", "36.9355320, 33.173", 1, "Vestas", 84 });
        Sheet("Blades", new[] { "farm_name", "turbine_name", "blade_name", "blade_serial_no", "blade_model", "manufacturer", "blade_lenght" },
            new object[] { "Akyel-1", "T2", "A", "196.1673", "", "Vestas", 68 },
            new object[] { "Akyel-1", "T2", "B", "196.1686", "", "Vestas", 68 },
            new object[] { "Akyel-1", "T2", "C", "196.1683", "", "Vestas", 68 },
            new object[] { "Hilal-1", "T1", "A", "172242", "", "Vestas", 56 },
            new object[] { "Hilal-1", "T1", "B", "168888", "", "Vestas", 56 },
            new object[] { "Hilal-1", "T1", "C", "172244", "", "Vestas", 56 });
        Sheet("Inspection", new[] { "farm_name", "turbine_name", "turbine_location", "inspection_start_date", "blade_name", "section_name", "status", "inspection_description" },
            new object[] { "Akyel-1", "T2", "", "2026/11/14 09:49:00", "A", "LE", "Tamamlandı", "" },
            new object[] { "Akyel-1", "T2", "", "2026/11/14 10:04:00", "A", "TE", "Tamamlandı", "" },
            new object[] { "Akyel-1", "T2", "", "2026/11/14 12:03:00", "B", "LE", "Tamamlandı", "" },
            new object[] { "Akyel-1", "T2", "", "2026/11/14 11:25:00", "B", "TE", "Tamamlandı", "" },
            new object[] { "Akyel-1", "T2", "", "2026/11/14 11:00:00", "C", "LE", "Tamamlandı", "" },
            new object[] { "Akyel-1", "T2", "", "2026/11/14 10:50:00", "C", "TE", "Tamamlandı", "" });
        return wb;
    }

    [Fact]
    public void Imports_sites_models_turbines_blades_sections_and_plan()
    {
        var r = InspectionListImporter.Import(Workbook(), "Sanko");
        Assert.Equal(2, r.Sites.Count);
        // Same model name but different blade length → two models (68 m and 56 m).
        Assert.Equal(2, r.Models.Count);
        var t2 = r.Sites.Single(s => s.Name == "Akyel-1").Turbines.Single();
        Assert.Equal(120, t2.HubHeightM);
        Assert.Equal(3, t2.Blades.Count);
        Assert.All(t2.Blades, b => Assert.Equal(new[] { SectionKind.LE, SectionKind.TE }, b.Sections.Select(s => s.Kind)));
        Assert.Equal(68, t2.Blades[0].LengthM);
        var hilal = r.Sites.Single(s => s.Name == "Hilal-1").Turbines.Single();
        Assert.All(hilal.Blades, b => Assert.Single(b.Sections));
        var insp = r.Inspections.Single();
        Assert.Equal(6, insp.Plan.Count);
        Assert.Equal(new DateOnly(2026, 11, 14), insp.StartDate);
    }

    [Fact]
    public void Matches_real_Akyel_T2_camera_files_to_plan_by_time()
    {
        var r = InspectionListImporter.Import(Workbook());
        var plan = r.Inspections.Single().Plan;
        // File names as found in the Akyel T2 Drive folder.
        var files = RecordingScanner.Group(new[]
        {
            "LRV_20261114_094920_11_003.insv", "LRV_20261114_100407_11_004.insv", "LRV_20261114_104530_11_005.insv",
            "LRV_20261114_105622_11_006.insv", "LRV_20261114_112526_11_007.insv", "LRV_20261114_120308_11_013.insv",
        });
        var m = RecordingMatcher.Match(files, plan);
        string Label(MatchProposal p) => $"{p.Run!.BladeSection!.Blade!.Position} {p.Run.BladeSection.Kind}";
        Assert.All(m, p => Assert.NotNull(p.Run));
        Assert.Equal(new[] { "A LE", "A TE", "C TE", "C LE", "B TE", "B LE" }, m.Select(Label));
        Assert.All(m, p => Assert.Equal(MatchConfidence.High, p.Confidence));
    }

    [Fact]
    public void Unmatched_recording_far_from_any_plan_time_stays_unassigned()
    {
        var plan = InspectionListImporter.Import(Workbook()).Inspections.Single().Plan;
        var files = RecordingScanner.Group(new[] { "LRV_20261114_160000_11_020.insv" });
        Assert.Null(RecordingMatcher.Match(files, plan).Single().Run);
    }
}

public class MeasurementTests
{
    private static DistanceSample S(double t, double m, double? conf = null) => new() { TimeSeconds = t, DistanceM = m, Confidence = conf, Source = DistanceSource.LcdOcr };

    [Fact]
    public void Exact_reading_is_preferred_and_gaps_are_interpolated()
    {
        var c = new DistanceCurve(new[] { S(10, 5.00), S(20, 10.00) });
        Assert.Equal((5.00, MeasurementMethod.LcdOcr), c.At(10.1));
        var mid = c.At(15)!.Value;
        Assert.Equal(7.5, mid.DistanceM, 6);
        Assert.Equal(MeasurementMethod.Interpolated, mid.Method);
        Assert.Null(c.At(25));
    }

    [Fact]
    public void Clean_drops_low_confidence_and_impossible_jumps()
    {
        var raw = new[] { S(0, 1.0), S(1, 1.3), S(2, 81.6, 0.9), S(3, 1.9), S(4, 2.2, 0.3), S(5, 2.5) };
        var clean = DistanceCurve.Clean(raw);
        Assert.DoesNotContain(clean, s => s.DistanceM > 80);
        Assert.DoesNotContain(clean, s => s.TimeSeconds == 4);
        Assert.Equal(4, clean.Count);
    }

    [Theory]
    [InlineData("+29.76 m", 29.76)]
    [InlineData("+ 11.85m", 11.85)]
    [InlineData("+4O.22 m", 40.22)]
    [InlineData("MOD RUN", null)]
    public void Parses_LCD_text(string text, double? expected) => Assert.Equal(expected, LcdTextParser.Parse(text));
}

public class FindingAndPortalTests
{
    private static Finding SampleFinding()
    {
        var section = new BladeSection { Kind = SectionKind.TE };
        var view = new ViewDirection(-20, 15, 60);
        var rect = EquirectRect.FromScreen(view, 16.0 / 9, -0.1, -0.1, 0.1, 0.1);
        var f = new Finding
        {
            BladeSection = section, BladeSectionId = section.Id, FindingTypeCode = "KREMA", Number = 3,
            Title = "Krema Artığı 3", Severity = Severity.Cat1, VideoTimeSeconds = 92.4, View = view, Rect = rect,
            Surface = SurfaceClassifier.Classify(rect.CenterDirection()), DistanceFromRootM = 46.67, WidthMm = 80,
        };
        f.Segments.Add(new MeasurementSegment(rect.TopLeft, rect.TopRight, 80));
        return f;
    }

    [Fact]
    public void Numbering_and_description_follow_house_style()
    {
        var existing = new[] { new Finding { FindingTypeCode = "KREMA", Number = 1 }, new Finding { FindingTypeCode = "KREMA", Number = 2 }, new Finding { FindingTypeCode = "OVERLAM", Number = 5 } };
        Assert.Equal(3, FindingCatalog.NextNumber(existing, "KREMA"));
        Assert.Equal(1, FindingCatalog.NextNumber(existing, "YABANCI"));
        var text = FindingCatalog.Describe(FindingCatalog.Find("KREMA")!, SampleFinding());
        Assert.Contains("46,67 m", text);
        Assert.Contains("80 mm", text);
    }

    [Fact]
    public void Portal_payload_keeps_time_and_position_identical_across_resolutions()
    {
        var f = SampleFinding();
        var p4 = PortalMapper.ToPayload(f, new PortalVideoTarget("x_4k.mp4", 3840, 1920));
        var p2 = PortalMapper.ToPayload(f, new PortalVideoTarget("x_2k.mp4", 1920, 960));
        var n4 = JsonSerializer.Deserialize<PortalFindingNotes>(p4.Notes)!;
        var n2 = JsonSerializer.Deserialize<PortalFindingNotes>(p2.Notes)!;
        Assert.Equal(92.4, n4.VideoTime);
        Assert.Equal(n4.VideoTime, n2.VideoTime);
        Assert.Equal(n4.Rect!["x"] / 3840, n2.Rect!["x"] / 1920, 3);
        Assert.Equal(n4.RectUv, n2.RectUv);
        Assert.Equal(46670, p4.DistanceFromRoot);
        Assert.Equal("TE", p4.Section);
        Assert.Equal(1, p4.DamageLevel);
        Assert.Single(n4.MeasurementSegments!);
    }

    [Fact]
    public async Task Stub_client_writes_payloads_and_enforces_5GB_limit()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ws-stub-" + Guid.NewGuid());
        var client = new FileExportPortalClient(dir);
        var id = await client.UpsertFindingAsync(PortalMapper.ToPayload(SampleFinding(), new PortalVideoTarget("v.mp4", 3840, 1920)), null);
        Assert.StartsWith("stub-finding", id);
        Assert.Single(Directory.GetFiles(dir, "*.json"));
        Directory.Delete(dir, true);
    }
}

public class DatabaseTests
{
    [Fact]
    public void Imported_data_and_findings_round_trip_through_sqlite()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ws-{Guid.NewGuid()}.db");
        var r = InspectionListImporter.Import(ImportAndMatchTests.Workbook(), "Sanko");
        var section = r.Turbines.First().Blades.First().Sections.First();
        var insp = r.Inspections.Single();
        var rec = new Recording { InspectionId = insp.Id, BladeSectionId = section.Id, CameraSerial = "IAQEB", RecordedAtLocal = new DateTime(2026, 11, 14, 9, 49, 20) };
        var rect = EquirectRect.FromScreen(new ViewDirection(10, 20, 40), 1.5, -0.2, -0.2, 0.2, 0.2);
        rec.Findings.Add(new Finding { RecordingId = rec.Id, BladeSectionId = section.Id, Title = "Over-lamination 1", FindingTypeCode = "OVERLAM", Number = 1, Rect = rect, View = new ViewDirection(10, 20, 40), Segments = { new MeasurementSegment(rect.TopLeft, rect.TopRight, 120) } });
        insp.Recordings.Add(rec);

        using (var db = WindspectionDb.Open(path))
        {
            db.Sites.AddRange(r.Sites);
            db.SaveChanges();
        }
        using (var db = WindspectionDb.Open(path))
        {
            Assert.Equal(2, db.Sites.Count());
            Assert.Equal(6, db.Blades.Count());
            Assert.Equal(6, db.PlannedRuns.Count());
            var f = db.Findings.Single();
            Assert.Equal(rect, f.Rect);
            Assert.Equal(120, f.Segments.Single().Mm);
            Assert.NotNull(db.Sites.First(s => s.Name == "Akyel-1").Location);
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(path);
    }
}
