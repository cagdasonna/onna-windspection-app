using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace Windspection.App.Player;

public sealed record VideoInfo(int Width, int Height, double Fps, double DurationSeconds);

/// <summary>
/// Decodes an equirectangular video with ffmpeg.exe (hardware decoding when available) and
/// hands out raw BGRA frames. Playback runs at a reduced size (default 3840×1920) so 8K HEVC
/// stays smooth; a paused frame is grabbed again at full size for detail.
/// ffmpeg.exe / ffprobe.exe are looked up next to the app, then on PATH.
/// </summary>
public sealed class FfmpegFrameSource : IDisposable
{
    private Process? _proc;
    private Thread? _reader;
    private volatile bool _stop;
    private readonly object _gate = new();
    private byte[]? _latest;
    private double _latestTime;
    private long _latestSeq;

    public int Width { get; private set; }
    public int Height { get; private set; }

    public static string Tool(string name)
    {
        var local = Path.Combine(AppContext.BaseDirectory, name + ".exe");
        return File.Exists(local) ? local : name;
    }

    public static async Task<VideoInfo> ProbeAsync(string path)
    {
        var psi = new ProcessStartInfo(Tool("ffprobe"))
        {
            RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in new[] { "-v", "error", "-select_streams", "v:0", "-show_entries",
                                  "stream=width,height,r_frame_rate:format=duration", "-of", "default=nw=1", path })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var text = await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();
        var kv = text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                     .Select(l => l.Trim().Split('=', 2)).Where(x => x.Length == 2)
                     .GroupBy(x => x[0]).ToDictionary(g => g.Key, g => g.First()[1]);
        double Rate(string r) { var s = r.Split('/'); return s.Length == 2 ? double.Parse(s[0], CultureInfo.InvariantCulture) / double.Parse(s[1], CultureInfo.InvariantCulture) : double.Parse(r, CultureInfo.InvariantCulture); }
        return new VideoInfo(int.Parse(kv["width"]), int.Parse(kv["height"]), Rate(kv["r_frame_rate"]),
                             double.Parse(kv["duration"], CultureInfo.InvariantCulture));
    }

    /// <summary>Starts real-time playback from <paramref name="startSeconds"/>.</summary>
    public void Start(string path, double startSeconds, int width, int height, double fps)
    {
        Stop();
        Width = width; Height = height;
        _stop = false;
        _proc = Launch(path, startSeconds, width, height, realtime: true, frames: null);
        var frameBytes = width * height * 4;
        _reader = new Thread(() =>
        {
            var stream = _proc.StandardOutput.BaseStream;
            var n = 0L;
            var spare = new byte[frameBytes];
            while (!_stop)
            {
                if (!ReadExactly(stream, spare)) break;
                var t = startSeconds + n++ / fps;
                lock (_gate)
                {
                    // keep only the newest frame; the UI drops frames it cannot draw in time
                    (spare, _latest) = (_latest ?? new byte[frameBytes], spare);
                    _latestTime = t;
                    _latestSeq++;
                }
            }
        }) { IsBackground = true, Name = "ffmpeg-reader" };
        _reader.Start();
    }

    /// <summary>Takes the newest decoded frame if it is newer than <paramref name="seenSeq"/>.</summary>
    public bool TryTakeLatest(ref long seenSeq, Action<byte[], double> use)
    {
        lock (_gate)
        {
            if (_latest is null || _latestSeq == seenSeq) return false;
            seenSeq = _latestSeq;
            use(_latest, _latestTime);
            return true;
        }
    }

    public void Stop()
    {
        _stop = true;
        try { if (_proc is { HasExited: false }) _proc.Kill(); } catch { /* already gone */ }
        _reader?.Join(1000);
        _proc?.Dispose();
        _proc = null; _reader = null;
        lock (_gate) { _latest = null; _latestSeq++; }
    }

    /// <summary>Decodes one frame at an exact time (accurate seek) at the given size.</summary>
    public static async Task<byte[]> GrabFrameAsync(string path, double seconds, int width, int height)
    {
        using var p = Launch(path, seconds, width, height, realtime: false, frames: 1);
        var buf = new byte[width * height * 4];
        var ok = await Task.Run(() => ReadExactly(p.StandardOutput.BaseStream, buf));
        await p.WaitForExitAsync();
        if (!ok) throw new InvalidOperationException($"ffmpeg {seconds:0.00} sn'deki kareyi veremedi.");
        return buf;
    }

    private static Process Launch(string path, double seconds, int width, int height, bool realtime, int? frames)
    {
        var psi = new ProcessStartInfo(Tool("ffmpeg"))
        {
            RedirectStandardOutput = true, RedirectStandardError = false, UseShellExecute = false, CreateNoWindow = true,
        };
        var args = new List<string> { "-v", "error", "-hwaccel", "auto" };
        if (realtime) args.Add("-re");
        args.AddRange(new[] { "-ss", seconds.ToString("0.000", CultureInfo.InvariantCulture), "-i", path, "-an", "-sn" });
        if (frames is { } f) args.AddRange(new[] { "-frames:v", f.ToString(CultureInfo.InvariantCulture) });
        args.AddRange(new[] { "-vf", $"scale={width}:{height}:flags=bilinear,format=bgra", "-f", "rawvideo", "-pix_fmt", "bgra", "-" });
        foreach (var a in args) psi.ArgumentList.Add(a);
        return Process.Start(psi) ?? throw new InvalidOperationException("ffmpeg başlatılamadı. ffmpeg.exe uygulama klasöründe veya PATH'te olmalı.");
    }

    private static bool ReadExactly(Stream s, byte[] buf)
    {
        var off = 0;
        while (off < buf.Length)
        {
            var n = s.Read(buf, off, buf.Length - off);
            if (n <= 0) return false;
            off += n;
        }
        return true;
    }

    public void Dispose() => Stop();
}
