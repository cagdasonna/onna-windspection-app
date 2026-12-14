using Windspection.Core.Geometry;

namespace Windspection.Core.Domain;

/// <summary>
/// Bulgu. Its position is stored resolution-independently (time in seconds + normalized
/// equirectangular coordinates), so the same finding lands on the same spot in the 6K master
/// and in any 4K/2K copy made from it.
/// </summary>
public class Finding : Entity
{
    public Guid RecordingId { get; set; }
    public Recording? Recording { get; set; }
    public Guid BladeSectionId { get; set; }
    public BladeSection? BladeSection { get; set; }

    /// <summary>Sequence within blade + section + type, used in titles ("Krema Artığı 3").</summary>
    public int Number { get; set; }
    public string Title { get; set; } = "";
    public string FindingTypeCode { get; set; } = "";
    public Severity Severity { get; set; } = Severity.Cat2;
    /// <summary>Portal "Etki Skoru" (0–10).</summary>
    public int ImpactScore { get; set; } = 1;
    public AnalysisPurpose Purpose { get; set; } = AnalysisPurpose.General;
    public string Description { get; set; } = "";

    // Where in the video
    public double VideoTimeSeconds { get; set; }
    /// <summary>End time for long findings marked start → end (e.g. an over-lamination strip).</summary>
    public double? VideoTimeEndSeconds { get; set; }
    public ViewDirection View { get; set; }
    public EquirectRect Rect { get; set; }
    public SurfaceZone Surface { get; set; }

    // Where on the blade
    public double DistanceFromRootM { get; set; }
    public double? DistanceEndFromRootM { get; set; }
    public MeasurementMethod DistanceMethod { get; set; } = MeasurementMethod.Manual;

    // Size
    public double? WidthMm { get; set; }
    public double? LengthMm { get; set; }
    public double? DepthMm { get; set; }
    public MeasurementMethod SizeMethod { get; set; } = MeasurementMethod.None;
    public List<MeasurementSegment> Segments { get; set; } = new();

    public FindingStatus Status { get; set; } = FindingStatus.Draft;
    public string? CreatedBy { get; set; }
    public string? UpdatedBy { get; set; }
    public List<FindingImage> Images { get; set; } = new();
}

/// <summary>Portal CAT scale. Definitions as printed in Portal reports.</summary>
public enum Severity
{
    /// <summary>CAT-1 — Gözlem. Aksiyon gerekmez; kayıt altında tutulur.</summary>
    Cat1 = 1,
    /// <summary>CAT-2 — Küçük bulgu veya doğrulanmamış şüphe. Bir sonraki inspection'da izlenir.</summary>
    Cat2 = 2,
    /// <summary>CAT-3 — Tamir 6 ay içinde planlanır.</summary>
    Cat3 = 3,
    /// <summary>CAT-4 — Ciddi hasar. Tamir 3 ay içinde yapılır, hasar izlenir.</summary>
    Cat4 = 4,
    /// <summary>CAT-5 — Kritik hasar. Türbin durdurulur.</summary>
    Cat5 = 5,
}

public static class SeverityExtensions
{
    public static string Label(this Severity s) => $"CAT-{(int)s}";

    public static string Meaning(this Severity s) => s switch
    {
        Severity.Cat1 => "Gözlem. Aksiyon gerekmez; kayıt altında tutulur.",
        Severity.Cat2 => "Küçük bulgu veya doğrulanmamış şüphe. Bir sonraki inspection'da izlenir.",
        Severity.Cat3 => "Tamir 6 ay içinde planlanır.",
        Severity.Cat4 => "Ciddi hasar. Tamir 3 ay içinde yapılır, hasar izlenir.",
        Severity.Cat5 => "Kritik hasar. Türbin durdurulur.",
        _ => "",
    };
}

/// <summary>Portal "Analiz amacı".</summary>
public enum AnalysisPurpose { General, DamageDetection, RepairIdentification }

public enum FindingStatus { Draft, Reviewed, Approved, Rejected }

public enum MeasurementMethod
{
    None,
    Manual,
    /// <summary>Read from the robot's LCD in the video (OCR).</summary>
    LcdOcr,
    RobotLog,
    /// <summary>Between two distance readings (linear).</summary>
    Interpolated,
    /// <summary>Length along the blade from start/end distances.</summary>
    StartEnd,
    /// <summary>Angular size × estimated range to the wall (blade geometry).</summary>
    GeometryEstimate,
    LaserScale,
    PointCloud,
}

/// <summary>A measured line on the image: two normalized equirect points and its length in mm (Portal measurementSegments).</summary>
public record MeasurementSegment(EquirectPoint A, EquirectPoint B, double Mm);

public class FindingImage : Entity
{
    public Guid FindingId { get; set; }
    public string Path { get; set; } = "";
    public FindingImageKind Kind { get; set; }
}

/// <summary>Matches Portal image captions.</summary>
public enum FindingImageKind { MeasurementView, CleanView, VideoCapture, Attachment }
