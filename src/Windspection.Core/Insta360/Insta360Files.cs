using System.Globalization;
using System.Text.RegularExpressions;

namespace Windspection.Core.Insta360;

public enum Insta360FileKind { Lens0, Lens1, Lrv, StitchedVideo, Unknown }

/// <summary>
/// Parsed Insta360 file name, e.g. VID_20261114_094920_00_003.insv.
/// Pattern: PREFIX_yyyyMMdd_HHmmss_LT_NNN where L = lens (0 = back lens, 1 = screen-side lens)
/// and T = type (0 = master, 1 = proxy). ONE RS 1-Inch 360 writes one master per lens
/// (_00_ and _10_) plus an LRV proxy (_11_).
/// </summary>
public sealed record Insta360FileName(string Path, string Prefix, DateTime RecordedAtLocal, int LensDigit, int TypeDigit, int Sequence, string Extension)
{
    private static readonly Regex Pattern = new(
        @"^(?<prefix>VID|LRV|IMG|PRO_VID|PRO_LRV)_(?<date>\d{8})_(?<time>\d{6})_(?<l>\d)(?<t>\d)_(?<seq>\d{3})(?<rest>[^.]*)\.(?<ext>[A-Za-z0-9]+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static Insta360FileName? TryParse(string path)
    {
        // Split on both separators so Windows paths parse the same on any OS.
        var name = path[(path.LastIndexOfAny(new[] { '/', '\\' }) + 1)..];
        var m = Pattern.Match(name);
        if (!m.Success) return null;
        if (!DateTime.TryParseExact(m.Groups["date"].Value + m.Groups["time"].Value, "yyyyMMddHHmmss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) return null;
        return new Insta360FileName(path, m.Groups["prefix"].Value.ToUpperInvariant(), at,
            m.Groups["l"].Value[0] - '0', m.Groups["t"].Value[0] - '0',
            int.Parse(m.Groups["seq"].Value, CultureInfo.InvariantCulture),
            m.Groups["ext"].Value.ToLowerInvariant());
    }

    public Insta360FileKind Kind => (Prefix, Extension, LensDigit, TypeDigit) switch
    {
        (_, "mp4" or "mov", _, _) => Insta360FileKind.StitchedVideo,
        ("LRV" or "PRO_LRV", _, _, _) => Insta360FileKind.Lrv,
        (_, "insv", 0, 0) => Insta360FileKind.Lens0,
        (_, "insv", 1, 0) => Insta360FileKind.Lens1,
        (_, "insv", _, 1) => Insta360FileKind.Lrv,
        _ => Insta360FileKind.Unknown,
    };

    /// <summary>Files of one recording share date, time and sequence number.</summary>
    public string RecordingKey => $"{RecordedAtLocal:yyyyMMdd_HHmmss}_{Sequence:000}";
}

/// <summary>All files of one camera recording, as found on an SD card or in a folder.</summary>
public sealed class RecordingFileSet
{
    public required string Key { get; init; }
    public required DateTime RecordedAtLocal { get; init; }
    public required int Sequence { get; init; }
    public string? Lens0 { get; set; }
    public string? Lens1 { get; set; }
    public string? Lrv { get; set; }
    public List<string> StitchedVideos { get; } = new();
    public long TotalBytes { get; set; }

    /// <summary>Both lens files are present, so a full-resolution 360 video can be stitched.</summary>
    public bool CanStitch => Lens0 is not null && Lens1 is not null;
    public bool HasPreview => Lrv is not null || StitchedVideos.Count > 0;

    public IEnumerable<string> Problems()
    {
        if (Lens0 is null) yield return "Arka lens dosyası (_00_) eksik";
        if (Lens1 is null) yield return "Ön lens dosyası (_10_) eksik";
        if (Lrv is null) yield return "LRV önizleme dosyası eksik";
    }

    public override string ToString() => $"{RecordedAtLocal:yyyy-MM-dd HH:mm:ss} #{Sequence:000}";
}

public static class RecordingScanner
{
    /// <summary>Groups every Insta360 file under <paramref name="root"/> into recordings, oldest first.</summary>
    public static IReadOnlyList<RecordingFileSet> Scan(string root, bool recursive = true)
    {
        var files = Directory.EnumerateFiles(root, "*", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly);
        return Group(files, p => new FileInfo(p).Length);
    }

    public static IReadOnlyList<RecordingFileSet> Group(IEnumerable<string> paths, Func<string, long>? sizeOf = null)
    {
        var sets = new Dictionary<string, RecordingFileSet>();
        foreach (var path in paths)
        {
            var f = Insta360FileName.TryParse(path);
            if (f is null || f.Kind == Insta360FileKind.Unknown) continue;
            if (!sets.TryGetValue(f.RecordingKey, out var set))
                sets[f.RecordingKey] = set = new RecordingFileSet { Key = f.RecordingKey, RecordedAtLocal = f.RecordedAtLocal, Sequence = f.Sequence };
            switch (f.Kind)
            {
                case Insta360FileKind.Lens0: set.Lens0 = path; break;
                case Insta360FileKind.Lens1: set.Lens1 = path; break;
                case Insta360FileKind.Lrv: set.Lrv = path; break;
                case Insta360FileKind.StitchedVideo: set.StitchedVideos.Add(path); break;
            }
            if (sizeOf is not null) set.TotalBytes += sizeOf(path);
        }
        return sets.Values.OrderBy(s => s.RecordedAtLocal).ThenBy(s => s.Sequence).ToList();
    }
}
