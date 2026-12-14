using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Windspection.Core.Domain;

namespace Windspection.Data;

/// <summary>Local SQLite database (works offline in the field). The central server stores the same model.</summary>
public class WindspectionDb(DbContextOptions<WindspectionDb> options) : DbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Site> Sites => Set<Site>();
    public DbSet<TurbineModel> TurbineModels => Set<TurbineModel>();
    public DbSet<Turbine> Turbines => Set<Turbine>();
    public DbSet<Blade> Blades => Set<Blade>();
    public DbSet<BladeSection> BladeSections => Set<BladeSection>();
    public DbSet<Inspection> Inspections => Set<Inspection>();
    public DbSet<PlannedRun> PlannedRuns => Set<PlannedRun>();
    public DbSet<Recording> Recordings => Set<Recording>();
    public DbSet<DistanceSample> DistanceSamples => Set<DistanceSample>();
    public DbSet<Finding> Findings => Set<Finding>();
    public DbSet<FindingImage> FindingImages => Set<FindingImage>();

    public static WindspectionDb Open(string path)
    {
        var options = new DbContextOptionsBuilder<WindspectionDb>().UseSqlite($"Data Source={path}").Options;
        var db = new WindspectionDb(options);
        db.Database.EnsureCreated();
        return db;
    }

    private static Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<T, string> JsonConverter<T>() =>
        new(v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null), v => JsonSerializer.Deserialize<T>(v, (JsonSerializerOptions?)null)!);

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Site>().Property(s => s.Location).HasConversion(JsonConverter<GeoPoint?>());
        b.Entity<Turbine>().Property(t => t.Location).HasConversion(JsonConverter<GeoPoint?>());
        b.Entity<Site>().HasMany(s => s.Turbines).WithOne(t => t.Site!).HasForeignKey(t => t.SiteId);
        b.Entity<Site>().HasMany(s => s.Inspections).WithOne(i => i.Site!).HasForeignKey(i => i.SiteId);
        b.Entity<Customer>().HasMany(c => c.Sites).WithOne(s => s.Customer).HasForeignKey(s => s.CustomerId);
        b.Entity<TurbineModel>().HasMany(m => m.Sections).WithOne().HasForeignKey(s => s.TurbineModelId);
        b.Entity<Turbine>().HasOne(t => t.Model).WithMany().HasForeignKey(t => t.TurbineModelId);
        b.Entity<Turbine>().HasMany(t => t.Blades).WithOne(x => x.Turbine!).HasForeignKey(x => x.TurbineId);
        b.Entity<Blade>().HasMany(x => x.Sections).WithOne(s => s.Blade!).HasForeignKey(s => s.BladeId);
        b.Entity<Blade>().HasIndex(x => new { x.TurbineId, x.Position }).IsUnique();
        b.Entity<Inspection>().HasMany(i => i.Plan).WithOne().HasForeignKey(p => p.InspectionId);
        b.Entity<Inspection>().HasMany(i => i.Recordings).WithOne().HasForeignKey(r => r.InspectionId);
        b.Entity<PlannedRun>().HasOne(p => p.BladeSection).WithMany().HasForeignKey(p => p.BladeSectionId);
        b.Entity<Recording>().HasOne(r => r.BladeSection).WithMany().HasForeignKey(r => r.BladeSectionId);
        b.Entity<Recording>().HasMany(r => r.DistanceCurve).WithOne().HasForeignKey(d => d.RecordingId);
        b.Entity<Recording>().HasMany(r => r.Findings).WithOne(f => f.Recording!).HasForeignKey(f => f.RecordingId);
        b.Entity<Recording>().HasIndex(r => r.MasterSha256);

        var f = b.Entity<Finding>();
        f.HasOne(x => x.BladeSection).WithMany().HasForeignKey(x => x.BladeSectionId).OnDelete(DeleteBehavior.Restrict);
        f.HasMany(x => x.Images).WithOne().HasForeignKey(i => i.FindingId);
        // Small value types are stored as JSON text: readable in the DB and stable across versions.
        f.Property(x => x.View).HasConversion(JsonConverter<Windspection.Core.Geometry.ViewDirection>());
        f.Property(x => x.Rect).HasConversion(JsonConverter<Windspection.Core.Geometry.EquirectRect>());
        f.Property(x => x.Segments).HasConversion(
            v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
            v => JsonSerializer.Deserialize<List<MeasurementSegment>>(v, (JsonSerializerOptions?)null) ?? new(),
            new ValueComparer<List<MeasurementSegment>>((a, c) => a!.SequenceEqual(c!), v => v.Aggregate(0, (h, s) => HashCode.Combine(h, s.GetHashCode())), v => v.ToList()));
        f.HasIndex(x => new { x.BladeSectionId, x.FindingTypeCode, x.Number });
    }
}
