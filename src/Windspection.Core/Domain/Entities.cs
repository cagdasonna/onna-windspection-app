namespace Windspection.Core.Domain;

/// <summary>Base for every stored record. Ids are GUIDs so records created offline never collide.</summary>
public abstract class Entity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Id of the matching record in Onna Portal, once synced.</summary>
    public string? PortalId { get; set; }
}

public class Customer : Entity
{
    public string Name { get; set; } = "";
    public List<Site> Sites { get; set; } = new();
}

/// <summary>Saha / santral (Portal: Farm).</summary>
public class Site : Entity
{
    public string Name { get; set; } = "";
    public Guid? CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public GeoPoint? Location { get; set; }
    public double? CapacityMw { get; set; }
    public string? Description { get; set; }
    public List<Turbine> Turbines { get; set; } = new();
    public List<Inspection> Inspections { get; set; } = new();
}

public readonly record struct GeoPoint(double Latitude, double Longitude)
{
    /// <summary>Parses "36.9600680, 33.490..." as written in the Portal inspection list.</summary>
    public static GeoPoint? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2) return null;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        return double.TryParse(parts[0], System.Globalization.NumberStyles.Float, inv, out var lat)
            && double.TryParse(parts[1], System.Globalization.NumberStyles.Float, inv, out var lon)
            ? new GeoPoint(lat, lon) : null;
    }

    public override string ToString() =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Latitude:0.0000000}, {Longitude:0.0000000}");
}

/// <summary>
/// Türbin modeli: blade length and the blade-section template live here, so every turbine
/// of the model gets the same blades and sections automatically.
/// </summary>
public class TurbineModel : Entity
{
    public string Manufacturer { get; set; } = "";
    public string Name { get; set; } = "";              // e.g. "V136 3.6MW-MK3B"
    public double? RatedPowerMw { get; set; }
    public double? RotorDiameterM { get; set; }
    public double BladeLengthM { get; set; }
    public string? BladeModel { get; set; }
    public List<SectionTemplate> Sections { get; set; } = new();

    public override string ToString() => $"{Manufacturer} {Name}".Trim();
}

/// <summary>One row of a model's section template (1–3 rows per model).</summary>
public class SectionTemplate : Entity
{
    public Guid TurbineModelId { get; set; }
    public SectionKind Kind { get; set; }
    public int Order { get; set; }
    public double StartFromRootM { get; set; }
    public double? EndFromRootM { get; set; }
    /// <summary>How far the robot can travel in this section (often shorter than the blade).</summary>
    public double? RobotReachM { get; set; }
}

public enum SectionKind
{
    /// <summary>Ön kenar (leading edge chamber).</summary>
    LE,
    /// <summary>Orta kuşak (shear-web / middle chamber).</summary>
    SW,
    /// <summary>Arka kenar / kılıç kenarı (trailing edge chamber).</summary>
    TE,
}

public class Turbine : Entity
{
    public Guid SiteId { get; set; }
    public Site? Site { get; set; }
    public string Name { get; set; } = "";              // T1 … T15
    public Guid? TurbineModelId { get; set; }
    public TurbineModel? Model { get; set; }
    public string? SerialNo { get; set; }
    public double? HubHeightM { get; set; }
    public GeoPoint? Location { get; set; }
    public List<Blade> Blades { get; set; } = new();
}

/// <summary>Kanat. Position A/B/C equals Portal "Kanat 1/2/3".</summary>
public class Blade : Entity
{
    public Guid TurbineId { get; set; }
    public Turbine? Turbine { get; set; }
    public BladePosition Position { get; set; }
    public string? SerialNo { get; set; }
    public string? Manufacturer { get; set; }
    public string? BladeModel { get; set; }
    /// <summary>Copied from the model; may be overridden per blade.</summary>
    public double LengthM { get; set; }
    public List<BladeSection> Sections { get; set; } = new();

    public int PortalNumber => (int)Position + 1;
}

public enum BladePosition { A = 0, B = 1, C = 2 }

/// <summary>Kanat bölümü. Every finding belongs to exactly one section.</summary>
public class BladeSection : Entity
{
    public Guid BladeId { get; set; }
    public Blade? Blade { get; set; }
    public SectionKind Kind { get; set; }
    public double StartFromRootM { get; set; }
    public double? EndFromRootM { get; set; }
}

/// <summary>Denetim (Portal: projects-v2 project).</summary>
public class Inspection : Entity
{
    public Guid SiteId { get; set; }
    public Site? Site { get; set; }
    public string Name { get; set; } = "";
    public DateOnly StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public InspectionStatus Status { get; set; } = InspectionStatus.Planned;
    public List<PlannedRun> Plan { get; set; } = new();
    public List<Recording> Recordings { get; set; } = new();
}

public enum InspectionStatus { Planned, InProgress, Reviewing, Completed }

/// <summary>
/// One planned/recorded robot run: turbine + blade + section + start time.
/// Comes from the Portal "Inspection" sheet; used to match camera files automatically.
/// </summary>
public class PlannedRun : Entity
{
    public Guid InspectionId { get; set; }
    public Guid BladeSectionId { get; set; }
    public BladeSection? BladeSection { get; set; }
    public DateTime? StartLocal { get; set; }
    public string? Status { get; set; }
    public string? Note { get; set; }
}

/// <summary>Kayıt: one robot run filmed by the 360 camera, tied to one blade section.</summary>
public class Recording : Entity
{
    public Guid InspectionId { get; set; }
    public Guid? BladeSectionId { get; set; }
    public BladeSection? BladeSection { get; set; }
    public string CameraSerial { get; set; } = "";
    public DateTime RecordedAtLocal { get; set; }
    public string? Lens0Path { get; set; }
    public string? Lens1Path { get; set; }
    public string? LrvPath { get; set; }
    public string? MasterPath { get; set; }          // stitched equirectangular mp4 (Studio: 5888x2944 or 7680x3840)
    /// <summary>
    /// Master (stitched) time = lens time - this offset. Insta360 Studio trims the start
    /// (Akyel2 T1-A-LE: 16.4 s). Found by audio cross-correlation of master vs lens file.
    /// </summary>
    public double MasterOffsetSeconds { get; set; }
    public string? PortalCopyPath { get; set; }      // 4K/2K copy for the Portal
    public string? MasterSha256 { get; set; }
    public double? DurationSeconds { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public double? FrameRate { get; set; }
    public RecordingStatus Status { get; set; } = RecordingStatus.Imported;
    public List<DistanceSample> DistanceCurve { get; set; } = new();
    public List<Finding> Findings { get; set; } = new();
}

public enum RecordingStatus { Imported, Matched, Stitching, Stitched, InReview, Reviewed, Approved, InPortal }

/// <summary>One point of the time → distance-from-root curve.</summary>
public class DistanceSample : Entity
{
    public Guid RecordingId { get; set; }
    public double TimeSeconds { get; set; }
    public double DistanceM { get; set; }
    public DistanceSource Source { get; set; }
    public double? Confidence { get; set; }
}

public enum DistanceSource { LcdOcr, RobotLog, Manual, Interpolated }
