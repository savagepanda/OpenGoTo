using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using static OpenGoTo.Core.Camera.Video.V4l2Native;

namespace OpenGoTo.Core.Camera.Video;

/// <summary>A USB video camera on Linux, read through V4L2 with memory-mapped buffers on a thread of its own.</summary>
[SupportedOSPlatform("linux")]
public sealed class V4l2Source : VideoSourceBase
{
    private const int BufferCount = 4;

    private readonly string _path;
    private readonly object _gate = new();
    private int _fd = -1;
    private string _name;
    private (nint Ptr, nuint Length)[] _buffers = [];
    private Thread? _thread;
    private volatile bool _stop;
    private bool _hasExposure, _hasGain;

    /// <param name="path">The device, e.g. /dev/v4l/by-id/usb-…-video-index0 or /dev/video0.</param>
    public V4l2Source(string path, string? name = null)
    {
        _path = path;
        _name = name ?? path;
    }

    public override string Description => _name;

    public override unsafe Task OpenAsync(CancellationToken ct)
    {
        if (_fd >= 0) return Task.CompletedTask;
        int fd = Open(_path, O_RDWR | O_NONBLOCK);
        if (fd < 0) throw OpenError(_path, Marshal.GetLastPInvokeError());
        try
        {
            var cap = default(Capability);
            Check(Call(fd, VIDIOC_QUERYCAP, ref cap), "read what the device is");
            uint caps = (cap.Capabilities & CapDeviceCaps) != 0 ? cap.DeviceCaps : cap.Capabilities;
            if ((caps & CapVideoCapture) == 0 || (caps & CapStreaming) == 0)
                throw new InvalidOperationException($"{_path} doesn't stream video (it may be the camera's second, metadata device).");
            _name = Text(cap.Card, 32);
            _fd = fd;
            Modes = ListModes(fd);
            if (Modes.Count == 0) throw new InvalidOperationException($"{_name} offers no MJPG, YUYV or NV12 modes.");
            Controls = ReadControls(fd);
        }
        catch
        {
            _fd = -1;
            Close(fd);
            throw;
        }
        return Task.CompletedTask;
    }

    /// <summary>The camera's modes in the formats OpenGoTo decodes, largest first.</summary>
    private static List<VideoMode> ListModes(int fd)
    {
        var modes = new List<VideoMode>();
        for (uint i = 0; ; i++)
        {
            var fmt = new FmtDesc { Index = i, Type = BufTypeVideoCapture };
            if (Call(fd, VIDIOC_ENUM_FMT, ref fmt) != 0) break;
            VideoFormat? format = fmt.PixelFormat == PixMjpg ? VideoFormat.Mjpg
                : fmt.PixelFormat == PixYuyv ? VideoFormat.Yuy2
                : fmt.PixelFormat == PixNv12 ? VideoFormat.Nv12 : null;
            if (format is null) continue;
            for (uint s = 0; ; s++)
            {
                var size = new FrmSizeEnum { Index = s, PixelFormat = fmt.PixelFormat };
                if (Call(fd, VIDIOC_ENUM_FRAMESIZES, ref size) != 0) break;
                // Stepwise sizes: offer the largest.
                (uint w, uint h) = size.Type == FrmSizeDiscrete ? (size.Width, size.Height) : (size.Height, size.StepMaxHeight);
                for (uint r = 0; ; r++)
                {
                    var ival = new FrmIvalEnum { Index = r, PixelFormat = fmt.PixelFormat, Width = w, Height = h };
                    if (Call(fd, VIDIOC_ENUM_FRAMEINTERVALS, ref ival) != 0) break;
                    if (ival.Discrete.Numerator > 0)
                        modes.Add(new VideoMode((int)w, (int)h, format.Value, Math.Round((double)ival.Discrete.Denominator / ival.Discrete.Numerator, 3)));
                    if (ival.Type != FrmIvalDiscrete) break;
                }
                if (size.Type != FrmSizeDiscrete) break;
            }
        }
        return modes.Distinct().OrderByDescending(m => m.W * m.H).ThenBy(m => m.Format).ThenByDescending(m => m.Fps).ToList();
    }

    private VideoControls ReadControls(int fd)
    {
        var exp = Query(fd, CidExposureAbsolute);
        var gain = Query(fd, CidGain);
        _hasExposure = exp is not null;
        _hasGain = gain is not null;
        return new VideoControls(
            exp is { } e ? Math.Max(0.1, e.Minimum / 10.0) : 1, exp is { } e2 ? e2.Maximum / 10.0 : 1000, _hasExposure,
            gain?.Minimum ?? 0, gain?.Maximum ?? 0, gain?.DefaultValue ?? 0, _hasGain);
    }

    private static QueryCtrl? Query(int fd, uint id)
    {
        var q = new QueryCtrl { Id = id };
        return Call(fd, VIDIOC_QUERYCTRL, ref q) == 0 && (q.Flags & CtrlFlagDisabled) == 0 ? q : null;
    }

    public override Task StartAsync(VideoMode mode, CancellationToken ct)
    {
        if (_fd < 0) throw new InvalidOperationException("The camera isn't open.");
        StopCore();
        lock (_gate)
        {
            var fmt = new Format { Type = BufTypeVideoCapture };
            fmt.Pix.Width = (uint)mode.W;
            fmt.Pix.Height = (uint)mode.H;
            fmt.Pix.PixelFormat = mode.Format switch { VideoFormat.Mjpg => PixMjpg, VideoFormat.Yuy2 => PixYuyv, _ => PixNv12 };
            fmt.Pix.Field = FieldNone;
            Check(Call(_fd, VIDIOC_S_FMT, ref fmt), "set the video mode");
            if (fmt.Pix.Width != mode.W || fmt.Pix.Height != mode.H)
                throw new InvalidOperationException($"The camera chose {fmt.Pix.Width}×{fmt.Pix.Height} instead of {mode.W}×{mode.H}.");

            var parm = new StreamParm { Type = BufTypeVideoCapture };
            parm.TimePerFrame = new Fract { Numerator = 1000, Denominator = (uint)Math.Round(mode.Fps * 1000) };
            Call(_fd, VIDIOC_S_PARM, ref parm); // not every camera lets the rate be set: it then keeps its own

            // Manual everything, so brightness doesn't change from frame to frame (that would spoil the grading).
            SetCtrl(CidExposureAuto, ExposureManual);
            SetCtrl(CidExposureAutoPriority, 0);
            SetCtrl(CidAutoGain, 0);
            SetCtrl(CidAutoWhiteBalance, 0);

            var req = new RequestBuffers { Count = BufferCount, Type = BufTypeVideoCapture, Memory = MemoryMmap };
            Check(Call(_fd, VIDIOC_REQBUFS, ref req), "set up the frame buffers");
            if (req.Count < 2) throw new InvalidOperationException("The camera gave too few frame buffers.");
            _buffers = new (nint, nuint)[req.Count];
            for (uint i = 0; i < req.Count; i++)
            {
                var b = new V4l2Native.Buffer { Index = i, Type = BufTypeVideoCapture, Memory = MemoryMmap };
                Check(Call(_fd, VIDIOC_QUERYBUF, ref b), "find a frame buffer");
                nint p = Mmap(0, b.Length, PROT_READ | PROT_WRITE, MAP_SHARED, _fd, b.Offset);
                if (p == -1) throw new IOException($"Couldn't map a frame buffer (errno {Marshal.GetLastPInvokeError()}).");
                _buffers[i] = (p, b.Length);
                Check(Call(_fd, VIDIOC_QBUF, ref b), "queue a frame buffer");
            }
            int type = (int)BufTypeVideoCapture;
            Check(Call(_fd, VIDIOC_STREAMON, ref type), "start the video");
            Mode = mode;
            ResetSequence();
            _stop = false;
            var w = mode.W;
            var h = mode.H;
            var format = mode.Format;
            _thread = new Thread(() => ReadLoop(format, w, h)) { IsBackground = true, Name = "V4L2 capture" };
            _thread.Start();
        }
        return Task.CompletedTask;
    }

    private unsafe void ReadLoop(VideoFormat format, int w, int h)
    {
        var pfd = new PollFd { Fd = _fd, Events = POLLIN };
        while (!_stop)
        {
            int r = Poll(&pfd, 1, 200);
            if (r < 0)
            {
                int e = Marshal.GetLastPInvokeError();
                if (e == EINTR) continue;
                Lost(e);
                return;
            }
            if (r == 0 || _stop) continue;
            var b = new V4l2Native.Buffer { Type = BufTypeVideoCapture, Memory = MemoryMmap };
            int err = Call(_fd, VIDIOC_DQBUF, ref b);
            if (err == EAGAIN) continue;
            if (err != 0)
            {
                Lost(err);
                return;
            }
            var (ptr, length) = _buffers[b.Index];
            int used = (int)Math.Min(b.BytesUsed, length);
            // A frame flagged as an error (bit 6) is a torn transfer: skip it.
            if (used > 0 && (b.Flags & 0x40) == 0) Publish(new ReadOnlySpan<byte>((void*)ptr, used), format, w, h, DateTime.UtcNow);
            err = Call(_fd, VIDIOC_QBUF, ref b);
            if (err != 0)
            {
                Lost(err);
                return;
            }
        }
    }

    private void Lost(int errno)
    {
        if (_stop) return;
        OnConnectionLost(new IOException(errno == ENODEV ? "The camera was unplugged." : $"The camera stopped sending video (errno {errno})."));
    }

    public override Task StopAsync()
    {
        StopCore();
        return Task.CompletedTask;
    }

    private void StopCore()
    {
        Thread? t;
        lock (_gate)
        {
            t = _thread;
            _thread = null;
            _stop = true;
        }
        t?.Join(2000);
        lock (_gate)
        {
            if (_fd >= 0 && _buffers.Length > 0)
            {
                int type = (int)BufTypeVideoCapture;
                Call(_fd, VIDIOC_STREAMOFF, ref type);
            }
            foreach (var (p, len) in _buffers) Munmap(p, len);
            if (_fd >= 0 && _buffers.Length > 0)
            {
                var req = new RequestBuffers { Count = 0, Type = BufTypeVideoCapture, Memory = MemoryMmap };
                Call(_fd, VIDIOC_REQBUFS, ref req);
            }
            _buffers = [];
            Mode = null;
        }
    }

    public override double SetExposure(double ms)
    {
        if (!_hasExposure) return ms;
        int units = (int)Math.Clamp(Math.Round(ms * 10), Controls.ExposureMinMs * 10, Controls.ExposureMaxMs * 10);
        lock (_gate)
        {
            SetCtrl(CidExposureAuto, ExposureManual);
            SetCtrl(CidExposureAbsolute, units);
            return (GetCtrl(CidExposureAbsolute) ?? units) / 10.0;
        }
    }

    public override int SetGain(int gain)
    {
        if (!_hasGain) return gain;
        lock (_gate)
        {
            SetCtrl(CidGain, Math.Clamp(gain, Controls.GainMin, Controls.GainMax));
            return GetCtrl(CidGain) ?? gain;
        }
    }

    private void SetCtrl(uint id, int value)
    {
        if (_fd < 0) return;
        var c = new Control { Id = id, Value = value };
        Call(_fd, VIDIOC_S_CTRL, ref c); // a control the camera lacks is left alone
    }

    private int? GetCtrl(uint id)
    {
        var c = new Control { Id = id };
        return _fd >= 0 && Call(_fd, VIDIOC_G_CTRL, ref c) == 0 ? c.Value : null;
    }

    private void Check(int errno, string what)
    {
        if (errno == 0) return;
        throw errno switch
        {
            EBUSY => new IOException($"Couldn't {what}: the camera is in use by another program."),
            ENODEV => new IOException($"Couldn't {what}: the camera was unplugged."),
            _ => new IOException($"Couldn't {what} (errno {errno})."),
        };
    }

    internal static Exception OpenError(string path, int errno) => errno switch
    {
        EACCES => new UnauthorizedAccessException(
            $"No permission to open {path}. Add the user running OpenGoTo to the video group " +
            "(sudo usermod -aG video <user>), then log in again or restart the service."),
        EBUSY => new IOException($"{path} is in use by another program."),
        ENOENT or ENODEV => new IOException($"{path} isn't there: is the camera plugged in?"),
        _ => new IOException($"Couldn't open {path} (errno {errno})."),
    };

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        lock (_gate)
        {
            if (_fd >= 0) Close(_fd);
            _fd = -1;
        }
    }

    /// <summary>The video capture devices, by their stable /dev/v4l/by-id names where there are any.</summary>
    public static unsafe List<VideoDeviceInfo> List()
    {
        var byId = new Dictionary<string, string>(); // /dev/videoN → its by-id link
        const string idDir = "/dev/v4l/by-id";
        if (Directory.Exists(idDir))
            foreach (var link in Directory.EnumerateFileSystemEntries(idDir))
            {
                var target = new FileInfo(link).ResolveLinkTarget(returnFinalTarget: true)?.FullName;
                if (target is not null) byId.TryAdd(target, link);
            }
        var list = new List<VideoDeviceInfo>();
        foreach (var dev in Directory.EnumerateFiles("/dev", "video*").OrderBy(d => d.Length).ThenBy(d => d, StringComparer.Ordinal))
        {
            string name = ReadName(dev) ?? Path.GetFileName(dev);
            int fd = Open(dev, O_RDWR | O_NONBLOCK);
            if (fd >= 0)
            {
                try
                {
                    var cap = default(Capability);
                    if (Call(fd, VIDIOC_QUERYCAP, ref cap) != 0) continue;
                    uint caps = (cap.Capabilities & CapDeviceCaps) != 0 ? cap.DeviceCaps : cap.Capabilities;
                    if ((caps & CapVideoCapture) == 0) continue; // a camera's metadata node, or an output
                    name = Text(cap.Card, 32);
                }
                finally
                {
                    Close(fd);
                }
            }
            else if (Marshal.GetLastPInvokeError() == EACCES) name += " (no permission: add the user to the video group)";
            list.Add(new VideoDeviceInfo(byId.GetValueOrDefault(dev, dev), name));
        }
        return list;
    }

    private static string? ReadName(string dev)
    {
        try
        {
            return File.ReadAllText($"/sys/class/video4linux/{Path.GetFileName(dev)}/name").Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
