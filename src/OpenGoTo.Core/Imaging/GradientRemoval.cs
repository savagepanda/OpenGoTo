namespace OpenGoTo.Core.Imaging;

/// <summary>
/// Takes out the glow light pollution spreads over the picture: the sky's level is measured in tiles with the
/// stars clipped out, a smooth surface (a 2D polynomial) is fitted to it per channel, leaving out tiles a
/// galaxy or nebula brightens, and subtracted. The channels' backgrounds are then made equal (a neutral grey
/// sky), and the colours balanced so the stars are white on average.
/// </summary>
public static class GradientRemoval
{
    private const int TilesAcross = 16;

    /// <param name="degree">1 (a tilt) to 3 (a curve with a bend).</param>
    /// <param name="coverage">Frames per pixel (0 = not covered); uncovered pixels are left out of the fit. All when null.</param>
    public static RgbImage Apply(RgbImage img, int degree = 2, ushort[]? coverage = null, bool balanceStars = true)
    {
        degree = Math.Clamp(degree, 1, 3);
        var outImg = img.Clone();
        int tilesX = TilesAcross, tilesY = Math.Max(4, (int)Math.Round(TilesAcross * (double)img.H / img.W));
        double tw = (double)img.W / tilesX, th = (double)img.H / tilesY;
        var levels = new double[outImg.Channels];

        for (int c = 0; c < outImg.Channels; c++)
        {
            var plane = outImg.Planes[c];
            var samples = new List<(double X, double Y, double V)>();
            var buffer = new List<float>();
            for (int ty = 0; ty < tilesY; ty++)
                for (int tx = 0; tx < tilesX; tx++)
                {
                    buffer.Clear();
                    int x0 = (int)(tx * tw), x1 = (int)((tx + 1) * tw), y0 = (int)(ty * th), y1 = (int)((ty + 1) * th);
                    for (int y = y0; y < y1; y += 2)
                        for (int x = x0; x < x1; x += 2)
                        {
                            int i = y * img.W + x;
                            if (coverage is not null && coverage[i] == 0) continue;
                            buffer.Add(plane[i]);
                        }
                    if (buffer.Count < 16) continue;
                    samples.Add(((x0 + x1) / 2.0 / img.W - 0.5, (y0 + y1) / 2.0 / img.H - 0.5, ClippedMedian(buffer)));
                }
            if (samples.Count < Terms(degree) + 3) { levels[c] = Median(plane); continue; }

            // Fit, then refit without the tiles well above the surface (a galaxy, a nebula, a bright star's halo).
            double[] coef = Fit(samples, degree);
            for (int round = 0; round < 3; round++)
            {
                var resid = samples.Select(s => s.V - Eval(coef, degree, s.X, s.Y)).ToList();
                double mad = 1.4826 * Median(resid.Select(Math.Abs).ToList());
                var kept = samples.Where((s, i) => resid[i] < 2.5 * mad + 1e-9 && resid[i] > -4 * mad - 1e-9).ToList();
                if (kept.Count < Terms(degree) + 3 || kept.Count == samples.Count) break;
                samples = kept;
                coef = Fit(samples, degree);
            }

            double level = Eval(coef, degree, 0, 0);
            levels[c] = level;
            // Per row, the surface is a polynomial in x alone: work out its coefficients once, then Horner along the row.
            var rowCoef = new double[degree + 1];
            for (int y = 0; y < img.H; y++)
            {
                double ny = (y + 0.5) / img.H - 0.5;
                Array.Clear(rowCoef);
                int k = 0;
                for (int d = 0; d <= degree; d++)
                    for (int i = 0; i <= d; i++)
                        rowCoef[d - i] += coef[k++] * Math.Pow(ny, i);
                rowCoef[0] -= level;
                for (int x = 0; x < img.W; x++)
                {
                    double nx = (x + 0.5) / img.W - 0.5, v = 0;
                    for (int p = degree; p >= 0; p--) v = v * nx + rowCoef[p];
                    plane[y * img.W + x] -= (float)v;
                }
            }
        }

        if (outImg.Channels == 3)
        {
            // A neutral sky: every channel's background to the same level.
            double target = levels.Average();
            for (int c = 0; c < 3; c++)
            {
                float shift = (float)(target - levels[c]);
                var plane = outImg.Planes[c];
                for (int i = 0; i < plane.Length; i++) plane[i] += shift;
            }
            if (balanceStars) BalanceOnStars(outImg, (float)target);
        }
        return outImg;
    }

    /// <summary>Scales R and B about the background so the stars' summed light is as bright in each channel as in green.</summary>
    private static void BalanceOnStars(RgbImage img, float background)
    {
        var bg = new SkyBackground(img.Planes[1], img.W, img.H);
        var spots = StarSpots.Find(img.Planes[1], bg, 8).Where(s => !s.Glare && s.SaturatedPixels == 0).Take(60).ToList();
        if (spots.Count < 5) return;
        var sums = new double[3];
        foreach (var s in spots)
        {
            int cx = (int)Math.Round(s.X), cy = (int)Math.Round(s.Y);
            for (int dy = -3; dy <= 3; dy++)
                for (int dx = -3; dx <= 3; dx++)
                {
                    int x = cx + dx, y = cy + dy;
                    if (x < 0 || y < 0 || x >= img.W || y >= img.H) continue;
                    int i = y * img.W + x;
                    for (int c = 0; c < 3; c++) sums[c] += img.Planes[c][i] - background;
                }
        }
        if (sums.Any(v => v <= 0)) return;
        foreach (int c in new[] { 0, 2 })
        {
            float gain = (float)Math.Clamp(sums[1] / sums[c], 0.33, 3);
            var plane = img.Planes[c];
            for (int i = 0; i < plane.Length; i++) plane[i] = background + (plane[i] - background) * gain;
        }
    }

    private static int Terms(int degree) => (degree + 1) * (degree + 2) / 2;

    private static double Eval(double[] coef, int degree, double x, double y)
    {
        double v = 0;
        int k = 0;
        for (int d = 0; d <= degree; d++)
            for (int i = 0; i <= d; i++)
                v += coef[k++] * Math.Pow(x, d - i) * Math.Pow(y, i);
        return v;
    }

    /// <summary>The least-squares polynomial through the samples (normal equations; there are only a few terms).</summary>
    private static double[] Fit(List<(double X, double Y, double V)> samples, int degree)
    {
        int m = Terms(degree);
        var ata = new double[m, m];
        var atb = new double[m];
        var row = new double[m];
        foreach (var (x, y, v) in samples)
        {
            int k = 0;
            for (int d = 0; d <= degree; d++)
                for (int i = 0; i <= d; i++)
                    row[k++] = Math.Pow(x, d - i) * Math.Pow(y, i);
            for (int a = 0; a < m; a++)
            {
                atb[a] += row[a] * v;
                for (int b = 0; b < m; b++) ata[a, b] += row[a] * row[b];
            }
        }
        return Solve(ata, atb);
    }

    /// <summary>Gaussian elimination with partial pivoting.</summary>
    internal static double[] Solve(double[,] a, double[] b)
    {
        int n = b.Length;
        a = (double[,])a.Clone();
        b = (double[])b.Clone();
        for (int col = 0; col < n; col++)
        {
            int pivot = col;
            for (int r = col + 1; r < n; r++)
                if (Math.Abs(a[r, col]) > Math.Abs(a[pivot, col])) pivot = r;
            if (Math.Abs(a[pivot, col]) < 1e-15) continue;
            if (pivot != col)
            {
                for (int k = 0; k < n; k++) (a[col, k], a[pivot, k]) = (a[pivot, k], a[col, k]);
                (b[col], b[pivot]) = (b[pivot], b[col]);
            }
            for (int r = 0; r < n; r++)
            {
                if (r == col) continue;
                double f = a[r, col] / a[col, col];
                if (f == 0) continue;
                for (int k = col; k < n; k++) a[r, k] -= f * a[col, k];
                b[r] -= f * b[col];
            }
        }
        var x = new double[n];
        for (int i = 0; i < n; i++) x[i] = Math.Abs(a[i, i]) < 1e-15 ? 0 : b[i] / a[i, i];
        return x;
    }

    /// <summary>The median after clipping what is well above it (the stars) twice.</summary>
    private static double ClippedMedian(List<float> values)
    {
        values.Sort();
        double median = values[values.Count / 2];
        for (int round = 0; round < 2; round++)
        {
            double mad = 1.4826 * MedianAbs(values, median);
            double hi = median + 2.5 * Math.Max(mad, 1e-9);
            int n = 0;
            while (n < values.Count && values[n] <= hi) n++;
            if (n < 8) break;
            median = values[n / 2];
            values.RemoveRange(n, values.Count - n);
        }
        return median;
    }

    private static double MedianAbs(List<float> sorted, double centre)
    {
        var d = sorted.Select(v => Math.Abs(v - centre)).ToArray();
        Array.Sort(d);
        return d[d.Length / 2];
    }

    internal static double Median(List<double> values)
    {
        if (values.Count == 0) return 0;
        var a = values.ToArray();
        Array.Sort(a);
        return a[a.Length / 2];
    }

    private static double Median(float[] plane)
    {
        int step = Math.Max(1, plane.Length / 50000);
        var s = new List<float>();
        for (int i = 0; i < plane.Length; i += step) s.Add(plane[i]);
        s.Sort();
        return s.Count == 0 ? 0 : s[s.Count / 2];
    }
}
