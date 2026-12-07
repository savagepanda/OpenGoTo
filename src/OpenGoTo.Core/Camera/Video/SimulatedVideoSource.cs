using System.Collections.Concurrent;
using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Imaging;

namespace OpenGoTo.Core.Camera.Video;

/// <summary>
/// A pretend USB video camera looking at a planet through the telescope, for tests and for trying planetary
/// video without a camera. The planet is drawn at its real size for the date and the focal length; each
/// frame the air blurs and shifts it by a random amount (a few frames sharp, most soft), as real seeing does.
/// </summary>
public sealed class SimulatedVideoSource : VideoSourceBase
{
    /// <summary>A mode, and how many sensor pixels each picture pixel covers (2 = the camera shrinks the picture, as cheap ones do).</summary>
    public sealed record SimMode(VideoMode Mode, int Scale);

    public static IReadOnlyList<SimMode> DefaultModes { get; } =
    [
        new(new VideoMode(3840, 2160, VideoFormat.Mjpg, 15), 1),
        new(new VideoMode(1920, 1080, VideoFormat.Mjpg, 60), 2),
        new(new VideoMode(1280, 720, VideoFormat.Mjpg, 60), 1),
        new(new VideoMode(640, 480, VideoFormat.Yuy2, 30), 1),
    ];

    private readonly Func<SolarSystemBody?> _target;
    private readonly Func<double> _focalMm;
    private readonly double _pixelUm;
    private readonly IReadOnlyList<SimMode> _modes;
    private readonly Random _rng;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<long, (double BlurPx, double X, double Y)> _truth = new();
    private CancellationTokenSource? _run;
    private Task? _loop;
    private double _exposureMs = 10;
    private int _gain = 50;
    private double _driftX, _driftY;
    private (SolarSystemBody Body, int DiameterTenths, int Size, RgbImage Image)? _sharp;
    private sbyte[] _noise = [];

    public SimulatedVideoSource(Func<SolarSystemBody?> target, Func<double> focalMm, double pixelUm = 2.0,
        IReadOnlyList<SimMode>? modes = null, int seed = 1)
    {
        _target = target;
        _focalMm = focalMm;
        _pixelUm = pixelUm;
        _modes = modes ?? DefaultModes;
        _rng = new Random(seed);
        Modes = _modes.Select(m => m.Mode).ToList();
        Controls = new VideoControls(0.1, 1000, true, 0, 100, 50, true);
    }

    public override string Description => "Simulated planetary camera";

    /// <summary>1 for real time; larger runs faster; 0 as fast as frames can be made.</summary>
    public double TimeScale { get; set; } = 1;

    /// <summary>The seeing: the typical blur (FWHM, arc seconds).</summary>
    public double SeeingArcsec { get; set; } = 2.0;

    /// <summary>How far the air shifts the planet from frame to frame (arc seconds, each way).</summary>
    public double TipTiltArcsec { get; set; } = 0.8;

    /// <summary>The planet drifts this far each frame (pixels): imperfect tracking.</summary>
    public double DriftPx { get; set; } = 0.05;

    /// <summary>The time the planet is shown at (its size changes with its distance); now when null.</summary>
    public DateTime? Utc { get; set; }

    /// <summary>The blur (FWHM, pixels) and the planet's centre in frame <paramref name="seq"/>: what the tests check against.</summary>
    public (double BlurPx, double X, double Y) TruthOf(long seq) => _truth.TryGetValue(seq, out var t) ? t : default;

    public double ExposureMs { get { lock (_gate) return _exposureMs; } }
    public int Gain { get { lock (_gate) return _gain; } }

    public override Task OpenAsync(CancellationToken ct) => Task.CompletedTask;

    public override async Task StartAsync(VideoMode mode, CancellationToken ct)
    {
        await StopAsync();
        var sim = _modes.FirstOrDefault(m => m.Mode == mode) ?? throw new ArgumentException("The simulated camera has no such mode.", nameof(mode));
        Mode = mode;
        ResetSequence();
        _truth.Clear();
        _driftX = _driftY = 0;
        var run = new CancellationTokenSource();
        _run = run;
        _loop = Task.Run(() => RunAsync(sim, run.Token));
    }

    public override async Task StopAsync()
    {
        var run = _run;
        _run = null;
        if (run is null) return;
        run.Cancel();
        try { if (_loop is not null) await _loop; } catch (OperationCanceledException) { }
        run.Dispose();
        Mode = null;
    }

    public override double SetExposure(double ms)
    {
        lock (_gate) return _exposureMs = Math.Round(Math.Clamp(ms, Controls.ExposureMinMs, Controls.ExposureMaxMs), 2);
    }

    public override int SetGain(int gain)
    {
        lock (_gate) return _gain = Math.Clamp(gain, Controls.GainMin, Controls.GainMax);
    }

    private async Task RunAsync(SimMode sim, CancellationToken ct)
    {
        var mode = sim.Mode;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double next = 0;
        while (!ct.IsCancellationRequested)
        {
            double exposure = ExposureMs;
            double interval = 1 / Math.Min(mode.Fps, 1000 / Math.Max(exposure, 0.01));
            if (TimeScale > 0)
            {
                next += interval / TimeScale;
                double wait = next - clock.Elapsed.TotalSeconds;
                if (wait > 0) await Task.Delay(TimeSpan.FromSeconds(wait), ct);
                else if (wait < -1) next = clock.Elapsed.TotalSeconds; // fell far behind: don't rush to catch up
            }
            var (bytes, truth) = Render(sim, exposure, Gain);
            if (_truth.Count > 20_000) _truth.Clear();
            long seq = Publish(bytes, mode.Format, mode.W, mode.H, DateTime.UtcNow);
            _truth[seq] = truth;
            if (TimeScale <= 0) await Task.Yield();
        }
    }

    /// <summary>One frame, encoded as the mode sends it, and what is true about it.</summary>
    private (byte[] Bytes, (double, double, double) Truth) Render(SimMode sim, double exposureMs, int gain)
    {
        var mode = sim.Mode;
        int w = mode.W, h = mode.H;
        var utc = Utc ?? DateTime.UtcNow;
        var body = _target() is { } b and not (SolarSystemBody.Sun or SolarSystemBody.Moon) ? b : SolarSystemBody.Jupiter;
        double arcsecPerPx = 206.265 * _pixelUm * sim.Scale / Math.Max(1, _focalMm());
        double diameterPx = SolarSystem.ApparentDiameterArcsec(body, utc) / arcsecPerPx;
        var sharp = Sharp(body, diameterPx);

        // The air: a blur (log-normal about the seeing: a few sharp frames, many soft) and a shift.
        double fwhmArcsec, sx, sy;
        lock (_rng)
        {
            fwhmArcsec = Math.Clamp(SeeingArcsec * Math.Exp(0.35 * Gauss()), 0.3, 6);
            _driftX += DriftPx * (0.6 + 0.4 * Gauss());
            _driftY += DriftPx * 0.3 * Gauss();
            sx = TipTiltArcsec / arcsecPerPx * Gauss();
            sy = TipTiltArcsec / arcsecPerPx * Gauss();
        }
        double blurPx = fwhmArcsec / arcsecPerPx;
        var blurred = Blur(sharp, blurPx / 2.3548);
        double cx = w / 2.0 + _driftX + sx, cy = h / 2.0 + _driftY + sy;

        // Brightness: proportional to the exposure and the gain; 8 bits, clipped.
        double level = PeakFor(body) * exposureMs / 10 * (1 + gain / 25.0) * 255;
        var rgb = new byte[w * h * 3];
        if (_noise.Length < w * h * 3 + 8192) MakeNoise(w * h * 3 + 8192);
        int noiseStart;
        lock (_rng) noiseStart = _rng.Next(8192);
        double noiseScale = 0.6 + gain / 60.0;
        for (int i = 0; i < rgb.Length; i++)
            rgb[i] = (byte)Math.Clamp(3 + _noise[noiseStart + i] * noiseScale * 0.5, 0, 255);
        int size = blurred.W, half = size / 2;
        int x0 = (int)Math.Floor(cx) - half, y0 = (int)Math.Floor(cy) - half;
        double fx = cx - Math.Floor(cx), fy = cy - Math.Floor(cy);
        for (int y = Math.Max(0, y0); y < Math.Min(h, y0 + size + 1); y++)
            for (int x = Math.Max(0, x0); x < Math.Min(w, x0 + size + 1); x++)
            {
                // Bilinear: the picture point at (x - x0 - fx, y - y0 - fy).
                double px = x - x0 - fx, py = y - y0 - fy;
                int ix = (int)Math.Floor(px), iy = (int)Math.Floor(py);
                double ax = px - ix, ay = py - iy;
                int o = (y * w + x) * 3;
                for (int c = 0; c < 3; c++)
                {
                    double v = (1 - ax) * (1 - ay) * At(blurred, c, ix, iy) + ax * (1 - ay) * At(blurred, c, ix + 1, iy)
                             + (1 - ax) * ay * At(blurred, c, ix, iy + 1) + ax * ay * At(blurred, c, ix + 1, iy + 1);
                    if (v <= 0) continue;
                    double s = v * level;
                    // Shot noise grows with the light.
                    s += Math.Sqrt(s) * 0.35 * _noise[noiseStart + o + c + 4096] / 16.0;
                    rgb[o + c] = (byte)Math.Clamp(rgb[o + c] + s, 0, 255);
                }
            }
        // Jupiter's moons, beside it on the equator.
        if (body == SolarSystemBody.Jupiter)
            foreach (var (along, bright) in new[] { (-1.3, 0.5), (1.65, 0.4) })
                Splat(rgb, w, h, cx + along * diameterPx, cy, Math.Max(blurPx / 2.3548, 0.7), bright * level);

        byte[] bytes = mode.Format switch
        {
            VideoFormat.Mjpg => JpegEncoder.Encode(rgb, w, h, 3, 90, JpegSampling.S422),
            VideoFormat.Yuy2 => ToYuy2(rgb, w, h),
            _ => ToNv12(rgb, w, h),
        };
        return (bytes, (blurPx, cx, cy));
    }

    private static void Splat(byte[] rgb, int w, int h, double x, double y, double sigma, double peak)
    {
        int r = (int)Math.Ceiling(3 * sigma);
        for (int py = Math.Max(0, (int)y - r); py <= Math.Min(h - 1, (int)y + r); py++)
            for (int px = Math.Max(0, (int)x - r); px <= Math.Min(w - 1, (int)x + r); px++)
            {
                double v = peak * Math.Exp(-((px - x) * (px - x) + (py - y) * (py - y)) / (2 * sigma * sigma));
                int o = (py * w + px) * 3;
                for (int c = 0; c < 3; c++) rgb[o + c] = (byte)Math.Clamp(rgb[o + c] + v, 0, 255);
            }
    }

    private static double At(RgbImage img, int c, int x, int y) =>
        x < 0 || y < 0 || x >= img.W || y >= img.H ? 0 : img.Planes[c][y * img.W + x];

    private double Gauss()
    {
        double u = 1 - _rng.NextDouble(), v = _rng.NextDouble();
        return Math.Sqrt(-2 * Math.Log(u)) * Math.Cos(2 * Math.PI * v);
    }

    /// <summary>A block of Gaussian noise (σ 16), reused with a random start each frame: cheap.</summary>
    private void MakeNoise(int n)
    {
        var noise = new sbyte[n];
        lock (_rng)
            for (int i = 0; i < n; i++) noise[i] = (sbyte)Math.Clamp(Math.Round(16 * Gauss()), -127, 127);
        _noise = noise;
    }

    /// <summary>How bright the planet's brightest part is at 10 ms and no gain (0..1 of full scale).</summary>
    private static double PeakFor(SolarSystemBody body) => body switch
    {
        SolarSystemBody.Venus => 2.0,
        SolarSystemBody.Mars => 0.4,
        SolarSystemBody.Jupiter => 0.23,
        SolarSystemBody.Saturn => 0.12,
        SolarSystemBody.Mercury => 0.5,
        _ => 0.05,
    };

    private RgbImage Sharp(SolarSystemBody body, double diameterPx)
    {
        int tenths = (int)Math.Round(diameterPx * 10);
        double span = body == SolarSystemBody.Saturn ? 2.5 : 1.3;
        int size = (int)Math.Ceiling(diameterPx * span / 2) * 2 + 24;
        var held = _sharp;
        if (held is { } s && s.Body == body && s.DiameterTenths == tenths && s.Size == size) return s.Image;
        var img = PlanetPicture.Render(body, diameterPx, size);
        _sharp = (body, tenths, size, img);
        return img;
    }

    /// <summary>A Gaussian blur (separable).</summary>
    private static RgbImage Blur(RgbImage img, double sigma)
    {
        if (sigma < 0.3) return img;
        int r = (int)Math.Ceiling(3 * sigma);
        var k = new float[2 * r + 1];
        double sum = 0;
        for (int i = -r; i <= r; i++) sum += k[i + r] = (float)Math.Exp(-i * i / (2 * sigma * sigma));
        for (int i = 0; i < k.Length; i++) k[i] /= (float)sum;
        int w = img.W, h = img.H;
        var outPlanes = new float[img.Channels][];
        var tmp = new float[w * h];
        for (int c = 0; c < img.Channels; c++)
        {
            var src = img.Planes[c];
            var dst = new float[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float s = 0;
                    for (int i = -r; i <= r; i++)
                    {
                        int xx = x + i;
                        if (xx >= 0 && xx < w) s += k[i + r] * src[y * w + xx];
                    }
                    tmp[y * w + x] = s;
                }
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float s = 0;
                    for (int i = -r; i <= r; i++)
                    {
                        int yy = y + i;
                        if (yy >= 0 && yy < h) s += k[i + r] * tmp[yy * w + x];
                    }
                    dst[y * w + x] = s;
                }
            outPlanes[c] = dst;
        }
        return new RgbImage(w, h, outPlanes);
    }

    private static byte[] ToYuy2(byte[] rgb, int w, int h)
    {
        var o = new byte[w * h * 2];
        for (int i = 0; i < w * h; i += 2)
        {
            var (y0, u0, v0) = Yuv(rgb, i * 3);
            var (y1, u1, v1) = Yuv(rgb, i * 3 + 3);
            o[2 * i] = y0;
            o[2 * i + 1] = (byte)((u0 + u1 + 1) / 2);
            o[2 * i + 2] = y1;
            o[2 * i + 3] = (byte)((v0 + v1 + 1) / 2);
        }
        return o;
    }

    private static byte[] ToNv12(byte[] rgb, int w, int h)
    {
        var o = new byte[w * h * 3 / 2];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var (Y, U, V) = Yuv(rgb, (y * w + x) * 3);
                o[y * w + x] = Y;
                if ((x & 1) == 0 && (y & 1) == 0)
                {
                    int c = w * h + y / 2 * w + x;
                    o[c] = U;
                    o[c + 1] = V;
                }
            }
        return o;
    }

    /// <summary>BT.601, limited range.</summary>
    private static (byte Y, byte U, byte V) Yuv(byte[] rgb, int i)
    {
        double r = rgb[i], g = rgb[i + 1], b = rgb[i + 2];
        double y = 16 + 0.256788 * r + 0.504129 * g + 0.097906 * b;
        double u = 128 - 0.148223 * r - 0.290993 * g + 0.439216 * b;
        double v = 128 + 0.439216 * r - 0.367788 * g - 0.071427 * b;
        return ((byte)Math.Clamp(Math.Round(y), 0, 255), (byte)Math.Clamp(Math.Round(u), 0, 255), (byte)Math.Clamp(Math.Round(v), 0, 255));
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
    }
}

/// <summary>Sharp pictures of the planets as a telescope shows them on a perfect night: for the simulated camera.</summary>
public static class PlanetPicture
{
    /// <summary>The planet, north up, its equatorial diameter <paramref name="diameterPx"/>, centred in a square of side <paramref name="size"/>; 0..1.</summary>
    public static RgbImage Render(SolarSystemBody body, double diameterPx, int size)
    {
        var img = new RgbImage(size, size, 3);
        double c = size / 2.0, r = diameterPx / 2, flat = 1 - SolarSystem.Flattening(body);
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                double dx = (x + 0.5 - c) / r, dy = (y + 0.5 - c) / r;
                var col = Pixel(body, dx, dy, flat);
                int i = y * size + x;
                img.Planes[0][i] = (float)col.R;
                img.Planes[1][i] = (float)col.G;
                img.Planes[2][i] = (float)col.B;
            }
        return img;
    }

    /// <summary>The colour at (dx, dy) in units of the equatorial radius (y down).</summary>
    private static (double R, double G, double B) Pixel(SolarSystemBody body, double dx, double dy, double flat)
    {
        double u = dx, v = dy / flat, rr = u * u + v * v;
        (double, double, double) globe = (0, 0, 0);
        bool onGlobe = rr <= 1;
        if (onGlobe)
        {
            double mu = Math.Sqrt(1 - rr);
            double lat = Math.Asin(Math.Clamp(-v, -1, 1)); // north is up
            double lon = Math.Asin(Math.Clamp(u / Math.Max(Math.Cos(lat), 1e-6), -1, 1));
            double limb = 0.35 + 0.65 * Math.Pow(mu, 0.6);
            globe = body switch
            {
                SolarSystemBody.Jupiter => Jupiter(lat, lon, limb),
                SolarSystemBody.Saturn => Scale((0.95, 0.85, 0.62), limb * (1 - 0.12 * Band(lat, 0.35, 0.12) - 0.25 * Polar(lat, 1.1))),
                SolarSystemBody.Mars => Mars(lat, lon, limb),
                SolarSystemBody.Venus => Scale((1.0, 0.97, 0.88), 0.55 + 0.45 * mu),
                SolarSystemBody.Uranus => Scale((0.65, 0.88, 0.9), limb),
                SolarSystemBody.Neptune => Scale((0.45, 0.6, 0.95), limb),
                _ => Scale((0.75, 0.72, 0.7), limb),
            };
        }
        if (body != SolarSystemBody.Saturn) return globe;

        // Saturn's rings, opened by 12° towards us: the near half in front of the globe, the far half behind it.
        const double openSin = 0.2079;
        double rho = Math.Sqrt(dx * dx + dy / openSin * (dy / openSin));
        double ring = rho switch
        {
            < 1.24 => 0,
            < 1.53 => 0.22,
            < 1.95 => 0.85 - 0.15 * (rho - 1.53),
            < 2.03 => 0.06,
            < 2.27 => 0.62 - (rho is > 2.21 and < 2.23 ? 0.3 : 0),
            _ => 0,
        };
        if (ring <= 0) return globe;
        var ringColour = Scale((0.92, 0.84, 0.68), ring);
        bool near = dy > 0;
        return onGlobe && !near ? globe : ringColour;
    }

    private static (double, double, double) Jupiter(double lat, double lon, double limb)
    {
        double deg = lat * 180 / Math.PI;
        // Belts (dark, brown) and zones (bright, cream), with wavy edges and small knots: detail seeing hides.
        double wave = 1.2 * Math.Sin(lon * 9 + deg * 0.3) + 0.6 * Math.Sin(lon * 23);
        double d = deg + wave;
        double belts = Band(d, 14, 5) + Band(d, -17, 5) + 0.6 * Band(d, 28, 3) + 0.5 * Band(d, -30, 3) + 0.3 * Band(d, 3, 1.5);
        double polar = Polar(lat, 0.9);
        (double R, double G, double B) zone = (1.0, 0.95, 0.85), belt = (0.72, 0.52, 0.38);
        double t = Math.Clamp(belts, 0, 1);
        var col = (zone.R + (belt.R - zone.R) * t, zone.G + (belt.G - zone.G) * t, zone.B + (belt.B - zone.B) * t);
        // The Great Red Spot.
        double gx = (lon - 0.35) / 0.17, gy = (deg + 22) / 5;
        double spot = Math.Exp(-(gx * gx + gy * gy));
        col = (col.Item1, col.Item2 - 0.25 * spot, col.Item3 - 0.3 * spot);
        // Festoons: small dark knots along the edge of the north equatorial belt.
        double knots = Math.Pow(Math.Max(0, Math.Sin(lon * 14)), 8) * Band(deg, 8, 1.5);
        return Scale(col, limb * (1 - 0.35 * polar) * (1 - 0.4 * knots));
    }

    private static (double, double, double) Mars(double lat, double lon, double limb)
    {
        double deg = lat * 180 / Math.PI;
        double dark = Math.Clamp(0.5 + 0.5 * Math.Sin(lon * 3 + 1) * Math.Cos(lat * 4) + 0.3 * Math.Sin(lon * 7 - lat * 5), 0, 1);
        if (deg > 70) return Scale((1, 1, 1), limb);
        return Scale((1.0 - 0.35 * dark, 0.55 - 0.2 * dark, 0.35 - 0.1 * dark), limb);
    }

    private static double Band(double deg, double centre, double width) => Math.Exp(-(deg - centre) * (deg - centre) / (2 * width * width));
    private static double Polar(double lat, double from) => Math.Clamp((Math.Abs(lat) - from) / (Math.PI / 2 - from), 0, 1);
    private static (double, double, double) Scale((double R, double G, double B) c, double k) => (c.R * k, c.G * k, c.B * k);
}
