namespace OpenGoTo.Core.Imaging;

/// <summary>How a stack is going.</summary>
public sealed record StackStats(int Frames, int Rejected, double TotalExposureSec, int Stars, double? FwhmPx);

/// <summary>
/// The running average of the aligned frames, per pixel (Welford's mean and variance). From the fifth frame
/// on, a pixel's sample far from its mean so far (a satellite, a plane, a cosmic ray) is left out.
/// </summary>
public sealed class LiveStack
{
    public const int RejectFrom = 5;

    private readonly object _gate = new();
    private float[][]? _mean, _m2;
    private ushort[]? _count;
    private int _w, _h, _channels;

    public bool RejectOutliers { get; set; } = true;

    /// <summary>How many noise levels from the mean a sample may be before it is left out.</summary>
    public double Kappa { get; set; } = 4;

    public int Frames { get; private set; }
    public int RejectedFrames { get; private set; }
    public long RejectedSamples { get; private set; }
    public double TotalExposureSec { get; private set; }
    public int Stars { get; private set; }
    public double? FwhmPx { get; private set; }
    public int W => _w;
    public int H => _h;

    public StackStats Stats
    {
        get { lock (_gate) return new StackStats(Frames, RejectedFrames, TotalExposureSec, Stars, FwhmPx); }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _mean = _m2 = null;
            _count = null;
            Frames = RejectedFrames = Stars = 0;
            RejectedSamples = 0;
            TotalExposureSec = 0;
            FwhmPx = null;
        }
    }

    /// <summary>A frame that couldn't be aligned: counted, not added.</summary>
    public void CountRejected()
    {
        lock (_gate) RejectedFrames++;
    }

    /// <summary>Adds an aligned frame; <paramref name="coverage"/> (0 or 1 per pixel) says which pixels it covers, all when null.</summary>
    public void Add(RgbImage frame, float[]? coverage, double exposureSec, int stars, double? fwhmPx)
    {
        lock (_gate)
        {
            if (_mean is null || frame.W != _w || frame.H != _h || frame.Channels != _channels)
            {
                _w = frame.W;
                _h = frame.H;
                _channels = frame.Channels;
                _mean = new float[_channels][];
                _m2 = new float[_channels][];
                for (int c = 0; c < _channels; c++)
                {
                    _mean[c] = new float[_w * _h];
                    _m2[c] = new float[_w * _h];
                }
                _count = new ushort[_w * _h];
                Frames = 0;
            }
            int n = _w * _h;
            bool reject = RejectOutliers && Frames >= RejectFrom - 1;
            float kappa2 = (float)(Kappa * Kappa);
            // A pixel's variance from a handful of frames is itself noisy: never judge against less than the
            // frame's own noise, so steady sky pixels don't reject their ordinary noise.
            var floors = new float[_channels];
            for (int c = 0; c < _channels; c++)
            {
                double sigma = HotPixels.NoiseOfDifferences(frame.Planes[c], _w, _h, 1);
                floors[c] = (float)(sigma * sigma);
            }
            long rejected = 0;
            for (int i = 0; i < n; i++)
            {
                if (coverage is not null && coverage[i] <= 0) continue;
                int k = _count![i];
                if (reject && k >= RejectFrom - 1)
                {
                    bool outlier = false;
                    for (int c = 0; c < _channels; c++)
                    {
                        float var = _m2![c][i] / (k - 1);
                        float d = frame.Planes[c][i] - _mean[c][i];
                        if (d * d > kappa2 * Math.Max(var, floors[c])) { outlier = true; break; }
                    }
                    if (outlier) { rejected++; continue; }
                }
                k++;
                _count[i] = (ushort)Math.Min(k, ushort.MaxValue);
                for (int c = 0; c < _channels; c++)
                {
                    float x = frame.Planes[c][i];
                    float m = _mean[c][i];
                    float d = x - m;
                    m += d / k;
                    _mean[c][i] = m;
                    _m2![c][i] += d * (x - m);
                }
            }
            RejectedSamples += rejected;
            Frames++;
            TotalExposureSec += exposureSec;
            Stars = stars;
            FwhmPx = fwhmPx;
        }
    }

    /// <summary>The stack so far (a copy), and how many frames each pixel holds; null before the first frame.</summary>
    public (RgbImage Image, ushort[] Count)? Snapshot()
    {
        lock (_gate)
        {
            if (_mean is null) return null;
            return (new RgbImage(_w, _h, _mean.Select(p => (float[])p.Clone()).ToArray()), (ushort[])_count!.Clone());
        }
    }
}
