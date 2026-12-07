using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Camera.Video;
using OpenGoTo.Core.Catalog;
using OpenGoTo.Core.Imaging;
using OpenGoTo.Core.Imaging.Planetary;

namespace OpenGoTo.Core.Session;

/// <summary>How the live video is doing: the frame rate reached and the planet in view.</summary>
/// <param name="PeakPercent">The planet's brightest pixel, 0..100; null with no planet in view.</param>
/// <param name="DiscPx">The planet's diameter in frame pixels.</param>
/// <param name="ArcsecPerPx">The scale measured from the planet's known size.</param>
/// <param name="ScaleWarning">Set when the mode shrinks the picture instead of cropping the sensor.</param>
public sealed record VideoStats(double Fps, long Dropped, double? PeakPercent, double? DiscPx, double? ArcsecPerPx, string ScaleWarning);

/// <summary>A recording under way.</summary>
public sealed record RecordingStats(double Progress, int Graded, int Kept, int Skipped, int CropSize);

/// <summary>
/// Planetary video (lucky imaging): a USB video camera streams, the live view shows the planet with its
/// brightness and size, and a recording grades every frame, keeps the sharpest, and stacks and sharpens them.
/// </summary>
public partial class TelescopeSession
{
    /// <summary>The video device id that means the built-in simulated planet camera.</summary>
    public const string SimulatedVideoId = "simulator";

    /// <summary>The live view looks for the planet on one frame in this many when not recording.</summary>
    private const int LookEvery = 4;

    private IVideoSource? _video;
    private CancellationTokenSource? _videoCts;
    private Task? _videoTask;
    private int _videoRun;
    private PlanetRecording? _recording;

    // The newest frame, for the live view (owned by the video loop; read under the lock).
    private readonly object _liveGate = new();
    private VideoFrame? _liveFrame;
    private (long Seq, bool Crop, byte[] Jpeg)? _liveCache;
    private Disc? _liveDisc;

    // The last result: the linear stack, and the picture made from it.
    private RgbImage? _planetLinear;
    private RgbImage? _planetFinished;
    private byte[]? _planetJpeg;
    private DateTime? _planetUtc;
    private string _planetName = "";
    private int _planetRendering;
    private volatile bool _planetRenderAgain;

    [ObservableProperty] private bool _isVideoConnected;
    [ObservableProperty] private string _videoDescription = "";

    /// <summary>What the video is doing, e.g. "Live" or "Recording 23 s of 60".</summary>
    [ObservableProperty] private string _videoState = "Not connected";
    [ObservableProperty] private string _videoError = "";
    [ObservableProperty] private VideoStats _videoStats = new(0, 0, null, null, null, "");
    [ObservableProperty] private bool _isRecording;
    [ObservableProperty] private RecordingStats? _recordingStats;

    /// <summary>Goes up with each new planet picture (<see cref="PlanetJpeg"/>).</summary>
    [ObservableProperty] private int _planetSeq;

    /// <summary>What the last stack was made of, e.g. "540 of 3600 frames stacked".</summary>
    [ObservableProperty] private string _planetSummary = "";

    /// <summary>The modes the video camera offers (once connected).</summary>
    public IReadOnlyList<VideoMode> VideoModes => _video?.Modes ?? [];

    /// <summary>The video camera's exposure and gain ranges, or null when none is connected.</summary>
    public VideoControls? VideoControls => IsVideoConnected ? _video?.Controls : null;

    /// <summary>The mode streaming now, or null.</summary>
    public VideoMode? VideoModeNow => _video?.Mode;

    /// <summary>The latest planet picture (JPEG), or null.</summary>
    public byte[]? PlanetJpeg => Volatile.Read(ref _planetJpeg);

    /// <summary>The planet that is selected (for its size, and for the simulator), or null.</summary>
    public SolarSystemBody? SelectedPlanet =>
        SelectedObject?.Object is SolarSystemObject { Body: not (SolarSystemBody.Sun or SolarSystemBody.Moon) } p ? p.Body : null;

    /// <summary>How big a SER clip of the next recording will be (bytes), or null when the planet isn't in view.</summary>
    public long? PlanetClipBytes =>
        _liveDisc is { } d && _video?.Mode is { } m
            ? PlanetRecording.ClipBytesFor(PlanetRecording.CropSizeFor(d, m.W, m.H), m.Fps, _settings.PlanetClipSec)
            : null;

    // --- settings ------------------------------------------------------------------------------

    public CameraMode CameraMode
    {
        get => _settings.CameraMode;
        set
        {
            if (!SetCameraSetting(value, _settings.CameraMode, v => _settings.CameraMode = v)) return;
            // One camera at a time: the other mode's lets go.
            if (value == CameraMode.Planets && _camera is not null) _ = DisconnectCameraAsync();
            if (value == CameraMode.DeepSky && _video is not null) _ = StopVideoAsync();
        }
    }

    public string VideoDevice
    {
        get => _settings.VideoDevice;
        set
        {
            if (!SetCameraSetting((value ?? "").Trim(), _settings.VideoDevice, v => _settings.VideoDevice = v)) return;
            _settings.VideoMode = "";
            _settings.Save();
            OnPropertyChanged(nameof(VideoMode));
        }
    }

    /// <summary>The video mode, as <see cref="Camera.Video.VideoMode.Key"/>; changing it restarts the stream.</summary>
    public string VideoMode
    {
        get => _settings.VideoMode;
        set
        {
            if (_video is not null && Camera.Video.VideoMode.Find(_video.Modes, value) is null) return;
            if (SetCameraSetting(value ?? "", _settings.VideoMode, v => _settings.VideoMode = v)) _ = RestartVideoAsync();
        }
    }

    public double VideoExposureMs
    {
        get => _settings.VideoExposureMs;
        set
        {
            double v = Math.Round(Math.Clamp(value, 0.05, 2000), 2);
            if (VideoControls is { HasExposure: true } c) v = Math.Clamp(v, c.ExposureMinMs, c.ExposureMaxMs);
            if (SetCameraSetting(v, _settings.VideoExposureMs, x => _settings.VideoExposureMs = x)) ApplyVideoControls();
        }
    }

    /// <summary>The video camera's gain; -1 for its default.</summary>
    public int VideoGain
    {
        get => _settings.VideoGain;
        set
        {
            int v = value < 0 ? -1 : VideoControls is { HasGain: true } c ? Math.Clamp(value, c.GainMin, c.GainMax) : value;
            if (SetCameraSetting(v, _settings.VideoGain, x => _settings.VideoGain = x)) ApplyVideoControls();
        }
    }

    public double VideoPixelSizeUm
    {
        get => _settings.VideoPixelSizeUm;
        set => SetCameraSetting(value <= 0 || double.IsNaN(value) ? 0 : Math.Round(Math.Clamp(value, 0.5, 30), 2),
            _settings.VideoPixelSizeUm, x => _settings.VideoPixelSizeUm = x);
    }

    public int PlanetClipSec
    {
        get => _settings.PlanetClipSec;
        set { if (SetCameraSetting(Math.Clamp(value, 5, 600), _settings.PlanetClipSec, x => _settings.PlanetClipSec = x)) OnPropertyChanged(nameof(PlanetClipBytes)); }
    }

    public double PlanetKeepPercent
    {
        get => _settings.PlanetKeepPercent;
        set => SetCameraSetting(Math.Round(Math.Clamp(value, 1, 100), 1), _settings.PlanetKeepPercent, x => _settings.PlanetKeepPercent = x);
    }

    public int PlanetMemoryMb
    {
        get => _settings.PlanetMemoryMb;
        set => SetCameraSetting(Math.Clamp(value, 32, 8192), _settings.PlanetMemoryMb, x => _settings.PlanetMemoryMb = x);
    }

    public bool PlanetSaveClip
    {
        get => _settings.PlanetSaveClip;
        set => SetCameraSetting(value, _settings.PlanetSaveClip, x => _settings.PlanetSaveClip = x);
    }

    public bool CorrectDispersion
    {
        get => _settings.CorrectDispersion;
        set => SetCameraSetting(value, _settings.CorrectDispersion, x => _settings.CorrectDispersion = x);
    }

    public double SharpenAmount
    {
        get => _settings.SharpenAmount;
        set { if (SetCameraSetting(Math.Round(Math.Clamp(value, 0, 2), 2), _settings.SharpenAmount, x => _settings.SharpenAmount = x)) RerenderPlanet(); }
    }

    public double SharpenFine
    {
        get => _settings.SharpenFine;
        set { if (SetCameraSetting(Math.Round(Math.Clamp(value, 0, 2), 2), _settings.SharpenFine, x => _settings.SharpenFine = x)) RerenderPlanet(); }
    }

    public double SharpenMedium
    {
        get => _settings.SharpenMedium;
        set { if (SetCameraSetting(Math.Round(Math.Clamp(value, 0, 2), 2), _settings.SharpenMedium, x => _settings.SharpenMedium = x)) RerenderPlanet(); }
    }

    public double SharpenCoarse
    {
        get => _settings.SharpenCoarse;
        set { if (SetCameraSetting(Math.Round(Math.Clamp(value, 0, 2), 2), _settings.SharpenCoarse, x => _settings.SharpenCoarse = x)) RerenderPlanet(); }
    }

    private SharpenSettings CurrentSharpen() =>
        new(_settings.SharpenAmount, _settings.SharpenFine, _settings.SharpenMedium, _settings.SharpenCoarse);

    private void ApplyVideoControls()
    {
        if (_video is not { } v) return;
        try
        {
            v.SetExposure(_settings.VideoExposureMs);
            v.SetGain(_settings.VideoGain < 0 ? v.Controls.GainDefault : _settings.VideoGain);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            AddLog($"The camera didn't take the exposure or gain: {e.Message}", isError: true);
        }
    }

    // --- the stream ----------------------------------------------------------------------------

    /// <summary>Opens the video camera chosen in the settings and starts the live view.</summary>
    [RelayCommand]
    private async Task StartVideoAsync()
    {
        IVideoSource source;
        try
        {
            source = _settings.VideoDevice switch
            {
                "" => throw new InvalidOperationException("Choose the video camera first."),
                SimulatedVideoId => NewSimulatedVideo(),
                var id => VideoDevices.Create(id),
            };
        }
        catch (Exception e) when (e is InvalidOperationException or PlatformNotSupportedException)
        {
            VideoError = e.Message;
            AddLog(e.Message, isError: true);
            return;
        }
        await UseVideoAsync(source);
    }

    /// <summary>Opens <paramref name="source"/> and streams from it (tests pass their own).</summary>
    public async Task UseVideoAsync(IVideoSource source)
    {
        await StopVideoAsync();
        if (_camera is not null) await DisconnectCameraAsync();
        VideoError = "";
        VideoState = "Connecting...";
        VideoMode mode;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await source.OpenAsync(cts.Token);
            mode = Camera.Video.VideoMode.Find(source.Modes, _settings.VideoMode) ?? DefaultVideoMode(source.Modes);
            await source.StartAsync(mode, cts.Token);
        }
        catch (Exception e)
        {
            try { await source.DisposeAsync(); } catch (Exception) { }
            VideoState = "Not connected";
            VideoError = $"The video camera didn't start: {e.Message}";
            AddLog(VideoError, isError: true);
            return;
        }
        _video = source;
        if (_settings.VideoMode != mode.Key)
        {
            _settings.VideoMode = mode.Key;
            _settings.Save();
        }
        ApplyVideoControls();
        source.ConnectionLost += OnVideoLost;
        var cts2 = new CancellationTokenSource();
        int run = ++_videoRun;
        _videoCts = cts2;
        _videoTask = Task.Run(() => VideoLoopAsync(source, run, cts2.Token));
        IsVideoConnected = true;
        VideoDescription = source.Description;
        VideoState = "Live";
        VideoStats = new VideoStats(0, 0, null, null, null, "");
        NotifyVideoProperties();
        AddLog($"Video started: {source.Description}, {mode.Text}.");
    }

    /// <summary>The mode to start in when none is saved: the largest at 25 fps or more, MJPG first.</summary>
    public static VideoMode DefaultVideoMode(IReadOnlyList<VideoMode> modes) =>
        modes.Where(m => m.Fps >= 25).OrderBy(m => m.Format == Camera.Video.VideoFormat.Mjpg ? 0 : 1).ThenByDescending(m => m.W * m.H).ThenByDescending(m => m.Fps).FirstOrDefault()
        ?? modes.OrderByDescending(m => m.W * m.H).First();

    private void NotifyVideoProperties()
    {
        OnPropertyChanged(nameof(VideoModes));
        OnPropertyChanged(nameof(VideoControls));
        OnPropertyChanged(nameof(VideoModeNow));
        OnPropertyChanged(nameof(VideoMode));
        OnPropertyChanged(nameof(PlanetClipBytes));
    }

    private void OnVideoLost(object? sender, Exception e) =>
        _context.Post(_ =>
        {
            if (sender != _video) return;
            VideoError = e.Message;
            AddLog($"The video stopped: {e.Message}", isError: true);
            _ = StopVideoAsync();
        }, null);

    [RelayCommand]
    public async Task StopVideoAsync()
    {
        var source = _video;
        var cts = _videoCts;
        var task = _videoTask;
        _video = null;
        _videoCts = null;
        _videoTask = null;
        _videoRun++;
        if (source is null) return;
        source.ConnectionLost -= OnVideoLost;
        cts?.Cancel();
        try { if (task is not null) await task.WaitAsync(TimeSpan.FromSeconds(10)); } catch (Exception) { }
        cts?.Dispose();
        try { await source.DisposeAsync(); } catch (Exception) { }
        var rec = Interlocked.Exchange(ref _recording, null);
        rec?.Dispose();
        lock (_liveGate)
        {
            _liveFrame?.Dispose();
            _liveFrame = null;
            _liveCache = null;
        }
        _liveDisc = null;
        IsVideoConnected = false;
        IsRecording = false;
        RecordingStats = null;
        VideoDescription = "";
        VideoState = "Not connected";
        NotifyVideoProperties();
        AddLog("Video stopped.");
    }

    /// <summary>A new mode: the stream starts again in it (a recording under way is stopped).</summary>
    private async Task RestartVideoAsync()
    {
        if (_video is not { } source || Camera.Video.VideoMode.Find(source.Modes, _settings.VideoMode) is not { } mode) return;
        CancelRecordingWith("The video mode changed: the recording was stopped.");
        try
        {
            await source.StopAsync();
            await source.StartAsync(mode, CancellationToken.None);
            ApplyVideoControls();
            _liveDisc = null;
            NotifyVideoProperties();
            AddLog($"Video mode: {mode.Text}.");
        }
        catch (Exception e)
        {
            VideoError = $"The camera didn't take that mode: {e.Message}";
            AddLog(VideoError, isError: true);
        }
    }

    private SimulatedVideoSource NewSimulatedVideo() =>
        new(() => SelectedPlanet, () => _settings.TelescopeFocalLengthMm * _settings.ReducerFactor);

    private void PostForVideo(int run, Action action) =>
        _context.Post(_ => { if (run == _videoRun) action(); }, null);

    private async Task VideoLoopAsync(IVideoSource source, int run, CancellationToken ct)
    {
        long frames = 0;
        int windowFrames = 0;
        long windowStart = Environment.TickCount64;
        PlanetLook? look = null;
        try
        {
            await foreach (var frame in source.Frames.ReadAllAsync(ct))
            {
                frames++;
                windowFrames++;
                lock (_liveGate)
                {
                    _liveFrame?.Dispose();
                    _liveFrame = frame;
                }
                try
                {
                    if (Volatile.Read(ref _recording) is { } rec)
                    {
                        RecordFrame(rec, frame, run);
                        // The box follows the planet; its brightness and size readouts stay as they were.
                        if (rec.LastDisc is { } d) look = look is null ? new PlanetLook(d, 0, d.Radius * 2) : look with { Disc = d };
                    }
                    else if (frames % LookEvery == 1) look = FramePictures.Look(frame);
                    _liveDisc = look?.Disc;
                }
                catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
                {
                    // A torn or odd frame: the next one will do.
                    _ = e;
                }

                long now = Environment.TickCount64;
                if (now - windowStart >= 1000)
                {
                    double fps = windowFrames * 1000.0 / (now - windowStart);
                    windowFrames = 0;
                    windowStart = now;
                    var seen = look;
                    long dropped = source.Dropped;
                    PostForVideo(run, () => UpdateVideoStats(fps, dropped, seen));
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            PostForVideo(run, () =>
            {
                VideoError = $"The video stopped: {e.Message}";
                AddLog(VideoError, isError: true);
                _ = StopVideoAsync();
            });
        }
    }

    private void UpdateVideoStats(double fps, long dropped, PlanetLook? look)
    {
        double? scale = null;
        string warning = "";
        if (look is not null && PlanetForScale() is { } body && look.DiameterPx > 4)
        {
            // The planet's equatorial diameter in pixels, from the disc of the same area.
            double eqPx = look.DiameterPx / Math.Sqrt(1 - SolarSystem.Flattening(body));
            scale = SolarSystem.ApparentDiameterArcsec(body, DateTime.UtcNow) / eqPx;
            if (ExpectedArcsecPerPx() is { } expected && scale / expected > 1.3)
                warning = string.Create(CultureInfo.InvariantCulture,
                    $"This mode shrinks the picture by about ×{scale / expected:0.#}: choose a larger resolution for the planet's full detail.");
        }
        VideoStats = new VideoStats(Math.Round(fps, 1), dropped,
            look is { PeakPercent: > 0 } ? Math.Round(look.PeakPercent) : null,
            look is null ? null : Math.Round(look.DiameterPx, 1), scale is { } s ? Math.Round(s, 3) : null, warning);
        OnPropertyChanged(nameof(PlanetClipBytes));
    }

    /// <summary>The planet whose size gives the scale: the one selected (Saturn's rings spoil it), Jupiter for the simulator.</summary>
    private SolarSystemBody? PlanetForScale()
    {
        var body = SelectedPlanet ?? (_video is SimulatedVideoSource ? SolarSystemBody.Jupiter : null);
        return body is SolarSystemBody.Saturn ? null : body;
    }

    /// <summary>The scale the sensor and focal length give (″/px), when the pixel size is known.</summary>
    private double? ExpectedArcsecPerPx()
    {
        double um = _video is SimulatedVideoSource ? 2.0 : _settings.VideoPixelSizeUm;
        double focal = _settings.TelescopeFocalLengthMm * _settings.ReducerFactor;
        return um > 0 && focal > 0 ? 206.265 * um / focal : null;
    }

    // --- the live view -------------------------------------------------------------------------

    /// <summary>
    /// The newest frame as a JPEG, whole or cropped round the planet, and its number (so a stream sends each
    /// frame once). Safe from any thread; the work is shared by everyone watching.
    /// </summary>
    public (long Seq, byte[]? Jpeg) LiveJpeg(bool crop)
    {
        VideoFrame? copy;
        lock (_liveGate)
        {
            if (_liveFrame is not { } f) return (0, null);
            if (_liveCache is { } c && c.Seq == f.Seq && c.Crop == crop) return (c.Seq, c.Jpeg);
            var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(f.Length);
            f.Data.CopyTo(buffer);
            copy = new VideoFrame(buffer, f.Length, f.Format, f.W, f.H, f.Seq, f.Utc);
        }
        using (copy)
        {
            PixelRect? rect = null;
            if (crop && _liveDisc is { } d)
            {
                int size = (int)Math.Clamp(Math.Max(d.BoxW, d.BoxH) * 1.6 + 32, 160, Math.Min(copy.W, copy.H));
                rect = PixelRect.Around(d.X, d.Y, size).ClampTo(copy.W, copy.H);
            }
            byte[] jpeg;
            try { jpeg = FramePictures.Jpeg(copy, rect); }
            catch (Exception e) when (e is InvalidDataException or IndexOutOfRangeException or ArgumentException) { return (0, null); }
            lock (_liveGate) _liveCache = (copy.Seq, crop, jpeg);
            return (copy.Seq, jpeg);
        }
    }

    // --- recording -----------------------------------------------------------------------------

    [RelayCommand]
    private void RecordPlanet()
    {
        if (_video?.Mode is not { } mode) { AddLog("Start the video first.", isError: true); return; }
        if (_recording is not null || IsRecording) return;
        if (_liveDisc is not { } disc) { AddLog("No planet in view: centre it first.", isError: true); return; }
        if (disc.TouchesEdge) { AddLog("The planet runs off the edge of the picture: centre it first.", isError: true); return; }
        int crop = PlanetRecording.CropSizeFor(disc, mode.W, mode.H);
        // The frames to expect: at the rate the camera really reaches, which can be well under the mode's.
        double fps = VideoStats.Fps > 0 ? Math.Min(VideoStats.Fps * 1.1, mode.Fps) : mode.Fps;
        int expected = (int)Math.Ceiling(fps * _settings.PlanetClipSec);
        // At least a few frames, however slow the camera: a stack of one or two is no stack.
        int capacity = Math.Max(BestFrames.CapacityFor(expected, _settings.PlanetKeepPercent, (long)_settings.PlanetMemoryMb << 20, crop * crop * 3), 10);
        Stream? clip = null;
        string? clipPath = null;
        _planetName = PlanetFileStem();
        if (_settings.PlanetSaveClip && !_settings.ReadOnly)
        {
            try
            {
                string folder = PlanetFolder;
                Directory.CreateDirectory(folder);
                clipPath = Path.Combine(folder, _planetName + ".ser");
                clip = new FileStream(clipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.Read, 1 << 20);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                AddLog($"The clip can't be saved ({e.Message}); recording without it.", isError: true);
                clipPath = null;
            }
        }
        var rec = new PlanetRecording(crop, capacity, _settings.PlanetClipSec, Volatile.Read(ref _slewEpoch), clip, clipPath);
        IsRecording = true;
        RecordingStats = new RecordingStats(0, 0, 0, 0, crop);
        VideoState = $"Recording 0 s of {_settings.PlanetClipSec} s";
        Volatile.Write(ref _recording, rec);
        AddLog(string.Create(CultureInfo.InvariantCulture,
            $"Recording {_settings.PlanetClipSec} s, keeping the sharpest {_settings.PlanetKeepPercent:0.#}% (up to {capacity} frames of {crop}×{crop})."));
    }

    [RelayCommand]
    private void CancelRecording() => CancelRecordingWith("Recording stopped.");

    private void CancelRecordingWith(string message)
    {
        if (_recording is not { } rec) return;
        if (_videoTask is null)
        {
            // No video loop to notice: let it go here.
            if (Interlocked.CompareExchange(ref _recording, null, rec) == rec) rec.Dispose();
            IsRecording = false;
            RecordingStats = null;
        }
        else rec.Cancel();
        AddLog(message);
    }

    /// <summary>One frame of a recording, on the video loop.</summary>
    private void RecordFrame(PlanetRecording rec, VideoFrame frame, int run)
    {
        bool moved = Volatile.Read(ref _slewEpoch) != rec.Epoch;
        if (rec.Cancelled || moved)
        {
            if (Interlocked.CompareExchange(ref _recording, null, rec) != rec) return;
            rec.Dispose();
            PostForVideo(run, () =>
            {
                if (moved) AddLog("The telescope moved: the recording was stopped.");
                IsRecording = false;
                RecordingStats = null;
                VideoState = "Live";
            });
            return;
        }
        // Frames while the arrow buttons move the telescope are blurred: leave them out.
        if (!_motionNow) rec.Add(frame);
        var stats = new RecordingStats(rec.Progress, rec.Graded, rec.Best.Count, rec.Skipped, rec.CropSize);
        if (rec.Graded % 10 == 0 || rec.Done)
            PostForVideo(run, () =>
            {
                if (!IsRecording) return;
                RecordingStats = stats;
                VideoState = $"Recording {stats.Progress * rec.ClipSec:0} s of {rec.ClipSec:0} s";
            });
        if (!rec.Done || Interlocked.CompareExchange(ref _recording, null, rec) != rec) return;
        rec.Dispose();
        PostForVideo(run, () => VideoState = $"Stacking {rec.Best.Count} frames...");
        _ = Task.Run(() => StackRecording(rec, run));
    }

    private void StackRecording(PlanetRecording rec, int run)
    {
        try
        {
            var kept = rec.Best.Count;
            if (kept < 3)
            {
                PostForVideo(run, () => FinishRecording($"Too few frames had the planet in them ({rec.Graded}): nothing was stacked.", isError: true));
                return;
            }
            var result = rec.Stack(_settings.PlanetKeepPercent);
            var linear = _settings.CorrectDispersion ? Dispersion.Correct(result.Image).Image : result.Image;
            var finished = PlanetRender.Finished(linear, CurrentSharpen());
            var jpeg = PlanetRender.Jpeg(finished);
            _planetLinear = linear;
            _planetFinished = finished;
            _planetUtc = rec.StartUtc;
            Volatile.Write(ref _planetJpeg, jpeg);
            string summary = string.Create(CultureInfo.InvariantCulture,
                $"{result.Used} of {rec.Graded} frames stacked ({result.Used * 100.0 / Math.Max(1, rec.Graded):0.#}%)")
                + (result.Dropped > 0 ? $", {result.Dropped} didn't line up" : "")
                + (rec.Skipped > 0 ? $", {rec.Skipped} had no planet in the box" : "") + ".";
            PostForVideo(run, () =>
            {
                PlanetSummary = summary;
                PlanetSeq++;
                FinishRecording($"Planet stacked: {summary}" + (rec.ClipPath is { } p ? $" Clip saved: {p}" : ""), isError: false);
            });
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            PostForVideo(run, () => FinishRecording($"The stack failed: {e.Message}", isError: true));
        }
    }

    private void FinishRecording(string message, bool isError)
    {
        IsRecording = false;
        RecordingStats = null;
        if (IsVideoConnected) VideoState = "Live";
        AddLog(message, isError);
    }

    /// <summary>Sharpens the stack again with new settings, without recording again.</summary>
    private void RerenderPlanet()
    {
        if (_planetLinear is null) return;
        _planetRenderAgain = true;
        if (Interlocked.Exchange(ref _planetRendering, 1) == 1) return;
        _ = Task.Run(() =>
        {
            try
            {
                while (_planetRenderAgain)
                {
                    _planetRenderAgain = false;
                    if (_planetLinear is not { } linear) break;
                    var finished = PlanetRender.Finished(linear, CurrentSharpen());
                    _planetFinished = finished;
                    Volatile.Write(ref _planetJpeg, PlanetRender.Jpeg(finished));
                    _context.Post(_ => PlanetSeq++, null);
                }
            }
            catch (Exception)
            {
                // The next change tries again.
            }
            finally
            {
                Volatile.Write(ref _planetRendering, 0);
            }
        });
    }

    // --- saving --------------------------------------------------------------------------------

    private string PlanetFolder => Path.Combine(_settings.FolderPath, "planets");

    /// <summary>E.g. "Jupiter 2026-12-06 2214".</summary>
    private string PlanetFileStem()
    {
        string what = SelectedPlanet?.ToString() ?? (_video is SimulatedVideoSource ? "Jupiter"
            : SelectedObject?.Object.Name is { Length: > 0 } n ? n : "Planet");
        foreach (char c in Path.GetInvalidFileNameChars()) what = what.Replace(c, '-');
        var when = (_planetUtc ?? DateTime.UtcNow).ToLocalTime();
        return string.Create(CultureInfo.InvariantCulture, $"{what} {when:yyyy-MM-dd HHmm}");
    }

    /// <summary>The planet picture as 16-bit PNG, or null before the first recording.</summary>
    public byte[]? PlanetPng() => _planetFinished is { } img ? PngWriter.Write16(img) : null;

    /// <summary>A file name for the planet picture.</summary>
    public string PlanetFileName() => (_planetName.Length > 0 ? _planetName : PlanetFileStem()) + ".png";

    [RelayCommand]
    private async Task SavePlanetAsync()
    {
        if (_planetFinished is null) { AddLog("Record the planet first.", isError: true); return; }
        if (_settings.ReadOnly) { AddLog("This run doesn't save files.", isError: true); return; }
        string path = Path.Combine(PlanetFolder, PlanetFileName());
        try
        {
            var bytes = await Task.Run(PlanetPng);
            if (bytes is null) return;
            Directory.CreateDirectory(PlanetFolder);
            await File.WriteAllBytesAsync(path, bytes);
            AddLog($"Planet saved: {path}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AddLog($"The planet couldn't be saved: {e.Message}", isError: true);
        }
    }

    /// <summary>Stops the video when the telescope's session ends.</summary>
    private async Task ShutdownVideoAsync()
    {
        if (_video is null) return;
        await StopVideoAsync();
    }
}
