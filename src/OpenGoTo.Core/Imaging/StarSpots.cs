namespace OpenGoTo.Core.Imaging;

/// <summary>A spot standing out from the sky: a star, or glare (a lamp, the Moon) when <see cref="Glare"/> is set.</summary>
/// <param name="X">Its light's centre (pixels from the left).</param>
/// <param name="Y">Pixels from the top.</param>
/// <param name="Flux">Its light above the sky, summed within 4 pixels.</param>
/// <param name="SaturatedPixels">How many of its pixels were saturated.</param>
/// <param name="Glare">A big bright patch rather than a star.</param>
public sealed record StarSpot(double X, double Y, double Flux, int SaturatedPixels, bool Glare);

/// <summary>
/// The sky's level and noise over a picture, measured in blocks (the median and the median absolute
/// deviation of each block, which the stars in it barely move).
/// </summary>
public sealed class SkyBackground
{
    public const int DefaultBlockPx = 32;

    public readonly int W, H, BlockPx, Nx, Ny;
    public readonly double[] Level, Sigma;

    /// <param name="img">The picture, row by row.</param>
    /// <param name="noiseFloor">The least noise a block at a given level can have (e.g. the video's 8-bit steps); none when null.</param>
    public SkyBackground(float[] img, int w, int h, Func<double, double>? noiseFloor = null, int blockPx = DefaultBlockPx)
    {
        W = w;
        H = h;
        BlockPx = blockPx;
        Nx = (w + blockPx - 1) / blockPx;
        Ny = (h + blockPx - 1) / blockPx;
        Level = new double[Nx * Ny];
        Sigma = new double[Nx * Ny];
        var buffer = new float[blockPx * blockPx];
        for (int by = 0; by < Ny; by++)
            for (int bx = 0; bx < Nx; bx++)
            {
                int n = 0;
                for (int y = by * blockPx; y < Math.Min(h, (by + 1) * blockPx); y++)
                    for (int x = bx * blockPx; x < Math.Min(w, (bx + 1) * blockPx); x++)
                        buffer[n++] = img[y * w + x];
                var values = buffer.AsSpan(0, n);
                values.Sort();
                double median = values[n / 2];
                for (int i = 0; i < n; i++) values[i] = Math.Abs(values[i] - (float)median);
                values.Sort();
                double mad = values[n / 2];
                Level[by * Nx + bx] = median;
                double sigma = 1.4826 * mad;
                Sigma[by * Nx + bx] = noiseFloor is null ? Math.Max(sigma, 1e-9) : Math.Max(sigma, noiseFloor(median));
            }
    }

    public int BlockOf(int x, int y) => Math.Min(y / BlockPx, Ny - 1) * Nx + Math.Min(x / BlockPx, Nx - 1);

    /// <summary>The sky's level at (x, y), blended between the blocks' centres.</summary>
    public double LevelAt(double x, double y)
    {
        double gx = Math.Clamp(x / BlockPx - 0.5, 0, Nx - 1), gy = Math.Clamp(y / BlockPx - 0.5, 0, Ny - 1);
        int x0 = Math.Min((int)gx, Nx - 2 < 0 ? 0 : Nx - 2), y0 = Math.Min((int)gy, Ny - 2 < 0 ? 0 : Ny - 2);
        int x1 = Math.Min(x0 + 1, Nx - 1), y1 = Math.Min(y0 + 1, Ny - 1);
        double fx = gx - x0, fy = gy - y0;
        return (Level[y0 * Nx + x0] * (1 - fx) + Level[y0 * Nx + x1] * fx) * (1 - fy)
               + (Level[y1 * Nx + x0] * (1 - fx) + Level[y1 * Nx + x1] * fx) * fy;
    }

    public double SigmaNear(int x, int y) => Sigma[BlockOf(x, y)];

    /// <summary>The median noise over the picture.</summary>
    public double MedianSigma
    {
        get
        {
            var s = (double[])Sigma.Clone();
            Array.Sort(s);
            return s[s.Length / 2];
        }
    }

    /// <summary>The sky's level over the middle of the picture (the median of the blocks there).</summary>
    public double CentreLevel
    {
        get
        {
            var levels = new List<double>();
            for (int by = 0; by < Ny; by++)
                for (int bx = 0; bx < Nx; bx++)
                {
                    double cx = (bx + 0.5) * BlockPx, cy = (by + 0.5) * BlockPx;
                    if (Math.Abs(cx - W / 2.0) <= W * 0.25 && Math.Abs(cy - H / 2.0) <= H * 0.25) levels.Add(Level[by * Nx + bx]);
                }
            if (levels.Count == 0) levels.AddRange(Level);
            levels.Sort();
            return levels[levels.Count / 2];
        }
    }
}

/// <summary>Finds the stars in a picture: local peaks standing well above the sky that spread over a few pixels.</summary>
public static class StarSpots
{
    /// <summary>The spots standing out from the sky, brightest first: stars, and glare (lamps, the Moon) marked as such.</summary>
    /// <param name="detectSigma">A star's peak must stand this many noise levels above the sky.</param>
    /// <param name="saturated">Per pixel, how many frames it was saturated in; null when not known.</param>
    /// <param name="satLimit">A pixel counts as saturated when saturated in more frames than this.</param>
    public static List<StarSpot> Find(float[] img, SkyBackground bg, double detectSigma = 5, byte[]? saturated = null,
        int satLimit = 0, int maxSpots = 200)
    {
        int w = bg.W, h = bg.H;
        var spots = new List<StarSpot>();
        for (int y = 4; y < h - 4; y++)
            for (int x = 4; x < w - 4; x++)
            {
                int i = y * w + x;
                float v = img[i];
                int b = bg.BlockOf(x, y);
                double s = bg.Sigma[b];
                if (v - bg.Level[b] < detectSigma * s) continue;
                if (!IsPeak(img, w, x, y, v)) continue;

                double level = bg.LevelAt(x, y), sum = 0, sx = 0, sy = 0;
                int above = 0, sat = 0;
                for (int dy = -4; dy <= 4; dy++)
                    for (int dx = -4; dx <= 4; dx++)
                    {
                        if (dx * dx + dy * dy > 16) continue;
                        int j = (y + dy) * w + x + dx;
                        double e = img[j] - level;
                        if (e > 0) { sum += e; sx += e * dx; sy += e * dy; }
                        if (e > 2.5 * s) above++;
                        if (saturated is not null && saturated[j] > satLimit) sat++;
                    }
                // A single bright pixel is a hot pixel or noise, not a star (a star spreads over a few).
                if (sum <= 0 || (above <= 1 && sat == 0)) continue;
                spots.Add(new StarSpot(x + sx / sum, y + sy / sum, sum, sat, IsGlare(img, w, h, x, y, level, s, saturated, satLimit)));
            }
        spots.Sort((a, b) => b.Flux.CompareTo(a.Flux));
        return spots.Count > maxSpots ? spots.GetRange(0, maxSpots) : spots;
    }

    private static bool IsPeak(float[] img, int w, int x, int y, float v)
    {
        for (int dy = -3; dy <= 3; dy++)
            for (int dx = -3; dx <= 3; dx++)
            {
                if (dx == 0 && dy == 0) continue;
                float n = img[(y + dy) * w + x + dx];
                if (n > v || (n == v && (dy < 0 || (dy == 0 && dx < 0)))) return false;
            }
        return true;
    }

    /// <summary>A big bright patch (a lamp, the Moon, a lit cloud) rather than a star.</summary>
    private static bool IsGlare(float[] img, int w, int h, int x, int y, double bg, double s, byte[]? saturated, int satLimit)
    {
        int lit = 0, sat = 0;
        for (int yy = Math.Max(0, y - 10); yy <= Math.Min(h - 1, y + 10); yy++)
            for (int xx = Math.Max(0, x - 10); xx <= Math.Min(w - 1, x + 10); xx++)
            {
                int j = yy * w + xx;
                if (img[j] - bg > 3 * s) lit++;
                if (saturated is not null && saturated[j] > satLimit) sat++;
            }
        return lit > 150 || sat > 30;
    }

    /// <summary>The stars' typical width (pixels, full width at half maximum), from the brighter unsaturated ones; null when none.</summary>
    public static double? MedianFwhm(float[] img, SkyBackground bg, IEnumerable<StarSpot> spots, int take = 15)
    {
        var widths = new List<double>();
        foreach (var spot in spots.Where(s => s.SaturatedPixels == 0 && !s.Glare).OrderByDescending(s => s.Flux).Take(take))
        {
            int x0 = (int)Math.Round(spot.X), y0 = (int)Math.Round(spot.Y);
            if (x0 < 6 || y0 < 6 || x0 >= bg.W - 6 || y0 >= bg.H - 6) continue;
            double level = bg.LevelAt(x0, y0), sum = 0, m2 = 0;
            for (int dy = -5; dy <= 5; dy++)
                for (int dx = -5; dx <= 5; dx++)
                {
                    double ddx = x0 + dx - spot.X, ddy = y0 + dy - spot.Y, d2 = ddx * ddx + ddy * ddy;
                    if (d2 > 25) continue;
                    double e = img[(y0 + dy) * bg.W + x0 + dx] - level;
                    if (e <= 0) continue;
                    sum += e;
                    m2 += e * d2;
                }
            if (sum > 0) widths.Add(2.3548 * Math.Sqrt(m2 / sum / 2));
        }
        if (widths.Count == 0) return null;
        widths.Sort();
        int n = widths.Count;
        return n % 2 == 1 ? widths[n / 2] : (widths[n / 2 - 1] + widths[n / 2]) / 2;
    }
}
