namespace Windspection.Core.Domain;

/// <summary>A finding type with the team's house title and standard sentence.</summary>
public sealed record FindingType(string Code, string Title, Severity DefaultSeverity, string Template, bool Numbered = true);

/// <summary>
/// One list of finding types, so reports aggregate cleanly. Today the same type appears under
/// several names in Portal reports (Krema Artığı / Yapıştırıcı artığı / Sarkan yapıştırıcı artığı);
/// the catalog keeps one title per type. Placeholders: {W}, {L} (mm), {D} (m from root), {S} (surface).
/// </summary>
public static class FindingCatalog
{
    public static readonly IReadOnlyList<FindingType> Default = new[]
    {
        new FindingType("OVERLAM", "Over-lamination", Severity.Cat1,
            "{W} mm x {L} mm boyutlarında mevcut laminat üzerine lokal olarak ilave elyaf takviye katmanlarının (Over-lamination) uygulandığı bir yapısal onarım görülmektedir."),
        new FindingType("KREMA", "Krema Artığı", Severity.Cat1,
            "Kökten {D} m mesafede, {S} üzerinde yaklaşık {W} mm boyutunda yapıştırıcı (krema) artığı görülmektedir."),
        new FindingType("YABANCI", "Bilinmeyen Cisim", Severity.Cat1,
            "Kökten {D} m mesafede, {S} üzerinde yaklaşık {L} mm uzunluğunda yabancı cisim görülmektedir."),
        new FindingType("ISIK", "Işık Geçirgenliği", Severity.Cat2,
            "Kökten {D} m mesafede, {S} üzerinde ışık geçirgenliği / katman anomalisi görülmektedir."),
        new FindingType("FABTAMIR", "Geçmiş Fabrikasyon Tamiratı", Severity.Cat1,
            "Kökten {D} m mesafede geçmişte uygulanmış fabrikasyon tamiratı görülmektedir."),
        new FindingType("SAPAN", "Sapan Güçlendirme", Severity.Cat1,
            "Kökten {D} m mesafede sapan pozisyonunda güçlendirme uygulaması görülmektedir."),
        new FindingType("DESTEK", "Destek Bloğu", Severity.Cat2,
            "Kökten {D} m mesafede yapıştırmalı destek bloğu (takoz) uygulaması görülmektedir."),
        new FindingType("RENK", "Yüzeyde Renk Değişimi", Severity.Cat1,
            "Kökten {D} m mesafede, {S} üzerinde renk değişimi görülmektedir."),
        new FindingType("DELAM", "Delaminasyon", Severity.Cat3,
            "Kökten {D} m mesafede, {S} üzerinde {W} mm x {L} mm boyutlarında katmanlar arası ayrılma (delaminasyon) görülmektedir. Onarım önerilir."),
        new FindingType("CATLAK", "Çatlak", Severity.Cat3,
            "Kökten {D} m mesafede, {S} üzerinde yaklaşık {L} mm uzunluğunda çatlak görülmektedir; yapısal bütünlüğü tehdit edebilir."),
        new FindingType("BONDLINE", "Yapıştırma Hattı Açılması", Severity.Cat3,
            "Kökten {D} m mesafede yapıştırma (bond) hattında yaklaşık {L} mm açılma görülmektedir."),
        new FindingType("OPNOT", "Operasyonel Not", Severity.Cat1,
            "[Operasyonel not – hasar değildir]", Numbered: false),
    };

    public static FindingType? Find(string code) => Default.FirstOrDefault(t => t.Code == code);

    /// <summary>Fills a type's sentence from a finding's measured values; unknown values stay as "?".</summary>
    public static string Describe(FindingType type, Finding f)
    {
        string Mm(double? v) => v is null ? "?" : Math.Round(v.Value).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return type.Template
            .Replace("{W}", Mm(f.WidthMm))
            .Replace("{L}", Mm(f.LengthMm))
            .Replace("{D}", f.DistanceFromRootM.ToString("0.00", System.Globalization.CultureInfo.GetCultureInfo("tr-TR")))
            .Replace("{S}", Geometry.SurfaceClassifier.Turkish(f.Surface));
    }

    /// <summary>
    /// Next number for a title within one blade section ("Krema Artığı 3"). Numbering follows
    /// the team's practice: per blade + section + type.
    /// </summary>
    public static int NextNumber(IEnumerable<Finding> existingInSection, string typeCode) =>
        existingInSection.Where(x => x.FindingTypeCode == typeCode).Select(x => x.Number).DefaultIfEmpty(0).Max() + 1;

    public static string TitleFor(FindingType type, int number) => type.Numbered ? $"{type.Title} {number}" : type.Title;
}
