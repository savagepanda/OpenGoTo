namespace OpenGoTo.Core.Imaging;

/// <summary>How to turn the linear stack into a picture to look at.</summary>
/// <param name="Background">Where the sky's level ends up, 0..1 (brighter shows more faint detail, and more noise).</param>
/// <param name="BlackClip">How many noise levels below the sky the black point sits.</param>
/// <param name="Saturation">1 keeps the colours; more makes them stronger, 0 is grey.</param>
/// <param name="Linked">Stretch the channels together (keeps the colours as they are) or each on its own (neutral sky).</param>
public sealed record StretchSettings(double Background = 0.2, double BlackClip = 2.8, double Saturation = 1.3, bool Linked = true);

/// <summary>
/// An automatic stretch: the black point just below the sky, then a midtones curve chosen so the sky lands at
/// the asked-for level. Faint things rise far more than bright ones, as an eye looking at a screen needs.
/// </summary>
public static class Stretch
{
    /// <summary>The stretched picture as 8-bit, interleaved (RGB, or one byte per pixel for mono).</summary>
    public static byte[] ToBytes(RgbImage img, StretchSettings s, ushort[]? coverage = null)
    {
        int n = img.W * img.H, ch = img.Channels;
        var stats = new (double Black, double Mid, double White)[ch];
        if (s.Linked || ch == 1)
        {
            var (median, mad, top) = Measure(img.Luminance, coverage);
            var curve = Curve(median, mad, top, s);
            for (int c = 0; c < ch; c++) stats[c] = curve;
        }
        else
            for (int c = 0; c < ch; c++)
            {
                var (median, mad, top) = Measure(img.Planes[c], coverage);
                stats[c] = Curve(median, mad, top, s);
            }

        var outBytes = new byte[n * ch];
        float sat = (float)s.Saturation;
        Span<float> v = stackalloc float[3];
        for (int i = 0; i < n; i++)
        {
            if (coverage is not null && coverage[i] == 0) continue; // black where no frame reached
            for (int c = 0; c < ch; c++)
            {
                var (black, mid, white) = stats[c];
                double x = (img.Planes[c][i] - black) / (white - black);
                v[c] = (float)Mtf(mid, Math.Clamp(x, 0, 1));
            }
            if (ch == 3 && sat != 1)
            {
                float l = 0.2126f * v[0] + 0.7152f * v[1] + 0.0722f * v[2];
                for (int c = 0; c < 3; c++) v[c] = l + (v[c] - l) * sat;
            }
            for (int c = 0; c < ch; c++) outBytes[i * ch + c] = (byte)Math.Clamp((int)(v[c] * 255 + 0.5f), 0, 255);
        }
        return outBytes;
    }

    /// <summary>The midtones transfer function: 0 → 0, m → 0.5, 1 → 1.</summary>
    public static double Mtf(double m, double x) =>
        x <= 0 ? 0 : x >= 1 ? 1 : (m - 1) * x / ((2 * m - 1) * x - m);

    /// <summary>The midtones value that takes <paramref name="x"/> to <paramref name="target"/>.</summary>
    public static double MidtonesFor(double x, double target)
    {
        x = Math.Clamp(x, 1e-6, 1 - 1e-6);
        return Math.Clamp(x * (1 - target) / (x - 2 * target * x + target), 1e-6, 1 - 1e-6);
    }

    private static (double Black, double Mid, double White) Curve(double median, double mad, double top, StretchSettings s)
    {
        double sigma = Math.Max(1.4826 * mad, 1e-7);
        double black = median - s.BlackClip * sigma;
        double white = Math.Max(top, median + 10 * sigma);
        double x = (median - black) / (white - black);
        return (black, MidtonesFor(x, Math.Clamp(s.Background, 0.02, 0.6)), white);
    }

    /// <summary>The median, its absolute deviation and the brightest level worth keeping (99.99th percentile), from a sample.</summary>
    public static (double Median, double Mad, double Top) Measure(float[] plane, ushort[]? coverage = null)
    {
        int step = Math.Max(1, plane.Length / 200000);
        var s = new List<float>(plane.Length / step + 1);
        for (int i = 0; i < plane.Length; i += step)
            if (coverage is null || coverage[i] > 0) s.Add(plane[i]);
        if (s.Count == 0) return (0, 1e-3, 1);
        s.Sort();
        double median = s[s.Count / 2];
        double top = s[Math.Min(s.Count - 1, (int)(s.Count * 0.9999))];
        var d = s.Select(v => Math.Abs(v - median)).ToArray();
        Array.Sort(d);
        return (median, d[d.Length / 2], top);
    }
}
