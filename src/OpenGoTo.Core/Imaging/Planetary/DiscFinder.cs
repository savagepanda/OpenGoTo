namespace OpenGoTo.Core.Imaging.Planetary;

/// <summary>A planet found in a frame, in full-resolution pixels.</summary>
/// <param name="X">Its centre (brightness-weighted).</param>
/// <param name="Radius">The radius of a disc of the same area.</param>
/// <param name="BoxW">The width of what is bright (Saturn's rings included).</param>
/// <param name="Peak">Its brightest pixel, 0..255 (on the picture it was found in).</param>
/// <param name="TouchesEdge">It runs off the frame: a frame to skip.</param>
public sealed record Disc(double X, double Y, double Radius, double BoxW, double BoxH, double Peak, bool TouchesEdge);

/// <summary>Finds the planet: the largest bright blob in a (small) grey picture.</summary>
public static class DiscFinder
{
    /// <param name="grey">Brightness 0..255, <paramref name="w"/> × <paramref name="h"/>.</param>
    /// <param name="scale">Full-resolution pixels per pixel of <paramref name="grey"/> (8 for a JPEG thumbnail).</param>
    /// <returns>The planet, or null when nothing stands out from the background.</returns>
    public static Disc? Find(float[] grey, int w, int h, double scale = 1)
    {
        if (grey.Length < w * h || w < 3 || h < 3) return null;
        float peak = 0;
        foreach (var v in grey.AsSpan(0, w * h)) if (v > peak) peak = v;
        float background = Median(grey, w * h);
        // Too faint to be a planet: noise or an empty sky.
        if (peak - background < 12) return null;
        float threshold = background + (peak - background) / 2;

        // The largest blob above the threshold (4-connected).
        var label = new int[w * h];
        var stack = new Stack<int>();
        int best = 0, bestCount = 0, next = 0;
        for (int start = 0; start < w * h; start++)
        {
            if (grey[start] < threshold || label[start] != 0) continue;
            next++;
            int count = 0;
            label[start] = next;
            stack.Push(start);
            while (stack.Count > 0)
            {
                int i = stack.Pop();
                count++;
                int x = i % w, y = i / w;
                if (x > 0) Visit(i - 1);
                if (x < w - 1) Visit(i + 1);
                if (y > 0) Visit(i - w);
                if (y < h - 1) Visit(i + w);
            }
            if (count > bestCount) { bestCount = count; best = next; }
        }
        if (bestCount == 0) return null;

        // Its centre: weighted by brightness over the background, over the blob and a margin round it
        // (the soft edge holds part of the light).
        int x0 = w, y0 = h, x1 = -1, y1 = -1;
        for (int i = 0; i < w * h; i++)
            if (label[i] == best)
            {
                int x = i % w, y = i / w;
                x0 = Math.Min(x0, x); x1 = Math.Max(x1, x);
                y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
            }
        int margin = Math.Max(1, (int)Math.Ceiling(0.15 * Math.Max(x1 - x0, y1 - y0)));
        double sum = 0, sx = 0, sy = 0, blobPeak = 0;
        float floor = background + (peak - background) * 0.08f;
        for (int y = Math.Max(0, y0 - margin); y <= Math.Min(h - 1, y1 + margin); y++)
            for (int x = Math.Max(0, x0 - margin); x <= Math.Min(w - 1, x1 + margin); x++)
            {
                double v = grey[y * w + x] - floor;
                if (v <= 0) continue;
                sum += v;
                sx += v * x;
                sy += v * y;
                blobPeak = Math.Max(blobPeak, grey[y * w + x]);
            }
        bool edge = x0 == 0 || y0 == 0 || x1 == w - 1 || y1 == h - 1;
        // Pixel centres sit at +0.5 of their full-resolution block.
        return new Disc((sx / sum + 0.5) * scale, (sy / sum + 0.5) * scale, Math.Sqrt(bestCount / Math.PI) * scale,
            (x1 - x0 + 1) * scale, (y1 - y0 + 1) * scale, blobPeak, edge);

        void Visit(int j)
        {
            if (label[j] == 0 && grey[j] >= threshold)
            {
                label[j] = next;
                stack.Push(j);
            }
        }
    }

    private static float Median(float[] values, int n)
    {
        // A histogram median: the values are 0..255.
        Span<int> hist = stackalloc int[256];
        for (int i = 0; i < n; i++) hist[Math.Clamp((int)values[i], 0, 255)]++;
        int half = n / 2, run = 0;
        for (int b = 0; b < 256; b++)
            if ((run += hist[b]) > half) return b;
        return 255;
    }
}

/// <summary>How sharp a frame of the planet is.</summary>
public static class FrameGrader
{
    /// <summary>
    /// The mean squared Laplacian over the planet (lightly smoothed first, so noise doesn't count as detail),
    /// divided by the planet's mean brightness squared, so a frame dimmed by thin cloud doesn't score as sharper.
    /// </summary>
    public static double Grade(float[] grey, int w, int h)
    {
        if (w < 5 || h < 5) return 0;
        // 3×3 binomial smoothing.
        var s = new float[w * h];
        for (int y = 1; y < h - 1; y++)
            for (int x = 1; x < w - 1; x++)
            {
                int i = y * w + x;
                s[i] = (4 * grey[i] + 2 * (grey[i - 1] + grey[i + 1] + grey[i - w] + grey[i + w])
                        + grey[i - w - 1] + grey[i - w + 1] + grey[i + w - 1] + grey[i + w + 1]) / 16;
            }
        float peak = 0;
        foreach (var v in s) if (v > peak) peak = v;
        float threshold = peak * 0.25f;
        double lap2 = 0, bright = 0;
        int n = 0;
        for (int y = 2; y < h - 2; y++)
            for (int x = 2; x < w - 2; x++)
            {
                int i = y * w + x;
                if (s[i] < threshold) continue;
                double l = s[i - 1] + s[i + 1] + s[i - w] + s[i + w] - 4 * s[i];
                lap2 += l * l;
                bright += s[i];
                n++;
            }
        if (n == 0 || bright <= 0) return 0;
        double mean = bright / n;
        return lap2 / n / (mean * mean);
    }
}
