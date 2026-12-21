using System.Buffers;
using System.Globalization;
using System.Threading.Channels;
using OpenGoTo.Core.Imaging;

namespace OpenGoTo.Core.Camera.Video;

/// <summary>How a USB video camera sends its frames.</summary>
public enum VideoFormat
{
    /// <summary>Each frame a JPEG (motion JPEG).</summary>
    Mjpg,
    /// <summary>Uncompressed 4:2:2: Y0 U Y1 V for each pair of pixels.</summary>
    Yuy2,
    /// <summary>Uncompressed 4:2:0: a Y plane, then U and V interleaved at half resolution.</summary>
    Nv12,
    /// <summary>A mono astronomy camera's 8-bit pixels, one byte each.</summary>
    Mono8,
    /// <summary>A colour astronomy camera's raw 8-bit pixels behind its Bayer filter, the top-left cell R G / G B.</summary>
    Rggb8,
    /// <summary>Raw 8-bit Bayer, the top-left cell B G / G R.</summary>
    Bggr8,
    /// <summary>Raw 8-bit Bayer, the top-left cell G R / B G.</summary>
    Grbg8,
    /// <summary>Raw 8-bit Bayer, the top-left cell G B / R G.</summary>
    Gbrg8,
}

/// <summary>What the formats are.</summary>
public static class VideoFormats
{
    /// <summary>The Bayer pattern of a raw colour format; null for the others.</summary>
    public static BayerPattern? Bayer(this VideoFormat f) => f switch
    {
        VideoFormat.Rggb8 => BayerPattern.RGGB,
        VideoFormat.Bggr8 => BayerPattern.BGGR,
        VideoFormat.Grbg8 => BayerPattern.GRBG,
        VideoFormat.Gbrg8 => BayerPattern.GBRG,
        _ => null,
    };

    /// <summary>The raw 8-bit format for a sensor with this Bayer pattern.</summary>
    public static VideoFormat Raw8(BayerPattern p) => p switch
    {
        BayerPattern.RGGB => VideoFormat.Rggb8,
        BayerPattern.BGGR => VideoFormat.Bggr8,
        BayerPattern.GRBG => VideoFormat.Grbg8,
        _ => VideoFormat.Gbrg8,
    };

    /// <summary>The name shown in the list of modes: RAW8 for every Bayer pattern.</summary>
    public static string Label(this VideoFormat f) => f.Bayer() is null ? f.ToString().ToUpperInvariant() : "RAW8";
}

/// <summary>A size, format and frame rate the camera offers.</summary>
public sealed record VideoMode(int W, int H, VideoFormat Format, double Fps)
{
    public string Text => string.Create(CultureInfo.InvariantCulture, $"{W}×{H} {Format.Label()} {Fps:0.#} fps");

    /// <summary>How the mode is saved in the settings, e.g. "1920x1080-Mjpg-60".</summary>
    public string Key => string.Create(CultureInfo.InvariantCulture, $"{W}x{H}-{Format}-{Fps:0.###}");

    /// <summary>The mode in <paramref name="modes"/> saved as <paramref name="key"/>, or null.</summary>
    public static VideoMode? Find(IEnumerable<VideoMode> modes, string? key) => modes.FirstOrDefault(m => m.Key == key);
}

/// <summary>What can be set on the camera, and over what range.</summary>
public sealed record VideoControls(
    double ExposureMinMs, double ExposureMaxMs, bool HasExposure, int GainMin, int GainMax, int GainDefault, bool HasGain);

/// <summary>A device that can be opened, e.g. a USB camera.</summary>
/// <param name="Id">A stable id (survives replugging into another port where the system allows).</param>
public sealed record VideoDeviceInfo(string Id, string Name);

/// <summary>One frame, its bytes lent from a pool: dispose it when done.</summary>
public sealed class VideoFrame : IDisposable
{
    private byte[]? _buffer;

    public VideoFrame(byte[] pooled, int length, VideoFormat format, int w, int h, long seq, DateTime utc)
    {
        _buffer = pooled;
        Length = length;
        Format = format;
        W = w;
        H = h;
        Seq = seq;
        Utc = utc;
    }

    public int Length { get; }
    public VideoFormat Format { get; }
    public int W { get; }
    public int H { get; }

    /// <summary>The frame's number since the stream started (gaps are frames the camera or the source dropped).</summary>
    public long Seq { get; }
    public DateTime Utc { get; }

    public ReadOnlySpan<byte> Data => _buffer is null ? throw new ObjectDisposedException(nameof(VideoFrame)) : _buffer.AsSpan(0, Length);

    /// <summary>A copy of the bytes, kept after the frame is disposed.</summary>
    public byte[] ToArray() => Data.ToArray();

    public void Dispose()
    {
        var b = Interlocked.Exchange(ref _buffer, null);
        if (b is not null) ArrayPool<byte>.Shared.Return(b);
    }
}

/// <summary>A camera that streams video: a USB (UVC) camera, a ZWO camera, or the simulator.</summary>
public interface IVideoSource : IAsyncDisposable
{
    string Description { get; }

    /// <summary>The modes it offers (known once opened).</summary>
    IReadOnlyList<VideoMode> Modes { get; }

    /// <summary>Exposure and gain ranges (known once opened).</summary>
    VideoControls Controls { get; }

    /// <summary>The mode it streams in, or null when stopped.</summary>
    VideoMode? Mode { get; }

    Task OpenAsync(CancellationToken ct);

    /// <summary>Starts streaming. Auto exposure, auto gain and auto white balance are turned off where the camera allows.</summary>
    Task StartAsync(VideoMode mode, CancellationToken ct);

    Task StopAsync();

    /// <summary>Sets the exposure (ms); returns what the camera actually uses.</summary>
    double SetExposure(double ms);

    /// <summary>Sets the gain; returns what the camera actually uses.</summary>
    int SetGain(int gain);

    /// <summary>The frames, newest last. The source never waits for its reader: when the reader falls behind, the oldest frames are dropped.</summary>
    ChannelReader<VideoFrame> Frames { get; }

    /// <summary>Frames dropped because the reader fell behind.</summary>
    long Dropped { get; }

    /// <summary>The size of a picture pixel on the sensor (µm), when the camera says (known once opened); null otherwise.</summary>
    double? PixelSizeUm => null;

    event EventHandler<Exception>? ConnectionLost;
}

/// <summary>The frame queue every video source shares: a few frames deep, dropping (and counting) the oldest when full.</summary>
public abstract class VideoSourceBase : IVideoSource
{
    public const int QueueDepth = 3;

    private readonly Channel<VideoFrame> _frames;
    private long _dropped, _seq;

    protected VideoSourceBase()
    {
        _frames = Channel.CreateBounded<VideoFrame>(
            new BoundedChannelOptions(QueueDepth) { FullMode = BoundedChannelFullMode.DropOldest, SingleWriter = true },
            dropped =>
            {
                dropped.Dispose();
                Interlocked.Increment(ref _dropped);
            });
    }

    public abstract string Description { get; }
    public IReadOnlyList<VideoMode> Modes { get; protected set; } = [];
    public VideoControls Controls { get; protected set; } = new(1, 1000, false, 0, 0, 0, false);
    public VideoMode? Mode { get; protected set; }
    public ChannelReader<VideoFrame> Frames => _frames.Reader;
    public long Dropped => Interlocked.Read(ref _dropped);
    public virtual double? PixelSizeUm => null;
    public event EventHandler<Exception>? ConnectionLost;

    public abstract Task OpenAsync(CancellationToken ct);
    public abstract Task StartAsync(VideoMode mode, CancellationToken ct);
    public abstract Task StopAsync();
    public abstract double SetExposure(double ms);
    public abstract int SetGain(int gain);

    /// <summary>Starts the frame numbers again (a new stream).</summary>
    protected void ResetSequence() => Interlocked.Exchange(ref _seq, 0);

    /// <summary>Queues a frame made of a copy of <paramref name="data"/>; returns its number.</summary>
    protected long Publish(ReadOnlySpan<byte> data, VideoFormat format, int w, int h, DateTime utc)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(Math.Max(1, data.Length));
        data.CopyTo(buffer);
        long seq = Interlocked.Increment(ref _seq);
        var frame = new VideoFrame(buffer, data.Length, format, w, h, seq, utc);
        if (!_frames.Writer.TryWrite(frame)) frame.Dispose(); // completed: the source is closing
        return seq;
    }

    protected void OnConnectionLost(Exception e) => ConnectionLost?.Invoke(this, e);

    public virtual async ValueTask DisposeAsync()
    {
        try { await StopAsync(); } catch (Exception) { }
        _frames.Writer.TryComplete();
        while (_frames.Reader.TryRead(out var f)) f.Dispose();
        GC.SuppressFinalize(this);
    }
}
