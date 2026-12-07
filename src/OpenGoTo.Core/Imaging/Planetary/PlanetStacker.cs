namespace OpenGoTo.Core.Imaging.Planetary;

/// <summary>How a stack of planet frames came out.</summary>
/// <param name="Used">Frames that went in.</param>
/// <param name="Dropped">Frames left out because they didn't line up well.</param>
public sealed record PlanetStackResult(RgbImage Image, int Used, int Dropped);

/// <summary>
/// Lines up the sharpest frames of a recording on a reference made from the best of them, and averages them.
/// The frames are crops already centred on the planet, so only small shifts are left to find.
/// </summary>
public static class PlanetStacker
{
    public const int ReferenceFrames = 10;

    /// <summary>A frame whose match with the reference is weaker than this share of the typical one is left out.</summary>
    public const double WeakMatch = 0.7;

    /// <param name="frames">Crops of one size, sharpest first.</param>
    public static PlanetStackResult Stack(IReadOnlyList<BytePicture> frames, CancellationToken ct = default)
    {
        if (frames.Count == 0) throw new ArgumentException("No frames to stack.", nameof(frames));
        int w = frames[0].W, h = frames[0].H, channels = frames[0].Channels;
        if (frames.Any(f => f.W != w || f.H != h || f.Channels != channels)) throw new ArgumentException("The frames differ in size.");
        int maxShift = Math.Max(4, Math.Min(w, h) / 4);

        // The reference: the best few, lined up on the best one and averaged.
        var best = Spectrum.Of(frames[0].Grey(), w, h);
        int nRef = Math.Min(ReferenceFrames, frames.Count);
        var refSum = new RgbImage(w, h, channels);
        for (int i = 0; i < nRef; i++)
        {
            var s = i == 0 ? new Shift(0, 0, 1) : Correlation.Find(best, Spectrum.Of(frames[i].Grey(), w, h), maxShift);
            AddShifted(refSum, frames[i], s.Dx, s.Dy, 1f / nRef);
        }
        var reference = Spectrum.Of(Luminance(refSum), w, h);

        // Every frame against the reference.
        var shifts = new Shift[frames.Count];
        Parallel.For(0, frames.Count, new ParallelOptions { CancellationToken = ct }, i =>
            shifts[i] = Correlation.Find(reference, Spectrum.Of(frames[i].Grey(), w, h), maxShift));
        var strengths = shifts.Select(s => s.Strength).OrderBy(s => s).ToArray();
        double typical = strengths[strengths.Length / 2];

        var sum = new RgbImage(w, h, channels);
        var used = Enumerable.Range(0, frames.Count).Where(i => shifts[i].Strength >= WeakMatch * typical).ToList();
        object gate = new();
        Parallel.ForEach(Partition(used, Environment.ProcessorCount), new ParallelOptions { CancellationToken = ct }, part =>
        {
            var local = new RgbImage(w, h, channels);
            foreach (int i in part) AddShifted(local, frames[i], shifts[i].Dx, shifts[i].Dy, 1);
            lock (gate)
                for (int c = 0; c < channels; c++)
                {
                    var dst = sum.Planes[c];
                    var src = local.Planes[c];
                    for (int k = 0; k < dst.Length; k++) dst[k] += src[k];
                }
        });
        float scale = 1f / (255 * used.Count);
        foreach (var plane in sum.Planes)
            for (int k = 0; k < plane.Length; k++) plane[k] *= scale;
        return new PlanetStackResult(sum, used.Count, frames.Count - used.Count);
    }

    private static IEnumerable<List<int>> Partition(List<int> items, int parts)
    {
        int size = Math.Max(1, (items.Count + parts - 1) / parts);
        for (int i = 0; i < items.Count; i += size) yield return items.GetRange(i, Math.Min(size, items.Count - i));
    }

    private static float[] Luminance(RgbImage img)
    {
        if (img.Channels == 1) return img.Planes[0];
        var g = new float[img.W * img.H];
        for (int i = 0; i < g.Length; i++) g[i] = (img.Planes[0][i] + img.Planes[1][i] + img.Planes[2][i]) / 3;
        return g;
    }

    /// <summary>Adds <paramref name="frame"/>, moved by (dx, dy) with bicubic interpolation and times <paramref name="weight"/>, to <paramref name="sum"/>.</summary>
    private static void AddShifted(RgbImage sum, BytePicture frame, double dx, double dy, float weight)
    {
        int w = frame.W, h = frame.H, ch = frame.Channels;
        // out(x) = in(x - d): sample at x - dx.
        int ix = (int)Math.Floor(-dx), iy = (int)Math.Floor(-dy);
        double fx = -dx - ix, fy = -dy - iy;
        Span<float> kx = stackalloc float[4], ky = stackalloc float[4];
        Cubic(fx, kx);
        Cubic(fy, ky);
        for (int c = 0; c < ch; c++)
        {
            var dst = sum.Planes[c];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float v = 0;
                    for (int j = 0; j < 4; j++)
                    {
                        int sy = Math.Clamp(y + iy + j - 1, 0, h - 1);
                        float row = 0;
                        for (int i = 0; i < 4; i++)
                        {
                            int sx = Math.Clamp(x + ix + i - 1, 0, w - 1);
                            row += kx[i] * frame.Pixels[(sy * w + sx) * ch + c];
                        }
                        v += ky[j] * row;
                    }
                    dst[y * w + x] += v * weight;
                }
        }
    }

    /// <summary>Catmull-Rom weights for the samples at -1, 0, 1, 2 around a point <paramref name="t"/> (0..1) past sample 0.</summary>
    internal static void Cubic(double t, Span<float> k)
    {
        double t2 = t * t, t3 = t2 * t;
        k[0] = (float)(-0.5 * t3 + t2 - 0.5 * t);
        k[1] = (float)(1.5 * t3 - 2.5 * t2 + 1);
        k[2] = (float)(-1.5 * t3 + 2 * t2 + 0.5 * t);
        k[3] = (float)(0.5 * t3 - 0.5 * t2);
    }

    /// <summary>A plane moved by (dx, dy), bicubic.</summary>
    public static float[] Shifted(float[] plane, int w, int h, double dx, double dy)
    {
        var o = new float[w * h];
        int ix = (int)Math.Floor(-dx), iy = (int)Math.Floor(-dy);
        Span<float> kx = stackalloc float[4], ky = stackalloc float[4];
        Cubic(-dx - ix, kx);
        Cubic(-dy - iy, ky);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float v = 0;
                for (int j = 0; j < 4; j++)
                {
                    int sy = Math.Clamp(y + iy + j - 1, 0, h - 1);
                    float row = 0;
                    for (int i = 0; i < 4; i++) row += kx[i] * plane[sy * w + Math.Clamp(x + ix + i - 1, 0, w - 1)];
                    v += ky[j] * row;
                }
                o[y * w + x] = v;
            }
        return o;
    }
}

/// <summary>
/// Puts red and blue back on green: low in the sky the air spreads a planet's colours apart like a weak prism,
/// leaving red and blue fringes on opposite edges.
/// </summary>
public static class Dispersion
{
    /// <summary>The picture with R and B lined up on G, and how far each was moved.</summary>
    public static (RgbImage Image, Shift Red, Shift Blue) Correct(RgbImage img)
    {
        if (img.Channels != 3) return (img, default, default);
        int w = img.W, h = img.H;
        var g = Spectrum.Of(img.Planes[1], w, h);
        int max = Math.Max(3, Math.Min(w, h) / 8);
        var red = Correlation.Find(g, Spectrum.Of(img.Planes[0], w, h), max);
        var blue = Correlation.Find(g, Spectrum.Of(img.Planes[2], w, h), max);
        var planes = new[]
        {
            PlanetStacker.Shifted(img.Planes[0], w, h, red.Dx, red.Dy),
            (float[])img.Planes[1].Clone(),
            PlanetStacker.Shifted(img.Planes[2], w, h, blue.Dx, blue.Dy),
        };
        return (new RgbImage(w, h, planes), red, blue);
    }
}

/// <summary>How much to sharpen a planet stack: an overall amount, and how much of it goes to fine, medium and coarse detail.</summary>
public sealed record SharpenSettings(double Amount = 0.5, double Fine = 1.0, double Medium = 0.6, double Coarse = 0.25, double Denoise = 1.0);

/// <summary>
/// Wavelet sharpening as RegiStax does it: the picture is split into six layers of detail, finest first
/// (à trous, B3-spline), each layer is boosted by its own gain, and they are added back up. The finest layer
/// is mostly noise, so small values there are let go first.
/// </summary>
public static class WaveletSharpen
{
    public const int Layers = 6;

    private static readonly float[] B3 = [1 / 16f, 4 / 16f, 6 / 16f, 4 / 16f, 1 / 16f];

    /// <summary>Each layer's gain for these settings (1 leaves it as it is).</summary>
    public static double[] Gains(SharpenSettings s)
    {
        double[] detail = [s.Fine, s.Fine, s.Medium, s.Medium, s.Coarse, s.Coarse];
        double[] reach = [10, 6, 4, 3, 2, 1.5];
        return Enumerable.Range(0, Layers).Select(j => 1 + Math.Max(0, s.Amount) * Math.Max(0, detail[j]) * reach[j]).ToArray();
    }

    public static RgbImage Apply(RgbImage img, SharpenSettings settings)
    {
        var gains = Gains(settings);
        var planes = new float[img.Channels][];
        Parallel.For(0, img.Channels, c => planes[c] = ApplyPlane(img.Planes[c], img.W, img.H, gains, settings.Denoise));
        return new RgbImage(img.W, img.H, planes);
    }

    private static float[] ApplyPlane(float[] plane, int w, int h, double[] gains, double denoise)
    {
        var current = (float[])plane.Clone();
        var result = new float[w * h];
        for (int j = 0; j < Layers; j++)
        {
            var smooth = Smooth(current, w, h, 1 << j);
            double gain = gains[j];
            // The noise in this layer, from its median absolute value.
            float threshold = 0;
            if (j < 2 && denoise > 0)
            {
                var abs = new float[w * h];
                for (int i = 0; i < abs.Length; i++) abs[i] = Math.Abs(current[i] - smooth[i]);
                threshold = (float)(Median(abs) / 0.6745 * denoise * (j == 0 ? 1.5 : 0.8));
            }
            for (int i = 0; i < result.Length; i++)
            {
                float d = current[i] - smooth[i];
                if (threshold > 0) d = Math.Sign(d) * Math.Max(0, Math.Abs(d) - threshold);
                result[i] += (float)(d * gain);
            }
            current = smooth;
        }
        for (int i = 0; i < result.Length; i++) result[i] += current[i];
        return result;
    }

    /// <summary>The B3-spline smoothing with holes <paramref name="step"/> apart (rows, then columns; edges mirrored).</summary>
    private static float[] Smooth(float[] src, int w, int h, int step)
    {
        var tmp = new float[w * h];
        var dst = new float[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float s = 0;
                for (int k = -2; k <= 2; k++) s += B3[k + 2] * src[y * w + Mirror(x + k * step, w)];
                tmp[y * w + x] = s;
            }
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float s = 0;
                for (int k = -2; k <= 2; k++) s += B3[k + 2] * tmp[Mirror(y + k * step, h) * w + x];
                dst[y * w + x] = s;
            }
        return dst;
    }

    private static int Mirror(int i, int n)
    {
        if (n == 1) return 0;
        while (i < 0 || i >= n) i = i < 0 ? -i : 2 * (n - 1) - i;
        return i;
    }

    private static float Median(float[] v)
    {
        var copy = (float[])v.Clone();
        Array.Sort(copy);
        return copy[copy.Length / 2];
    }
}
