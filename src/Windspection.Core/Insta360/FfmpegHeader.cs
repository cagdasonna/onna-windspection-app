using System.Globalization;
using System.Text.RegularExpressions;

namespace Windspection.Core.Insta360;

/// <summary>Parses the stream summary that <c>ffmpeg -i file</c> prints on stderr.</summary>
public static class FfmpegHeader
{
    private static readonly Regex Duration = new(@"Duration:\s*(\d+):(\d{2}):(\d{2}(?:\.\d+)?)", RegexOptions.Compiled);
    private static readonly Regex VideoLine = new(@"Stream #\d+:\d+.*?:\s*Video:(?<rest>.*)", RegexOptions.Compiled);
    private static readonly Regex Size = new(@"\b(\d{2,5})x(\d{2,5})\b", RegexOptions.Compiled);
    private static readonly Regex Fps = new(@"([\d.]+)\s*(?:fps|tbr)\b", RegexOptions.Compiled);

    public sealed record Info(int Width, int Height, double Fps, double DurationSeconds);

    public static Info? Parse(string stderr)
    {
        var v = VideoLine.Match(stderr);
        var d = Duration.Match(stderr);
        if (!v.Success || !d.Success) return null;
        var rest = v.Groups["rest"].Value;
        var size = Size.Match(rest);
        var fps = Fps.Match(rest);
        if (!size.Success || !fps.Success) return null;
        var ci = CultureInfo.InvariantCulture;
        var dur = int.Parse(d.Groups[1].Value, ci) * 3600 + int.Parse(d.Groups[2].Value, ci) * 60 + double.Parse(d.Groups[3].Value, ci);
        return new Info(int.Parse(size.Groups[1].Value, ci), int.Parse(size.Groups[2].Value, ci), double.Parse(fps.Groups[1].Value, ci), dur);
    }
}
