using OpenGoTo.Core.Imaging;

namespace OpenGoTo.Core.Camera;

/// <summary>What happened to a frame offered to the stack.</summary>
/// <param name="Added">It went into the stack.</param>
/// <param name="Problem">Why not, for the page; empty when added.</param>
/// <param name="Restarted">The view had changed, so a new stack began with this frame.</param>
public sealed record StackFrameResult(bool Added, string Problem, int Stars, double? FwhmPx, bool Restarted);

/// <summary>
/// The live stack's frame-by-frame work: find the stars, line the frame up with the first one, add it, and
/// turn the stack into a picture (light pollution taken out, stretched, JPEG). Three frames in a row that
/// don't line up mean the view changed (someone moved the telescope from the hand controller): the stack
/// starts again from the next frame.
/// </summary>
public sealed class LiveStackRunner
{
    public const int MinStars = FrameAligner.MinMatches;
    public const int FailuresBeforeRestart = 3;

    private readonly object _gate = new();
    private FrameAligner? _aligner;
    private int _refW, _refH, _failures;
    private (int Frames, bool Gradient, RgbImage Image, ushort[] Count)? _flattened;

    public LiveStack Stack { get; } = new();

    public void Reset()
    {
        lock (_gate)
        {
            _aligner = null;
            _failures = 0;
            _flattened = null;
            Stack.Reset();
        }
    }

    public StackFrameResult Add(RgbImage img, double exposureSec)
    {
        var lum = img.Luminance;
        var bg = new SkyBackground(lum, img.W, img.H);
        var spots = StarSpots.Find(lum, bg);
        int stars = spots.Count(s => !s.Glare);
        double? fwhm = StarSpots.MedianFwhm(lum, bg, spots);
        lock (_gate)
        {
            bool restarted = false;
            if (_aligner is not null && (img.W != _refW || img.H != _refH))
            {
                ResetLocked();
                restarted = true;
            }
            if (_aligner is null) return Start(img, spots, stars, fwhm, exposureSec, restarted);

            var (alignment, problem) = _aligner.Align(spots);
            if (alignment is null)
            {
                Stack.CountRejected();
                if (++_failures < FailuresBeforeRestart)
                    return new StackFrameResult(false, $"Couldn't line this frame up ({problem}).", stars, fwhm, false);
                ResetLocked();
                return Start(img, spots, stars, fwhm, exposureSec, restarted: true);
            }
            _failures = 0;
            var (warped, coverage) = Warp.ToReference(img, alignment, _refW, _refH);
            Stack.Add(warped, coverage, exposureSec, stars, fwhm);
            return new StackFrameResult(true, "", stars, fwhm, restarted);
        }
    }

    private StackFrameResult Start(RgbImage img, List<StarSpot> spots, int stars, double? fwhm, double exposureSec, bool restarted)
    {
        if (stars < MinStars)
            return new StackFrameResult(false,
                $"Only {stars} star{(stars == 1 ? "" : "s")} showed: at least {MinStars} are needed to line frames up. " +
                "Try a longer exposure, more gain, or check the focus.", stars, fwhm, restarted);
        _aligner = new FrameAligner(spots);
        _refW = img.W;
        _refH = img.H;
        _failures = 0;
        Stack.Add(img, null, exposureSec, stars, fwhm);
        return new StackFrameResult(true, "", stars, fwhm, restarted);
    }

    private void ResetLocked()
    {
        _aligner = null;
        _failures = 0;
        _flattened = null;
        Stack.Reset();
    }

    /// <summary>The stack as a picture to look at (JPEG), or null before the first frame.</summary>
    public byte[]? Render(StretchSettings stretch, bool removeGradient, int quality = 85)
    {
        var flat = Flattened(removeGradient);
        if (flat is null) return null;
        var (img, count) = flat.Value;
        var bytes = Stretch.ToBytes(img, stretch, count);
        return JpegEncoder.Encode(bytes, img.W, img.H, img.Channels, quality);
    }

    /// <summary>The stack with the light-pollution glow taken out (when asked), kept until the next frame.</summary>
    private (RgbImage Image, ushort[] Count)? Flattened(bool removeGradient)
    {
        int frames;
        lock (_gate)
        {
            frames = Stack.Frames;
            if (_flattened is { } held && held.Frames == frames && held.Gradient == removeGradient) return (held.Image, held.Count);
        }
        if (Stack.Snapshot() is not { } snap) return null;
        var image = removeGradient ? GradientRemoval.Apply(snap.Image, 2, snap.Count) : snap.Image;
        lock (_gate) _flattened = (frames, removeGradient, image, snap.Count);
        return (image, snap.Count);
    }

    /// <summary>The linear stack as FITS (for Siril and the like), or null before the first frame.</summary>
    public byte[]? Fits(IEnumerable<(string, object, string)> cards) =>
        Stack.Snapshot() is { } snap ? FitsFile.Write(snap.Image, cards) : null;
}
