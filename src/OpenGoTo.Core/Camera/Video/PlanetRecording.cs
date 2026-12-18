using OpenGoTo.Core.Imaging;
using OpenGoTo.Core.Imaging.Planetary;

namespace OpenGoTo.Core.Camera.Video;

/// <summary>What the live view shows of the planet: where it is, how bright, how big.</summary>
/// <param name="PeakPercent">The brightest pixel (any colour) on the planet, 0..100: aim for 60–80.</param>
/// <param name="DiameterPx">The diameter of a disc of the same area, in frame pixels.</param>
public sealed record PlanetLook(Disc Disc, double PeakPercent, double DiameterPx);

/// <summary>Pictures from a video frame, whatever its format: a thumbnail, a box of it, a JPEG.</summary>
public static class FramePictures
{
    /// <summary>A 1/8-scale grey picture: enough to find the planet in a 4K frame cheaply.</summary>
    public static BytePicture Thumbnail(VideoFrame f) => f.Format switch
    {
        VideoFormat.Mjpg => JpegDecoder.Thumbnail(f.Data),
        VideoFormat.Yuy2 => VideoPixels.LumaThumbnail(f.Data, f.W, f.H, yuy2: true),
        VideoFormat.Nv12 => VideoPixels.LumaThumbnail(f.Data, f.W, f.H, yuy2: false),
        _ => VideoPixels.RawThumbnail(f.Data, f.W, f.H),
    };

    /// <summary>The box <paramref name="rect"/> of the frame in RGB (cut to fit the frame).</summary>
    public static BytePicture Region(VideoFrame f, PixelRect? rect) => f.Format switch
    {
        VideoFormat.Mjpg => JpegDecoder.DecodeRegion(f.Data, rect),
        VideoFormat.Yuy2 => VideoPixels.Yuy2ToRgb(f.Data, f.W, f.H, rect),
        VideoFormat.Nv12 => VideoPixels.Nv12ToRgb(f.Data, f.W, f.H, rect),
        VideoFormat.Mono8 => VideoPixels.MonoToRgb(f.Data, f.W, f.H, rect),
        _ => VideoPixels.BayerToRgb(f.Data, f.W, f.H, f.Format.Bayer()!.Value, rect),
    };

    /// <summary>The frame (or a box of it) as a JPEG: an MJPG frame as it came, when whole.</summary>
    public static byte[] Jpeg(VideoFrame f, PixelRect? rect = null, int quality = 80, PictureTurn turn = default)
    {
        if (f.Format == VideoFormat.Mjpg && rect is null && turn.IsNone) return f.ToArray();
        var pic = turn.Apply(Region(f, rect));
        return JpegEncoder.Encode(pic.Pixels, pic.W, pic.H, pic.Channels, quality);
    }

    /// <summary>The planet, roughly (from the thumbnail), in frame pixels; null when there is none.</summary>
    public static Disc? FindDisc(VideoFrame f)
    {
        var t = Thumbnail(f);
        return DiscFinder.Find(t.Grey(), t.W, t.H, 8);
    }

    /// <summary>The planet measured on a box of the frame at full resolution; null when there is none.</summary>
    public static PlanetLook? Look(VideoFrame f)
    {
        if (FindDisc(f) is not { } coarse) return null;
        int size = (int)Math.Clamp(Math.Max(coarse.BoxW, coarse.BoxH) * 1.4 + 16, 32, Math.Max(f.W, f.H));
        var rect = PixelRect.Around(coarse.X, coarse.Y, size).ClampTo(f.W, f.H);
        var pic = Region(f, rect);
        byte peak = 0;
        foreach (var b in pic.Pixels) if (b > peak) peak = b;
        var grey = pic.Grey();
        if (DiscFinder.Find(grey, pic.W, pic.H) is not { } fine)
            return new PlanetLook(coarse, peak / 2.55, coarse.Radius * 2);
        var disc = fine with { X = fine.X + rect.X, Y = fine.Y + rect.Y, TouchesEdge = coarse.TouchesEdge };
        return new PlanetLook(disc, peak / 2.55, EdgeDiameter(grey, pic.W, pic.H, fine.Peak));
    }

    /// <summary>
    /// The diameter of a disc with the planet's area, counted down to a fifth of its brightness: a planet's
    /// limb is darker than its middle, so half-brightness (what finding it uses) cuts it short.
    /// </summary>
    private static double EdgeDiameter(float[] grey, int w, int h, double peak)
    {
        double sky = 0;
        int n = 0;
        for (int x = 0; x < w; x++) { sky += grey[x] + grey[(h - 1) * w + x]; n += 2; }
        for (int y = 1; y < h - 1; y++) { sky += grey[y * w] + grey[y * w + w - 1]; n += 2; }
        sky /= n;
        double level = sky + 0.2 * (peak - sky);
        int area = 0;
        foreach (var v in grey) if (v > level) area++;
        return 2 * Math.Sqrt(area / Math.PI);
    }
}

/// <summary>
/// A recording in progress: each frame's planet is found, a box of a fixed size is cut around it, graded, and
/// kept if it is among the sharpest; the box can also be written to a SER file as it comes.
/// </summary>
public sealed class PlanetRecording : IDisposable
{
    private readonly SerWriter? _ser;
    private volatile bool _cancelled;

    /// <param name="clip">Where to write the boxes as SER, or null not to.</param>
    public PlanetRecording(int cropSize, int capacity, double clipSec, int epoch, Stream? clip = null, string? clipPath = null)
    {
        CropSize = cropSize;
        Best = new BestFrames(capacity);
        ClipSec = clipSec;
        Epoch = epoch;
        ClipPath = clipPath;
        if (clip is not null) _ser = new SerWriter(clip, cropSize, cropSize, 3, instrument: "OpenGoTo");
    }

    public int CropSize { get; }
    public BestFrames Best { get; }
    public double ClipSec { get; }

    /// <summary>The slew epoch it began in: a GoTo since means it was aimed somewhere else.</summary>
    public int Epoch { get; }
    public string? ClipPath { get; }

    /// <summary>When the first frame came (UTC); null before.</summary>
    public DateTime? StartUtc { get; private set; }
    public DateTime? LastUtc { get; private set; }
    public int Graded { get; private set; }

    /// <summary>Frames with no planet, or with it too near the edge for the box.</summary>
    public int Skipped { get; private set; }

    /// <summary>Where the planet was in the last frame graded.</summary>
    public Disc? LastDisc { get; private set; }

    public bool Cancelled => _cancelled;

    /// <summary>Asks the recording to stop; the reader of the frames lets it go.</summary>
    public void Cancel() => _cancelled = true;

    /// <summary>How far along it is, 0..1.</summary>
    public double Progress => StartUtc is { } s && LastUtc is { } l ? Math.Clamp((l - s).TotalSeconds / ClipSec, 0, 1) : 0;

    public bool Done => Progress >= 1;

    /// <summary>The box size for a planet that looks like <paramref name="d"/>: half as big again as it, even, within the frame.</summary>
    public static int CropSizeFor(Disc d, int w, int h)
    {
        double size = Math.Max(d.BoxW, d.BoxH) * 1.5 + 16;
        int max = (int)(Math.Min(w, h) * 0.9);
        return (int)Math.Clamp(Math.Round(size / 2) * 2, Math.Min(64, max), max) & ~1;
    }

    /// <summary>The bytes one recorded frame takes in the SER file.</summary>
    public static long ClipBytesFor(int cropSize, double fps, double clipSec) =>
        SerWriter.SizeFor(cropSize, cropSize, 3, (long)Math.Ceiling(fps * clipSec));

    /// <summary>Grades the frame (when the planet is in it and the box fits); returns whether it was graded.</summary>
    public bool Add(VideoFrame f)
    {
        StartUtc ??= f.Utc;
        LastUtc = f.Utc;
        var disc = FramePictures.FindDisc(f);
        if (disc is null || disc.TouchesEdge) { Skipped++; return false; }
        var rect = PixelRect.Around(disc.X, disc.Y, CropSize);
        if (rect.X < 0 || rect.Y < 0 || rect.Right > f.W || rect.Bottom > f.H) { Skipped++; return false; }
        var crop = FramePictures.Region(f, rect);
        LastDisc = disc;
        Graded++;
        _ser?.Add(crop, f.Utc);
        double score = FrameGrader.Grade(crop.Grey(), crop.W, crop.H);
        Best.Offer(new GradedFrame(score, crop, f.Seq, f.Utc));
        return true;
    }

    /// <summary>The sharpest <paramref name="keepPercent"/>% of the frames graded (of those kept), lined up and averaged.</summary>
    public PlanetStackResult Stack(double keepPercent = 100, CancellationToken ct = default)
    {
        int take = Math.Max(3, (int)Math.Ceiling(Graded * keepPercent / 100));
        return PlanetStacker.Stack(Best.Sharpest().Take(take).Select(g => g.Crop).ToList(), ct);
    }

    /// <summary>Writes the end of the SER file (frame count and times).</summary>
    public void Dispose() => _ser?.Dispose();
}

/// <summary>Turning a planet stack into the picture shown and saved.</summary>
public static class PlanetRender
{
    /// <summary>Sharpened, then scaled so the planet's brightest part sits just under white.</summary>
    public static RgbImage Finished(RgbImage linear, SharpenSettings sharpen)
    {
        var img = WaveletSharpen.Apply(linear, sharpen);
        // The brightest 0.05% may clip: a sharpened edge overshoots.
        var values = new List<float>(img.W * img.H);
        for (int i = 0; i < img.W * img.H; i++)
        {
            float m = 0;
            foreach (var p in img.Planes) m = Math.Max(m, p[i]);
            values.Add(m);
        }
        values.Sort();
        float top = values[Math.Clamp((int)(values.Count * 0.9995), 0, values.Count - 1)];
        float k = top > 0.05f ? 0.97f / top : 1;
        foreach (var p in img.Planes)
            for (int i = 0; i < p.Length; i++) p[i] = Math.Clamp(p[i] * k, 0, 1);
        return img;
    }

    public static byte[] Jpeg(RgbImage img, int quality = 92)
    {
        int n = img.W * img.H, ch = img.Channels;
        var px = new byte[n * ch];
        for (int i = 0; i < n; i++)
            for (int c = 0; c < ch; c++) px[i * ch + c] = (byte)Math.Clamp((int)Math.Round(img.Planes[c][i] * 255), 0, 255);
        return JpegEncoder.Encode(px, img.W, img.H, ch, quality);
    }
}
