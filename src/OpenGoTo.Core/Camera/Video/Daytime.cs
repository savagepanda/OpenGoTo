using OpenGoTo.Core.Imaging;

namespace OpenGoTo.Core.Camera.Video;

/// <summary>How bright a frame is, for setting the exposure by itself, and its colour cast (raw frames).</summary>
/// <param name="Mean">The mean brightness, 0..1.</param>
/// <param name="Clipped">The share of the picture that is white (blown out), 0..1.</param>
/// <param name="Black">The darkest part's level, 0..1: the camera's black, for a raw frame.</param>
/// <param name="RedGain">What red is multiplied by to make grey grey (1 for a frame the camera balanced).</param>
/// <param name="BlueGain">The same for blue.</param>
public sealed record FrameLevels(double Mean, double Clipped, double Black, double RedGain, double BlueGain);

/// <summary>
/// Daytime viewing (boats, birds, a far hillside): the exposure and gain set by themselves, and a raw frame
/// turned into a natural picture (colour balanced and gamma encoded, as an ordinary camera's would be).
/// Planets keep the raw, linear picture, so that their brightness reads true.
/// </summary>
public static class Daytime
{
    /// <summary>The longest exposure before the gain goes up: anything that moves stays sharp.</summary>
    public const double ExposureCapMs = 40;

    /// <summary>The longest exposure at all, once the gain is up too: the live view stays at 10 frames a second.</summary>
    public const double LongestMs = 100;

    /// <summary>Errors smaller than this ratio are left alone, so the picture doesn't flicker.</summary>
    private const double Deadband = 1.15;

    /// <summary>Whether the frame is linear sensor data (raw Bayer or mono), not a picture the camera made.</summary>
    public static bool IsRaw(this VideoFormat f) => f is VideoFormat.Mono8 || f.Bayer() is not null;

    /// <summary>
    /// The mean to aim for: middle grey. A raw frame is linear, so 18% (which shows as mid-grey after the
    /// gamma); a picture the camera made is already gamma encoded.
    /// </summary>
    public static double TargetFor(VideoFormat f) => f.IsRaw() ? 0.18 : 0.45;

    /// <summary>
    /// The next exposure and gain to bring <paramref name="levels"/> to <paramref name="target"/>, or null
    /// to leave them. Brighter: a longer exposure up to <see cref="ExposureCapMs"/>, then more gain, then a
    /// longer exposure still (to <see cref="LongestMs"/>). Darker: the other way round. The gain's units differ by camera, so it is
    /// stepped and the next frame says whether it was enough.
    /// </summary>
    public static (double ExposureMs, int Gain)? NextExposure(FrameLevels levels, double target, double exposureMs, int gain, VideoControls c)
    {
        double signal = Math.Max(levels.Mean - levels.Black, 0.002);
        double ratio = levels.Clipped > 0.05 ? 0.4 : (target - levels.Black) / signal;
        ratio = Math.Clamp(ratio, 0.25, 4);
        if (Math.Abs(Math.Log(ratio)) < Math.Log(Deadband)) return null;

        double expMin = c.HasExposure ? c.ExposureMinMs : exposureMs, expMax = c.HasExposure ? Math.Max(expMin, Math.Min(c.ExposureMaxMs, LongestMs)) : exposureMs;
        double cap = Math.Clamp(ExposureCapMs, expMin, expMax);
        int step = Math.Max(1, (int)Math.Round((c.GainMax - c.GainMin) * 0.08 * Math.Abs(Math.Log2(ratio))));
        double exp = exposureMs;
        int g = gain;
        if (ratio > 1)
        {
            if (c.HasExposure && exp < cap) exp = Math.Min(cap, exp * ratio);
            else if (c.HasGain && g < c.GainMax) g = Math.Min(c.GainMax, g + step);
            else if (c.HasExposure && exp < expMax) exp = Math.Min(expMax, exp * ratio);
            else return null;
        }
        else
        {
            if (c.HasExposure && exp > cap) exp = Math.Max(cap, exp * ratio);
            else if (c.HasGain && g > c.GainMin) g = Math.Max(c.GainMin, g - step);
            else if (c.HasExposure && exp > expMin) exp = Math.Max(expMin, exp * ratio);
            else return null;
        }
        return (Math.Round(exp, 3), g);
    }

    /// <summary>How bright the frame is, and (for a raw colour frame) the red and blue gains that make it neutral.</summary>
    public static FrameLevels Measure(VideoFrame f)
    {
        var t = FramePictures.Thumbnail(f);
        var px = t.Pixels;
        double sum = 0;
        int clipped = 0, darkest = 255;
        for (int i = 0; i < px.Length; i++)
        {
            sum += px[i];
            if (px[i] >= 235) clipped++;
            if (px[i] < darkest) darkest = px[i];
        }
        int n = Math.Max(1, px.Length);
        // The darkest block is the camera's black in a raw frame (a few levels up); a dark scene keeps it small.
        double black = f.Format.IsRaw() ? Math.Min(darkest, 8) / 255.0 : 0;
        var (r, b) = f.Format.Bayer() is { } pattern ? GreyWorld(f.Data, f.W, f.H, pattern, black * 255) : (1.0, 1.0);
        return new FrameLevels(sum / n / 255, clipped / (double)n, black, r, b);
    }

    /// <summary>
    /// The red and blue gains that make the frame's average grey (the "grey world" white balance), from its
    /// Bayer cells, leaving out blown-out ones; between 0.4 and 4.
    /// </summary>
    public static (double Red, double Blue) GreyWorld(ReadOnlySpan<byte> px, int w, int h, BayerPattern pattern, double black = 0)
    {
        int rx = pattern is BayerPattern.RGGB or BayerPattern.GBRG ? 0 : 1, ry = pattern is BayerPattern.RGGB or BayerPattern.GRBG ? 0 : 1;
        double r = 0, g = 0, b = 0;
        // Every 4th cell each way is plenty, and quick on a 4K frame.
        for (int y = 0; y + 1 < h; y += 8)
            for (int x = 0; x + 1 < w; x += 8)
            {
                byte red = px[(y + ry) * w + x + rx], blue = px[(y + 1 - ry) * w + x + 1 - rx];
                byte g1 = px[(y + ry) * w + x + 1 - rx], g2 = px[(y + 1 - ry) * w + x + rx];
                if (red >= 240 || blue >= 240 || g1 >= 240 || g2 >= 240) continue;
                r += red - black;
                b += blue - black;
                g += (g1 + g2) / 2.0 - black;
            }
        if (r <= 0 || b <= 0 || g <= 0) return (1, 1);
        return (Math.Clamp(g / r, 0.4, 4), Math.Clamp(g / b, 0.4, 4));
    }

    /// <summary>
    /// The frame (or a box of it) as a picture for the eye: a raw frame has its black taken off, its colours
    /// balanced and the sRGB gamma applied; a frame the camera made is left as it is.
    /// </summary>
    public static BytePicture Picture(VideoFrame f, PixelRect? rect, double black, double redGain, double blueGain)
    {
        var pic = FramePictures.Region(f, rect);
        if (!f.Format.IsRaw()) return pic;
        bool colour = f.Format.Bayer() is not null;
        var red = Lut(black, colour ? redGain : 1);
        var green = Lut(black, 1);
        var blue = Lut(black, colour ? blueGain : 1);
        var p = pic.Pixels;
        for (int i = 0; i + 2 < p.Length; i += 3)
        {
            p[i] = red[p[i]];
            p[i + 1] = green[p[i + 1]];
            p[i + 2] = blue[p[i + 2]];
        }
        return pic;
    }

    /// <summary>The frame (or a box of it) as a daytime JPEG.</summary>
    public static byte[] Jpeg(VideoFrame f, PixelRect? rect, FrameLevels levels, int quality = 80, PictureTurn turn = default)
    {
        if (!f.Format.IsRaw()) return FramePictures.Jpeg(f, rect, quality, turn);
        var pic = turn.Apply(Picture(f, rect, levels.Black, levels.RedGain, levels.BlueGain));
        return JpegEncoder.Encode(pic.Pixels, pic.W, pic.H, pic.Channels, quality);
    }

    /// <summary>A table from raw 8-bit level to the picture's: black off, times the gain, sRGB gamma.</summary>
    private static byte[] Lut(double black, double gain)
    {
        var lut = new byte[256];
        double b = black * 255, span = Math.Max(1, 255 - b);
        for (int v = 0; v < 256; v++)
        {
            double x = Math.Clamp((v - b) / span * gain, 0, 1);
            double s = x <= 0.0031308 ? 12.92 * x : 1.055 * Math.Pow(x, 1 / 2.4) - 0.055;
            lut[v] = (byte)Math.Round(s * 255);
        }
        return lut;
    }
}
