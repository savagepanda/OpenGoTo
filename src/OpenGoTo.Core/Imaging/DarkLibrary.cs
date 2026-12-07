using System.Globalization;

namespace OpenGoTo.Core.Imaging;

/// <summary>What a master dark is for: frames of this size, layout and settings.</summary>
public sealed record DarkKey(int W, int H, PixelLayout Layout, double ExposureSec, int Gain, int Bin)
{
    public static DarkKey Of(RawFrame f) => new(f.W, f.H, f.Layout, f.ExposureSec, f.Gain, f.Bin);

    public string FileName => string.Create(CultureInfo.InvariantCulture,
        $"dark_{W}x{H}_{Layout.ToString().ToLowerInvariant()}_{ExposureSec:0.###}s_g{Gain}_b{Bin}.fits");
}

/// <summary>
/// Master darks: frames taken with the telescope covered, averaged, so the sensor's own glow and hot pixels
/// can be taken out of every frame taken with the same settings. Kept as FITS files in a folder.
/// </summary>
public sealed class DarkLibrary(string folder)
{
    private readonly Dictionary<DarkKey, float[]> _loaded = new();

    public string Folder => folder;

    public bool Has(DarkKey key) => _loaded.ContainsKey(key) || File.Exists(Path.Combine(folder, key.FileName));

    /// <summary>The master dark for these settings, in ADU per raw pixel (planes one after another), or null.</summary>
    public float[]? Get(DarkKey key)
    {
        lock (_loaded)
        {
            if (_loaded.TryGetValue(key, out var held)) return held;
            string path = Path.Combine(folder, key.FileName);
            if (!File.Exists(path)) return null;
            try
            {
                var (img, _) = FitsFile.Read(File.ReadAllBytes(path));
                var data = img.Planes.SelectMany(p => p).ToArray();
                if (img.W != key.W || img.H != key.H) return null;
                _loaded[key] = data;
                return data;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or FormatException or KeyNotFoundException)
            {
                return null;
            }
        }
    }

    public void Save(DarkKey key, float[] master)
    {
        Directory.CreateDirectory(folder);
        int planes = key.Layout == PixelLayout.Rgb ? 3 : 1, n = key.W * key.H;
        var img = new RgbImage(key.W, key.H, Enumerable.Range(0, planes).Select(p => master[(p * n)..((p + 1) * n)]).ToArray());
        var cards = new List<(string, object, string)>
        {
            ("IMAGETYP", "Dark", ""), ("EXPTIME", key.ExposureSec, "seconds"), ("GAIN", key.Gain, ""), ("XBINNING", key.Bin, ""),
        };
        string path = Path.Combine(folder, key.FileName), tmp = path + ".tmp";
        File.WriteAllBytes(tmp, FitsFile.Write(img, cards));
        File.Move(tmp, path, overwrite: true);
        lock (_loaded) _loaded[key] = master;
    }

    /// <summary>
    /// Averages dark frames into a master, leaving out each pixel's highest value (a cosmic ray or a stray
    /// flash): (sum − max) / (n − 1). Keeps only a sum and a maximum per pixel, so it needs no stack of frames.
    /// </summary>
    public sealed class Builder
    {
        private float[]? _sum;
        private ushort[]? _max;
        public int Frames { get; private set; }

        public void Add(RawFrame f)
        {
            _sum ??= new float[f.Data.Length];
            _max ??= new ushort[f.Data.Length];
            if (_sum.Length != f.Data.Length) throw new ArgumentException("The dark frames differ in size.");
            for (int i = 0; i < _sum.Length; i++)
            {
                ushort v = f.Data[i];
                _sum[i] += v;
                if (v > _max[i]) _max[i] = v;
            }
            Frames++;
        }

        public float[] Master()
        {
            if (_sum is null || Frames == 0) throw new InvalidOperationException("No dark frames.");
            var m = new float[_sum.Length];
            for (int i = 0; i < m.Length; i++) m[i] = Frames > 2 ? (_sum[i] - _max![i]) / (Frames - 1) : _sum[i] / Frames;
            return m;
        }
    }
}
