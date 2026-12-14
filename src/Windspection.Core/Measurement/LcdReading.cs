using System.Globalization;
using System.Text.RegularExpressions;
using Windspection.Core.Geometry;

namespace Windspection.Core.Measurement;

/// <summary>
/// Where the robot's LCD sits in the 360 frame. The camera is fixed on the robot, so after
/// direction lock the LCD stays at the same yaw/pitch for the whole run (typically yaw −40…−80°,
/// pitch −30…−45°). Set once per robot/camera mount and reused.
/// </summary>
public sealed record LcdRegion(ViewDirection View, int CropWidth = 640, int CropHeight = 360);

/// <summary>Reads the metre value from video frames. Implementations: OCR engine on Windows (Windows.Media.Ocr or Tesseract).</summary>
public interface ILcdReader
{
    /// <summary>Samples the LCD every <paramref name="stepSeconds"/> and returns raw readings (clean them with <see cref="DistanceCurve.Clean"/>).</summary>
    IAsyncEnumerable<Domain.DistanceSample> ReadAsync(string videoPath, LcdRegion region, double stepSeconds = 0.5, CancellationToken ct = default);
}

public static class LcdTextParser
{
    // The LCD shows e.g. "+29.76 m". OCR often confuses characters, so accept common look-alikes.
    private static readonly Regex Metres = new(@"(?<sign>[+\-])?\s*(?<int>\d{1,3})\s*[.,:]\s*(?<frac>\d{1,3})\s*m\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Parses an OCR line into metres, or null if no "NN.NN m" value is found.</summary>
    public static double? Parse(string? ocrText)
    {
        if (string.IsNullOrWhiteSpace(ocrText)) return null;
        var t = ocrText.Replace('O', '0').Replace('o', '0').Replace('l', '1').Replace('I', '1').Replace('S', '5');
        var m = Metres.Match(t);
        if (!m.Success) return null;
        var value = double.Parse($"{m.Groups["int"].Value}.{m.Groups["frac"].Value}", CultureInfo.InvariantCulture);
        return m.Groups["sign"].Value == "-" ? -value : value;
    }
}
