using OpenGoTo.Core.Imaging;

namespace OpenGoTo.Core.Camera.Video;

/// <summary>
/// A focus meter for the live view: how sharp the middle of the picture is. The number only means
/// something against itself (it depends on what is in view), so turn the focuser for the highest.
/// </summary>
public static class Focus
{
    /// <summary>Below this the picture has next to no detail: far out of focus (or a blank sky).</summary>
    public const double NoDetail = 1.0;

    /// <summary>The box the meter reads: the middle half each way, which Daytime's Zoom shows.</summary>
    public static PixelRect Box(int w, int h) => new(w / 4 & ~1, h / 4 & ~1, Math.Max(2, w / 2 & ~1), Math.Max(2, h / 2 & ~1));

    /// <summary>The sharpness of the middle of the frame, or null if it is too dark or small to tell.</summary>
    public static double? Measure(VideoFrame f)
    {
        var pic = FramePictures.Region(f, Box(f.W, f.H));
        return Score(pic.Grey(), pic.W, pic.H);
    }

    /// <summary>
    /// The sharpness of a grey picture: the root-mean-square brightness gradient, binned 2×2 first so
    /// noise counts less, as a percentage of the mean brightness (so the exposure and gain don't change it).
    /// </summary>
    public static double? Score(ReadOnlySpan<float> grey, int w, int h)
    {
        int bw = w / 2, bh = h / 2;
        if (bw < 8 || bh < 8) return null;
        var b = new float[bw * bh];
        for (int y = 0; y < bh; y++)
            for (int x = 0; x < bw; x++)
            {
                int i = 2 * y * w + 2 * x;
                b[y * bw + x] = (grey[i] + grey[i + 1] + grey[i + w] + grey[i + w + 1]) * 0.25f;
            }
        double sum = 0, grad = 0;
        for (int y = 0; y < bh; y++)
            for (int x = 0; x < bw; x++)
            {
                float v = b[y * bw + x];
                sum += v;
                if (x + 1 < bw && y + 1 < bh)
                {
                    float gx = b[y * bw + x + 1] - v, gy = b[(y + 1) * bw + x] - v;
                    grad += gx * gx + gy * gy;
                }
            }
        double mean = sum / b.Length;
        if (mean < 3) return null;
        double rms = Math.Sqrt(grad / ((bw - 1) * (bh - 1)));
        return Math.Round(100 * rms / mean, 2);
    }
}
