using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Catalog;
using OpenGoTo.Core.DarkSky;
using OpenGoTo.Core.Imaging;

namespace OpenGoTo.Core.Camera;

/// <summary>Where the simulated camera looks: the telescope's pointing (of date) and the time.</summary>
/// <param name="Equatorial">An equatorial mount keeps north up; an alt-az one keeps the horizon level, so the sky turns.</param>
public sealed record CameraPointing(EquatorialCoordinates OfDate, DateTime Utc, ObserverLocation Site, bool Equatorial);

/// <summary>The simulated sensor.</summary>
public sealed record SimulatedSensor(
    int W = 3840, int H = 2160, double PixelUm = 2.9, PixelLayout Layout = PixelLayout.Mosaic, int MaxAdu = 65535,
    double ElectronsPerAduAtUnity = 1.0)
{
    /// <summary>An IMX585-like colour camera (the ZWO ASI585MC's sensor).</summary>
    public static SimulatedSensor Imx585 => new();

    /// <summary>A cheap eyepiece camera that sends 8-bit colour it made itself.</summary>
    public static SimulatedSensor EyepieceCamera => new(1920, 1080, 4.0, PixelLayout.Rgb, 255, 60);
}

/// <summary>
/// A camera that photographs the real sky where the session says the telescope points: the catalogue's bright
/// stars plus made-up faint ones (the same for the same patch of sky every time), galaxies and nebulae from the
/// object catalogue as glows, a light-polluted sky with a gradient, noise, hot pixels and a slight drift. On an
/// alt-az mount the field turns with the parallactic angle, as a real one does.
/// </summary>
public sealed class SimulatedCamera : ICamera
{
    private const double FaintestMag = 15.5;
    private const double CellDeg = 0.2;
    private readonly Func<CameraPointing?> _pointing;
    private readonly Func<double> _focalMm;
    private readonly ObjectCatalog? _catalog;
    private readonly SimulatedSensor _sensor;
    private readonly Random _noise;
    private readonly HashSet<int> _hotPixels;
    private readonly Dictionary<(int, int), List<(EquatorialCoordinates J2000, double Mag, double Colour)>> _cells = new();
    private double _driftX, _driftY;

    /// <param name="pointing">Where the telescope points now, or null to point at nothing (a blank sky).</param>
    /// <param name="focalMm">The effective focal length (reducer included).</param>
    public SimulatedCamera(Func<CameraPointing?> pointing, Func<double> focalMm, ObjectCatalog? catalog = null,
        SimulatedSensor? sensor = null, int seed = 1)
    {
        _pointing = pointing;
        _focalMm = focalMm;
        _catalog = catalog;
        _sensor = sensor ?? SimulatedSensor.Imx585;
        _noise = new Random(seed);
        var rng = new Random(seed * 7919 + 13);
        int count = _sensor.W * _sensor.H / 20000;
        _hotPixels = Enumerable.Range(0, count).Select(_ => rng.Next(_sensor.W * _sensor.H)).ToHashSet();
        Info = new CameraInfo(
            _sensor.Layout == PixelLayout.Rgb ? "Simulated eyepiece camera" : "Simulated camera (IMX585-like)",
            _sensor.W, _sensor.H, _sensor.PixelUm, _sensor.Layout, BayerPattern.RGGB, _sensor.MaxAdu,
            0, 500, 100, 1, 0.001, 60);
    }

    /// <summary>1 runs in real time; 0 doesn't wait at all (tests).</summary>
    public double TimeScale { get; set; } = 1;

    /// <summary>The sky's brightness (mag/arcsec²): 19.5 is a suburban sky.</summary>
    public double SkyMagPerArcsec2 { get; set; } = 19.5;

    /// <summary>The stars' blur (arcseconds, full width at half maximum).</summary>
    public double SeeingArcsec { get; set; } = 2.5;

    /// <summary>How far the pointing wanders per frame (pixels, rms): imperfect tracking.</summary>
    public double DriftPx { get; set; } = 0.3;

    public string Description => Info.Name;
    public CameraInfo Info { get; }

    public Task ConnectAsync(CancellationToken ct) => Task.CompletedTask;

    public async Task<RawFrame> ExposeAsync(double seconds, int gain, int hardwareBin, CancellationToken ct)
    {
        seconds = Info.ClampExposure(seconds);
        var started = DateTime.UtcNow;
        var pointing = _pointing();
        if (TimeScale > 0) await Task.Delay(TimeSpan.FromSeconds(seconds * TimeScale), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var data = await Task.Run(() => Render(pointing, seconds, Info.ClampGain(gain)), ct).ConfigureAwait(false);
        return new RawFrame(data, _sensor.W, _sensor.H, _sensor.Layout, BayerPattern.RGGB, _sensor.MaxAdu,
            pointing?.Utc ?? started, seconds, gain, 1);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>Electrons per second a star of magnitude 0 gives an 8-inch telescope's camera.</summary>
    private const double ZeroMagElectrons = 2e8;

    /// <summary>Renders one exposure: electrons per pixel per channel, plus noise, turned into ADU.</summary>
    private ushort[] Render(CameraPointing? p, double seconds, int gain)
    {
        int w = _sensor.W, h = _sensor.H, n = w * h, planes = _sensor.Layout == PixelLayout.Rgb ? 3 : 1;
        var e = new float[planes * n];
        double f = Math.Max(1, _focalMm());
        double radPerPx = _sensor.PixelUm / 1000 / f;
        double arcsecPerPx = radPerPx * 206264.8;
        double cx = (w - 1) / 2.0, cy = (h - 1) / 2.0;
        // The light pollution is orange: more red, less blue.
        double[] skyColour = [1.25, 1.0, 0.7];

        // The sky, with a gradient across the frame (brighter towards one corner, as towards a town).
        double skyPerPx = ZeroMagElectrons * Math.Pow(10, -0.4 * SkyMagPerArcsec2) * arcsecPerPx * arcsecPerPx * seconds;
        for (int y = 0; y < h; y++)
        {
            double g = 1 + 0.15 * (y / (double)h) + 0.08 * (1 - (double)y / h);
            for (int x = 0; x < w; x++)
            {
                double s = skyPerPx * (g + 0.1 * x / w);
                if (planes == 3)
                    for (int c = 0; c < 3; c++) e[c * n + y * w + x] = (float)(s * skyColour[c]);
                else
                    e[y * w + x] = (float)(s * (_sensor.Layout == PixelLayout.Mosaic ? skyColour[Channel(x, y)] : 1));
            }
        }

        if (p is not null)
        {
            _driftX += DriftPx * SyntheticGauss();
            _driftY += DriftPx * SyntheticGauss();
            var basis = Basis(p);
            double sigmaPx = SeeingArcsec / arcsecPerPx / 2.3548;
            double halfDiag = Math.Sqrt(w * w + h * h) / 2 * radPerPx;
            double minCos = Math.Cos(halfDiag * 1.1 + 0.002);

            bool Project(EquatorialCoordinates j2000, out double x, out double y)
            {
                var v = SkyVectors.FromEquatorial(Transforms.PrecessFromJ2000(j2000, p.Utc));
                double d = v.Dot(basis.C);
                x = y = 0;
                if (d < minCos) return false;
                x = cx + v.Dot(basis.R) / d / radPerPx + _driftX;
                y = cy - v.Dot(basis.U) / d / radPerPx + _driftY;
                return x > -20 && y > -20 && x < w + 20 && y < h + 20;
            }

            // Stars.
            var j2000Centre = Transforms.PrecessToJ2000(p.OfDate, p.Utc);
            foreach (var (j2000, mag, colour) in StarsNear(j2000Centre, halfDiag * 180 / Math.PI * 1.2))
            {
                if (!Project(j2000, out double x, out double y)) continue;
                double flux = ZeroMagElectrons * Math.Pow(10, -0.4 * mag) * seconds;
                // A star's colour: from blue-white (0) to orange (1).
                double[] col = [0.8 + 0.4 * colour, 1.0, 1.2 - 0.45 * colour];
                Splat(e, w, h, planes, x, y, flux, sigmaPx, col);
            }

            // Galaxies and nebulae.
            if (_catalog is not null)
                foreach (var o in _catalog.Objects)
                {
                    if (o is not FixedObject fo || fo.SizeArcmin is not > 0 || fo.Magnitude is not { } mag) continue;
                    if (o.Kind is not (ObjectKind.Galaxy or ObjectKind.Nebula or ObjectKind.PlanetaryNebula or ObjectKind.SupernovaRemnant or ObjectKind.ClusterNebula)) continue;
                    double radiusPx = fo.SizeArcmin.Value * 60 / 2 / arcsecPerPx;
                    if (!Project(fo.J2000, out double x, out double y))
                    {
                        // Its centre may be outside the frame while it still covers part of it.
                        var v = SkyVectors.FromEquatorial(Transforms.PrecessFromJ2000(fo.J2000, p.Utc));
                        if (Math.Acos(Math.Clamp(v.Dot(basis.C), -1, 1)) > halfDiag + fo.SizeArcmin.Value / 60 * Math.PI / 180) continue;
                        double d = v.Dot(basis.C);
                        if (d <= 0) continue;
                        x = cx + v.Dot(basis.R) / d / radPerPx + _driftX;
                        y = cy - v.Dot(basis.U) / d / radPerPx + _driftY;
                    }
                    double flux = ZeroMagElectrons * Math.Pow(10, -0.4 * mag) * seconds;
                    double[] col = o.Kind switch
                    {
                        ObjectKind.Galaxy => [1.1, 1.0, 0.85],
                        ObjectKind.PlanetaryNebula => [0.7, 1.15, 1.05],
                        _ => [1.4, 0.9, 0.9], // hydrogen red
                    };
                    int hash = StableHash(o.Id);
                    double axis = o.Kind == ObjectKind.Galaxy ? 0.35 + 0.6 * ((hash & 0xFF) / 255.0) : 0.8;
                    double pa = ((hash >> 8) & 0xFF) / 255.0 * Math.PI;
                    // A galaxy's light gathers in its core (the bulge); without one, a big galaxy is a faint smudge.
                    double core = o.Kind == ObjectKind.Galaxy ? 0.3 : 0;
                    Glow(e, w, h, planes, x, y, flux * (1 - core), Math.Max(radiusPx, 1.5), axis, pa, col);
                    if (core > 0) Glow(e, w, h, planes, x, y, flux * core, Math.Max(radiusPx / 6, 1.5), axis, pa, col);
                }
        }

        // Hot pixels, dark current, shot noise and read noise; then the camera's gain into ADU.
        double ePerAdu = _sensor.ElectronsPerAduAtUnity * 100.0 / Math.Max(1, gain);
        const double readNoise = 2.0;
        var data = new ushort[planes * n];
        foreach (int i in _hotPixels)
            for (int c = 0; c < planes; c++) e[c * n + i] += (float)(40 * seconds + 200);
        int baseSeed;
        lock (_noise) baseSeed = _noise.Next();
        Parallel.For(0, planes * h, row =>
        {
            var rng = new Random(baseSeed ^ row * 7919);
            int start = row * w;
            for (int i = start; i < start + w; i++)
            {
                double v = e[i] + 0.02 * seconds;
                double noisy = v + Math.Sqrt(Math.Max(v, 0) + readNoise * readNoise) * Gauss(rng);
                double adu = noisy / ePerAdu + 0.002 * _sensor.MaxAdu; // a small offset keeps the noise above zero
                data[i] = (ushort)Math.Clamp(Math.Round(adu), 0, _sensor.MaxAdu);
            }
        });
        return data;
    }

    /// <summary>A pixel's colour in an RGGB mosaic: 0 red, 1 green, 2 blue.</summary>
    private static int Channel(int x, int y) => ((x & 1) | (y & 1) << 1) switch { 0 => 0, 3 => 2, _ => 1 };

    /// <summary>Adds a star's light, spread as a Gaussian, to the electrons; to each pixel its own colour's share in a mosaic.</summary>
    private void Splat(float[] e, int w, int h, int planes, double x, double y, double flux, double sigma, double[] col)
    {
        int reach = (int)Math.Ceiling(4 * sigma) + 1;
        double norm = flux / (2 * Math.PI * sigma * sigma), inv = 1 / (2 * sigma * sigma);
        int n = w * h;
        for (int py = Math.Max(0, (int)y - reach); py <= Math.Min(h - 1, (int)y + reach); py++)
            for (int px = Math.Max(0, (int)x - reach); px <= Math.Min(w - 1, (int)x + reach); px++)
            {
                double v = norm * Math.Exp(-((px - x) * (px - x) + (py - y) * (py - y)) * inv);
                int i = py * w + px;
                if (planes == 3)
                    for (int c = 0; c < 3; c++) e[c * n + i] += (float)(v * col[c]);
                else
                    e[i] += (float)(v * (_sensor.Layout == PixelLayout.Mosaic ? col[Channel(px, py)] : 1));
            }
    }

    /// <summary>An elliptical glow with light falling off exponentially from its centre.</summary>
    private void Glow(float[] e, int w, int h, int planes, double x, double y, double flux, double radiusPx, double axis, double pa, double[] col)
    {
        double scale = radiusPx / 2.5; // the catalogue size spans about 2.5 scale lengths each way
        double norm = flux / (2 * Math.PI * scale * scale * axis);
        double cosA = Math.Cos(pa), sinA = Math.Sin(pa);
        int reach = (int)Math.Ceiling(radiusPx * 1.6);
        int n = w * h;
        for (int py = Math.Max(0, (int)y - reach); py <= Math.Min(h - 1, (int)y + reach); py++)
            for (int px = Math.Max(0, (int)x - reach); px <= Math.Min(w - 1, (int)x + reach); px++)
            {
                double dx = px - x, dy = py - y;
                double u = dx * cosA + dy * sinA, v = (-dx * sinA + dy * cosA) / axis;
                double r = Math.Sqrt(u * u + v * v);
                double light = norm * Math.Exp(-r / scale);
                if (light < 1e-3) continue;
                int i = py * w + px;
                if (planes == 3)
                    for (int c = 0; c < 3; c++) e[c * n + i] += (float)(light * col[c]);
                else
                    e[i] += (float)(light * (_sensor.Layout == PixelLayout.Mosaic ? col[Channel(px, py)] : 1));
            }
    }

    private readonly record struct Frame(Vec3 C, Vec3 R, Vec3 U);

    /// <summary>The picture's axes on the sky (equatorial of date): up is north on an equatorial mount, the zenith on an alt-az one.</summary>
    private static Frame Basis(CameraPointing p)
    {
        var c = SkyVectors.FromEquatorial(p.OfDate).Normalized();
        Vec3 up;
        if (p.Equatorial) up = new Vec3(0, 0, 1);
        else
        {
            var m = SkyVectors.EquatorialToHorizontal(p.Site, p.Utc);
            up = m.R2; // the zenith, in equatorial coordinates (the matrix's third row)
        }
        up = up - c * c.Dot(up);
        if (up.Length < 1e-6) up = new Vec3(1, 0, 0) - c * c.X;
        up = up.Normalized();
        return new Frame(c, c.Cross(up).Normalized(), up);
    }

    /// <summary>The catalogue's stars and the made-up faint ones within <paramref name="radiusDeg"/> of a J2000 position.</summary>
    private IEnumerable<(EquatorialCoordinates J2000, double Mag, double Colour)> StarsNear(EquatorialCoordinates centre, double radiusDeg)
    {
        var cv = SkyVectors.FromEquatorial(centre);
        double minCos = Math.Cos(radiusDeg * Math.PI / 180);
        foreach (var s in StarField.All)
            if (SkyVectors.FromEquatorial(s.J2000).Dot(cv) >= minCos)
                yield return (s.J2000, s.Magnitude, (StableHash(FormattableString.Invariant($"{s.J2000.RaHours:F5},{s.J2000.DecDeg:F5}")) & 0xFF) / 255.0);

        int decLo = (int)Math.Floor((centre.DecDeg - radiusDeg) / CellDeg), decHi = (int)Math.Floor((centre.DecDeg + radiusDeg) / CellDeg);
        for (int di = decLo; di <= decHi; di++)
        {
            double dec = (di + 0.5) * CellDeg;
            if (dec < -90 || dec > 90) continue;
            double cellRaDeg = CellDeg / Math.Max(0.05, Math.Cos(dec * Math.PI / 180));
            int raCells = Math.Max(1, (int)Math.Floor(360 / cellRaDeg));
            double raWidth = 360.0 / raCells;
            double span = radiusDeg / Math.Max(0.05, Math.Cos(Math.Min(89, Math.Abs(dec) + radiusDeg) * Math.PI / 180));
            int riLo = (int)Math.Floor((centre.RaDeg - span) / raWidth), riHi = (int)Math.Floor((centre.RaDeg + span) / raWidth);
            for (int ri = riLo; ri <= Math.Min(riHi, riLo + raCells - 1); ri++)
                foreach (var star in Cell(((ri % raCells) + raCells) % raCells, di, raWidth))
                    if (SkyVectors.FromEquatorial(star.J2000).Dot(cv) >= minCos) yield return star;
        }
    }

    /// <summary>The made-up stars of one sky cell, fainter than the catalogue's: always the same for the same cell.</summary>
    private List<(EquatorialCoordinates J2000, double Mag, double Colour)> Cell(int ri, int di, double raWidth)
    {
        lock (_cells)
        {
            if (_cells.TryGetValue((ri, di), out var held)) return held;
            var rng = new Random(StableHash($"{ri}/{di}"));
            double dec0 = di * CellDeg, ra0 = ri * raWidth;
            double area = raWidth * Math.Cos((dec0 + CellDeg / 2) * Math.PI / 180) * CellDeg;
            // Stars brighter than m per square degree, about the sky's average a little towards the Milky Way.
            static double Count(double m) => 0.5 * Math.Pow(10, 0.36 * (m - 6.5));
            double expected = area * (Count(FaintestMag) - Count(6.5));
            int count = Poisson(rng, expected);
            var list = new List<(EquatorialCoordinates, double, double)>(count);
            for (int i = 0; i < count; i++)
            {
                // Magnitudes drawn so that their numbers grow as 10^(0.36 m).
                double u = rng.NextDouble();
                double lo = Math.Pow(10, 0.36 * 6.5), hi = Math.Pow(10, 0.36 * FaintestMag);
                double mag = Math.Log10(lo + u * (hi - lo)) / 0.36;
                double ra = ra0 + rng.NextDouble() * raWidth;
                double dec = dec0 + rng.NextDouble() * CellDeg;
                list.Add((new EquatorialCoordinates(AstroMath.Normalize24(ra / 15), Math.Clamp(dec, -90, 90)), mag, rng.NextDouble()));
            }
            _cells[(ri, di)] = list;
            return list;
        }
    }

    private static int Poisson(Random rng, double mean)
    {
        if (mean > 50) return Math.Max(0, (int)Math.Round(mean + Math.Sqrt(mean) * Gauss(rng)));
        double l = Math.Exp(-mean), prod = rng.NextDouble();
        int k = 0;
        while (prod > l) { k++; prod *= rng.NextDouble(); }
        return k;
    }

    private double SyntheticGauss()
    {
        lock (_noise) return Gauss(_noise);
    }

    private static double Gauss(Random rng) => Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(2 * Math.PI * rng.NextDouble());

    /// <summary>A hash that is the same in every run (string.GetHashCode isn't).</summary>
    private static int StableHash(string s)
    {
        unchecked
        {
            uint hash = 2166136261;
            foreach (char ch in s) hash = (hash ^ ch) * 16777619;
            return (int)(hash & 0x7FFFFFFF);
        }
    }
}
