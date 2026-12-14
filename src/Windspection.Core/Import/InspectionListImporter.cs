using System.Globalization;
using ClosedXML.Excel;
using Windspection.Core.Domain;

namespace Windspection.Core.Import;

/// <summary>
/// Reads the Portal "Listeden yükle" workbook (sheets Farm, Turbine, Blades, Inspection — the
/// Sanko_Akyel_Turbine_Inspection_List format) into the app's domain objects.
/// </summary>
public static class InspectionListImporter
{
    public sealed class Result
    {
        public List<Site> Sites { get; } = new();
        public List<TurbineModel> Models { get; } = new();
        public List<Inspection> Inspections { get; } = new();
        public List<string> Warnings { get; } = new();
        public IEnumerable<Turbine> Turbines => Sites.SelectMany(s => s.Turbines);
    }

    public static Result Import(string xlsxPath, string? customerName = null)
    {
        using var wb = new XLWorkbook(xlsxPath);
        return Import(wb, customerName);
    }

    public static Result Import(XLWorkbook wb, string? customerName = null)
    {
        var r = new Result();
        var customer = customerName is null ? null : new Customer { Name = customerName };

        // --- Farm ---
        foreach (var row in Rows(wb, "Farm"))
        {
            var site = new Site
            {
                Name = row.Get("farm_name"),
                Location = GeoPoint.TryParse(row.Get("farm_location")),
                CapacityMw = row.GetDouble("farm_capacity"),
                Description = row.GetOrNull("description"),
                Customer = customer,
                CustomerId = customer?.Id,
            };
            if (site.Name.Length > 0) r.Sites.Add(site);
        }
        Site SiteFor(string name)
        {
            var s = r.Sites.FirstOrDefault(x => Same(x.Name, name));
            if (s is null)
            {
                s = new Site { Name = name, Customer = customer, CustomerId = customer?.Id };
                r.Sites.Add(s);
                r.Warnings.Add($"'{name}' sahası Farm sayfasında yok; otomatik eklendi.");
            }
            return s;
        }

        // --- Blades (read first: blade length per turbine feeds the model template) ---
        var bladeRows = Rows(wb, "Blades").ToList();

        // --- Inspection rows tell which section kinds a turbine really has ---
        var inspRows = Rows(wb, "Inspection").ToList();

        // --- Turbine ---
        foreach (var row in Rows(wb, "Turbine"))
        {
            var site = SiteFor(row.Get("farm_name"));
            var modelName = row.Get("turbine_model");
            var manufacturer = row.Get("manufacturer");
            var sectionCount = (int)(row.GetDouble("section_count") ?? 0);
            var turbineName = row.Get("turbine_name");
            var lengths = bladeRows.Where(b => Same(b.Get("farm_name"), site.Name) && Same(b.Get("turbine_name"), turbineName))
                                   .Select(b => b.GetDouble("blade_lenght") ?? b.GetDouble("blade_length")).Where(x => x is > 0).Select(x => x!.Value).ToList();
            var bladeLength = lengths.Count > 0 ? lengths.Max() : 0;

            var kindsSeen = inspRows.Where(i => Same(i.Get("farm_name"), site.Name) && Same(i.Get("turbine_name"), turbineName))
                                    .Select(i => ParseSection(i.Get("section_name"))).Where(k => k is not null).Select(k => k!.Value)
                                    .Distinct().OrderBy(k => k).ToList();

            var model = r.Models.FirstOrDefault(m => Same(m.Name, modelName) && Same(m.Manufacturer, manufacturer) && Math.Abs(m.BladeLengthM - bladeLength) < 0.01);
            if (model is null)
            {
                model = new TurbineModel { Name = modelName, Manufacturer = manufacturer, BladeLengthM = bladeLength };
                var kinds = kindsSeen.Count > 0 && (sectionCount == 0 || kindsSeen.Count == sectionCount) ? kindsSeen : DefaultSections(sectionCount);
                if (kindsSeen.Count > 0 && sectionCount > 0 && kindsSeen.Count != sectionCount)
                    r.Warnings.Add($"{site.Name} {turbineName}: section_count={sectionCount} ama denetim satırlarında {string.Join("/", kindsSeen)} var; varsayılan şablon kullanıldı.");
                model.Sections = kinds.Select((k, i) => new SectionTemplate { TurbineModelId = model.Id, Kind = k, Order = i, StartFromRootM = 0, EndFromRootM = bladeLength > 0 ? bladeLength : null }).ToList();
                r.Models.Add(model);
            }

            var turbine = new Turbine
            {
                Name = turbineName,
                SiteId = site.Id,
                Site = site,
                Model = model,
                TurbineModelId = model.Id,
                SerialNo = NullIfPlaceholder(row.GetOrNull("turbine_serial_no")),
                HubHeightM = row.GetDouble("hub_height"),
                Location = GeoPoint.TryParse(row.Get("turbine_location")),
            };
            if (turbine.SerialNo is null && row.GetOrNull("turbine_serial_no") is { } raw)
                r.Warnings.Add($"{site.Name} {turbineName}: seri no '{raw}' yer tutucu görünüyor.");

            foreach (var b in bladeRows.Where(b => Same(b.Get("farm_name"), site.Name) && Same(b.Get("turbine_name"), turbineName)))
            {
                if (!Enum.TryParse<BladePosition>(b.Get("blade_name"), true, out var pos)) continue;
                var serial = b.GetOrNull("blade_serial_no")?.Trim();
                var blade = new Blade
                {
                    TurbineId = turbine.Id,
                    Turbine = turbine,
                    Position = pos,
                    SerialNo = serial,
                    Manufacturer = b.GetOrNull("manufacturer"),
                    BladeModel = b.GetOrNull("blade_model"),
                    LengthM = b.GetDouble("blade_lenght") ?? b.GetDouble("blade_length") ?? bladeLength,
                };
                if (serial is not null && serial.StartsWith("999.", StringComparison.Ordinal))
                    r.Warnings.Add($"{site.Name} {turbineName} {pos}: kanat seri no '{serial}' yer tutucu görünüyor.");
                blade.Sections = BladeFactory.SectionsFor(blade, model);
                turbine.Blades.Add(blade);
            }
            if (turbine.Blades.Count == 0) BladeFactory.AddDefaultBlades(turbine, model);
            site.Turbines.Add(turbine);
        }

        // --- Inspection: one Inspection per site, one PlannedRun per row ---
        foreach (var group in inspRows.GroupBy(i => i.Get("farm_name"), StringComparer.OrdinalIgnoreCase))
        {
            var site = SiteFor(group.Key);
            var runs = new List<PlannedRun>();
            var insp = new Inspection { SiteId = site.Id, Site = site, Name = $"{site.Name} iç kanat denetimi" };
            foreach (var row in group)
            {
                var turbine = site.Turbines.FirstOrDefault(t => Same(t.Name, row.Get("turbine_name")));
                var kind = ParseSection(row.Get("section_name"));
                Enum.TryParse<BladePosition>(row.Get("blade_name"), true, out var pos);
                var section = turbine?.Blades.FirstOrDefault(b => b.Position == pos)?.Sections.FirstOrDefault(s => s.Kind == kind);
                if (section is null)
                {
                    r.Warnings.Add($"{site.Name} {row.Get("turbine_name")} {row.Get("blade_name")} {row.Get("section_name")}: türbin/kanat/bölüm bulunamadı, satır atlandı.");
                    continue;
                }
                runs.Add(new PlannedRun
                {
                    InspectionId = insp.Id,
                    BladeSection = section,
                    BladeSectionId = section.Id,
                    StartLocal = row.GetDateTime("inspection_start_date"),
                    Status = row.GetOrNull("status"),
                    Note = row.GetOrNull("inspection_description") ?? row.GetOrNull("inspection_descrip"),
                });
            }
            var dates = runs.Where(p => p.StartLocal is not null).Select(p => DateOnly.FromDateTime(p.StartLocal!.Value)).ToList();
            if (dates.Count > 0) { insp.StartDate = dates.Min(); insp.EndDate = dates.Max(); }
            insp.Plan = runs.OrderBy(p => p.StartLocal).ToList();
            site.Inspections.Add(insp);
            r.Inspections.Add(insp);
        }
        return r;
    }

    public static IReadOnlyList<SectionKind> DefaultSections(int count) => count switch
    {
        1 => new[] { SectionKind.SW },
        3 => new[] { SectionKind.LE, SectionKind.SW, SectionKind.TE },
        _ => new[] { SectionKind.LE, SectionKind.TE },
    };

    public static SectionKind? ParseSection(string? text) =>
        Enum.TryParse<SectionKind>(text?.Trim(), true, out var k) ? k : null;

    private static string? NullIfPlaceholder(string? serial)
    {
        if (string.IsNullOrWhiteSpace(serial)) return null;
        var s = serial.Trim();
        return s.Length <= 1 ? null : s; // "0", "1", "2", "3" are placeholders in the current list
    }

    private static bool Same(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    // ----- tiny sheet reader: header row → dictionary per row -----

    internal sealed class SheetRow(Dictionary<string, IXLCell> cells)
    {
        public string Get(string col) => GetOrNull(col) ?? "";

        public string? GetOrNull(string col)
        {
            if (!cells.TryGetValue(col, out var c)) return null;
            var s = c.GetFormattedString().Trim();
            return s.Length == 0 ? null : s;
        }

        public double? GetDouble(string col)
        {
            if (!cells.TryGetValue(col, out var c) || c.IsEmpty()) return null;
            if (c.DataType == XLDataType.Number) return c.GetDouble();
            var s = c.GetString().Trim().Replace(',', '.');
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
        }

        public DateTime? GetDateTime(string col)
        {
            if (!cells.TryGetValue(col, out var c) || c.IsEmpty()) return null;
            if (c.DataType == XLDataType.DateTime) return c.GetDateTime();
            var s = c.GetString().Trim();
            string[] formats = { "yyyy/MM/dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss", "yyyy/MM/dd HH:mm", "dd.MM.yyyy HH:mm", "yyyy-MM-ddTHH:mm:ss" };
            return DateTime.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
        }
    }

    internal static IEnumerable<SheetRow> Rows(XLWorkbook wb, string sheet)
    {
        if (!wb.TryGetWorksheet(sheet, out var ws)) yield break;
        var used = ws.RangeUsed();
        if (used is null) yield break;
        var header = used.FirstRow().Cells().Select(c => c.GetString().Trim().ToLowerInvariant()).ToList();
        foreach (var row in used.RowsUsed().Skip(1))
        {
            var dict = new Dictionary<string, IXLCell>();
            for (var i = 0; i < header.Count; i++)
                if (header[i].Length > 0) dict[header[i]] = row.Cell(i + 1);
            yield return new SheetRow(dict);
        }
    }
}

public static class BladeFactory
{
    /// <summary>Creates the blade's sections from its turbine model's template.</summary>
    public static List<BladeSection> SectionsFor(Blade blade, TurbineModel model) =>
        model.Sections.OrderBy(s => s.Order).Select(t => new BladeSection
        {
            BladeId = blade.Id,
            Blade = blade,
            Kind = t.Kind,
            StartFromRootM = t.StartFromRootM,
            EndFromRootM = t.EndFromRootM is null ? null : Math.Min(t.EndFromRootM.Value, blade.LengthM > 0 ? blade.LengthM : t.EndFromRootM.Value),
        }).ToList();

    /// <summary>Adds blades A, B, C with sections from the model (used when a turbine is created by hand).</summary>
    public static void AddDefaultBlades(Turbine turbine, TurbineModel model)
    {
        foreach (var pos in Enum.GetValues<BladePosition>())
        {
            var blade = new Blade { TurbineId = turbine.Id, Turbine = turbine, Position = pos, LengthM = model.BladeLengthM };
            blade.Sections = SectionsFor(blade, model);
            turbine.Blades.Add(blade);
        }
    }
}
