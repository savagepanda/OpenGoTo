using System.Numerics;

namespace OpenGoTo.Core.Imaging;

/// <summary>How a frame lines up with the reference: reference pixel = A·p + B, with p = x + i·y in the frame.</summary>
/// <param name="Matches">How many stars matched.</param>
/// <param name="ResidualPx">How far the matched stars are from where the fit puts them (rms, pixels).</param>
public sealed record Alignment(Complex A, Complex B, int Matches, double ResidualPx)
{
    public double Scale => A.Magnitude;
    public double RotationDeg => A.Phase * 180 / Math.PI;
    public Complex Map(double x, double y) => A * new Complex(x, y) + B;
}

/// <summary>
/// Lines each frame up with a reference frame from their stars. Triangles of bright stars keep their shape
/// when the field shifts and rotates (as it does on an alt-az mount), so triangles of the same shape in both
/// frames vote for which star is which; a similarity fit to the voted pairs, refined on all the stars, gives
/// the shift and rotation.
/// </summary>
public sealed class FrameAligner
{
    public const int MaxStars = 40;
    private const int TriangleStars = 20;
    private const double ShapeTolerance = 0.008;
    public const int MinMatches = 6;
    public const double MaxScaleError = 0.01;
    public const double MaxResidualPx = 1.5;

    private readonly List<Complex> _ref;
    private readonly List<Triangle> _refTriangles;
    private readonly Dictionary<(int, int), List<int>> _shapeIndex = new();

    public FrameAligner(IReadOnlyList<StarSpot> referenceStars)
    {
        _ref = Brightest(referenceStars, MaxStars);
        _refTriangles = Triangles(_ref.Take(TriangleStars).ToList());
        for (int t = 0; t < _refTriangles.Count; t++)
        {
            var key = ShapeKey(_refTriangles[t]);
            if (!_shapeIndex.TryGetValue(key, out var list)) _shapeIndex[key] = list = [];
            list.Add(t);
        }
    }

    public int ReferenceStars => _ref.Count;

    /// <summary>Where this frame's stars put it on the reference, or null (with the reason) when they don't match well enough.</summary>
    public (Alignment? Alignment, string Problem) Align(IReadOnlyList<StarSpot> stars)
    {
        var pts = Brightest(stars, MaxStars);
        if (pts.Count < MinMatches || _ref.Count < MinMatches)
            return (null, $"only {Math.Min(pts.Count, _ref.Count)} stars");

        // Vote: each pair of matching triangles says which star is which, three times.
        var votes = new Dictionary<(int F, int R), int>();
        foreach (var t in Triangles(pts.Take(TriangleStars).ToList()))
        {
            var (k1, k2) = ShapeKey(t);
            for (int d1 = -1; d1 <= 1; d1++)
                for (int d2 = -1; d2 <= 1; d2++)
                {
                    if (!_shapeIndex.TryGetValue((k1 + d1, k2 + d2), out var list)) continue;
                    foreach (int r in list)
                    {
                        var rt = _refTriangles[r];
                        if (Math.Abs(rt.Ratio1 - t.Ratio1) > ShapeTolerance || Math.Abs(rt.Ratio2 - t.Ratio2) > ShapeTolerance) continue;
                        if (rt.Clockwise != t.Clockwise) continue;
                        Vote(votes, t.V0, rt.V0);
                        Vote(votes, t.V1, rt.V1);
                        Vote(votes, t.V2, rt.V2);
                    }
                }
        }
        if (votes.Count == 0) return (null, "no matching star patterns");

        // Each frame star's best-voted reference star, when the vote is clear.
        var pairs = votes.GroupBy(v => v.Key.F)
            .Select(g => g.OrderByDescending(v => v.Value).First())
            .Where(v => v.Value >= 2)
            .OrderByDescending(v => v.Value)
            .Take(25)
            .Select(v => (P: pts[v.Key.F], Z: _ref[v.Key.R]))
            .ToList();
        if (pairs.Count < 3) return (null, "no matching star patterns");

        // Drop the pairs the fit disagrees with, worst first.
        var (A, B) = Similarity.Fit(pairs);
        while (pairs.Count > 3)
        {
            var worst = pairs.Select((p, i) => (D: (A * p.P + B - p.Z).Magnitude, I: i)).MaxBy(x => x.D);
            if (worst.D < 3) break;
            pairs.RemoveAt(worst.I);
            (A, B) = Similarity.Fit(pairs);
        }

        // Refine on every star: pair each with the nearest reference star where the fit puts it.
        var grid = new PointGrid(_ref, 4);
        List<(Complex P, Complex Z)> matched = [];
        foreach (double tol in new[] { 4.0, 2.5, 2.0 })
        {
            matched = [];
            var used = new HashSet<int>();
            foreach (var p in pts)
            {
                int k = grid.Nearest(A * p + B, tol);
                if (k >= 0 && used.Add(k)) matched.Add((p, _ref[k]));
            }
            if (matched.Count < 3) return (null, $"only {matched.Count} stars matched");
            (A, B) = Similarity.Fit(matched);
        }
        double rms = Math.Sqrt(matched.Average(m => Math.Pow((A * m.P + B - m.Z).Magnitude, 2)));
        var alignment = new Alignment(A, B, matched.Count, rms);
        if (matched.Count < MinMatches) return (null, $"only {matched.Count} stars matched");
        if (Math.Abs(alignment.Scale - 1) > MaxScaleError) return (null, $"the scale changed by {(alignment.Scale - 1) * 100:0.0}%");
        if (rms > MaxResidualPx) return (null, $"the stars disagree by {rms:0.0} px");
        return (alignment, "");
    }

    private static void Vote(Dictionary<(int, int), int> votes, int f, int r) =>
        votes[(f, r)] = votes.TryGetValue((f, r), out int n) ? n + 1 : 1;

    private static List<Complex> Brightest(IReadOnlyList<StarSpot> stars, int n) =>
        stars.Where(s => !s.Glare && s.SaturatedPixels == 0).OrderByDescending(s => s.Flux).Take(n)
            .Select(s => new Complex(s.X, s.Y)).ToList();

    /// <summary>
    /// A triangle described by its shape: its sides' lengths over the longest (Ratio1 ≤ Ratio2 ≤ 1), and its
    /// corners named by the side opposite them (V0 opposite the shortest), so matching triangles match corner to corner.
    /// </summary>
    private readonly record struct Triangle(int V0, int V1, int V2, double Ratio1, double Ratio2, bool Clockwise);

    private static List<Triangle> Triangles(List<Complex> pts)
    {
        var list = new List<Triangle>();
        for (int i = 0; i < pts.Count; i++)
            for (int j = i + 1; j < pts.Count; j++)
                for (int k = j + 1; k < pts.Count; k++)
                {
                    // Sides opposite each corner.
                    Span<(double Len, int Opp)> sides =
                    [
                        ((pts[j] - pts[k]).Magnitude, i),
                        ((pts[i] - pts[k]).Magnitude, j),
                        ((pts[i] - pts[j]).Magnitude, k),
                    ];
                    sides.Sort((a, b) => a.Len.CompareTo(b.Len));
                    if (sides[2].Len < 15 || sides[0].Len < 4) continue; // too small to measure the shape well
                    double r1 = sides[0].Len / sides[2].Len, r2 = sides[1].Len / sides[2].Len;
                    if (r1 + r2 < 1.05) continue; // nearly flat: its corners are ambiguous
                    var a = pts[sides[0].Opp]; var b = pts[sides[1].Opp]; var c = pts[sides[2].Opp];
                    double cross = (b.Real - a.Real) * (c.Imaginary - a.Imaginary) - (b.Imaginary - a.Imaginary) * (c.Real - a.Real);
                    list.Add(new Triangle(sides[0].Opp, sides[1].Opp, sides[2].Opp, r1, r2, cross > 0));
                }
        return list;
    }

    private static (int, int) ShapeKey(Triangle t) => ((int)(t.Ratio1 / (2 * ShapeTolerance)), (int)(t.Ratio2 / (2 * ShapeTolerance)));
}

public static class Warp
{
    /// <summary>
    /// Resamples <paramref name="frame"/> onto the reference's pixel grid (bilinear). The coverage is 1 where
    /// the frame covers the reference pixel and 0 where it doesn't (a rotated frame leaves the corners bare).
    /// </summary>
    public static (RgbImage Image, float[] Coverage) ToReference(RgbImage frame, Alignment a, int refW, int refH)
    {
        var outImg = new RgbImage(refW, refH, frame.Channels);
        var coverage = new float[refW * refH];
        var inv = 1 / a.A;
        int fw = frame.W, fh = frame.H;
        for (int y = 0; y < refH; y++)
        {
            // Frame position of (0, y) and the step per x along the row.
            var p0 = (new Complex(0, y) - a.B) * inv;
            var dp = inv;
            for (int x = 0; x < refW; x++)
            {
                var p = p0 + dp * x;
                double fx = p.Real, fy = p.Imaginary;
                if (fx < 0 || fy < 0 || fx > fw - 1 || fy > fh - 1) continue;
                int x0 = Math.Min((int)fx, fw - 2), y0 = Math.Min((int)fy, fh - 2);
                float tx = (float)(fx - x0), ty = (float)(fy - y0);
                int i00 = y0 * fw + x0;
                int o = y * refW + x;
                for (int c = 0; c < frame.Channels; c++)
                {
                    var s = frame.Planes[c];
                    float top = s[i00] + (s[i00 + 1] - s[i00]) * tx;
                    float bot = s[i00 + fw] + (s[i00 + fw + 1] - s[i00 + fw]) * tx;
                    outImg.Planes[c][o] = top + (bot - top) * ty;
                }
                coverage[o] = 1;
            }
        }
        return (outImg, coverage);
    }
}
