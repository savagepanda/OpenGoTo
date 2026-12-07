using System.Numerics;

namespace OpenGoTo.Core.Imaging;

/// <summary>
/// A similarity transform on the plane (shift, rotation and scale), written with complex numbers:
/// z = A·p + B, where |A| is the scale and arg A the rotation.
/// </summary>
public static class Similarity
{
    /// <summary>The least-squares A, B with A·p + B ≈ z.</summary>
    public static (Complex A, Complex B) Fit(IReadOnlyList<(Complex P, Complex Z)> pairs)
    {
        Complex pm = Complex.Zero, zm = Complex.Zero;
        foreach (var (p, z) in pairs) { pm += p; zm += z; }
        pm /= pairs.Count; zm /= pairs.Count;
        Complex num = Complex.Zero;
        double den = 0;
        foreach (var (p, z) in pairs)
        {
            num += (z - zm) * Complex.Conjugate(p - pm);
            den += (p - pm).Magnitude * (p - pm).Magnitude;
        }
        var a = den > 0 ? num / den : Complex.One;
        return (a, zm - a * pm);
    }
}

/// <summary>Points on a plane, bucketed for finding the nearest one quickly.</summary>
public sealed class PointGrid
{
    private readonly IReadOnlyList<Complex> _points;
    private readonly double _cell;
    private readonly Dictionary<(int, int), List<int>> _cells = new();

    public PointGrid(IReadOnlyList<Complex> points, double cell)
    {
        _points = points;
        _cell = Math.Max(cell, 1e-9);
        for (int i = 0; i < points.Count; i++)
        {
            var key = Key(points[i]);
            if (!_cells.TryGetValue(key, out var list)) _cells[key] = list = [];
            list.Add(i);
        }
    }

    private (int, int) Key(Complex z) => ((int)Math.Floor(z.Real / _cell), (int)Math.Floor(z.Imaginary / _cell));

    /// <summary>The nearest point within <paramref name="tol"/> of <paramref name="z"/>, or -1.</summary>
    public int Nearest(Complex z, double tol)
    {
        var (kx, ky) = Key(z);
        int reach = (int)Math.Ceiling(tol / _cell), best = -1;
        double bestD = tol;
        for (int dy = -reach; dy <= reach; dy++)
            for (int dx = -reach; dx <= reach; dx++)
            {
                if (!_cells.TryGetValue((kx + dx, ky + dy), out var list)) continue;
                foreach (int i in list)
                {
                    double d = (_points[i] - z).Magnitude;
                    if (d <= bestD) { bestD = d; best = i; }
                }
            }
        return best;
    }
}
