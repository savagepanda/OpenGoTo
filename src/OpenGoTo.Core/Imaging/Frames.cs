namespace OpenGoTo.Core.Imaging;

/// <summary>How a camera's pixels are laid out.</summary>
public enum PixelLayout
{
    /// <summary>One plane behind a Bayer colour filter (a colour sensor's raw data).</summary>
    Mosaic,

    /// <summary>One plane, no colour.</summary>
    Mono,

    /// <summary>Three planes (R, G, B) one after another: the camera already made the colour.</summary>
    Rgb,
}

/// <summary>The colour of a Bayer mosaic's top-left 2×2 cell, read left to right, top to bottom.</summary>
public enum BayerPattern { RGGB, GRBG, GBRG, BGGR }

/// <summary>One exposure as the camera gave it.</summary>
/// <param name="Data">The pixels, row by row; for <see cref="PixelLayout.Rgb"/>, the R plane, then G, then B.</param>
/// <param name="MaxAdu">The largest value a pixel can have (255 for an 8-bit camera).</param>
/// <param name="StartUtc">When the exposure began.</param>
/// <param name="Bin">The camera's own binning used for it (1 when none).</param>
public sealed record RawFrame(
    ushort[] Data, int W, int H, PixelLayout Layout, BayerPattern Bayer, int MaxAdu,
    DateTime StartUtc, double ExposureSec, int Gain, int Bin)
{
    public int Planes => Layout == PixelLayout.Rgb ? 3 : 1;
}

/// <summary>A picture in floating point: one plane (mono) or three (R, G, B), row by row.</summary>
public sealed class RgbImage
{
    public readonly int W, H;
    public readonly float[][] Planes;

    public RgbImage(int w, int h, int channels)
    {
        if (channels is not (1 or 3)) throw new ArgumentOutOfRangeException(nameof(channels));
        W = w;
        H = h;
        Planes = new float[channels][];
        for (int c = 0; c < channels; c++) Planes[c] = new float[w * h];
    }

    public RgbImage(int w, int h, float[][] planes)
    {
        W = w;
        H = h;
        Planes = planes;
    }

    public int Channels => Planes.Length;
    public bool IsColour => Planes.Length == 3;

    /// <summary>The brightness plane: green for colour (it has the most signal and the stars' sharpest image), else the one plane.</summary>
    public float[] Luminance => Planes.Length == 3 ? Planes[1] : Planes[0];

    public RgbImage Clone() => new(W, H, Planes.Select(p => (float[])p.Clone()).ToArray());
}

/// <summary>
/// Turns a camera frame into a picture: dark subtraction (or hot-pixel removal), colour, binning, and
/// scaling to 0..1 by the camera's full scale, so 8-bit and 16-bit cameras share one set of thresholds.
/// </summary>
public static class FrameConverter
{
    /// <summary>The bins a camera with this layout can be used at (the size of one output pixel, in sensor pixels).</summary>
    public static IReadOnlyList<int> AllowedBins(PixelLayout layout) => layout switch
    {
        PixelLayout.Mosaic => [2, 4],
        _ => [1, 2, 3, 4],
    };

    /// <summary>The nearest bin to <paramref name="bin"/> this layout allows.</summary>
    public static int ClampBin(PixelLayout layout, int bin) =>
        AllowedBins(layout).OrderBy(b => Math.Abs(b - bin)).ThenByDescending(b => b).First();

    /// <param name="softBin">The binning still to do in software (the camera's own already happened).</param>
    /// <param name="dark">A master dark for this frame's size and settings, in ADU per raw pixel; null for none.</param>
    /// <param name="removeHotPixels">When there is no dark, replace pixels standing alone far above their neighbours.</param>
    public static RgbImage ToImage(RawFrame frame, int softBin, float[]? dark = null, bool removeHotPixels = true)
    {
        int w = frame.W, h = frame.H, n = w * h;
        var raw = new float[frame.Data.Length];
        float scale = 1f / Math.Max(1, frame.MaxAdu);
        if (dark is not null && dark.Length == raw.Length)
            for (int i = 0; i < raw.Length; i++) raw[i] = (frame.Data[i] - dark[i]) * scale;
        else
        {
            for (int i = 0; i < raw.Length; i++) raw[i] = frame.Data[i] * scale;
            if (removeHotPixels)
            {
                int step = frame.Layout == PixelLayout.Mosaic ? 2 : 1;
                for (int p = 0; p < frame.Planes; p++) HotPixels.Remove(raw.AsSpan(p * n, n), w, h, step);
            }
        }

        RgbImage image;
        switch (frame.Layout)
        {
            case PixelLayout.Mosaic:
                image = Debayer.SuperPixel(raw, w, h, frame.Bayer);
                softBin = Math.Max(1, softBin / 2);
                break;
            case PixelLayout.Mono:
                image = new RgbImage(w, h, [raw]);
                break;
            default:
                image = new RgbImage(w, h, [raw[..n], raw[n..(2 * n)], raw[(2 * n)..]]);
                break;
        }
        return softBin > 1 ? SoftBin.Average(image, softBin) : image;
    }
}

public static class Debayer
{
    /// <summary>Each 2×2 cell of the mosaic becomes one RGB pixel (the two greens averaged): half the size, no interpolation.</summary>
    public static RgbImage SuperPixel(float[] raw, int w, int h, BayerPattern pattern)
    {
        int ow = w / 2, oh = h / 2;
        var img = new RgbImage(ow, oh, 3);
        // Where R and B sit in the cell (0 = top left, 1 = top right, 2 = bottom left, 3 = bottom right).
        var (r, b) = pattern switch
        {
            BayerPattern.RGGB => (0, 3),
            BayerPattern.BGGR => (3, 0),
            BayerPattern.GRBG => (1, 2),
            _ => (2, 1), // GBRG
        };
        float[] R = img.Planes[0], G = img.Planes[1], B = img.Planes[2];
        for (int y = 0; y < oh; y++)
        {
            int row0 = 2 * y * w, row1 = row0 + w;
            for (int x = 0; x < ow; x++)
            {
                int i = row0 + 2 * x;
                Span<float> cell = [raw[i], raw[i + 1], raw[row1 + 2 * x], raw[row1 + 2 * x + 1]];
                int o = y * ow + x;
                R[o] = cell[r];
                B[o] = cell[b];
                G[o] = (cell[0] + cell[1] + cell[2] + cell[3] - cell[r] - cell[b]) * 0.5f;
            }
        }
        return img;
    }
}

public static class SoftBin
{
    /// <summary>The n×n mean of each block; pixels on the right and bottom that don't fill a block are dropped.</summary>
    public static RgbImage Average(RgbImage img, int n)
    {
        if (n <= 1) return img;
        int ow = img.W / n, oh = img.H / n;
        var outImg = new RgbImage(ow, oh, img.Channels);
        float inv = 1f / (n * n);
        for (int c = 0; c < img.Channels; c++)
        {
            float[] src = img.Planes[c], dst = outImg.Planes[c];
            for (int y = 0; y < oh; y++)
                for (int x = 0; x < ow; x++)
                {
                    float sum = 0;
                    for (int dy = 0; dy < n; dy++)
                    {
                        int row = (y * n + dy) * img.W + x * n;
                        for (int dx = 0; dx < n; dx++) sum += src[row + dx];
                    }
                    dst[y * ow + x] = sum * inv;
                }
        }
        return outImg;
    }
}

public static class HotPixels
{
    /// <summary>How many noise levels a pixel must stand above its brightest same-colour neighbour to count as hot.</summary>
    public const double Threshold = 8;

    /// <summary>
    /// Replaces pixels that stand far above all eight of their same-colour neighbours (<paramref name="step"/>
    /// pixels away: 2 in a Bayer mosaic) with the neighbours' median. A star spreads over several pixels, so
    /// at least one neighbour is nearly as bright and it is left alone. Returns how many were replaced.
    /// </summary>
    public static int Remove(Span<float> plane, int w, int h, int step)
    {
        double sigma = NoiseOfDifferences(plane, w, h, step);
        float limit = (float)(Threshold * sigma);
        int replaced = 0;
        Span<float> nb = stackalloc float[8];
        var copy = plane.ToArray();
        for (int y = step; y < h - step; y++)
            for (int x = step; x < w - step; x++)
            {
                int i = y * w + x;
                float v = copy[i], max = float.MinValue, min = float.MaxValue;
                int k = 0;
                for (int dy = -step; dy <= step; dy += step)
                    for (int dx = -step; dx <= step; dx += step)
                    {
                        if (dx == 0 && dy == 0) continue;
                        float n = copy[i + dy * w + dx];
                        nb[k++] = n;
                        if (n > max) max = n;
                        if (n < min) min = n;
                    }
                if (v - max <= limit) continue;
                // A star's neighbours fall off gradually (the brightest is well above the faintest); a hot
                // pixel's neighbours are just sky, all about the same.
                if (max - min >= 0.2f * (v - min)) continue;
                nb.Sort();
                plane[i] = (nb[3] + nb[4]) * 0.5f;
                replaced++;
            }
        return replaced;
    }

    /// <summary>The noise of one pixel, from the spread of differences between same-colour neighbours over a sample of the plane.</summary>
    public static double NoiseOfDifferences(ReadOnlySpan<float> plane, int w, int h, int step)
    {
        var diffs = new List<float>(20000);
        int stride = Math.Max(1, (w * h) / 20000);
        for (int i = 0; i < w * h - step; i += stride)
        {
            if (i % w >= w - step) continue;
            diffs.Add(Math.Abs(plane[i] - plane[i + step]));
        }
        if (diffs.Count == 0) return 1e-6;
        diffs.Sort();
        // The difference of two pixels has √2 times one pixel's noise.
        return Math.Max(1.4826 * diffs[diffs.Count / 2] / Math.Sqrt(2), 1e-6);
    }
}
