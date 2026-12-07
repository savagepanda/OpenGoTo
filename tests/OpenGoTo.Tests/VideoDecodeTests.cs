using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Camera.Video;
using OpenGoTo.Core.Imaging;

namespace OpenGoTo.Tests;

[Collection(VideoCollection.Name)]
public class VideoDecodeTests
{
    /// <summary>A test picture: smooth colour gradients, a bright disc and some fine stripes.</summary>
    private static byte[] TestPicture(int w, int h, int channels)
    {
        var px = new byte[w * h * channels];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double disc = Math.Max(0, 1 - Math.Sqrt((x - w * 0.6) * (x - w * 0.6) + (y - h * 0.4) * (y - h * 0.4)) / (h * 0.3));
                double stripes = (y / 3) % 2 == 0 ? 20 : 0;
                double r = 40 + 150.0 * x / w + 60 * disc, g = 30 + 120.0 * y / h + 80 * disc + stripes, b = 200 - 120.0 * x / w + 40 * disc;
                int i = (y * w + x) * channels;
                if (channels == 1) px[i] = (byte)Math.Clamp(0.3 * r + 0.6 * g + 0.1 * b, 0, 255);
                else { px[i] = (byte)Math.Clamp(r, 0, 255); px[i + 1] = (byte)Math.Clamp(g, 0, 255); px[i + 2] = (byte)Math.Clamp(b, 0, 255); }
            }
        return px;
    }

    private static double MeanError(byte[] a, byte[] b)
    {
        Assert.Equal(a.Length, b.Length);
        double sum = 0;
        for (int i = 0; i < a.Length; i++) sum += Math.Abs(a[i] - b[i]);
        return sum / a.Length;
    }

    [Theory]
    [InlineData(JpegSampling.S420, 3)]
    [InlineData(JpegSampling.S422, 3)]
    [InlineData(JpegSampling.S444, 3)]
    [InlineData(JpegSampling.S444, 1)]
    public void Decodes_what_the_encoder_wrote(JpegSampling sampling, int channels)
    {
        const int w = 101, h = 67; // not whole MCUs
        var px = TestPicture(w, h, channels);
        var jpeg = JpegEncoder.Encode(px, w, h, channels, 95, sampling);
        Assert.Equal((w, h, channels), JpegDecoder.ReadSize(jpeg));
        var back = JpegDecoder.Decode(jpeg);
        Assert.Equal((w, h, channels), (back.W, back.H, back.Channels));
        Assert.True(MeanError(px, back.Pixels) < 2.5, $"mean error {MeanError(px, back.Pixels):0.00}");
    }

    [Fact]
    public void Reads_restart_markers()
    {
        const int w = 120, h = 64;
        var px = TestPicture(w, h, 3);
        var plain = JpegDecoder.Decode(JpegEncoder.Encode(px, w, h, 3, 90, JpegSampling.S422));
        var restarts = JpegDecoder.Decode(JpegEncoder.Encode(px, w, h, 3, 90, JpegSampling.S422, restartInterval: 3));
        Assert.Equal(plain.Pixels, restarts.Pixels);
    }

    /// <summary>The JPEG without its Huffman table segments, as many USB cameras send their MJPG frames.</summary>
    private static byte[] WithoutHuffmanTables(byte[] jpeg)
    {
        var o = new List<byte> { 0xFF, 0xD8 };
        int p = 2;
        while (true)
        {
            int marker = jpeg[p + 1], len = jpeg[p + 2] << 8 | jpeg[p + 3];
            if (marker != 0xC4) o.AddRange(jpeg.AsSpan(p, 2 + len).ToArray());
            p += 2 + len;
            if (marker == 0xDA) break;
        }
        o.AddRange(jpeg.AsSpan(p).ToArray());
        return [.. o];
    }

    [Fact]
    public void Uses_the_standard_tables_when_a_frame_has_none()
    {
        const int w = 64, h = 48;
        var jpeg = JpegEncoder.Encode(TestPicture(w, h, 3), w, h, 3, 85, JpegSampling.S422);
        var stripped = WithoutHuffmanTables(jpeg);
        Assert.True(stripped.Length < jpeg.Length - 400);
        Assert.Equal(JpegDecoder.Decode(jpeg).Pixels, JpegDecoder.Decode(stripped).Pixels);
    }

    [Theory]
    [InlineData(JpegSampling.S420)]
    [InlineData(JpegSampling.S422)]
    public void A_region_is_the_same_as_cut_from_the_whole(JpegSampling sampling)
    {
        const int w = 160, h = 96;
        var jpeg = JpegEncoder.Encode(TestPicture(w, h, 3), w, h, 3, 90, sampling);
        var whole = JpegDecoder.Decode(jpeg);
        var rect = new PixelRect(37, 21, 50, 41);
        var part = JpegDecoder.DecodeRegion(jpeg, rect);
        Assert.Equal((50, 41), (part.W, part.H));
        for (int y = 0; y < rect.H; y++)
            Assert.Equal(whole.Pixels.AsSpan(((rect.Y + y) * w + rect.X) * 3, rect.W * 3).ToArray(), part.Pixels.AsSpan(y * rect.W * 3, rect.W * 3).ToArray());
        // A rectangle partly outside is cut to the picture.
        var edge = JpegDecoder.DecodeRegion(jpeg, new PixelRect(140, 80, 40, 40));
        Assert.Equal((20, 16), (edge.W, edge.H));
    }

    [Fact]
    public void The_thumbnail_is_the_mean_of_each_block()
    {
        const int w = 96, h = 64;
        var px = TestPicture(w, h, 1);
        var jpeg = JpegEncoder.Encode(px, w, h, 1, 95, JpegSampling.S444);
        var full = JpegDecoder.Decode(jpeg);
        var thumb = JpegDecoder.Thumbnail(jpeg);
        Assert.Equal((12, 8, 1), (thumb.W, thumb.H, thumb.Channels));
        for (int ty = 0; ty < 8; ty++)
            for (int tx = 0; tx < 12; tx++)
            {
                double sum = 0;
                for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++) sum += full.Pixels[(ty * 8 + y) * w + tx * 8 + x];
                Assert.True(Math.Abs(thumb.Pixels[ty * 12 + tx] - sum / 64) <= 1.5, $"block {tx},{ty}: {thumb.Pixels[ty * 12 + tx]} vs {sum / 64:0.0}");
            }
        // In colour, it follows the luma.
        var colour = JpegEncoder.Encode(TestPicture(w, h, 3), w, h, 3, 95, JpegSampling.S420);
        var ct = JpegDecoder.Thumbnail(colour);
        Assert.Equal((12, 8), (ct.W, ct.H));
    }

    [Fact]
    public void Converts_yuy2_and_nv12()
    {
        // BT.601 limited range: white, red, and mid grey.
        (byte Y, byte U, byte V, byte R, byte G, byte B)[] colours = [(235, 128, 128, 255, 255, 255), (81, 90, 240, 255, 0, 0), (126, 128, 128, 128, 128, 128)];
        foreach (var c in colours)
        {
            const int w = 4, h = 2;
            var yuy2 = new byte[w * h * 2];
            for (int i = 0; i < w * h / 2; i++) { yuy2[4 * i] = c.Y; yuy2[4 * i + 1] = c.U; yuy2[4 * i + 2] = c.Y; yuy2[4 * i + 3] = c.V; }
            var nv12 = new byte[w * h * 3 / 2];
            Array.Fill(nv12, c.Y, 0, w * h);
            for (int i = w * h; i < nv12.Length; i += 2) { nv12[i] = c.U; nv12[i + 1] = c.V; }
            foreach (var pic in new[] { VideoPixels.Yuy2ToRgb(yuy2, w, h), VideoPixels.Nv12ToRgb(nv12, w, h, new PixelRect(1, 1, 2, 1)) })
                for (int i = 0; i < pic.W * pic.H; i++)
                {
                    Assert.InRange(pic.Pixels[3 * i], c.R - 3, c.R + 3);
                    Assert.InRange(pic.Pixels[3 * i + 1], c.G - 3, c.G + 3);
                    Assert.InRange(pic.Pixels[3 * i + 2], c.B - 3, c.B + 3);
                }
        }
    }

    private static readonly SimulatedVideoSource.SimMode SmallMjpg = new(new VideoMode(320, 240, VideoFormat.Mjpg, 30), 4);

    [Fact]
    public async Task The_simulated_camera_drops_frames_instead_of_waiting_for_a_slow_reader()
    {
        await using var src = new SimulatedVideoSource(() => SolarSystemBody.Jupiter, () => 2032, modes: [SmallMjpg]) { TimeScale = 0 };
        await src.StartAsync(SmallMjpg.Mode, CancellationToken.None);
        var until = DateTime.UtcNow.AddSeconds(20);
        while (src.Dropped < 5 && DateTime.UtcNow < until) await Task.Delay(20);
        Assert.True(src.Dropped >= 5, "it waited for the reader");

        // What is queued is the newest few frames, and each is a JPEG of the mode's size with the planet where it says.
        int read = 0;
        while (src.Frames.TryRead(out var f))
            using (f)
            {
                read++;
                Assert.Equal((320, 240, 3), JpegDecoder.ReadSize(f.Data));
                var truth = src.TruthOf(f.Seq);
                Assert.InRange(truth.X, 140, 180);
                Assert.True(truth.BlurPx > 0);
            }
        Assert.InRange(read, 1, VideoSourceBase.QueueDepth + 1);
        await src.StopAsync();
        Assert.Null(src.Mode);
    }

    [Fact]
    public void Planet_sizes_are_right()
    {
        // Jupiter at opposition on 2027 Feb 10 is about 45.5″ across; Saturn's globe in autumn 2026 about 19″.
        Assert.InRange(SolarSystem.ApparentDiameterArcsec(SolarSystemBody.Jupiter, new DateTime(2027, 2, 10, 0, 0, 0, DateTimeKind.Utc)), 44.5, 46.5);
        Assert.InRange(SolarSystem.ApparentDiameterArcsec(SolarSystemBody.Saturn, new DateTime(2026, 10, 4, 0, 0, 0, DateTimeKind.Utc)), 18.5, 20);
    }
}
