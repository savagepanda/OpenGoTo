namespace OpenGoTo.Core.Imaging.Planetary;

/// <summary>A radix-2 complex FFT, in one and two dimensions (sizes powers of two).</summary>
public static class Fft2D
{
    public static bool IsPowerOfTwo(int n) => n > 0 && (n & (n - 1)) == 0;

    public static int NextPowerOfTwo(int n)
    {
        int p = 1;
        while (p < n) p <<= 1;
        return p;
    }

    /// <summary>In place. The inverse is scaled by 1/n, so a forward then an inverse transform gives back the input.</summary>
    public static void Transform(Span<double> re, Span<double> im, bool inverse)
    {
        int n = re.Length;
        if (!IsPowerOfTwo(n) || im.Length != n) throw new ArgumentException("The FFT needs a power-of-two length.");
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j |= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            double angle = 2 * Math.PI / len * (inverse ? 1 : -1);
            double wr = Math.Cos(angle), wi = Math.Sin(angle);
            for (int i = 0; i < n; i += len)
            {
                double cr = 1, ci = 0;
                for (int k = 0; k < len / 2; k++)
                {
                    int a = i + k, b = a + len / 2;
                    double tr = re[b] * cr - im[b] * ci, ti = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - tr;
                    im[b] = im[a] - ti;
                    re[a] += tr;
                    im[a] += ti;
                    double ncr = cr * wr - ci * wi;
                    ci = cr * wi + ci * wr;
                    cr = ncr;
                }
            }
        }
        if (inverse)
            for (int i = 0; i < n; i++)
            {
                re[i] /= n;
                im[i] /= n;
            }
    }

    /// <summary>The 2D transform of a w × h array (row by row), in place.</summary>
    public static void Transform(double[] re, double[] im, int w, int h, bool inverse)
    {
        for (int y = 0; y < h; y++) Transform(re.AsSpan(y * w, w), im.AsSpan(y * w, w), inverse);
        var cr = new double[h];
        var ci = new double[h];
        for (int x = 0; x < w; x++)
        {
            for (int y = 0; y < h; y++) { cr[y] = re[y * w + x]; ci[y] = im[y * w + x]; }
            Transform(cr, ci, inverse);
            for (int y = 0; y < h; y++) { re[y * w + x] = cr[y]; im[y * w + x] = ci[y]; }
        }
    }
}

/// <summary>A picture's spectrum, ready to be matched against others of the same size.</summary>
public sealed class Spectrum
{
    internal readonly double[] Re, Im;
    public int Size { get; }

    private Spectrum(double[] re, double[] im, int size)
    {
        Re = re;
        Im = im;
        Size = size;
    }

    /// <summary>The share of each side the window tapers over; the middle is left as it is.</summary>
    public const double Taper = 0.1;

    /// <summary>
    /// The spectrum of <paramref name="grey"/> (w × h), the sky level taken off and its edges tapered to nothing
    /// (so they don't match as if the picture wrapped round), padded to a square power-of-two size.
    /// </summary>
    /// <remarks>
    /// The window is flat over the middle, where the planet is: a window that dims the planet itself stays put
    /// while the planet moves, and pulls the match towards no shift at all.
    /// </remarks>
    public static Spectrum Of(float[] grey, int w, int h)
    {
        int size = Fft2D.NextPowerOfTwo(Math.Max(w, h));
        var re = new double[size * size];
        var im = new double[size * size];
        double sky = Sky(grey, w, h);
        var wx = Window(w);
        var wy = Window(h);
        int ox = (size - w) / 2, oy = (size - h) / 2;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                re[(y + oy) * size + x + ox] = (grey[y * w + x] - sky) * wx[x] * wy[y];
        Fft2D.Transform(re, im, size, size, inverse: false);
        return new Spectrum(re, im, size);
    }

    /// <summary>The sky level: the mean round the picture's edge.</summary>
    private static double Sky(float[] grey, int w, int h)
    {
        double sum = 0;
        int n = 0;
        for (int x = 0; x < w; x++) { sum += grey[x] + grey[(h - 1) * w + x]; n += 2; }
        for (int y = 1; y < h - 1; y++) { sum += grey[y * w] + grey[y * w + w - 1]; n += 2; }
        return n > 0 ? sum / n : 0;
    }

    /// <summary>A Tukey window: a raised-cosine taper over <see cref="Taper"/> of each end, 1 between.</summary>
    private static double[] Window(int n)
    {
        var win = new double[n];
        double edge = Math.Max(1, Taper * n);
        for (int i = 0; i < n; i++)
        {
            double d = Math.Min(i + 0.5, n - i - 0.5);
            win[i] = d >= edge ? 1 : 0.5 - 0.5 * Math.Cos(Math.PI * d / edge);
        }
        return win;
    }
}

/// <summary>How far one picture is shifted from another.</summary>
/// <param name="Dx">Shift <c>other</c> by this much (pixels) to line it up with the reference.</param>
/// <param name="Strength">How well they match at that shift: 1 for identical, near 0 for unrelated.</param>
public readonly record struct Shift(double Dx, double Dy, double Strength);

/// <summary>Lines pictures up by cross-correlation through the FFT, to a fraction of a pixel.</summary>
public static class Correlation
{
    /// <summary>The shift that lines <paramref name="other"/> up with <paramref name="reference"/>, within <paramref name="maxShift"/> pixels.</summary>
    public static Shift Find(Spectrum reference, Spectrum other, int maxShift = int.MaxValue)
    {
        if (reference.Size != other.Size) throw new ArgumentException("The spectra differ in size.");
        int n = reference.Size;
        var re = new double[n * n];
        var im = new double[n * n];
        double ea = 0, eb = 0;
        for (int i = 0; i < n * n; i++)
        {
            // reference × conj(other): the correlation peaks where `other`, shifted, matches.
            double ar = reference.Re[i], ai = reference.Im[i], br = other.Re[i], bi = other.Im[i];
            re[i] = ar * br + ai * bi;
            im[i] = ai * br - ar * bi;
            ea += ar * ar + ai * ai;
            eb += br * br + bi * bi;
        }
        Fft2D.Transform(re, im, n, n, inverse: true);
        int limit = Math.Min(maxShift, n / 2 - 1);
        int bx = 0, by = 0;
        double best = double.NegativeInfinity;
        for (int dy = -limit; dy <= limit; dy++)
            for (int dx = -limit; dx <= limit; dx++)
            {
                double v = re[Wrap(dy, n) * n + Wrap(dx, n)];
                if (v > best) { best = v; bx = dx; by = dy; }
            }
        double At(int dx, int dy) => re[Wrap(dy, n) * n + Wrap(dx, n)];
        double fx = Refine(At(bx - 1, by), best, At(bx + 1, by));
        double fy = Refine(At(bx, by - 1), best, At(bx, by + 1));
        // Parseval: the correlation's peak over the pictures' energies (the inverse FFT divided by n²).
        double strength = ea > 0 && eb > 0 ? best * n * n / Math.Sqrt(ea * eb) : 0;
        return new Shift(bx + fx, by + fy, strength);
    }

    private static int Wrap(int d, int n) => ((d % n) + n) % n;

    /// <summary>Where the peak through three samples lies, from the middle one: a Gaussian fit when it can, else a parabola.</summary>
    private static double Refine(double left, double mid, double right)
    {
        if (left > 0 && mid > 0 && right > 0)
        {
            double l = Math.Log(left), m = Math.Log(mid), r = Math.Log(right);
            double d = l - 2 * m + r;
            if (d < 0) return Math.Clamp((l - r) / (2 * d), -0.5, 0.5);
        }
        double den = left - 2 * mid + right;
        return den < 0 ? Math.Clamp((left - right) / (2 * den), -0.5, 0.5) : 0;
    }
}
