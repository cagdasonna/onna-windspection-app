using System.Text.Json;
using System.Text.Json.Serialization;
using Windspection.Core.Domain;
using Windspection.Core.Geometry;

namespace Windspection.Core.Portal;

// Portal integration is deliberately last (decision 14.12.2026): this file fixes the shapes and
// the interface; the HTTP endpoints are filled in once the Portal team confirms /api/v1/.
// Field names follow the finding JSON seen in Portal (Denetim › Genel Bilgiler › Ham Veri).

public sealed record PortalPoint([property: JsonPropertyName("x")] double X, [property: JsonPropertyName("y")] double Y);

public sealed record PortalMeasurementSegment(
    [property: JsonPropertyName("a")] PortalPoint A,
    [property: JsonPropertyName("b")] PortalPoint B,
    [property: JsonPropertyName("mm")] double Mm,
    [property: JsonPropertyName("mid")] PortalPoint Mid);

/// <summary>Contents of the Portal finding's "notes" JSON.</summary>
public sealed record PortalFindingNotes
{
    [JsonPropertyName("annotation_id")] public string AnnotationId { get; init; } = "";
    [JsonPropertyName("video_time")] public double VideoTime { get; init; }
    [JsonPropertyName("position")] public Dictionary<string, double>? Position { get; init; }
    [JsonPropertyName("distanceFromRoot")] public double DistanceFromRoot { get; init; }
    [JsonPropertyName("width")] public double? Width { get; init; }
    [JsonPropertyName("length")] public double? Length { get; init; }
    [JsonPropertyName("depth")] public double? Depth { get; init; }
    [JsonPropertyName("severity")] public int Severity { get; init; }
    [JsonPropertyName("filename")] public string Filename { get; init; } = "";
    [JsonPropertyName("room")] public string Room { get; init; } = "";
    /// <summary>Pixel box in the target (Portal) video.</summary>
    [JsonPropertyName("rect")] public Dictionary<string, double>? Rect { get; init; }
    /// <summary>The four corners as unit directions on the sphere (resolution independent).</summary>
    [JsonPropertyName("rect3d")] public List<Dictionary<string, double>>? Rect3d { get; init; }
    [JsonPropertyName("measurementSegments")] public List<PortalMeasurementSegment>? MeasurementSegments { get; init; }
    /// <summary>Normalized equirect corners, kept so the App can re-import its own data losslessly.</summary>
    [JsonPropertyName("windspection_rect_uv")] public List<PortalPoint>? RectUv { get; init; }
}

public sealed record PortalFindingPayload
{
    [JsonPropertyName("title")] public string Title { get; init; } = "";
    [JsonPropertyName("description")] public string Description { get; init; } = "";
    [JsonPropertyName("damage_level")] public int DamageLevel { get; init; }
    [JsonPropertyName("impact_score")] public int ImpactScore { get; init; }
    [JsonPropertyName("section")] public string Section { get; init; } = "";
    /// <summary>Millimetres, as shown in the Portal ("Uzaklık: 40189mm").</summary>
    [JsonPropertyName("distance_from_root")] public double DistanceFromRoot { get; init; }
    [JsonPropertyName("surface_angle")] public double SurfaceAngle { get; init; }
    [JsonPropertyName("inspection_id")] public string? InspectionId { get; init; }
    [JsonPropertyName("notes")] public string Notes { get; init; } = "";
}

public sealed record PortalVideoTarget(string FileName, int Width, int Height);

public static class PortalMapper
{
    public static readonly JsonSerializerOptions Json = new() { WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>
    /// Builds the Portal payload for a finding on a given Portal video copy. Time is copied as is
    /// and the rectangle is rescaled to the copy's resolution, so the finding sits on the same
    /// spot at the same second in 6K, 4K or 2K.
    /// </summary>
    public static PortalFindingPayload ToPayload(Finding f, PortalVideoTarget video, string? portalInspectionId = null)
    {
        var (x, y, w, h) = f.Rect.PixelBounds(video.Width, video.Height);
        var center = f.Rect.CenterDirection();
        var corners = f.Rect.Corners.ToList();

        PortalPoint Px(EquirectPoint p) { var (px, py) = p.ToPixel(video.Width, video.Height); return new PortalPoint(Math.Round(px, 1), Math.Round(py, 1)); }

        var notes = new PortalFindingNotes
        {
            AnnotationId = f.Id.ToString(),
            VideoTime = Math.Round(f.VideoTimeSeconds, 3),
            Position = new() { ["x"] = center.X, ["y"] = center.Y, ["z"] = center.Z },
            DistanceFromRoot = Math.Round(f.DistanceFromRootM * 1000),
            Width = f.WidthMm, Length = f.LengthMm, Depth = f.DepthMm,
            Severity = (int)f.Severity,
            Filename = video.FileName,
            Room = f.BladeSection?.Kind.ToString() ?? "",
            Rect = new() { ["x"] = Math.Round(x, 1), ["y"] = Math.Round(y, 1), ["w"] = Math.Round(w, 1), ["h"] = Math.Round(h, 1) },
            Rect3d = corners.Select(c => { var d = c.ToDirection(); return new Dictionary<string, double> { ["x"] = d.X, ["y"] = d.Y, ["z"] = d.Z }; }).ToList(),
            MeasurementSegments = f.Segments.Count == 0 ? null : f.Segments.Select(s =>
            {
                var a = Px(s.A); var b = Px(s.B);
                return new PortalMeasurementSegment(a, b, Math.Round(s.Mm), new PortalPoint((a.X + b.X) / 2, (a.Y + b.Y) / 2));
            }).ToList(),
            RectUv = corners.Select(c => new PortalPoint(c.U, c.V)).ToList(),
        };

        return new PortalFindingPayload
        {
            Title = f.Title,
            Description = f.Description,
            DamageLevel = (int)f.Severity,
            ImpactScore = f.ImpactScore,
            Section = f.BladeSection?.Kind.ToString() ?? "",
            DistanceFromRoot = Math.Round(f.DistanceFromRootM * 1000),
            SurfaceAngle = Math.Round(f.Rect.Center.YawDeg, 1),
            InspectionId = portalInspectionId,
            Notes = JsonSerializer.Serialize(notes, Json),
        };
    }
}

/// <summary>What the App needs from the Portal. Endpoints are filled in last.</summary>
public interface IPortalClient
{
    Task<string> EnsureSiteAsync(Site site, CancellationToken ct = default);
    Task<string> EnsureTurbineAsync(Turbine turbine, string portalSiteId, CancellationToken ct = default);
    Task<string> EnsureBladeAsync(Blade blade, string portalTurbineId, CancellationToken ct = default);
    Task<string> EnsureProjectAsync(Inspection inspection, string portalSiteId, CancellationToken ct = default);
    /// <summary>Uploads a Portal copy (≤ 5 GB) and links it to turbine/blade/section.</summary>
    Task<string> UploadVideoAsync(Recording recording, string filePath, string portalProjectId, IProgress<double>? progress = null, CancellationToken ct = default);
    Task<string> UpsertFindingAsync(PortalFindingPayload payload, string? existingPortalId, CancellationToken ct = default);
    Task UploadFindingImageAsync(string portalFindingId, FindingImage image, CancellationToken ct = default);
    Task DeleteFindingAsync(string portalFindingId, CancellationToken ct = default);
}

/// <summary>
/// Stand-in until the Portal API is confirmed: writes everything the real client would send
/// into a folder (one JSON per call, files copied), so the payloads can be reviewed and the
/// mapping tested end to end. Returns stable fake ids.
/// </summary>
public sealed class FileExportPortalClient(string outputFolder) : IPortalClient
{
    private int _counter;

    private async Task<string> WriteAsync(string kind, object body, CancellationToken ct)
    {
        Directory.CreateDirectory(outputFolder);
        var id = $"stub-{kind}-{Interlocked.Increment(ref _counter):0000}";
        var path = Path.Combine(outputFolder, $"{id}.json");
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(body, new JsonSerializerOptions { WriteIndented = true }), ct);
        return id;
    }

    public Task<string> EnsureSiteAsync(Site site, CancellationToken ct = default) =>
        site.PortalId is { } id ? Task.FromResult(id) : WriteAsync("farm", new { farm_name = site.Name, farm_location = site.Location?.ToString(), farm_capacity = site.CapacityMw, description = site.Description }, ct);

    public Task<string> EnsureTurbineAsync(Turbine t, string portalSiteId, CancellationToken ct = default) =>
        t.PortalId is { } id ? Task.FromResult(id) : WriteAsync("turbine", new { farm = portalSiteId, turbine_name = t.Name, turbine_model = t.Model?.Name, turbine_serial_no = t.SerialNo, turbine_location = t.Location?.ToString(), section_count = t.Model?.Sections.Count, manufacturer = t.Model?.Manufacturer, hub_height = t.HubHeightM }, ct);

    public Task<string> EnsureBladeAsync(Blade b, string portalTurbineId, CancellationToken ct = default) =>
        b.PortalId is { } id ? Task.FromResult(id) : WriteAsync("blade", new { turbine = portalTurbineId, blade_name = b.Position.ToString(), blade_serial_no = b.SerialNo, blade_model = b.BladeModel, manufacturer = b.Manufacturer, blade_lenght = b.LengthM }, ct);

    public Task<string> EnsureProjectAsync(Inspection i, string portalSiteId, CancellationToken ct = default) =>
        i.PortalId is { } id ? Task.FromResult(id) : WriteAsync("project", new { farm = portalSiteId, name = i.Name, start = i.StartDate, end = i.EndDate }, ct);

    public async Task<string> UploadVideoAsync(Recording r, string filePath, string portalProjectId, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        const long PortalLimit = 5L * 1024 * 1024 * 1024;
        var size = new FileInfo(filePath).Length;
        if (size > PortalLimit) throw new InvalidOperationException($"Portal en fazla 5 GB video kabul ediyor; dosya {size / 1e9:0.0} GB.");
        progress?.Report(1);
        return await WriteAsync("video", new { project = portalProjectId, file = Path.GetFileName(filePath), bytes = size, section = r.BladeSection?.Kind.ToString(), recorded_at = r.RecordedAtLocal }, ct);
    }

    public Task<string> UpsertFindingAsync(PortalFindingPayload payload, string? existingPortalId, CancellationToken ct = default) =>
        existingPortalId is not null ? WriteAsync("finding-update", new { id = existingPortalId, payload }, ct) : WriteAsync("finding", payload, ct);

    public Task UploadFindingImageAsync(string portalFindingId, FindingImage image, CancellationToken ct = default) =>
        WriteAsync("image", new { finding = portalFindingId, caption = image.Kind.ToString(), file = Path.GetFileName(image.Path) }, ct);

    public Task DeleteFindingAsync(string portalFindingId, CancellationToken ct = default) =>
        WriteAsync("finding-delete", new { id = portalFindingId }, ct);
}
