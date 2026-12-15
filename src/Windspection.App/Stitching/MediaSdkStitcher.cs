using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Windspection.Core.Insta360;

namespace Windspection.App.Stitching;

/// <summary>
/// Makes the 360 video from the two lens files with Insta360 MediaSDK (the SDK's own
/// command-line stitcher, <c>MediaSDK\MediaSDKTest.exe</c> next to the app). Uses the NVIDIA GPU.
///
/// FlowState is turned off on purpose: the picture then stays fixed to the robot, so the
/// display and the blade axis do not drift in the frame — better for reading the distance
/// and for measuring findings. Studio's output levels the horizon and trims the start.
/// </summary>
public static class MediaSdkStitcher
{
    private static readonly Regex Progress = new(@"process\s*=\s*(\d+)%", RegexOptions.Compiled);

    public static string? StitcherPath()
    {
        var p = Path.Combine(AppContext.BaseDirectory, "MediaSDK", "MediaSDKTest.exe");
        return File.Exists(p) ? p : null;
    }

    /// <summary>Output name: the folder name ("Akyel2-T1-a-LE") + "-360.mp4"; "-360-sdk.mp4" if a Studio file already has that name.</summary>
    public static string OutputPathFor(RecordingFileSet set)
    {
        var dir = Path.GetDirectoryName(set.Lens0!)!;
        var name = Path.GetFileName(dir);
        if (Insta360FileName.TryParse(name + ".mp4") is not null || string.IsNullOrWhiteSpace(name)) name = set.Key;
        var p = Path.Combine(dir, name + "-360.mp4");
        return File.Exists(p) ? Path.Combine(dir, name + "-360-sdk.mp4") : p;
    }

    public static async Task<string> StitchAsync(RecordingFileSet set, string output, int width, int height,
                                                 IProgress<int> progress, CancellationToken ct, IProgress<string>? log = null)
    {
        var exe = StitcherPath() ?? throw new InvalidOperationException("MediaSDK bulunamadı: uygulama klasöründe MediaSDK\\MediaSDKTest.exe olmalı.");
        if (!set.CanStitch) throw new InvalidOperationException("İki lens dosyası (VID_…_00_ ve VID_…_10_) gerekli.");

        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in new[]
                 {
                     "-inputs", set.Lens0!, set.Lens1!,
                     "-output", output,
                     "-stitch_type", "optflow",
                     "-output_size", $"{width}x{height}",
                     "-disable_flowstate",
                     "-enable_h265_encoder",          // NVENC H.264 stops at 4096 px wide
                 })
            psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("MediaSDK başlatılamadı.");
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
        var text = new StringBuilder();
        string? error = null;

        // The stitcher rewrites its progress line with '\r', so read characters, not lines.
        var outTask = Task.Run(() =>
        {
            var line = new StringBuilder();
            int c;
            while ((c = p.StandardOutput.Read()) >= 0)
            {
                if (c is '\r' or '\n')
                {
                    var l = line.ToString(); line.Clear();
                    if (l.Length == 0) continue;
                    text.AppendLine(l);
                    var m = Progress.Match(l);
                    if (m.Success) progress.Report(int.Parse(m.Groups[1].Value));
                    else log?.Report(l);
                    if (l.StartsWith("error:", StringComparison.OrdinalIgnoreCase)) error = l[6..].Trim();
                }
                else line.Append((char)c);
            }
        });
        var errTask = Task.Run(() =>
        {
            var err = new StringBuilder();
            string? l;
            while ((l = p.StandardError.ReadLine()) is not null) { err.AppendLine(l); log?.Report(l); }
            return err.ToString();
        });
        await p.WaitForExitAsync(ct);
        await outTask;
        text.Append(await errTask);
        File.WriteAllText(output + ".log", text.ToString());

        if (error is not null || p.ExitCode != 0 || !File.Exists(output) || new FileInfo(output).Length == 0)
            throw new InvalidOperationException($"Dikiş başarısız{(error is null ? "" : ": " + error)} (kod {p.ExitCode}). Ayrıntı: {output}.log");
        return output;
    }
}
