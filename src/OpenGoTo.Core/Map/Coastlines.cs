using System.Globalization;

namespace OpenGoTo.Core.Map;

/// <summary>
/// The world's coastlines for the globe the sky view zooms out to: Natural Earth 1:110m (public domain),
/// rebuilt into Data/coastlines.txt by tools/build_coastlines.py.
/// </summary>
public static class Coastlines
{
    private static readonly Lazy<IReadOnlyList<double[]>> Embedded = new(LoadEmbedded);

    /// <summary>Each coastline as flat [lon, lat, lon, lat, ...] in degrees.</summary>
    public static IReadOnlyList<double[]> All => Embedded.Value;

    private static IReadOnlyList<double[]> LoadEmbedded()
    {
        var asm = typeof(Coastlines).Assembly;
        string resource = asm.GetManifestResourceNames().Single(n => n.EndsWith("coastlines.txt", StringComparison.Ordinal));
        using var reader = new StreamReader(asm.GetManifestResourceStream(resource)!);
        return Load(reader);
    }

    /// <summary>Reads one coastline per line, as "lon,lat lon,lat ..."; '#' lines are comments.</summary>
    public static IReadOnlyList<double[]> Load(TextReader reader)
    {
        var all = new List<double[]>();
        string? row;
        while ((row = reader.ReadLine()) is not null)
        {
            if (row.Length == 0 || row[0] == '#') continue;
            var line = new List<double>();
            foreach (var p in row.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var c = p.Split(',');
                if (c.Length != 2) continue;
                line.Add(double.Parse(c[0], CultureInfo.InvariantCulture));
                line.Add(double.Parse(c[1], CultureInfo.InvariantCulture));
            }
            if (line.Count >= 4) all.Add([.. line]);
        }
        return all;
    }
}
