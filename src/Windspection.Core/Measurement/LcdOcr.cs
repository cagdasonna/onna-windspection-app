using Windspection.Core.Domain;

namespace Windspection.Core.Measurement;

/// <summary>8-bit grayscale image, rows tightly packed.</summary>
public sealed class GrayImage
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }

    public GrayImage(int width, int height, byte[] pixels)
    {
        if (pixels.Length < width * height) throw new ArgumentException("Görüntü verisi kısa.");
        Width = width; Height = height; Pixels = pixels;
    }

    public byte this[int x, int y] => Pixels[y * Width + x];

    public double Mean()
    {
        long s = 0;
        for (var i = 0; i < Width * Height; i++) s += Pixels[i];
        return (double)s / (Width * Height);
    }
}

/// <summary>
/// Reads the robot's distance display ("+DD.DD m") from the rear lens (<c>VID_…_10_…insv</c>).
/// The display is bolted to the robot, so in the lens image it is always in the same place
/// (upside down). ffmpeg cuts that region out and turns it 180° (<see cref="FfmpegCropFilter"/>);
/// this class aligns each cut to a reference cut and recognises the four digits by comparing
/// them with digit samples taken from real recordings (<see cref="LcdDigitBank"/>).
/// Tesseract cannot read this blurred dot-matrix display; template matching can.
/// </summary>
public sealed class LcdReader
{
    /// <summary>ffmpeg filter for the ONE RS 1-Inch rear lens (2944×2880): display region, turned 180°.</summary>
    public const string FfmpegCropFilter = "crop=440:260:1140:690,rotate=PI";
    public const int CropWidth = 440, CropHeight = 260;

    // Digit cells in the reference cut. The display writes "+DD.DD m" from 10 m on and
    // "+D.DD m" below 10 m, where the whole number moves one place to the left.
    private static readonly int[] SlotsTwoDigit = { 124, 154, 207, 237 };  // tens, units, tenths, hundredths
    private static readonly int[] SlotsOneDigit = { 124, 177, 207 };       // units, tenths, hundredths
    private const int SlotY = 92, Cell = 30, Margin = 4, MaxShift = 24;

    private readonly LcdDigitBank _bank;

    public LcdReader(LcdDigitBank bank) => _bank = bank;

    /// <summary>Shift (dx, dy) that best aligns <paramref name="im"/> with the bank's reference cut.</summary>
    public (int Dx, int Dy, double Score) Register(GrayImage im)
    {
        var reference = _bank.Reference;
        // coarse: every 4th pixel, steps of 4 px
        (int, int, double) best = (0, 0, double.MinValue);
        for (var dy = -MaxShift; dy <= MaxShift; dy += 4)
            for (var dx = -MaxShift; dx <= MaxShift; dx += 4)
            {
                var s = ShiftNcc(reference, im, dx, dy, 4);
                if (s > best.Item3) best = (dx, dy, s);
            }
        var (cx, cy, _) = best;
        best = (cx, cy, double.MinValue);
        for (var dy = cy - 3; dy <= cy + 3; dy++)
            for (var dx = cx - 3; dx <= cx + 3; dx++)
            {
                var s = ShiftNcc(reference, im, dx, dy, 1);
                if (s > best.Item3) best = (dx, dy, s);
            }
        return best;
    }

    /// <summary>NCC between reference(x, y) and image(x + dx, y + dy) over the inner part of the cut.</summary>
    private static double ShiftNcc(GrayImage a, GrayImage b, int dx, int dy, int step)
    {
        const int border = MaxShift + 4;
        double sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0; var n = 0;
        for (var y = border; y < a.Height - border; y += step)
            for (var x = border; x < a.Width - border; x += step)
            {
                double va = a[x, y], vb = b[x + dx, y + dy];
                sa += va; sb += vb; saa += va * va; sbb += vb * vb; sab += va * vb; n++;
            }
        var cov = sab - sa * sb / n;
        var den = Math.Sqrt((saa - sa * sa / n) * (sbb - sb * sb / n));
        return den < 1e-9 ? 0 : cov / den;
    }

    /// <summary>The four digit cells (with a small margin to absorb leftover shift).</summary>
    public float[][] Cells(GrayImage im, int dx, int dy, int margin = Margin) => Cells(im, dx, dy, SlotsTwoDigit, margin);

    private static float[][] Cells(GrayImage im, int dx, int dy, int[] slots, int margin)
    {
        var size = Cell + 2 * margin;
        var cells = new float[slots.Length][];
        for (var k = 0; k < slots.Length; k++)
        {
            var c = new float[size * size];
            int x0 = slots[k] + dx - margin, y0 = SlotY + dy - margin;
            for (var y = 0; y < size; y++)
                for (var x = 0; x < size; x++)
                    c[y * size + x] = im[Math.Clamp(x0 + x, 0, im.Width - 1), Math.Clamp(y0 + y, 0, im.Height - 1)];
            cells[k] = c;
        }
        return cells;
    }

    /// <summary>Adds the digits of a cut whose display value is known (e.g. "+30.96" or "+8.12").</summary>
    public void Learn(GrayImage im, string text)
    {
        var (dx, dy, _) = Register(im);
        var digits = text.TrimStart('+').Replace(".", "");
        var slots = digits.Length == 3 ? SlotsOneDigit : SlotsTwoDigit;
        if (digits.Length != slots.Length) throw new ArgumentException($"Beklenen biçim +D.DD veya +DD.DD: {text}");
        var cells = Cells(im, dx, dy, slots, 0);
        for (var k = 0; k < slots.Length; k++) _bank.Add(digits[k], cells[k]);
    }

    /// <summary>Reads one cut. Null when the display is dark, out of place or unreadable.</summary>
    public (double? Meters, double Confidence) Read(GrayImage im)
    {
        if (im.Mean() < 20) return (null, 0);
        var (dx, dy, _) = Register(im);
        if (Math.Abs(dx) >= MaxShift || Math.Abs(dy) >= MaxShift) return (null, 0);
        // Blown-out display (bright backlight against the dark blade, glare at the tip): unreadable.
        if (SaturatedFraction(im, dx, dy) >= 0.25) return (null, 0);
        // Below 10 m the left half of the units cell of "+DD.DD" holds only the gap before the
        // decimal point. A narrow "1" in that place looks the same, so then both layouts are tried.
        var two = ReadLayout(im, dx, dy, SlotsTwoDigit);
        if (GapRatio(im, dx, dy) >= 0.2) return two.Meters is null ? (null, 0) : two;
        var one = ReadLayout(im, dx, dy, SlotsOneDigit);
        var best = one.Confidence >= two.Confidence ? one : two;
        return best.Meters is null ? (null, 0) : best;
    }

    /// <summary>Share of fully saturated pixels on the distance line.</summary>
    internal static double SaturatedFraction(GrayImage im, int dx, int dy)
    {
        int n = 0, sat = 0;
        for (var y = SlotY; y < SlotY + Cell; y++)
            for (var x = 100; x < 300; x++) { n++; if (Px(im, x + dx, y + dy) >= 250) sat++; }
        return (double)sat / n;
    }

    /// <summary>
    /// Brightness of the upper left part of the units cell, between background (0) and lit
    /// segments (1): about 0.1 when the display shows "+D.DD", 0.5–0.9 for "+DD.DD".
    /// </summary>
    internal static double GapRatio(GrayImage im, int dx, int dy)
    {
        var lit = Percentile(im, SlotsTwoDigit[0] + dx, SlotY + dy, Cell, Cell, 0.9);
        var bg = Percentile(im, 90 + dx, 60 + dy, 210, 100, 0.1);
        double sum = 0; var n = 0;
        for (var y = SlotY; y < SlotY + 12; y++)
            for (var x = 157; x < 172; x++) { sum += Px(im, x + dx, y + dy); n++; }
        return (sum / n - bg) / Math.Max(lit - bg, 1);
    }

    private static byte Px(GrayImage im, int x, int y) => im[Math.Clamp(x, 0, im.Width - 1), Math.Clamp(y, 0, im.Height - 1)];

    private static double Percentile(GrayImage im, int x0, int y0, int w, int h, double q)
    {
        var hist = new int[256];
        for (var y = y0; y < y0 + h; y++)
            for (var x = x0; x < x0 + w; x++) hist[Px(im, x, y)]++;
        var target = q * w * h; var acc = 0;
        for (var v = 0; v < 256; v++) { acc += hist[v]; if (acc >= target) return v; }
        return 255;
    }

    private (double? Meters, double Confidence) ReadLayout(GrayImage im, int dx, int dy, int[] slots)
    {
        var cells = Cells(im, dx, dy, slots, Margin);
        var value = 0;
        var conf = 1.0;
        for (var k = 0; k < slots.Length; k++)
        {
            var (ch, score) = Classify(cells[k], Cell + 2 * Margin);
            if (ch is < '0' or > '9') return (null, 0);
            value = value * 10 + (ch - '0');
            conf = Math.Min(conf, score);
        }
        return (value / 100.0, conf);
    }

    private (char, double) Classify(float[] window, int size)
    {
        var best = ('?', double.MinValue);
        foreach (var (ch, samples) in _bank.Samples)
            foreach (var t in samples)
            {
                var s = MatchMax(window, size, t);
                if (s > best.Item2) best = (ch, s);
            }
        return best;
    }

    /// <summary>Best normalized cross-correlation of a 30×30 template inside the window (like TM_CCOEFF_NORMED).</summary>
    private static double MatchMax(float[] w, int size, LcdDigitBank.Template t)
    {
        var best = double.MinValue;
        const int n = Cell * Cell;
        for (var oy = 0; oy <= size - Cell; oy++)
            for (var ox = 0; ox <= size - Cell; ox++)
            {
                double s = 0, ss = 0, st = 0;
                for (var y = 0; y < Cell; y++)
                {
                    var row = (oy + y) * size + ox; var trow = y * Cell;
                    for (var x = 0; x < Cell; x++)
                    {
                        double v = w[row + x];
                        s += v; ss += v * v; st += v * t.Zero[trow + x];
                    }
                }
                var var = ss - s * s / n;
                if (var < 1e-6) continue;
                var r = st / (Math.Sqrt(var) * t.Norm);
                if (r > best) best = r;
            }
        return best;
    }

    /// <summary>
    /// Keeps readings that are confident and agree with their neighbours within what the robot
    /// can drive (<paramref name="maxSpeed"/> m/s). Isolated misreads drop out.
    /// </summary>
    public static List<DistanceSample> Consistent(IEnumerable<(double Time, double? Meters, double Confidence)> readings,
        double minConfidence = 0.85, double maxSpeed = 0.6, double window = 4.0, int minSupport = 2)
    {
        var r = readings.Where(x => x.Meters is not null && x.Confidence >= minConfidence)
                        .Select(x => (x.Time, M: x.Meters!.Value, x.Confidence)).OrderBy(x => x.Time).ToList();
        var keep = new List<DistanceSample>();
        foreach (var a in r)
        {
            var support = r.Count(b => b.Time != a.Time && Math.Abs(b.Time - a.Time) <= window
                                       && Math.Abs(b.M - a.M) <= maxSpeed * Math.Abs(b.Time - a.Time) + 0.3);
            if (support >= minSupport)
                keep.Add(new DistanceSample { TimeSeconds = a.Time, DistanceM = a.M, Confidence = a.Confidence, Source = DistanceSource.LcdOcr });
        }
        return DropLocalOutliers(DrivableIslands(keep));
    }

    /// <summary>
    /// Drops readings that stand off the median of their neighbours (±<paramref name="halfWindow"/> s)
    /// by more than <paramref name="tolerance"/> m: blurred 0/9 or 3/8 swaps in the decimals.
    /// </summary>
    public static List<DistanceSample> DropLocalOutliers(List<DistanceSample> s, double halfWindow = 2.5, double tolerance = 0.5)
    {
        var keep = new List<DistanceSample>();
        foreach (var a in s)
        {
            var near = s.Where(b => Math.Abs(b.TimeSeconds - a.TimeSeconds) <= halfWindow).Select(b => b.DistanceM).OrderBy(v => v).ToList();
            if (near.Count < 3) { keep.Add(a); continue; }
            var median = near.Count % 2 == 1 ? near[near.Count / 2] : (near[near.Count / 2 - 1] + near[near.Count / 2]) / 2;
            if (Math.Abs(a.DistanceM - median) <= tolerance) keep.Add(a);
        }
        return keep;
    }

    /// <summary>
    /// Readings come in islands separated by unreadable stretches (glare at the start and at the
    /// tip). Each island is reduced to its longest drivable chain; then neighbouring islands
    /// that the robot could not have driven between are resolved by dropping the smaller one.
    /// </summary>
    public static List<DistanceSample> DrivableIslands(List<DistanceSample> s, double maxSpeed = 0.8, double gapSeconds = 10)
    {
        var islands = new List<List<DistanceSample>>();
        foreach (var x in s.OrderBy(x => x.TimeSeconds))
        {
            if (islands.Count == 0 || x.TimeSeconds - islands[^1][^1].TimeSeconds > gapSeconds) islands.Add(new());
            islands[^1].Add(x);
        }
        islands = islands.Select(i => LongestDrivablePath(i, maxSpeed, gapSeconds)).ToList();
        bool changed;
        do
        {
            changed = false;
            for (var i = 0; i + 1 < islands.Count; i++)
            {
                var a = islands[i][^1]; var b = islands[i + 1][0];
                if (Math.Abs(b.DistanceM - a.DistanceM) > maxSpeed * (b.TimeSeconds - a.TimeSeconds) + 0.6)
                {
                    islands.RemoveAt(islands[i].Count < islands[i + 1].Count ? i : i + 1);
                    changed = true;
                    break;
                }
            }
        } while (changed);
        return islands.SelectMany(i => i).ToList();
    }

    /// <summary>
    /// The robot drives one continuous path (out to the tip and back). Of the remaining
    /// readings, keeps the largest set in which every step is drivable; runs of misreads (for
    /// example a blown-out display reading 54 m at the start) fall out as a whole.
    /// </summary>
    public static List<DistanceSample> LongestDrivablePath(List<DistanceSample> s, double maxSpeed = 0.8, double maxGapSeconds = 10)
    {
        if (s.Count == 0) return s;
        var best = new int[s.Count]; var prev = new int[s.Count];
        for (var i = 0; i < s.Count; i++)
        {
            best[i] = 1; prev[i] = -1;
            for (var j = 0; j < i; j++)
            {
                var dt = s[i].TimeSeconds - s[j].TimeSeconds;
                if (dt > maxGapSeconds) continue;   // across a long gap nothing can be checked
                if (Math.Abs(s[i].DistanceM - s[j].DistanceM) <= maxSpeed * dt + 0.6 && best[j] + 1 > best[i])
                { best[i] = best[j] + 1; prev[i] = j; }
            }
        }
        var end = Array.IndexOf(best, best.Max());
        var path = new List<DistanceSample>();
        for (var k = end; k >= 0; k = prev[k]) path.Add(s[k]);
        path.Reverse();
        return path;
    }
}

/// <summary>Reference cut and digit samples for <see cref="LcdReader"/>. Stored as a small binary file.</summary>
public sealed class LcdDigitBank
{
    public sealed class Template
    {
        public float[] Pixels { get; }
        public float[] Zero { get; }   // mean removed
        public double Norm { get; }
        public Template(float[] pixels)
        {
            Pixels = pixels;
            var mean = pixels.Average();
            Zero = pixels.Select(p => p - mean).ToArray();
            Norm = Math.Sqrt(Zero.Sum(z => (double)z * z));
        }
    }

    public GrayImage Reference { get; }
    public Dictionary<char, List<Template>> Samples { get; } = new();

    public LcdDigitBank(GrayImage reference) => Reference = reference;

    public void Add(char ch, float[] pixels)
    {
        if (!Samples.TryGetValue(ch, out var list)) Samples[ch] = list = new List<Template>();
        list.Add(new Template(pixels));
    }

    private const int Magic = 0x4C434442; // "LCDB"

    public void Save(Stream s)
    {
        using var w = new BinaryWriter(s, System.Text.Encoding.UTF8, leaveOpen: true);
        w.Write(Magic); w.Write(Reference.Width); w.Write(Reference.Height); w.Write(Reference.Pixels, 0, Reference.Width * Reference.Height);
        w.Write(Samples.Sum(k => k.Value.Count));
        foreach (var (ch, list) in Samples)
            foreach (var t in list)
            {
                w.Write(ch); w.Write(t.Pixels.Length);
                foreach (var p in t.Pixels) w.Write((byte)Math.Clamp(Math.Round(p), 0, 255));
            }
    }

    public static LcdDigitBank Load(Stream s)
    {
        using var r = new BinaryReader(s, System.Text.Encoding.UTF8, leaveOpen: true);
        if (r.ReadInt32() != Magic) throw new InvalidDataException("LCD şablon dosyası tanınmadı.");
        int w = r.ReadInt32(), h = r.ReadInt32();
        var bank = new LcdDigitBank(new GrayImage(w, h, r.ReadBytes(w * h)));
        var count = r.ReadInt32();
        for (var i = 0; i < count; i++)
        {
            var ch = r.ReadChar(); var len = r.ReadInt32();
            bank.Add(ch, r.ReadBytes(len).Select(b => (float)b).ToArray());
        }
        return bank;
    }

    /// <summary>The bank built from Akyel2 T1-A-LE (Insta360 ONE RS 1-Inch, Onna robot display).</summary>
    public static LcdDigitBank Default()
    {
        using var s = typeof(LcdDigitBank).Assembly.GetManifestResourceStream("Windspection.Core.Resources.lcd-bank.bin")
                      ?? throw new InvalidOperationException("Gömülü LCD şablonları bulunamadı.");
        return Load(s);
    }
}

/// <summary>Finds how far the stitched master is behind the lens file by matching their sound.</summary>
public static class AudioSync
{
    /// <summary>
    /// Inputs are mono 16-bit samples. Returns seconds to add to a master time to get the lens
    /// time (Insta360 Studio trims the start of the recording).
    /// </summary>
    public static double MasterOffsetSeconds(short[] master, short[] lens, int sampleRate, double compareSeconds = 60)
    {
        var block = sampleRate / 100;                      // 100 Hz loudness envelope
        double[] Env(short[] x)
        {
            var n = x.Length / block; var e = new double[n];
            for (var i = 0; i < n; i++) { double s = 0; for (var j = 0; j < block; j++) s += Math.Abs((int)x[i * block + j]); e[i] = s / block; }
            var mean = e.Average(); for (var i = 0; i < n; i++) e[i] -= mean;
            return e;
        }
        var m = Env(master); var l = Env(lens);
        var len = Math.Min(m.Length, (int)(compareSeconds * 100));
        var bestLag = 0; var best = double.MinValue;
        for (var lag = 0; lag + len <= l.Length; lag++)
        {
            double s = 0;
            for (var i = 0; i < len; i++) s += l[lag + i] * m[i];
            if (s > best) { best = s; bestLag = lag; }
        }
        return bestLag / 100.0;
    }
}
