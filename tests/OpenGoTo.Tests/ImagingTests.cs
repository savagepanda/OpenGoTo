using System.Numerics;
using System.Text;
using OpenGoTo.Core.Imaging;
using OpenGoTo.Core.Optics;

namespace OpenGoTo.Tests;

public class ImagingTests
{
    private static RawFrame Raw(ushort[] data, int w, int h, PixelLayout layout, int maxAdu = 65535, BayerPattern bayer = BayerPattern.RGGB) =>
        new(data, w, h, layout, bayer, maxAdu, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), 5, 100, 1);

    [Fact]
    public void SuperPixel_TakesEachCellsColours()
    {
        // One 2×2 cell per pattern: R = 10, the greens 20 and 30, B = 40.
        float[] rggb = [10, 20, 30, 40], grbg = [20, 10, 40, 30], gbrg = [20, 40, 10, 30], bggr = [40, 20, 30, 10];
        foreach (var (raw, pattern) in new[] { (rggb, BayerPattern.RGGB), (grbg, BayerPattern.GRBG), (gbrg, BayerPattern.GBRG), (bggr, BayerPattern.BGGR) })
        {
            var img = Debayer.SuperPixel(raw, 2, 2, pattern);
            Assert.Equal((1, 1), (img.W, img.H));
            Assert.Equal(10, img.Planes[0][0]);
            Assert.Equal(25, img.Planes[1][0]);
            Assert.Equal(40, img.Planes[2][0]);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void SoftBin_AveragesBlocksAndDropsTheLeftovers(int n)
    {
        int w = 4 * n + 1, h = 2 * n + n - 1; // sizes that leave pixels over on both edges
        var img = new RgbImage(w, h, 1);
        for (int i = 0; i < w * h; i++) img.Planes[0][i] = i % w + 100 * (i / w);
        var b = SoftBin.Average(img, n);
        Assert.Equal((w / n, h / n), (b.W, b.H));
        // Block (1, 1) covers x n..2n-1, y n..2n-1: its mean x is n + (n-1)/2, mean y likewise.
        double mean = n + (n - 1) / 2.0;
        Assert.Equal(mean + 100 * mean, b.Planes[0][1 * b.W + 1], 3);
    }

    [Fact]
    public void Bins_FollowTheLayout()
    {
        Assert.Equal([2, 4], FrameConverter.AllowedBins(PixelLayout.Mosaic));
        Assert.Equal([1, 2, 3, 4], FrameConverter.AllowedBins(PixelLayout.Rgb));
        Assert.Equal(2, FrameConverter.ClampBin(PixelLayout.Mosaic, 1));
        Assert.Equal(4, FrameConverter.ClampBin(PixelLayout.Mosaic, 3));
        Assert.Equal(3, FrameConverter.ClampBin(PixelLayout.Mono, 3));

        // Bin 4 on a mosaic is the super pixel, then 2×2.
        var rng = new Random(3);
        int w = 32, h = 24;
        var data = Enumerable.Range(0, w * h).Select(_ => (ushort)rng.Next(1000, 2000)).ToArray();
        var frame = Raw(data, w, h, PixelLayout.Mosaic);
        var four = FrameConverter.ToImage(frame, 4, removeHotPixels: false);
        var two = SoftBin.Average(FrameConverter.ToImage(frame, 2, removeHotPixels: false), 2);
        Assert.Equal((two.W, two.H), (four.W, four.H));
        for (int c = 0; c < 3; c++) Assert.Equal(two.Planes[c], four.Planes[c]);
    }

    [Fact]
    public void ToImage_ScalesByFullScale_AndSplitsRgbPlanes()
    {
        int w = 4, h = 2, n = w * h;
        var data = new ushort[3 * n];
        for (int i = 0; i < n; i++) { data[i] = 255; data[n + i] = 51; data[2 * n + i] = 0; }
        var img = FrameConverter.ToImage(Raw(data, w, h, PixelLayout.Rgb, 255), 1, removeHotPixels: false);
        Assert.Equal(3, img.Channels);
        Assert.Equal(1f, img.Planes[0][5]);
        Assert.Equal(0.2f, img.Planes[1][5], 4);
        Assert.Equal(0f, img.Planes[2][5]);

        var dark = Enumerable.Repeat(51f, 3 * n).ToArray();
        img = FrameConverter.ToImage(Raw(data, w, h, PixelLayout.Rgb, 255), 1, dark);
        Assert.Equal(0.8f, img.Planes[0][0], 4);
        Assert.Equal(0f, img.Planes[1][0], 4);
    }

    [Fact]
    public void HotPixels_GoButStarsStay()
    {
        int w = 64, h = 64;
        var img = SyntheticSky.Render([(20, 20, 2.0)], w, h, 0, 0, 0, fwhm: 2.5);
        img[40 * w + 40] = 0.9f; // a hot pixel on its own
        float starPeak = img[20 * w + 20];
        int removed = HotPixels.Remove(img, w, h, 1);
        Assert.Equal(1, removed);
        Assert.InRange(img[40 * w + 40], 0.03f, 0.07f);
        Assert.Equal(starPeak, img[20 * w + 20]);
    }

    [Fact]
    public void FrameAligner_RecoversRotationAndShift()
    {
        int w = 640, h = 480;
        var stars = SyntheticSky.Stars(w, h);
        var reference = SyntheticSky.Render(stars, w, h, 0, 0, 0, seed: 1);
        var moved = SyntheticSky.Render(stars, w, h, 0.7, 12.3, -5.1, seed: 2);

        var aligner = new FrameAligner(SyntheticSky.Spots(reference, w, h));
        var (a, problem) = aligner.Align(SyntheticSky.Spots(moved, w, h));

        Assert.True(a is not null, problem);
        Assert.Equal(0.7, a!.RotationDeg, 0.02);
        Assert.Equal(1, a.Scale, 3);
        var c = new Complex((w - 1) / 2.0, (h - 1) / 2.0);
        var rot = Complex.FromPolarCoordinates(1, 0.7 * Math.PI / 180);
        foreach (var (x, y) in new[] { (0.0, 0.0), (w - 1.0, 0.0), (w / 2.0, h / 2.0), (0.0, h - 1.0), (w - 1.0, h - 1.0) })
        {
            var expected = rot * (new Complex(x, y) - c) + c + new Complex(12.3, -5.1);
            Assert.True((a.Map(x, y) - expected).Magnitude < 0.1, $"({x}, {y}) off by {(a.Map(x, y) - expected).Magnitude:0.000} px");
        }
    }

    [Fact]
    public void FrameAligner_RejectsAnotherField()
    {
        int w = 640, h = 480;
        var aligner = new FrameAligner(SyntheticSky.Spots(SyntheticSky.Render(SyntheticSky.Stars(w, h, seed: 1), w, h, 0, 0, 0), w, h));
        var (a, problem) = aligner.Align(SyntheticSky.Spots(SyntheticSky.Render(SyntheticSky.Stars(w, h, seed: 2), w, h, 0, 0, 0), w, h));
        Assert.Null(a);
        Assert.NotEmpty(problem);
    }

    [Fact]
    public void Warp_PutsTheFrameOnTheReferenceGrid()
    {
        int w = 320, h = 240;
        var stars = SyntheticSky.Stars(w, h, 80);
        var reference = SyntheticSky.Render(stars, w, h, 0, 0, 0, noise: 0);
        var moved = SyntheticSky.Render(stars, w, h, 1.5, 7.5, 3.25, noise: 0);
        var (a, _) = new FrameAligner(SyntheticSky.Spots(reference, w, h)).Align(SyntheticSky.Spots(moved, w, h));
        Assert.NotNull(a);
        var (warped, coverage) = Warp.ToReference(new RgbImage(w, h, [moved]), a!, w, h);

        // Where both have light, they agree closely; the corners the rotated frame leaves are uncovered.
        double diff = 0, total = 0;
        for (int i = 0; i < w * h; i++)
        {
            if (coverage[i] == 0) continue;
            diff += Math.Abs(warped.Planes[0][i] - reference[i]);
            total += Math.Abs(reference[i] - 0.05);
        }
        Assert.True(diff / total < 0.25, $"warped differs by {diff / total:P0}");
        Assert.Contains(0f, coverage);
    }

    [Fact]
    public void LiveStack_NoiseFallsAsTheSquareRoot()
    {
        int w = 128, h = 96;
        var stack = new LiveStack();
        for (int f = 0; f < 16; f++)
        {
            var img = SyntheticSky.Render([], w, h, 0, 0, 0, noise: 0.01, seed: f + 1);
            stack.Add(new RgbImage(w, h, [img]), null, 5, 0, null);
        }
        var (result, count) = stack.Snapshot()!.Value;
        double sd = Math.Sqrt(result.Planes[0].Average(v => (v - 0.05) * (v - 0.05)));
        Assert.InRange(sd, 0.01 / 4 * 0.85, 0.01 / 4 * 1.2);
        Assert.True(count.Average(c => (double)c) > 15.95, "ordinary noise was rejected as outliers");
        Assert.Equal(new StackStats(16, 0, 80, 0, null), stack.Stats);
    }

    [Fact]
    public void LiveStack_RejectsASatelliteTrail()
    {
        int w = 128, h = 96;
        var stack = new LiveStack();
        for (int f = 0; f < 12; f++)
        {
            var img = SyntheticSky.Render([], w, h, 0, 0, 0, noise: 0.005, seed: f + 1);
            if (f == 8)
                for (int x = 0; x < w; x++) img[(30 + x / 4) * w + x] += 0.5f; // a bright streak
            stack.Add(new RgbImage(w, h, [img]), null, 5, 0, null);
        }
        var (result, _) = stack.Snapshot()!.Value;
        for (int x = 0; x < w; x += 7) Assert.InRange(result.Planes[0][(30 + x / 4) * w + x], 0.04f, 0.06f);
        Assert.True(stack.RejectedSamples >= w / 2);
    }

    [Fact]
    public void GradientRemoval_TakesOutALinearGlow()
    {
        int w = 320, h = 200;
        var stars = SyntheticSky.Stars(w, h, 60);
        var img = SyntheticSky.Render(stars, w, h, 0, 0, 0, noise: 0.001, gradient: (x, y) => 0.1 * x / w + 0.05 * y / h);
        var rgb = new RgbImage(w, h, [img, (float[])img.Clone(), (float[])img.Clone()]);
        var flat = GradientRemoval.Apply(rgb, 1, balanceStars: false);

        double Corner(int x0, int y0)
        {
            var v = new List<float>();
            for (int y = y0; y < y0 + 20; y++)
                for (int x = x0; x < x0 + 20; x++) v.Add(flat.Planes[1][y * w + x]);
            v.Sort();
            return v[v.Count / 2];
        }
        double tl = Corner(5, 5), br = Corner(w - 25, h - 25);
        Assert.True(Math.Abs(tl - br) < 0.006, $"corners still differ by {tl - br:0.0000}");
    }

    [Fact]
    public void Stretch_PutsTheSkyAtTheTarget()
    {
        int w = 200, h = 150;
        var img = SyntheticSky.Render(SyntheticSky.Stars(w, h, 40), w, h, 0, 0, 0, sky: 0.01, noise: 0.0005);
        var bytes = Stretch.ToBytes(new RgbImage(w, h, [img]), new StretchSettings(Background: 0.25));
        var sorted = bytes.Select(b => (int)b).OrderBy(b => b).ToArray();
        Assert.InRange(sorted[sorted.Length / 2], 0.25 * 255 - 6, 0.25 * 255 + 6);
        Assert.Equal(0.5, Stretch.Mtf(0.3, 0.3), 9);
        Assert.Equal(0.25, Stretch.Mtf(Stretch.MidtonesFor(0.01, 0.25), 0.01), 9);
    }

    [Fact]
    public void Fits_HasBlocksAHeaderAndRoundTrips()
    {
        var img = new RgbImage(5, 3, 3);
        for (int c = 0; c < 3; c++)
            for (int i = 0; i < 15; i++) img.Planes[c][i] = c * 100 + i + 0.25f;
        var bytes = FitsFile.Write(img, [("EXPTIME", 5.0, "seconds"), ("OBJECT", "M51", ""), ("STACKCNT", 12, "")]);
        Assert.Equal(0, bytes.Length % 2880);
        string header = Encoding.ASCII.GetString(bytes, 0, 2880);
        Assert.StartsWith("SIMPLE  =                    T", header);
        Assert.Contains("NAXIS3  =                    3", header);
        Assert.Contains("OBJECT  = 'M51'", header);

        var (back, cards) = FitsFile.Read(bytes);
        Assert.Equal("12", cards["STACKCNT"]);
        Assert.Equal("M51", cards["OBJECT"]);
        for (int c = 0; c < 3; c++) Assert.Equal(img.Planes[c], back.Planes[c]);
    }

    [Fact]
    public void Jpeg_HasValidMarkersAndSize()
    {
        int w = 37, h = 21;
        var rgb = new byte[w * h * 3];
        for (int i = 0; i < rgb.Length; i++) rgb[i] = (byte)(i * 7);
        foreach (var (pixels, channels) in new[] { (rgb, 3), (rgb[..(w * h)], 1) })
        {
            var jpg = JpegEncoder.Encode(pixels, w, h, channels, 80);
            Assert.Equal([0xFF, 0xD8], jpg[..2]);
            Assert.Equal([0xFF, 0xD9], jpg[^2..]);
            int sof = IndexOf(jpg, [0xFF, 0xC0]);
            Assert.True(sof > 0);
            Assert.Equal(h, jpg[sof + 5] << 8 | jpg[sof + 6]);
            Assert.Equal(w, jpg[sof + 7] << 8 | jpg[sof + 8]);
            Assert.Equal(channels, jpg[sof + 9]);
        }
    }

    private static int IndexOf(byte[] data, byte[] pattern)
    {
        for (int i = 0; i + pattern.Length <= data.Length; i++)
            if (data.AsSpan(i, pattern.Length).SequenceEqual(pattern)) return i;
        return -1;
    }

    [Fact]
    public void DarkLibrary_AveragesWithoutTheHighestAndKeepsTheMaster()
    {
        var builder = new DarkLibrary.Builder();
        foreach (ushort v in new ushort[] { 100, 110, 120, 4000 })
            builder.Add(Raw([v, (ushort)(v + 1)], 2, 1, PixelLayout.Mono));
        var master = builder.Master();
        Assert.Equal(110f, master[0], 3);

        string folder = Path.Combine(Path.GetTempPath(), "og-darks-" + Guid.NewGuid().ToString("N"));
        try
        {
            var key = new DarkKey(2, 1, PixelLayout.Mono, 5, 100, 1);
            var lib = new DarkLibrary(folder);
            Assert.False(lib.Has(key));
            lib.Save(key, master);
            var again = new DarkLibrary(folder);
            Assert.True(again.Has(key));
            Assert.Equal(master, again.Get(key));
            Assert.Null(again.Get(key with { Gain = 200 }));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void SensorField_UsesTheOverrideAndTheReducer()
    {
        // An IMX585 (3840×2160, 2.9 µm) binned 2×2 on a C8 with an f/6.3 reducer.
        var f = SensorField.Of(3840, 2160, 2.9, 2, 2032, 0.63)!;
        Assert.Equal(0.497, f.WidthDeg, 2);
        Assert.Equal(0.28, f.HeightDeg, 2);
        Assert.Equal(0.93, f.ArcsecPerPx, 2);
        Assert.Equal("0.50° × 0.28°, 0.93″/px", f.Text);

        Assert.Null(SensorField.Of(3840, 2160, null, 2, 2032, 1));
        Assert.Equal(2.0, SensorField.EffectivePixelUm(2.0, 1.0));
        Assert.Equal(1.0, SensorField.EffectivePixelUm(0, 1.0));
        Assert.Null(SensorField.EffectivePixelUm(0, null));
    }
}
