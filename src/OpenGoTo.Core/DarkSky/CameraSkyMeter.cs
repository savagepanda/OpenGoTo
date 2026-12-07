using System.Numerics;
using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Imaging;
using Spot = OpenGoTo.Core.Imaging.StarSpot;

namespace OpenGoTo.Core.DarkSky;

/// <summary>A catalogue star found in the picture, and what it measured.</summary>
/// <param name="X">Where it is in the picture (pixels from the left).</param>
/// <param name="Y">Pixels from the top.</param>
/// <param name="Magnitude">Its catalogue magnitude.</param>
/// <param name="AltDeg">How high it is.</param>
/// <param name="Flux">Its light in the picture (linear units, summed over its aperture).</param>
/// <param name="Snr">Signal to noise.</param>
/// <param name="ZeroPoint">The magnitude its light makes one unit (its seen magnitude + 2.5 log10 flux); null when not measured.</param>
/// <param name="Note">Why it was left out of the measurement; empty when used.</param>
public sealed record CameraStar(double X, double Y, double Magnitude, double AltDeg, double Flux, double Snr, double? ZeroPoint, string Note);

/// <summary>What the camera measured.</summary>
public sealed record CameraSkyReading
{
    public bool Ok { get; init; }

    /// <summary>Why there is no reading, for the person holding the phone; empty when there is.</summary>
    public string Problem { get; init; } = "";

    /// <summary>The sky in the middle of the picture as measured, now (mag/arcsec²).</summary>
    public double? SqmThere { get; init; }

    /// <summary>The site's sky on a moonless, fully dark night, from that (mag/arcsec²).</summary>
    public double? SiteSqm { get; init; }

    /// <summary>The sky was darker than the camera can measure: the readings are the darkest it could tell.</summary>
    public bool AtLeast { get; init; }

    /// <summary>How much the stars disagree about the camera's sensitivity (mag, one standard deviation).</summary>
    public double? Scatter { get; init; }

    public int Spots { get; init; }
    public int Matched { get; init; }
    public int Measured { get; init; }
    public double? CentreAltDeg { get; init; }
    public double? CentreAzDeg { get; init; }

    /// <summary>The picture's long side (degrees), as the stars show it.</summary>
    public double? FovDeg { get; init; }

    public double? FwhmPx { get; init; }

    /// <summary>How far the stars are from where the fit puts them (pixels, rms).</summary>
    public double? ResidualPx { get; init; }

    /// <summary>The sky's level in the picture, as a video value (0-255).</summary>
    public double? BackgroundDn { get; init; }

    public IReadOnlyList<CameraStar> Stars { get; init; } = [];
}

/// <summary>
/// Measures how bright the sky is from a phone camera's picture of it, the way observatories do: the picture
/// is compared with itself. The bright stars in it are found and recognised (the phone's sensors say roughly
/// where it pointed; the pattern of the stars settles exactly where, and how many degrees the picture spans).
/// Each recognised star's catalogue magnitude and the light it put in the picture say how much light one unit
/// in the picture is, and the sky's level per pixel, over the sky one pixel covers, then gives its brightness
/// in mag/arcsec². The exposure, the gain and the camera's sensitivity cancel out, so no camera has to be
/// calibrated.
/// <para>
/// What does not cancel: phone video is tone-mapped and noise-reduced in ways a web page can't turn off, so the
/// picture is not quite linear; and a dark sky can sink into the camera's black level, when the result is only
/// "at least this dark". The readings are kept (see <see cref="SkyCaptureStore"/>) so this can be tuned.
/// </para>
/// </summary>
public static class CameraSkyMeter
{
    private const int BlockPx = SkyBackground.DefaultBlockPx;             // the background is estimated in blocks this size
    private const double DetectSigma = 5;         // a star's peak must stand this many noise levels above the sky
    private const double PairMagnitude = 3.8;     // stars tried as the brightest spots' partners
    private const double MatchMagnitude = 4.5;    // stars that confirm a guess
    private const int PairSpots = 7;              // the brightest spots tried as pairs
    private const int VerifySpots = 20;           // the spots checked against each guess
    private const double ScaleRange = 1.6;        // the picture's width may be this far from the guess either way
    private const double TrialCoverDeg = 16;      // a guess must put the picture's centre within this of the trial centre
    private const double MinSnr = 8;              // stars noisier than this are not measured
    private const double BlackDn = 1.5;           // a sky below this video level is lost in the camera's black level
    private const int MaxSpots = 200;

    public static CameraSkyReading Measure(SkyCapture capture, ObserverLocation site)
    {
        var pic = new Picture(capture);
        var spots = pic.FindSpots();
        int usable = spots.Count(s => !s.Glare);
        if (usable < 5)
            return new CameraSkyReading
            {
                Problem = usable == 0
                    ? "No stars showed in the picture. Point the camera at a clear part of the sky away from lights and the Moon."
                    : $"Only {usable} star{(usable == 1 ? "" : "s")} showed in the picture: it needs at least 5 to recognise the sky. " +
                      "Try a clearer part of the sky, higher up and away from lights.",
                Spots = usable,
                BackgroundDn = pic.CentreBackgroundDn,
            };

        var catalog = Catalog(site, capture.Info.Utc);
        var solution = Solve(pic, spots, catalog, capture.Info);
        if (solution is null)
            return new CameraSkyReading
            {
                Problem = $"{usable} stars showed, but they couldn't be matched to the sky. Hold the phone still (or lay it down) and make sure " +
                          "the motion sensors were on (the chart follows the phone).",
                Spots = usable,
                BackgroundDn = pic.CentreBackgroundDn,
            };

        return Photometry(pic, solution, catalog, site, capture.Info.Utc) with { Spots = usable };
    }

    // --- The picture ------------------------------------------------------------------------------

    private sealed class Picture
    {
        public readonly float[] Img;
        public readonly byte[] Sat;
        public readonly int W, H, Frames, SatLimit;
        public readonly SkyBackground Background;

        public Picture(SkyCapture capture)
        {
            Img = capture.Mean;
            Sat = capture.Saturated;
            W = capture.Info.Width;
            H = capture.Info.Height;
            Frames = capture.Info.Frames;
            SatLimit = Math.Max(0, Frames / 20); // saturated in more than 5% of the frames
            Background = new SkyBackground(Img, W, H, QuantizationNoise, BlockPx);
        }

        /// <summary>The noise left by the video's 8-bit steps, averaged over the frames: a floor under the measured noise.</summary>
        private double QuantizationNoise(double level)
        {
            double dn = Math.Floor(Srgb.Encode(Math.Clamp(level, 0, 1)) * 255);
            double step = Srgb.Decode(Math.Min(dn + 1, 255) / 255) - Srgb.Decode(dn / 255);
            return Math.Max(step / Math.Sqrt(12.0 * Frames), 1e-7);
        }

        public double LevelAt(double x, double y) => Background.LevelAt(x, y);

        public double SigmaNear(int x, int y) => Background.SigmaNear(x, y);

        /// <summary>The sky's level over the middle of the picture (the median of the blocks there).</summary>
        public double CentreBackground => Background.CentreLevel;

        public double CentreBackgroundDn => Math.Round(Srgb.Encode(CentreBackground) * 255, 2);

        /// <summary>The spots standing out from the sky, brightest first: stars, and glare (lamps, the Moon) marked as such.</summary>
        public List<Spot> FindSpots() => StarSpots.Find(Img, Background, DetectSigma, Sat, SatLimit, MaxSpots);
    }

    // --- Recognising the stars --------------------------------------------------------------------

    private readonly record struct SkyStar(Vec3 Dir, double Magnitude, double AltDeg);

    /// <summary>The catalogue's stars above the horizon now, as east-north-up vectors.</summary>
    private static List<SkyStar> Catalog(ObserverLocation site, DateTime utc)
    {
        var toHz = SkyVectors.EquatorialToHorizontal(site, utc);
        var stars = new List<SkyStar>();
        foreach (var s in StarField.All)
        {
            var v = toHz.Transform(SkyVectors.FromEquatorial(Transforms.PrecessFromJ2000(s.J2000, utc)));
            if (v.Z > 0.05) stars.Add(new SkyStar(v, s.Magnitude, SkyVectors.ToHorizontal(v).AltDeg));
        }
        return stars;
    }

    /// <summary>A tangent plane: looking along C, with R to the right and U up in the picture's sky.</summary>
    private readonly record struct Basis(Vec3 C, Vec3 R, Vec3 U)
    {
        private static readonly Vec3 Zenith = new(0, 0, 1), North = new(0, 1, 0);

        /// <summary>Looking along <paramref name="c"/> with the way up the sky up (north, looking straight up).</summary>
        public static Basis At(Vec3 c)
        {
            c = c.Normalized();
            var up = Zenith - c * c.Dot(Zenith);
            if (up.Length < 1e-3) up = North - c * c.Dot(North);
            up = up.Normalized();
            return new Basis(c, c.Cross(up).Normalized(), up);
        }

        public Complex? Project(Vec3 v, double minCos = 0.25)
        {
            double d = v.Dot(C);
            return d < minCos ? null : new Complex(v.Dot(R) / d, v.Dot(U) / d);
        }

        public Vec3 Deproject(Complex z) => (C + R * z.Real + U * z.Imaginary).Normalized();
    }

    /// <summary>Where the picture is: pixel p (x right, y up from the centre) goes to A·p + B on <see cref="Basis"/>'s plane.</summary>
    private sealed record Solution(Basis Basis, Complex A, Complex B, List<(Spot Spot, int Star)> Matches, double ResidualPx, int Score);

    private static Solution? Solve(Picture pic, List<Spot> spots, List<SkyStar> catalog, SkyCaptureInfo info)
    {
        var usable = spots.Where(s => !s.Glare).ToList();
        double cx = (pic.W - 1) / 2.0, cy = (pic.H - 1) / 2.0, longSide = Math.Max(pic.W, pic.H);
        Complex P(Spot s) => new(s.X - cx, cy - s.Y);
        double scaleGuess = Math.Tan(Math.Clamp(info.FovDeg, 20, 120) / 2 * Math.PI / 180) / (longSide / 2); // radians per pixel
        double sLo = scaleGuess / ScaleRange, sHi = scaleGuess * ScaleRange;
        double halfDiagDeg = Math.Atan(Math.Sqrt(pic.W * pic.W + pic.H * pic.H) / 2 * sHi) * 180 / Math.PI;
        double searchCos = Math.Cos(Math.Min(halfDiagDeg + TrialCoverDeg + 4, 75) * Math.PI / 180);
        double cover = Math.Tan(TrialCoverDeg * Math.PI / 180);
        double quickTolPx = 0.025 * longSide;

        var pairSpots = usable.Take(PairSpots).ToList();
        var verifySpots = usable.Take(VerifySpots).ToList();
        var bright = Enumerable.Range(0, catalog.Count).Where(i => catalog[i].Magnitude <= MatchMagnitude).ToList();

        // The best guess for each distinct placement (the right one turns up from many pairs of stars).
        var candidates = new Dictionary<(int, long, long, long, long), (int Score, Basis Basis, Complex A, Complex B)>();
        int trialIndex = -1;
        foreach (var trial in TrialCentres(info))
        {
            trialIndex++;
            var basis = Basis.At(trial);
            var pts = new List<(Complex Z, int Star)>();
            foreach (int i in bright)
                if (catalog[i].Dir.Dot(basis.C) >= searchCos && basis.Project(catalog[i].Dir) is { } z) pts.Add((z, i));
            if (pts.Count < 3) continue;
            var grid = new PointGrid(pts.Select(p => p.Z).ToList(), quickTolPx * sHi);
            var pairs = new List<(double D, int A, int B)>();
            for (int a = 0; a < pts.Count; a++)
                for (int b = a + 1; b < pts.Count; b++)
                    if (catalog[pts[a].Star].Magnitude <= PairMagnitude && catalog[pts[b].Star].Magnitude <= PairMagnitude)
                        pairs.Add(((pts[a].Z - pts[b].Z).Magnitude, a, b));
            pairs.Sort((p, q) => p.D.CompareTo(q.D));
            var dists = pairs.Select(p => p.D).ToArray();

            for (int i = 0; i < pairSpots.Count; i++)
                for (int j = i + 1; j < pairSpots.Count; j++)
                {
                    Complex pi = P(pairSpots[i]), pj = P(pairSpots[j]);
                    double dp = (pi - pj).Magnitude;
                    if (dp < 0.05 * longSide) continue;
                    int from = LowerBound(dists, dp * sLo), to = LowerBound(dists, dp * sHi);
                    for (int k = from; k < to; k++)
                    {
                        var (_, a, b) = pairs[k];
                        for (int flip = 0; flip < 2; flip++)
                        {
                            Complex za = flip == 0 ? pts[a].Z : pts[b].Z, zb = flip == 0 ? pts[b].Z : pts[a].Z;
                            Complex A = (za - zb) / (pi - pj), B = za - A * pi;
                            if (B.Magnitude > cover) continue; // this trial centre isn't the nearest to this guess
                            double tol = quickTolPx * A.Magnitude;
                            int score = 2;
                            foreach (var s in verifySpots)
                            {
                                if (ReferenceEquals(s, pairSpots[i]) || ReferenceEquals(s, pairSpots[j])) continue;
                                if (grid.Nearest(A * P(s) + B, tol) >= 0) score++;
                            }
                            if (score < 4) continue;
                            var key = (trialIndex, (long)Math.Round(B.Real / 0.005), (long)Math.Round(B.Imaginary / 0.005),
                                (long)Math.Round(Math.Log(A.Magnitude) / 0.01), (long)Math.Round(A.Phase / 0.01));
                            if (!candidates.TryGetValue(key, out var held) || held.Score < score) candidates[key] = (score, basis, A, B);
                        }
                    }
                }
        }

        Solution? best = null;
        foreach (var c in candidates.Values.OrderByDescending(c => c.Score).Take(100))
        {
            var refined = Refine(c.Basis, c.A, c.B, usable, catalog, P, longSide, verifySpots);
            if (refined is null) continue;
            if (best is null || refined.Score > best.Score || (refined.Score == best.Score && refined.ResidualPx < best.ResidualPx)) best = refined;
        }
        if (best is null || best.Score < 5) return null;
        double fov = 2 * Math.Atan(longSide / 2 * best.A.Magnitude) * 180 / Math.PI;
        if (best.A.Magnitude < sLo || best.A.Magnitude > sHi || fov > 130) return null;
        return best;
    }

    /// <summary>
    /// Where to centre the guesses: around where the sensors say the camera pointed, else around the sky
    /// at the height they say, else all over the sky.
    /// </summary>
    private static IEnumerable<Vec3> TrialCentres(SkyCaptureInfo info)
    {
        if (info.LookAltDeg is { } alt && info.LookAzDeg is { } az)
        {
            var hint = Basis.At(SkyVectors.FromHorizontal(new HorizontalCoordinates(alt, az)));
            yield return hint.C;
            foreach (var (ring, count) in new[] { (18.0, 6), (36.0, 12) })
                for (int k = 0; k < count; k++)
                {
                    double t = ring * Math.PI / 180, phi = 2 * Math.PI * k / count;
                    yield return (hint.C * Math.Cos(t) + (hint.R * Math.Cos(phi) + hint.U * Math.Sin(phi)) * Math.Sin(t)).Normalized();
                }
            yield break;
        }
        var rings = info.LookAltDeg is { } h
            ? new[] { (Math.Clamp(h, 0, 90), 12), (Math.Clamp(h + 18, 0, 90), 10), (Math.Clamp(h - 18, 0, 90), 14) }
            : new[] { (90.0, 1), (68.0, 8), (46.0, 12), (24.0, 16) };
        foreach (var (ringAlt, count) in rings)
            for (int k = 0; k < (ringAlt >= 89.9 ? 1 : count); k++)
                yield return SkyVectors.FromHorizontal(new HorizontalCoordinates(ringAlt, 360.0 * k / count));
    }

    private static Solution? Refine(Basis basis, Complex A, Complex B, List<Spot> spots, List<SkyStar> catalog,
        Func<Spot, Complex> P, double longSide, List<Spot> verifySpots)
    {
        List<(Spot Spot, int Star)> matches = [];
        // Tighter each round, and down to fainter stars once the fit is close.
        foreach (var (tolFraction, faintest) in new[] { (0.02, MatchMagnitude), (0.012, 5.0), (0.008, 5.5), (0.006, 6.5), (0.006, 6.5) })
        {
            // Project the catalogue's stars on this plane, and pair each spot with its nearest star there.
            var pts = new List<(Complex Z, int Star)>();
            for (int i = 0; i < catalog.Count; i++)
                if (catalog[i].Magnitude <= faintest && basis.Project(catalog[i].Dir, 0.3) is { } z) pts.Add((z, i));
            if (matches.Count >= 3)
            {
                // Refit on this plane from the last round's pairs.
                var fit = Similarity.Fit(matches.Select(m => (P(m.Spot), basis.Project(catalog[m.Star].Dir, 0.05) ?? Complex.Zero)).ToList());
                (A, B) = fit;
            }
            var grid = new PointGrid(pts.Select(p => p.Z).ToList(), tolFraction * longSide * A.Magnitude);
            var nearest = new Dictionary<int, (Spot Spot, double D)>();
            foreach (var s in spots)
            {
                var z = A * P(s) + B;
                int k = grid.Nearest(z, tolFraction * longSide * A.Magnitude);
                if (k < 0) continue;
                double d = (pts[k].Z - z).Magnitude;
                int star = pts[k].Star;
                if (!nearest.TryGetValue(star, out var held) || d < held.D) nearest[star] = (s, d);
            }
            matches = nearest.Select(kv => (kv.Value.Spot, kv.Key)).ToList();
            if (matches.Count < 3) return null;
            // Recentre the plane on the picture's centre, so the next round's fit isn't bent by the projection.
            var centre = basis.Deproject(B);
            basis = Basis.At(centre);
            var refit = Similarity.Fit(matches.Select(m => (P(m.Spot), basis.Project(catalog[m.Star].Dir, 0.05) ?? Complex.Zero)).ToList());
            (A, B) = refit;
        }
        double residual = Math.Sqrt(matches.Average(m =>
        {
            var z = basis.Project(catalog[m.Star].Dir, 0.05) ?? Complex.Zero;
            return Math.Pow(((A * P(m.Spot) + B - z) / A).Magnitude, 2);
        }));
        var verify = verifySpots.ToHashSet();
        int score = matches.Count(m => verify.Contains(m.Spot) && catalog[m.Star].Magnitude <= MatchMagnitude + 0.5);
        return new Solution(basis, A, B, matches, residual, score);
    }

    private static int LowerBound(double[] sorted, double value)
    {
        int lo = 0, hi = sorted.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (sorted[mid] < value) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    // --- Measuring ----------------------------------------------------------------------------------

    private static CameraSkyReading Photometry(Picture pic, Solution sol, List<SkyStar> catalog, ObserverLocation site, DateTime utc)
    {
        double cx = (pic.W - 1) / 2.0, cy = (pic.H - 1) / 2.0, longSide = Math.Max(pic.W, pic.H);
        double radPerPx = sol.A.Magnitude;
        var centre = SkyVectors.ToHorizontal(sol.Basis.Deproject(sol.B));
        double fov = 2 * Math.Atan(longSide / 2 * radPerPx) * 180 / Math.PI;

        // Where each catalogue star in the picture falls, to spot neighbours that would add their light.
        Complex toPixel(Vec3 v) => sol.Basis.Project(v, 0.05) is { } z ? (z - sol.B) / sol.A : new Complex(double.NaN, double.NaN);
        var inPicture = new List<(int Star, double X, double Y)>();
        for (int i = 0; i < catalog.Count; i++)
        {
            var p = toPixel(catalog[i].Dir);
            double x = cx + p.Real, y = cy - p.Imaginary;
            if (x > -20 && x < pic.W + 20 && y > -20 && y < pic.H + 20) inPicture.Add((i, x, y));
        }

        double fwhm = MeasureFwhm(pic, sol.Matches);
        double r = Math.Clamp(1.6 * fwhm, 3, 14), inner = r + 3, outer = r + 9;

        var stars = new List<CameraStar>();
        var zeroPoints = new List<double>();
        foreach (var (spot, index) in sol.Matches.OrderBy(m => catalog[m.Star].Magnitude))
        {
            var star = catalog[index];
            string note = "";
            double flux = 0, snr = 0;
            if (spot.X - outer < 0 || spot.Y - outer < 0 || spot.X + outer >= pic.W || spot.Y + outer >= pic.H) note = "too near the edge";
            else if (inPicture.Any(o => o.Star != index && catalog[o.Star].Magnitude < star.Magnitude + 2.5
                                        && Math.Pow(o.X - spot.X, 2) + Math.Pow(o.Y - spot.Y, 2) < outer * outer)) note = "another star too close";
            else
            {
                (flux, snr, int saturated) = Aperture(pic, spot.X, spot.Y, r, inner, outer);
                if (saturated > 0) note = "saturated";
                else if (flux <= 0 || snr < MinSnr) note = "too faint to measure well";
            }
            double? zp = null;
            if (note.Length == 0)
            {
                double seen = star.Magnitude + SkyBrightness.ExtinctionPerAirmass * SkyBrightness.Airmass(star.AltDeg);
                zp = seen + 2.5 * Math.Log10(flux);
                zeroPoints.Add(zp.Value);
            }
            stars.Add(new CameraStar(Math.Round(spot.X, 1), Math.Round(spot.Y, 1), star.Magnitude, Math.Round(star.AltDeg, 1),
                flux, Math.Round(snr, 1), zp is { } z ? Math.Round(z, 3) : null, note));
        }

        var reading = new CameraSkyReading
        {
            Matched = sol.Matches.Count,
            Measured = zeroPoints.Count,
            CentreAltDeg = Math.Round(centre.AltDeg, 1),
            CentreAzDeg = Math.Round(centre.AzDeg, 1),
            FovDeg = Math.Round(fov, 1),
            FwhmPx = Math.Round(fwhm, 2),
            ResidualPx = Math.Round(sol.ResidualPx, 2),
            BackgroundDn = pic.CentreBackgroundDn,
            Stars = stars,
        };
        if (zeroPoints.Count < 3)
            return reading with
            {
                Problem = $"The sky was recognised ({sol.Matches.Count} stars), but only {zeroPoints.Count} were clean enough to measure " +
                          "(not saturated, not crowded, clear of the edge). Try a longer hold or a part of the sky with more bright stars.",
            };

        // The camera's zero point: the median, then again without the stars far from it.
        double median = Median(zeroPoints);
        double scatter = 1.4826 * Median(zeroPoints.Select(z => Math.Abs(z - median)).ToList());
        var kept = zeroPoints.Where(z => Math.Abs(z - median) <= Math.Max(3 * scatter, 0.3)).ToList();
        double zeroPoint = Median(kept);
        scatter = kept.Count > 1 ? Math.Sqrt(kept.Sum(z => (z - zeroPoint) * (z - zeroPoint)) / (kept.Count - 1)) : scatter;

        double background = pic.CentreBackground;
        bool atLeast = Srgb.Encode(background) * 255 < BlackDn;
        if (atLeast) background = Srgb.Decode(BlackDn / 255);
        if (Srgb.Encode(background) * 255 > 250)
            return reading with { Problem = "The sky filled the picture's brightest level: it is too bright (twilight?) to measure." };
        double pixelArcsec2 = Math.Pow(radPerPx * 180 / Math.PI * 3600, 2);
        double there = zeroPoint - 2.5 * Math.Log10(background / pixelArcsec2);
        return reading with
        {
            Ok = true,
            SqmThere = Math.Round(there, 2),
            SiteSqm = SkyConditions.MoonlessSqm(there, centre, site, utc),
            AtLeast = atLeast,
            Scatter = Math.Round(scatter, 3),
            Measured = kept.Count,
        };
    }

    /// <summary>The stars' typical width (pixels, full width at half maximum), from the brighter unsaturated ones.</summary>
    private static double MeasureFwhm(Picture pic, List<(Spot Spot, int Star)> matches) =>
        StarSpots.MedianFwhm(pic.Img, pic.Background, matches.Select(m => m.Spot)) is { } fwhm ? Math.Clamp(fwhm, 1.2, 10) : 3;

    /// <summary>A star's light within radius <paramref name="r"/>, less the sky from the ring between <paramref name="inner"/> and <paramref name="outer"/>.</summary>
    private static (double Flux, double Snr, int Saturated) Aperture(Picture pic, double x, double y, double r, double inner, double outer)
    {
        var ring = new List<double>();
        double sum = 0;
        int n = 0, saturated = 0;
        for (int yy = (int)Math.Floor(y - outer); yy <= (int)Math.Ceiling(y + outer); yy++)
            for (int xx = (int)Math.Floor(x - outer); xx <= (int)Math.Ceiling(x + outer); xx++)
            {
                if (xx < 0 || yy < 0 || xx >= pic.W || yy >= pic.H) continue;
                double d2 = (xx - x) * (xx - x) + (yy - y) * (yy - y);
                int j = yy * pic.W + xx;
                if (d2 <= r * r)
                {
                    sum += pic.Img[j];
                    n++;
                    if (pic.Sat[j] > pic.SatLimit) saturated++;
                }
                else if (d2 >= inner * inner && d2 <= outer * outer) ring.Add(pic.Img[j]);
            }
        if (ring.Count < 10 || n == 0) return (0, 0, saturated);
        double sky = Median(ring);
        double noise = 1.4826 * Median(ring.Select(v => Math.Abs(v - sky)).ToList());
        noise = Math.Max(noise, pic.SigmaNear((int)x, (int)y));
        double flux = sum - n * sky;
        double snr = flux / (noise * Math.Sqrt(n * (1 + (double)n / ring.Count)));
        return (flux, snr, saturated);
    }

    private static double Median(List<double> values)
    {
        var sorted = values.ToArray();
        Array.Sort(sorted);
        int n = sorted.Length;
        return n == 0 ? double.NaN : n % 2 == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) / 2;
    }
}
