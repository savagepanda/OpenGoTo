using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Camera.Video;
using OpenGoTo.Core.Imaging;
using OpenGoTo.Core.Imaging.Planetary;

namespace OpenGoTo.Tests;

public class PlanetaryProcessingTests
{
    // ---- Finding the planet ----

    [Fact]
    public void The_disc_is_found_where_it_is_and_the_size_it_is()
    {
        const int w = 200, h = 160;
        var grey = Disc(w, h, 90.3, 70.6, 30, 12, 180);
        var d = DiscFinder.Find(grey, w, h);
        Assert.NotNull(d);
        Assert.InRange(d.X, 89.8, 90.8);
        Assert.InRange(d.Y, 70.1, 71.1);
        Assert.InRange(d.Radius, 30 * 0.98, 30 * 1.02);
        Assert.False(d.TouchesEdge);
        Assert.InRange(d.BoxW, 58, 62);

        // On a 1/8 thumbnail, in full-resolution pixels.
        var thumb = Downsample(grey, w, h, 8);
        var t = DiscFinder.Find(thumb, w / 8, h / 8, 8);
        Assert.NotNull(t);
        Assert.InRange(t.X, 88, 92.6);
        Assert.InRange(t.Y, 68.5, 72.7);
    }

    [Fact]
    public void A_planet_off_the_edge_or_an_empty_sky_is_said_so()
    {
        const int w = 200, h = 160;
        var d = DiscFinder.Find(Disc(w, h, 10, 70, 30, 12, 180), w, h);
        Assert.NotNull(d);
        Assert.True(d.TouchesEdge);

        var rng = new Random(3);
        var sky = new float[w * h];
        for (int i = 0; i < sky.Length; i++) sky[i] = 20 + rng.Next(-3, 4);
        Assert.Null(DiscFinder.Find(sky, w, h));
    }

    // ---- Grading ----

    [Fact]
    public void Sharper_frames_grade_higher_and_dimming_does_not_count_as_sharpness()
    {
        const int size = 128;
        var truth = PlanetPicture.Render(SolarSystemBody.Jupiter, 80, size);
        var grey = Grey(truth);
        double[] blurs = [0.8, 1.2, 1.6, 2.2, 3.0];
        var rng = new Random(1);
        var grades = blurs.Select(b => FrameGrader.Grade(Noisy(Scale(Blur(grey, size, size, b), 220), rng, 1.5), size, size)).ToArray();
        for (int i = 1; i < grades.Length; i++) Assert.True(grades[i] < grades[i - 1], $"blur {blurs[i]} graded {grades[i]} vs {grades[i - 1]}");

        var sharp = Scale(Blur(grey, size, size, 1.2), 220);
        var dim = Scale(Blur(grey, size, size, 1.2), 140);
        Assert.InRange(FrameGrader.Grade(dim, size, size) / FrameGrader.Grade(sharp, size, size), 0.95, 1.05);
    }

    [Fact]
    public void The_best_frames_keeps_exactly_the_top_ones()
    {
        var best = new BestFrames(10);
        var rng = new Random(7);
        var scores = Enumerable.Range(0, 100).Select(_ => rng.NextDouble()).ToList();
        var pic = new BytePicture(new byte[12], 2, 2, 3);
        int seq = 0;
        foreach (var s in scores)
        {
            bool would = best.WouldKeep(s);
            Assert.Equal(would, best.Offer(new GradedFrame(s, pic, seq++, DateTime.UtcNow)));
        }
        Assert.Equal(100, best.Offered);
        Assert.Equal(10, best.Count);
        Assert.Equal(scores.OrderByDescending(s => s).Take(10), best.Sharpest().Select(f => f.Score));
        Assert.Equal(120, best.Bytes);

        // 15% of a minute at 60 fps, unless the memory runs out first.
        Assert.Equal(540, BestFrames.CapacityFor(3600, 15, 256L << 20, 100_000));
        Assert.Equal(100, BestFrames.CapacityFor(3600, 15, 10_000_000, 100_000));
    }

    // ---- FFT and matching ----

    [Fact]
    public void The_fft_matches_a_direct_transform_and_comes_back()
    {
        const int n = 32;
        var rng = new Random(5);
        var re = Enumerable.Range(0, n).Select(_ => rng.NextDouble() - 0.5).ToArray();
        var im = Enumerable.Range(0, n).Select(_ => rng.NextDouble() - 0.5).ToArray();
        var input = re.Zip(im, (a, b) => new Complex(a, b)).ToArray();
        var fr = (double[])re.Clone();
        var fi = (double[])im.Clone();
        Fft2D.Transform(fr, fi, inverse: false);
        for (int k = 0; k < n; k++)
        {
            Complex sum = 0;
            for (int j = 0; j < n; j++) sum += input[j] * Complex.Exp(new Complex(0, -2 * Math.PI * j * k / n));
            Assert.Equal(sum.Real, fr[k], 9);
            Assert.Equal(sum.Imaginary, fi[k], 9);
        }

        // 2-D, forward then back.
        const int w = 16, h = 8;
        var r2 = Enumerable.Range(0, w * h).Select(_ => rng.NextDouble()).ToArray();
        var i2 = new double[w * h];
        var keep = (double[])r2.Clone();
        Fft2D.Transform(r2, i2, w, h, inverse: false);
        Fft2D.Transform(r2, i2, w, h, inverse: true);
        double norm = r2[0] / keep[0];
        for (int k = 0; k < w * h; k++)
        {
            Assert.Equal(keep[k], r2[k] / norm, 9);
            Assert.Equal(0, i2[k] / norm, 9);
        }
        Assert.Equal(64, Fft2D.NextPowerOfTwo(33));
        Assert.Equal(64, Fft2D.NextPowerOfTwo(64));
    }

    [Fact]
    public void A_shift_is_found_to_a_tenth_of_a_pixel()
    {
        const int size = 128;
        var reference = Scale(Blur(Grey(PlanetPicture.Render(SolarSystemBody.Jupiter, 70, size)), size, size, 1.0), 200);
        var moved = PlanetStacker.Shifted(reference, size, size, 7.3, -2.6);
        var s = Correlation.Find(Spectrum.Of(reference, size, size), Spectrum.Of(moved, size, size), 20);
        // Moving the other picture by what was found lines it up: the opposite of how it was moved.
        Assert.InRange(s.Dx, -7.4, -7.2);
        Assert.InRange(s.Dy, 2.5, 2.7);
        Assert.True(s.Strength > 0);
    }

    // ---- Stacking and sharpening ----

    [Fact]
    public void The_stack_is_cleaner_than_its_best_frame_and_sharpening_brings_detail_out()
    {
        const int size = 96, n = 40;
        var truth = PlanetPicture.Render(SolarSystemBody.Jupiter, 60, size);
        var rng = new Random(11);
        var frames = Enumerable.Range(0, n).Select(_ =>
        {
            double blur = 1.0 + 0.6 * rng.NextDouble();
            double dx = rng.NextDouble() * 6 - 3, dy = rng.NextDouble() * 6 - 3;
            return (Blur: blur, Dx: dx, Dy: dy);
        }).OrderBy(f => f.Blur).ToList();
        var pictures = frames.Select(f => Bytes(Moved(truth, f.Dx, f.Dy, f.Blur), rng, 10)).ToList();

        var result = PlanetStacker.Stack(pictures);
        Assert.Equal(n, result.Used + result.Dropped);
        Assert.True(result.Used >= n * 3 / 4, $"only {result.Used} used");

        // Compare against the noiseless planet where the best frame had it.
        double meanBlur = frames.Average(f => f.Blur);
        var best = frames[0];
        var clean = Moved(truth, best.Dx, best.Dy, meanBlur);
        var cleanBest = Moved(truth, best.Dx, best.Dy, best.Blur);
        double stackErr = Rms(result.Image, clean, 8);
        double bestErr = Rms(ToImage(pictures[0]), cleanBest, 8);
        Assert.True(stackErr < bestErr / 2, $"stack {stackErr:F4} vs best frame {bestErr:F4}");

        var sharpened = WaveletSharpen.Apply(result.Image, new SharpenSettings());
        Assert.True(Grade(sharpened) > 1.5 * Grade(result.Image));
        var untouched = WaveletSharpen.Apply(result.Image, new SharpenSettings(Amount: 0, Denoise: 0));
        Assert.True(Rms(untouched, result.Image, 0) < 1e-5);
    }

    [Fact]
    public void Dispersion_is_put_right()
    {
        const int size = 96;
        var truth = PlanetPicture.Render(SolarSystemBody.Jupiter, 60, size);
        var sharp = new RgbImage(size, size, truth.Planes.Select(p => Blur(p, size, size, 1.0)).ToArray());
        var spread = new RgbImage(size, size,
        [
            PlanetStacker.Shifted(sharp.Planes[0], size, size, 1.5, -0.8),
            sharp.Planes[1],
            PlanetStacker.Shifted(sharp.Planes[2], size, size, -1.2, 0.9),
        ]);
        var (fixedImg, red, blue) = Dispersion.Correct(spread);
        Assert.InRange(red.Dx, -1.65, -1.35);
        Assert.InRange(red.Dy, 0.65, 0.95);
        Assert.InRange(blue.Dx, 1.05, 1.35);
        Assert.InRange(blue.Dy, -1.05, -0.75);
        Assert.True(Rms(fixedImg, sharp, 6) < Rms(spread, sharp, 6) / 3);
    }

    // ---- Files ----

    [Fact]
    public void The_png_is_well_formed()
    {
        Assert.Equal(0xCBF43926u, PngWriter.Crc(0xFFFFFFFF, "123456789"u8) ^ 0xFFFFFFFF);

        var img = new RgbImage(5, 3, 3);
        img.Planes[0][0] = 1f;
        img.Planes[1][0] = 0.5f;
        img.Planes[2][14] = 2f; // clipped
        var png = PngWriter.Write16(img);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png[..8]);

        int at = 8;
        var chunks = new List<(string Type, byte[] Data)>();
        while (at < png.Length)
        {
            int len = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
            string type = Encoding.ASCII.GetString(png, at + 4, 4);
            var data = png.AsSpan(at + 8, len).ToArray();
            uint crc = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(at + 8 + len));
            Assert.Equal(PngWriter.Crc(0xFFFFFFFF, png.AsSpan(at + 4, 4 + len)) ^ 0xFFFFFFFF, crc);
            chunks.Add((type, data));
            at += 12 + len;
        }
        Assert.Equal(["IHDR", "IDAT", "IEND"], chunks.Select(c => c.Type));
        var ihdr = chunks[0].Data;
        Assert.Equal(5, BinaryPrimitives.ReadInt32BigEndian(ihdr));
        Assert.Equal(3, BinaryPrimitives.ReadInt32BigEndian(ihdr.AsSpan(4)));
        Assert.Equal(16, ihdr[8]);
        Assert.Equal(2, ihdr[9]);

        using var z = new ZLibStream(new MemoryStream(chunks[1].Data), CompressionMode.Decompress);
        using var raw = new MemoryStream();
        z.CopyTo(raw);
        var rows = raw.ToArray();
        Assert.Equal(3 * (1 + 5 * 6), rows.Length);
        Assert.Equal(0, rows[0]);
        Assert.Equal(65535, BinaryPrimitives.ReadUInt16BigEndian(rows.AsSpan(1)));
        Assert.Equal(32768, BinaryPrimitives.ReadUInt16BigEndian(rows.AsSpan(3)));
        Assert.Equal(65535, BinaryPrimitives.ReadUInt16BigEndian(rows.AsSpan(2 * 31 + 1 + 4 * 6 + 4)));
    }

    [Fact]
    public void The_ser_recording_has_its_header_frames_and_times()
    {
        using var ms = new MemoryStream();
        var w = new SerWriter(ms, 4, 3, 3, telescope: "C8");
        var t0 = new DateTime(2026, 12, 6, 3, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 3; i++)
        {
            var px = Enumerable.Repeat((byte)(10 * (i + 1)), 36).ToArray();
            w.Add(new BytePicture(px, 4, 3, 3), t0.AddMilliseconds(16.7 * i));
        }
        Assert.Throws<ArgumentException>(() => w.Add(new BytePicture(new byte[12], 2, 2, 3), t0));
        w.Finish();
        var ser = ms.ToArray();

        Assert.Equal(SerWriter.SizeFor(4, 3, 3, 3), ser.Length);
        Assert.Equal("LUCAM-RECORDER", Encoding.ASCII.GetString(ser, 0, 14));
        Assert.Equal(100, BinaryPrimitives.ReadInt32LittleEndian(ser.AsSpan(18)));
        Assert.Equal(4, BinaryPrimitives.ReadInt32LittleEndian(ser.AsSpan(26)));
        Assert.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(ser.AsSpan(30)));
        Assert.Equal(8, BinaryPrimitives.ReadInt32LittleEndian(ser.AsSpan(34)));
        Assert.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(ser.AsSpan(38)));
        Assert.Equal("C8", Encoding.ASCII.GetString(ser, 122, 2));
        Assert.Equal(0, ser[124]);
        Assert.Equal(30, ser[SerWriter.HeaderBytes + 2 * 36]);
        int trailer = SerWriter.HeaderBytes + 3 * 36;
        for (int i = 0; i < 3; i++)
            Assert.Equal(t0.AddMilliseconds(16.7 * i).Ticks, BinaryPrimitives.ReadInt64LittleEndian(ser.AsSpan(trailer + 8 * i)));
    }

    // ---- Helpers ----

    /// <summary>A flat disc, anti-aliased (4×4 samples a pixel), on a flat background.</summary>
    private static float[] Disc(int w, int h, double cx, double cy, double r, float background, float bright)
    {
        var g = new float[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int inside = 0;
                for (int sy = 0; sy < 4; sy++)
                    for (int sx = 0; sx < 4; sx++)
                    {
                        double px = x + (sx + 0.5) / 4 - cx, py = y + (sy + 0.5) / 4 - cy;
                        if (px * px + py * py <= r * r) inside++;
                    }
                g[y * w + x] = background + (bright - background) * inside / 16f;
            }
        return g;
    }

    private static float[] Downsample(float[] g, int w, int h, int f)
    {
        int tw = w / f, th = h / f;
        var o = new float[tw * th];
        for (int y = 0; y < th; y++)
            for (int x = 0; x < tw; x++)
            {
                float s = 0;
                for (int j = 0; j < f; j++)
                    for (int i = 0; i < f; i++) s += g[(y * f + j) * w + x * f + i];
                o[y * tw + x] = s / (f * f);
            }
        return o;
    }

    private static float[] Grey(RgbImage img)
    {
        var g = new float[img.W * img.H];
        for (int i = 0; i < g.Length; i++) g[i] = (img.Planes[0][i] + img.Planes[1][i] + img.Planes[2][i]) / 3;
        return g;
    }

    private static float[] Scale(float[] p, float k) => p.Select(v => v * k).ToArray();

    private static float[] Noisy(float[] p, Random rng, double sigma) => p.Select(v => (float)(v + sigma * Gauss(rng))).ToArray();

    private static double Gauss(Random rng) =>
        Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(2 * Math.PI * rng.NextDouble());

    /// <summary>Separable Gaussian blur, edges clamped.</summary>
    private static float[] Blur(float[] p, int w, int h, double sigma)
    {
        int r = (int)Math.Ceiling(3 * sigma);
        var k = Enumerable.Range(-r, 2 * r + 1).Select(i => Math.Exp(-i * i / (2 * sigma * sigma))).ToArray();
        double ks = k.Sum();
        var tmp = new float[w * h];
        var o = new float[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double s = 0;
                for (int i = -r; i <= r; i++) s += k[i + r] * p[y * w + Math.Clamp(x + i, 0, w - 1)];
                tmp[y * w + x] = (float)(s / ks);
            }
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double s = 0;
                for (int i = -r; i <= r; i++) s += k[i + r] * tmp[Math.Clamp(y + i, 0, h - 1) * w + x];
                o[y * w + x] = (float)(s / ks);
            }
        return o;
    }

    private static RgbImage Moved(RgbImage img, double dx, double dy, double blur) =>
        new(img.W, img.H, img.Planes.Select(p => Blur(PlanetStacker.Shifted(p, img.W, img.H, dx, dy), img.W, img.H, blur)).ToArray());

    private static BytePicture Bytes(RgbImage img, Random rng, double noise)
    {
        int n = img.W * img.H;
        var px = new byte[n * 3];
        for (int i = 0; i < n; i++)
            for (int c = 0; c < 3; c++)
                px[i * 3 + c] = (byte)Math.Clamp(Math.Round(img.Planes[c][i] * 255 + noise * Gauss(rng)), 0, 255);
        return new BytePicture(px, img.W, img.H, 3);
    }

    private static RgbImage ToImage(BytePicture b)
    {
        var img = new RgbImage(b.W, b.H, 3);
        for (int i = 0; i < b.W * b.H; i++)
            for (int c = 0; c < 3; c++) img.Planes[c][i] = b.Pixels[i * 3 + c] / 255f;
        return img;
    }

    /// <summary>RMS difference over all planes, leaving out a border.</summary>
    private static double Rms(RgbImage a, RgbImage b, int border)
    {
        double s = 0;
        int n = 0;
        for (int c = 0; c < a.Channels; c++)
            for (int y = border; y < a.H - border; y++)
                for (int x = border; x < a.W - border; x++)
                {
                    double d = a.Planes[c][y * a.W + x] - b.Planes[c][y * a.W + x];
                    s += d * d;
                    n++;
                }
        return Math.Sqrt(s / n);
    }

    private static double Grade(RgbImage img) => FrameGrader.Grade(Scale(Grey(img), 255), img.W, img.H);
}
