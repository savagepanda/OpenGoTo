using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OpenGoTo.Core.Camera.Video;

/// <summary>
/// A USB video camera on Windows, read through Media Foundation's source reader on a thread of its own.
/// It asks for the camera's own (native) formats, so MJPG arrives still compressed.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MediaFoundationSource : VideoSourceBase
{
    private readonly string _link;
    private readonly object _gate = new();
    private readonly Dictionary<VideoMode, uint> _typeIndex = [];
    private string _name;
    private IMFMediaSource? _source;
    private IMFSourceReader? _reader;
    private IAMCameraControl? _camera;
    private IAMVideoProcAmp? _procAmp;
    private Thread? _thread;
    private volatile bool _stop;
    private int _expMin, _expMax;

    /// <param name="symbolicLink">The device's symbolic link, from <see cref="List"/>.</param>
    public MediaFoundationSource(string symbolicLink, string? name = null)
    {
        _link = symbolicLink;
        _name = name ?? "USB camera";
    }

    public override string Description => _name;

    public override Task OpenAsync(CancellationToken ct)
    {
        if (_reader is not null) return Task.CompletedTask;
        MF.Start();
        IMFAttributes? attrs = null, readerAttrs = null;
        try
        {
            MF.Check(MF.MFCreateAttributes(out attrs, 2), "open the camera");
            attrs!.SetGUID(MF.SourceType, MF.SourceTypeVidcap);
            attrs.SetString(MF.SymbolicLink, _link);
            int hr = MF.MFCreateDeviceSource(attrs, out _source);
            if (hr < 0 && hr != MF.AccessDenied) throw new IOException("The camera isn't there: is it plugged in?");
            MF.Check(hr, "open the camera");
            MF.Check(MF.MFCreateAttributes(out readerAttrs, 1), "open the camera");
            readerAttrs!.SetUINT32(MF.DisableConverters, 1);
            MF.Check(MF.MFCreateSourceReaderFromMediaSource(_source!, readerAttrs, out _reader), "read from the camera");
            Modes = ListModes(_reader!);
            if (Modes.Count == 0) throw new InvalidOperationException($"{_name} offers no MJPG, YUY2 or NV12 modes.");
            _camera = _source as IAMCameraControl;
            _procAmp = _source as IAMVideoProcAmp;
            Controls = ReadControls();
        }
        catch
        {
            Close();
            throw;
        }
        finally
        {
            MF.Release(attrs);
            MF.Release(readerAttrs);
        }
        return Task.CompletedTask;
    }

    private List<VideoMode> ListModes(IMFSourceReader reader)
    {
        _typeIndex.Clear();
        for (uint i = 0; ; i++)
        {
            int hr = reader.GetNativeMediaType(MF.FirstVideoStream, i, out var type);
            if (hr == MF.NoMoreTypes || hr < 0 || type is null) break;
            try
            {
                if (type.GetGUID(MF.MtSubtype, out var sub) < 0) continue;
                VideoFormat? format = sub == MF.Mjpg ? VideoFormat.Mjpg : sub == MF.Yuy2 ? VideoFormat.Yuy2 : sub == MF.Nv12 ? VideoFormat.Nv12 : null;
                if (format is null || type.GetUINT64(MF.MtFrameSize, out ulong size) < 0) continue;
                int w = (int)(size >> 32), h = (int)(size & 0xFFFF_FFFF);
                double fps = type.GetUINT64(MF.MtFrameRate, out ulong rate) >= 0 && (rate & 0xFFFF_FFFF) != 0
                    ? Math.Round((double)(rate >> 32) / (rate & 0xFFFF_FFFF), 3) : 30;
                _typeIndex.TryAdd(new VideoMode(w, h, format.Value, fps), i);
            }
            finally
            {
                MF.Release(type);
            }
        }
        return _typeIndex.Keys.OrderByDescending(m => m.W * m.H).ThenBy(m => m.Format).ThenByDescending(m => m.Fps).ToList();
    }

    private VideoControls ReadControls()
    {
        bool hasExp = _camera is not null && _camera.GetRange(MF.CameraControlExposure, out _expMin, out _expMax, out _, out _, out _) >= 0;
        int gMin = 0, gMax = 0, gDef = 0;
        bool hasGain = _procAmp is not null && _procAmp.GetRange(MF.ProcAmpGain, out gMin, out gMax, out _, out gDef, out _) >= 0 && gMax > gMin;
        // Exposure is in powers of two of a second: -5 is 1/32 s.
        return new VideoControls(hasExp ? ExposureMs(_expMin) : 1, hasExp ? ExposureMs(_expMax) : 1000, hasExp, gMin, gMax, gDef, hasGain);
    }

    private static double ExposureMs(int log2Sec) => 1000 * Math.Pow(2, log2Sec);

    public override Task StartAsync(VideoMode mode, CancellationToken ct)
    {
        var reader = _reader ?? throw new InvalidOperationException("The camera isn't open.");
        if (!_typeIndex.TryGetValue(mode, out uint index)) throw new ArgumentException($"The camera doesn't offer {mode.Text}.");
        StopCore();
        lock (_gate)
        {
            MF.Check(reader.GetNativeMediaType(MF.FirstVideoStream, index, out var type), "set the video mode");
            try
            {
                MF.Check(reader.SetCurrentMediaType(MF.FirstVideoStream, 0, type!), "set the video mode");
            }
            finally
            {
                MF.Release(type);
            }
            reader.SetStreamSelection(MF.AllStreams, 0);
            reader.SetStreamSelection(MF.FirstVideoStream, 1);

            // Manual everything, so brightness doesn't change from frame to frame (that would spoil the grading).
            Manual(_camera, MF.CameraControlExposure);
            Manual(_procAmp, MF.ProcAmpGain);
            Manual(_procAmp, MF.ProcAmpWhiteBalance);

            Mode = mode;
            ResetSequence();
            _stop = false;
            _thread = new Thread(() => ReadLoop(reader, mode.Format, mode.W, mode.H)) { IsBackground = true, Name = "Media Foundation capture" };
            _thread.Start();
        }
        return Task.CompletedTask;
    }

    /// <summary>Holds a control at its current value, out of auto.</summary>
    private static void Manual(object? control, int property)
    {
        switch (control)
        {
            case IAMCameraControl c when c.Get(property, out int v, out _) >= 0:
                c.Set(property, v, MF.FlagsManual);
                break;
            case IAMVideoProcAmp p when p.Get(property, out int v, out _) >= 0:
                p.Set(property, v, MF.FlagsManual);
                break;
        }
    }

    private unsafe void ReadLoop(IMFSourceReader reader, VideoFormat format, int w, int h)
    {
        MF.Start();
        while (!_stop)
        {
            int hr = reader.ReadSample(MF.FirstVideoStream, 0, out _, out uint flags, out _, out nint sample);
            try
            {
                if (_stop) return;
                if (hr < 0 || (flags & (MF.ReaderFlagError | MF.ReaderFlagEndOfStream)) != 0)
                {
                    OnConnectionLost(new IOException(hr < 0 ? $"The camera stopped sending video (0x{hr:X8})." : "The camera was unplugged."));
                    return;
                }
                if (sample == 0) continue; // a gap in the stream
                if (MF.ContiguousBuffer(sample, out nint buffer) < 0) continue;
                try
                {
                    if (MF.Lock(buffer, out byte* data, out int length) < 0) continue;
                    try
                    {
                        if (length > 0) Publish(new ReadOnlySpan<byte>(data, length), format, w, h, DateTime.UtcNow);
                    }
                    finally
                    {
                        MF.Unlock(buffer);
                    }
                }
                finally
                {
                    Marshal.Release(buffer);
                }
            }
            finally
            {
                if (sample != 0) Marshal.Release(sample);
            }
        }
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
        // ReadSample returns with the next frame, a frame time away.
        t?.Join(3000);
        lock (_gate)
        {
            if (t is not null) _reader?.Flush(MF.FirstVideoStream);
            Mode = null;
        }
    }

    public override double SetExposure(double ms)
    {
        if (_camera is null || !Controls.HasExposure) return ms;
        int v = (int)Math.Clamp(Math.Round(Math.Log2(Math.Max(ms, 0.001) / 1000)), _expMin, _expMax);
        lock (_gate)
        {
            _camera.Set(MF.CameraControlExposure, v, MF.FlagsManual);
            if (_camera.Get(MF.CameraControlExposure, out int now, out _) >= 0) v = now;
        }
        return ExposureMs(v);
    }

    public override int SetGain(int gain)
    {
        if (_procAmp is null || !Controls.HasGain) return gain;
        int v = Math.Clamp(gain, Controls.GainMin, Controls.GainMax);
        lock (_gate)
        {
            _procAmp.Set(MF.ProcAmpGain, v, MF.FlagsManual);
            return _procAmp.Get(MF.ProcAmpGain, out int now, out _) >= 0 ? now : v;
        }
    }

    private void Close()
    {
        lock (_gate)
        {
            _source?.Shutdown();
            MF.Release(_reader);
            MF.Release(_camera);
            MF.Release(_procAmp);
            MF.Release(_source);
            _reader = null;
            _camera = null;
            _procAmp = null;
            _source = null;
        }
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        Close();
    }

    /// <summary>The video capture devices, each by its symbolic link (which names the USB device, so it survives a restart).</summary>
    public static List<VideoDeviceInfo> List()
    {
        MF.Start();
        var list = new List<VideoDeviceInfo>();
        MF.Check(MF.MFCreateAttributes(out var attrs, 1), "list the cameras");
        try
        {
            attrs!.SetGUID(MF.SourceType, MF.SourceTypeVidcap);
            MF.Check(MF.MFEnumDeviceSources(attrs, out nint array, out uint count), "list the cameras");
            try
            {
                for (int i = 0; i < count; i++)
                {
                    nint p = Marshal.ReadIntPtr(array, i * IntPtr.Size);
                    var a = (IMFAttributes)MF.Wrappers.GetOrCreateObjectForComInstance(p, CreateObjectFlags.UniqueInstance);
                    Marshal.Release(p);
                    try
                    {
                        var link = MF.String(a, MF.SymbolicLink);
                        if (link is not null) list.Add(new VideoDeviceInfo(link, MF.String(a, MF.FriendlyName) ?? "USB camera"));
                    }
                    finally
                    {
                        MF.Release(a);
                    }
                }
            }
            finally
            {
                Marshal.FreeCoTaskMem(array);
            }
        }
        finally
        {
            MF.Release(attrs);
        }
        return list;
    }
}
