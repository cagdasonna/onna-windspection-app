using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Windspection.Core.Domain;
using Windspection.Core.Insta360;
using Windspection.Core.Measurement;

namespace Windspection.App.Player;

/// <summary>Result of reading the robot display for one recording.</summary>
public sealed record LcdResult(List<DistanceSample> Samples, double MasterOffsetSeconds, int FramesRead);

/// <summary>
/// Prepares the time → distance curve for a stitched video without user action:
/// finds the rear-lens file (<c>VID_…_10_…insv</c>) next to the video, reads the robot display
/// in it (~2 frames/s), finds Studio's trim offset from the sound, and caches the result under
/// %LOCALAPPDATA%\Windspection\lcd so the second opening is instant.
/// </summary>
public static class LcdPreparation
{
    private static readonly Regex PtsTime = new(@"pts_time:\s*([-\d.]+)", RegexOptions.Compiled);

    public static string? FindRearLens(string masterPath)
    {
        var dir = Path.GetDirectoryName(masterPath);
        if (dir is null || !Directory.Exists(dir)) return null;
        return RecordingScanner.Scan(dir, recursive: false).Select(s => s.Lens1).FirstOrDefault(p => p is not null);
    }

    // v2: one-digit display layout ("+D.DD" below 10 m), glare rejection, local outlier filter.
    private const string ReaderVersion = "v2";

    private static string CachePath(string kind, params string[] files)
    {
        var parts = files.Select(f => { var fi = new FileInfo(f); return $"{fi.FullName}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}"; });
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("|", parts) + "|" + kind + ReaderVersion)))[..16];
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Windspection", "lcd");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, $"{kind}-{key}.json");
    }

    /// <summary>
    /// Display readings belong to the lens file; the time offset belongs to the pair (video, lens),
    /// because Studio trims the start and the in-app (MediaSDK) stitch does not. Both are cached
    /// separately, so opening the other 360 video of the same recording only re-measures the offset.
    /// </summary>
    public static async Task<LcdResult> PrepareAsync(string masterPath, string lensPath, IProgress<string> progress, CancellationToken ct)
    {
        var readPath = CachePath("lcd", lensPath);
        List<DistanceSample> samples; int frames;
        if (File.Exists(readPath))
            (samples, frames) = ReadSamples(readPath);
        else
        {
            var reader = new LcdReader(LcdDigitBank.Default());
            progress.Report("Metraj: robot ekranı okunuyor…");
            var readings = await Task.Run(() => ReadDisplay(lensPath, reader, progress, ct), ct);
            samples = LcdReader.Consistent(readings);
            frames = readings.Count;
            await File.WriteAllTextAsync(readPath, JsonSerializer.Serialize(new
            {
                samples = samples.Select(s => new { t = Math.Round(s.TimeSeconds, 3), m = s.DistanceM, conf = Math.Round(s.Confidence ?? 0, 3) }),
                frames,
            }), ct);
        }

        var offPath = CachePath("offset", masterPath, lensPath);
        double offset;
        if (File.Exists(offPath))
            offset = JsonDocument.Parse(File.ReadAllText(offPath)).RootElement.GetProperty("master_offset_s").GetDouble();
        else
        {
            progress.Report("Metraj: video ile lens arasındaki kayma bulunuyor…");
            var master = await AudioAsync(masterPath, 120, ct);
            var lens = await AudioAsync(lensPath, 180, ct);
            offset = await Task.Run(() => AudioSync.MasterOffsetSeconds(master, lens, 4000), ct);
            await File.WriteAllTextAsync(offPath, JsonSerializer.Serialize(new { master_offset_s = offset }), ct);
        }
        return new LcdResult(samples, offset, frames);
    }

    /// <summary>Reads the same format as tools/lcd-ocr: {"samples":[{"t","m","conf"}], "frames"}.</summary>
    public static (List<DistanceSample> Samples, int Frames) ReadSamples(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var samples = doc.RootElement.GetProperty("samples").EnumerateArray().Select(s => new DistanceSample
        {
            TimeSeconds = s.GetProperty("t").GetDouble(),
            DistanceM = s.GetProperty("m").GetDouble(),
            Confidence = s.TryGetProperty("conf", out var c) ? c.GetDouble() : null,
            Source = DistanceSource.LcdOcr,
        }).ToList();
        var frames = doc.RootElement.TryGetProperty("frames", out var f) ? f.GetInt32() : 0;
        return (samples, frames);
    }

    private static List<(double, double?, double)> ReadDisplay(string lensPath, LcdReader reader, IProgress<string> progress, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(FfmpegFrameSource.Tool("ffmpeg"))
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in new[] { "-hide_banner", "-v", "info", "-skip_frame", "nokey", "-i", lensPath, "-an", "-sn",
                                  "-vf", LcdReader.FfmpegCropFilter + ",format=gray,showinfo", "-fps_mode", "passthrough",
                                  "-f", "rawvideo", "-pix_fmt", "gray", "-" })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("ffmpeg başlatılamadı.");
        using var reg = ct.Register(() => { try { p.Kill(); } catch { } });

        var times = new List<double>();
        var stderr = Task.Run(() =>
        {
            string? line;
            while ((line = p.StandardError.ReadLine()) is not null)
            {
                var m = PtsTime.Match(line);
                if (m.Success && line.Contains("Parsed_showinfo"))
                    lock (times) times.Add(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
            }
        });

        var size = LcdReader.CropWidth * LcdReader.CropHeight;
        var frames = new List<byte[]>();
        var stream = p.StandardOutput.BaseStream;
        while (true)
        {
            var buf = new byte[size];
            var off = 0;
            while (off < size) { var n = stream.Read(buf, off, size - off); if (n <= 0) break; off += n; }
            if (off < size) break;
            frames.Add(buf);
            if (frames.Count % 40 == 0) progress.Report($"Metraj: {frames.Count} kare çözüldü…");
        }
        p.WaitForExit();
        stderr.Wait();
        ct.ThrowIfCancellationRequested();

        var fps = 30000.0 / 1001;
        var result = new (double, double?, double)[frames.Count];
        progress.Report($"Metraj: {frames.Count} karede ekran okunuyor…");
        Parallel.For(0, frames.Count, new ParallelOptions { CancellationToken = ct }, i =>
        {
            var t = i < times.Count ? times[i] : i * 15 / fps;   // showinfo time; fallback: GOP of 15
            var (m, c) = reader.Read(new GrayImage(LcdReader.CropWidth, LcdReader.CropHeight, frames[i]));
            result[i] = (t, m, c);
        });
        return result.ToList();
    }

    private static async Task<short[]> AudioAsync(string path, int seconds, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(FfmpegFrameSource.Tool("ffmpeg"))
        {
            RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in new[] { "-v", "error", "-i", path, "-vn", "-ac", "1", "-ar", "4000", "-t", seconds.ToString(CultureInfo.InvariantCulture), "-f", "s16le", "-" })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("ffmpeg başlatılamadı.");
        using var ms = new MemoryStream();
        await p.StandardOutput.BaseStream.CopyToAsync(ms, ct);
        await p.WaitForExitAsync(ct);
        var bytes = ms.ToArray();
        var samples = new short[bytes.Length / 2];
        Buffer.BlockCopy(bytes, 0, samples, 0, samples.Length * 2);
        return samples;
    }
}
