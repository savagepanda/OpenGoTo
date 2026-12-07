using System.Numerics;
using OpenGoTo.Core.Imaging;

namespace OpenGoTo.Tests;

/// <summary>A made-up star field in pixel space, rendered as a camera would see it after a known shift and rotation.</summary>
internal static class SyntheticSky
{
    /// <summary>Stars (x, y, flux) scattered over a field somewhat larger than the frames, so rotated frames stay full.</summary>
    public static List<(double X, double Y, double Flux)> Stars(int w, int h, int count = 150, int seed = 7)
    {
        var rng = new Random(seed);
        var stars = new List<(double, double, double)>();
        for (int i = 0; i < count; i++)
        {
            double flux = 0.02 * Math.Pow(10, -0.4 * rng.NextDouble() * 6); // a 6-magnitude range
            stars.Add((rng.NextDouble() * w * 1.3 - w * 0.15, rng.NextDouble() * h * 1.3 - h * 0.15, flux * 40));
        }
        return stars;
    }

    /// <summary>
    /// Renders the stars into a frame: frame pixel p sees field point R(θ)·(p − c) + c + shift, i.e. the frame is the
    /// field rotated by −θ about the centre and moved. So a star at field point z is at frame point R(−θ)(z − c − shift) + c.
    /// </summary>
    public static float[] Render(List<(double X, double Y, double Flux)> stars, int w, int h, double rotDeg, double shiftX, double shiftY,
        double fwhm = 2.5, double sky = 0.05, double noise = 0.002, int seed = 1, Func<double, double, double>? gradient = null)
    {
        var img = new float[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                img[y * w + x] = (float)(sky + (gradient?.Invoke(x, y) ?? 0));
        var c = new Complex((w - 1) / 2.0, (h - 1) / 2.0);
        var rot = Complex.FromPolarCoordinates(1, -rotDeg * Math.PI / 180);
        double sigma = fwhm / 2.3548;
        foreach (var (sx, sy, flux) in stars)
        {
            var p = rot * (new Complex(sx, sy) - c - new Complex(shiftX, shiftY)) + c;
            Splat(img, w, h, p.Real, p.Imaginary, flux, sigma);
        }
        var rng = new Random(seed);
        for (int i = 0; i < img.Length; i++) img[i] += (float)(noise * Gauss(rng));
        return img;
    }

    public static void Splat(float[] img, int w, int h, double x, double y, double flux, double sigma)
    {
        int reach = (int)Math.Ceiling(4 * sigma);
        double norm = flux / (2 * Math.PI * sigma * sigma);
        for (int py = (int)y - reach; py <= (int)y + reach; py++)
            for (int px = (int)x - reach; px <= (int)x + reach; px++)
            {
                if (px < 0 || py < 0 || px >= w || py >= h) continue;
                img[py * w + px] += (float)(norm * Math.Exp(-((px - x) * (px - x) + (py - y) * (py - y)) / (2 * sigma * sigma)));
            }
    }

    public static double Gauss(Random rng) => Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(2 * Math.PI * rng.NextDouble());

    public static List<StarSpot> Spots(float[] img, int w, int h)
    {
        var bg = new SkyBackground(img, w, h);
        return StarSpots.Find(img, bg);
    }
}
