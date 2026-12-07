namespace OpenGoTo.Core.Imaging.Planetary;

/// <summary>A frame kept for stacking: the box around the planet, and how sharp it was.</summary>
public sealed record GradedFrame(double Score, BytePicture Crop, long Seq, DateTime Utc);

/// <summary>
/// The sharpest frames seen so far, at most <see cref="Capacity"/> of them: a min-heap, so a recording
/// never has to be held in memory, only the frames worth keeping.
/// </summary>
public sealed class BestFrames
{
    private readonly PriorityQueue<GradedFrame, double> _heap = new();
    private readonly object _gate = new();

    public BestFrames(int capacity)
    {
        Capacity = Math.Max(1, capacity);
    }

    public int Capacity { get; }
    public int Offered { get; private set; }

    public int Count
    {
        get { lock (_gate) return _heap.Count; }
    }

    /// <summary>How many frames to keep: the share asked for of those expected, within the memory budget.</summary>
    public static int CapacityFor(int expectedFrames, double keepPercent, long budgetBytes, int bytesPerFrame) =>
        (int)Math.Clamp(Math.Min(Math.Ceiling(expectedFrames * keepPercent / 100), budgetBytes / Math.Max(1, bytesPerFrame)), 1, 100_000);

    /// <summary>Would a frame of this score be kept? (So a frame that wouldn't needn't be decoded in colour.)</summary>
    public bool WouldKeep(double score)
    {
        lock (_gate) return _heap.Count < Capacity || _heap.TryPeek(out _, out double worst) && score > worst;
    }

    /// <summary>Keeps the frame if it is among the best so far; returns whether it was kept.</summary>
    public bool Offer(GradedFrame frame)
    {
        lock (_gate)
        {
            Offered++;
            if (_heap.Count < Capacity)
            {
                _heap.Enqueue(frame, frame.Score);
                return true;
            }
            if (!_heap.TryPeek(out _, out double worst) || frame.Score <= worst) return false;
            _heap.DequeueEnqueue(frame, frame.Score);
            return true;
        }
    }

    /// <summary>The frames kept, sharpest first.</summary>
    public List<GradedFrame> Sharpest()
    {
        lock (_gate) return _heap.UnorderedItems.Select(e => e.Element).OrderByDescending(f => f.Score).ToList();
    }

    /// <summary>The bytes the kept frames hold.</summary>
    public long Bytes
    {
        get { lock (_gate) return _heap.UnorderedItems.Sum(e => (long)e.Element.Crop.Pixels.Length); }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _heap.Clear();
            Offered = 0;
        }
    }
}
