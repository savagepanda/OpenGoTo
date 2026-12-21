using System.Diagnostics;

namespace OpenGoTo.Core.Camera.Video;

/// <summary>
/// A ZWO ASI camera read through ZWO's own SDK in video mode, on a thread of its own. It sends raw 8-bit
/// frames (a Bayer mosaic from a colour camera); a smaller picture is cut from the middle of the sensor,
/// which is how these cameras reach hundreds of frames a second.
/// </summary>
public sealed class ZwoSource : VideoSourceBase
{
    /// <summary>What the ids of ZWO cameras start with, to tell them from USB video cameras.</summary>
    public const string IdPrefix = "zwo:";

    /// <summary>How long one wait for a frame lasts: short, so stopping is quick (a longer exposure just takes a few).</summary>
    private const int WaitMs = 500;

    private readonly IAsiApi? _api;
    private readonly string _id;
    private readonly object _gate = new();
    private string _name;
    private AsiCameraInfo? _info;
    private int _cameraId = -1;
    private Thread? _thread;
    private volatile bool _stop;
    private bool _hasExposure, _hasGain;
    private double _exposureMs = 10;

    /// <param name="id">The camera's id, from <see cref="List"/>.</param>
    /// <param name="api">The SDK (tests pass their own); ZWO's own library when null.</param>
    public ZwoSource(string id, string? name = null, IAsiApi? api = null)
    {
        _id = id;
        _name = name ?? "ZWO camera";
        _api = api ?? AsiSdk.Shared;
    }

    public override string Description => _name;

    /// <summary>The sensor's pixel size: the video is never binned (each mode is a box cut from the sensor).</summary>
    public override double? PixelSizeUm => _info is { PixelSizeUm: > 0 } info ? info.PixelSizeUm : null;

    /// <summary>The ZWO cameras plugged in; empty when ZWO's library isn't installed.</summary>
    public static List<VideoDeviceInfo> List(IAsiApi? api = null)
    {
        api ??= AsiSdk.Shared;
        if (api is null) return [];
        return Cameras(api).Select(c => new VideoDeviceInfo(c.Id, c.Info.Name)).ToList();
    }

    /// <summary>
    /// The connected cameras with their ids: "zwo:" and the name, then "#2", "#3"… for a second camera of
    /// the same model. (A serial number would survive replugging better, but the SDK gives one only for an
    /// open camera, and opening one to list it would take it from a program using it.)
    /// </summary>
    internal static List<(string Id, AsiCameraInfo Info)> Cameras(IAsiApi api)
    {
        // ZWO's SDK gives garbled answers (a camera with no name) when two threads list at once.
        lock (s_listGate) return CamerasCore(api);
    }

    private static readonly Lock s_listGate = new();

    private static List<(string Id, AsiCameraInfo Info)> CamerasCore(IAsiApi api)
    {
        var list = new List<(string, AsiCameraInfo)>();
        var seen = new Dictionary<string, int>();
        int n = api.CameraCount();
        for (int i = 0; i < n; i++)
        {
            if (api.Camera(i) is not { } info) continue;
            int k = seen[info.Name] = seen.GetValueOrDefault(info.Name) + 1;
            list.Add((IdPrefix + info.Name + (k > 1 ? $"#{k}" : ""), info));
        }
        return list;
    }

    /// <summary>The fastest a mode is said to run, whatever the sums give.</summary>
    public const double MaxFps = 300;

    /// <summary>
    /// The modes offered: the whole sensor, then the usual smaller sizes cut from its middle, all raw 8-bit.
    /// The frame rates are estimates from the USB link's speed (about 220 MB/s on USB 3, 40 MB/s on USB 2):
    /// ZWO's SDK doesn't say, and the exposure can hold them lower.
    /// </summary>
    public static List<VideoMode> ModesFor(AsiCameraInfo c)
    {
        if (!c.VideoFormats.Contains(AsiImageType.Raw8)) return [];
        var format = c.IsColor ? VideoFormats.Raw8(c.Bayer) : VideoFormat.Mono8;
        // The SDK wants a width that is a multiple of 8 and an even height (and on some USB 2 cameras,
        // w×h a multiple of 1024: all the smaller sizes here are).
        int fw = c.MaxWidth & ~7, fh = c.MaxHeight & ~1;
        var sizes = new List<(int W, int H)> { (fw, fh) };
        foreach (var (w, h) in new[] { (1920, 1080), (1280, 960), (1280, 720), (1024, 768), (640, 480), (320, 240) })
            if (w <= fw && h <= fh && (w, h) != (fw, fh)) sizes.Add((w, h));
        double bytesPerSec = c.Usb3 ? 220e6 : 40e6;
        return sizes.Select(s => new VideoMode(s.W, s.H, format, Math.Round(Math.Min(MaxFps, bytesPerSec / (s.W * s.H))))).ToList();
    }

    public override Task OpenAsync(CancellationToken ct)
    {
        if (_cameraId >= 0) return Task.CompletedTask;
        var api = _api ?? throw new InvalidOperationException(MissingLibraryMessage);
        var (_, info) = Cameras(api).FirstOrDefault(c => c.Id == _id);
        if (info is null) throw new IOException($"{Name(_id)} isn't there: is it plugged in?");
        _name = info.Name;
        var e = api.Open(info.CameraId);
        if (e != AsiError.Success)
            throw new IOException(InUseMessage(_name, e));
        try
        {
            Check(api.Init(info.CameraId), "start the camera");
            _info = info;
            _cameraId = info.CameraId;
            Modes = ModesFor(info);
            if (Modes.Count == 0) throw new InvalidOperationException($"{_name} doesn't send raw 8-bit video.");
            Controls = ReadControls(api, info.CameraId);
        }
        catch
        {
            _cameraId = -1;
            api.Close(info.CameraId);
            throw;
        }
        return Task.CompletedTask;
    }

    /// <summary>What to do when ZWO's library isn't there.</summary>
    public static string MissingLibraryMessage => OperatingSystem.IsWindows()
        ? "ZWO's camera library isn't installed. Install ZWO's ASCOM driver for its cameras (from zwoastro.com), then try again."
        : "ZWO's camera library (libASICamera2.so) isn't installed. Install ZWO's SDK or INDI's libasi, then try again.";

    /// <summary>What to do when a ZWO camera won't open.</summary>
    public static string InUseMessage(string name, AsiError e) =>
        $"Couldn't open {name} ({e}). It may be in use by another program: close ASIStudio, SharpCap, FireCapture or NINA, then try again.";

    internal static string Name(string id) => id.StartsWith(IdPrefix, StringComparison.Ordinal) ? id[IdPrefix.Length..] : id;

    private VideoControls ReadControls(IAsiApi api, int camera)
    {
        var caps = api.Controls(camera);
        var exp = caps.FirstOrDefault(c => c.Type == AsiControlType.Exposure && c.Writable);
        var gain = caps.FirstOrDefault(c => c.Type == AsiControlType.Gain && c.Writable);
        _hasExposure = exp is not null;
        _hasGain = gain is not null;
        if (api.GetControl(camera, AsiControlType.Exposure, out long us, out _) == AsiError.Success && us > 0) _exposureMs = us / 1000.0;
        // Exposure is in microseconds. Past 2 s isn't video any more.
        return new VideoControls(
            exp is null ? 1 : Math.Max(0.001, exp.Min / 1000.0), exp is null ? 1000 : Math.Min(2000, exp.Max / 1000.0), _hasExposure,
            (int)(gain?.Min ?? 0), (int)(gain?.Max ?? 0), (int)(gain?.Default ?? 0), _hasGain);
    }

    public override Task StartAsync(VideoMode mode, CancellationToken ct)
    {
        var api = _api;
        if (api is null || _info is not { } info || _cameraId < 0) throw new InvalidOperationException("The camera isn't open.");
        if (!Modes.Contains(mode)) throw new ArgumentException($"The camera doesn't offer {mode.Text}.");
        StopCore();
        lock (_gate)
        {
            int id = _cameraId;
            Check(api.SetRoi(id, mode.W, mode.H, 1, AsiImageType.Raw8), "set the picture size");
            // From the middle of the sensor, at an even place so the colours of the mosaic stay as they are.
            Check(api.SetStartPos(id, (info.MaxWidth - mode.W) / 2 & ~1, (info.MaxHeight - mode.H) / 2 & ~1), "set where the picture is cut");

            // Manual everything, so brightness doesn't change from frame to frame (that would spoil the grading).
            var caps = api.Controls(id);
            foreach (var type in new[] { AsiControlType.Exposure, AsiControlType.Gain, AsiControlType.WhiteBalanceRed, AsiControlType.WhiteBalanceBlue })
                if (caps.Any(c => c.Type == type && c.CanAuto) && api.GetControl(id, type, out long v, out bool auto) == AsiError.Success && auto)
                    api.SetControl(id, type, v, false);
            // Its fastest readout: for 8-bit frames it costs nothing.
            if (caps.Any(c => c.Type == AsiControlType.HighSpeedMode && c.Writable)) api.SetControl(id, AsiControlType.HighSpeedMode, 1, false);

            Check(api.StartVideo(id), "start the video");
            Mode = mode;
            ResetSequence();
            _stop = false;
            _thread = new Thread(() => ReadLoop(api, id, mode.Format, mode.W, mode.H)) { IsBackground = true, Name = "ZWO capture" };
            _thread.Start();
        }
        return Task.CompletedTask;
    }

    private void ReadLoop(IAsiApi api, int id, VideoFormat format, int w, int h)
    {
        var buffer = new byte[w * h];
        var sinceFrame = Stopwatch.StartNew();
        int errors = 0;
        while (!_stop)
        {
            var e = api.GetVideoData(id, buffer, WaitMs);
            if (_stop) return;
            switch (e)
            {
                case AsiError.Success:
                    Publish(buffer, format, w, h, DateTime.UtcNow);
                    sinceFrame.Restart();
                    errors = 0;
                    break;
                case AsiError.Timeout:
                    // A long exposure takes a few waits; a camera that has gone quiet for much longer than one
                    // exposure may have been unplugged without the SDK saying so: ask it something.
                    if (sinceFrame.Elapsed.TotalMilliseconds > Math.Max(5000, 4 * _exposureMs))
                    {
                        if (Gone(api.GetControl(id, AsiControlType.Gain, out _, out _)))
                        {
                            Lost(AsiError.CameraRemoved);
                            return;
                        }
                        sinceFrame.Restart();
                    }
                    break;
                case var _ when Gone(e):
                    Lost(e);
                    return;
                default:
                    if (++errors >= 20)
                    {
                        Lost(e);
                        return;
                    }
                    Thread.Sleep(10);
                    break;
            }
        }
    }

    private static bool Gone(AsiError e) => e is AsiError.CameraRemoved or AsiError.CameraClosed or AsiError.InvalidId;

    private void Lost(AsiError e)
    {
        if (_stop) return;
        OnConnectionLost(new IOException(Gone(e) ? "The camera was unplugged." : $"The camera stopped sending video ({e})."));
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
        t?.Join(WaitMs + 1000);
        lock (_gate)
        {
            if (Mode is not null && _cameraId >= 0) _api?.StopVideo(_cameraId);
            Mode = null;
        }
    }

    public override double SetExposure(double ms)
    {
        if (!_hasExposure || _api is null || _cameraId < 0) return ms;
        long us = (long)Math.Round(Math.Clamp(ms, Controls.ExposureMinMs, Controls.ExposureMaxMs) * 1000);
        lock (_gate)
        {
            _api.SetControl(_cameraId, AsiControlType.Exposure, us, false);
            if (_api.GetControl(_cameraId, AsiControlType.Exposure, out long now, out _) == AsiError.Success) us = now;
        }
        return _exposureMs = us / 1000.0;
    }

    public override int SetGain(int gain)
    {
        if (!_hasGain || _api is null || _cameraId < 0) return gain;
        long g = Math.Clamp(gain, Controls.GainMin, Controls.GainMax);
        lock (_gate)
        {
            _api.SetControl(_cameraId, AsiControlType.Gain, g, false);
            if (_api.GetControl(_cameraId, AsiControlType.Gain, out long now, out _) == AsiError.Success) g = now;
        }
        return (int)g;
    }

    private static void Check(AsiError e, string what)
    {
        if (e == AsiError.Success) return;
        throw Gone(e) ? new IOException($"Couldn't {what}: the camera was unplugged.") : new IOException($"Couldn't {what} ({e}).");
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        lock (_gate)
        {
            if (_cameraId >= 0) _api?.Close(_cameraId);
            _cameraId = -1;
        }
    }
}
