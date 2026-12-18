using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Camera;
using OpenGoTo.Core.Camera.Video;
using OpenGoTo.Core.Imaging;
using OpenGoTo.Core.Mount;
using OpenGoTo.Core.Optics;

namespace OpenGoTo.Core.Session;

/// <summary>
/// The camera and its live stack: frames are taken one after another on the thread pool, lined up and added
/// to a running average, and the stack is turned into a picture the page shows. Frames taken while the
/// telescope moves are left out; after a GoTo a new stack begins.
/// </summary>
public partial class TelescopeSession
{
    /// <summary>How many frames make a master dark.</summary>
    public const int DarkFrameCount = 10;

    /// <summary>How long after the telescope stops before frames count again (the tube stops shaking).</summary>
    private const int MotionSettleMs = 1000;

    /// <summary>Arrow-button moves this recent don't count as a GoTo (the mount's status may still say slewing).</summary>
    private const int ArrowGraceMs = 3000;

    /// <summary>Where M 51 is: what the simulated camera shows with no telescope and nothing selected.</summary>
    private static readonly EquatorialCoordinates DefaultCameraField = new(13.498, 47.195);

    private ICamera? _camera;
    private CancellationTokenSource? _captureCts;
    private Task? _captureTask;
    private int _captureRun;
    private CancellationTokenSource? _darkCts;
    private readonly LiveStackRunner _stackRunner = new();
    private DarkLibrary? _darks;
    private byte[]? _latestFrameJpeg;
    private DateTime? _stackStartUtc;

    // Motion: written on the session thread, read by the capture loop.
    private volatile bool _motionNow;
    private long _motionEndedTicks = long.MinValue / 2;
    private long _lastArrowTicks = long.MinValue / 2;
    private int _slewEpoch;
    // The slew epoch of the frames in the stack (the processing loop's own).
    private int _stackEpoch;

    // Re-rendering after a stretch change, without a new frame.
    private int _rendering;
    private volatile bool _renderAgain;

    [ObservableProperty] private bool _isCameraConnected;
    [ObservableProperty] private string _cameraDescription = "";

    /// <summary>What the camera is doing, e.g. "Exposing 5 s" or "Paused while the telescope moves".</summary>
    [ObservableProperty] private string _cameraState = "Not connected";
    [ObservableProperty] private string _cameraError = "";
    [ObservableProperty] private bool _isStacking;
    [ObservableProperty] private bool _isTakingDarks;

    /// <summary>Goes up each time there is a new picture to show (<see cref="LatestFrameJpeg"/>).</summary>
    [ObservableProperty] private int _cameraFrameSeq;
    [ObservableProperty] private StackStats _stackStats = new(0, 0, 0, 0, null);

    /// <summary>Why the last frame wasn't added (too few stars, didn't line up, the telescope moved); empty when it was.</summary>
    [ObservableProperty] private string _lastFrameProblem = "";
    [ObservableProperty] private bool _cameraHasDark;

    /// <summary>The newest picture of the stack (JPEG), or null.</summary>
    public byte[]? LatestFrameJpeg => Volatile.Read(ref _latestFrameJpeg);

    /// <summary>The connected camera's sensor and limits, or null.</summary>
    public CameraInfo? CameraInfo => IsCameraConnected ? _camera?.Info : null;

    /// <summary>The pixel size in use (µm): the one typed in, else the driver's; null when neither is known.</summary>
    public double? CameraEffectivePixelUm => SensorField.EffectivePixelUm(_settings.CameraPixelSizeUm, CameraInfo?.PixelUm);

    /// <summary>What the camera sees at the current bin and focal length, or null without a camera or pixel size.</summary>
    public SensorField? CameraField => CameraInfo is { } info
        ? SensorField.Of(info.W, info.H, CameraEffectivePixelUm, CameraBin, _settings.TelescopeFocalLengthMm, _settings.ReducerFactor)
        : null;

    /// <summary>The bins this camera can be used at.</summary>
    public IReadOnlyList<int> CameraBins => CameraInfo is { } info ? FrameConverter.AllowedBins(info.Layout) : [1, 2, 3, 4];

    /// <summary>The stars' median size in the latest frame, in arc seconds; null when unknown.</summary>
    public double? StackFwhmArcsec => StackStats.FwhmPx is { } px && CameraField is { } f ? px * f.ArcsecPerPx : null;

    // --- settings ------------------------------------------------------------------------------

    public CameraKind CameraConnection
    {
        get => _settings.CameraConnection;
        set { if (SetCameraSetting(value, _settings.CameraConnection, v => _settings.CameraConnection = v)) ForgetPixelSize(); }
    }

    public string CameraAscomDriver
    {
        get => _settings.CameraAscomDriver;
        set { if (SetCameraSetting((value ?? "").Trim(), _settings.CameraAscomDriver, v => _settings.CameraAscomDriver = v)) ForgetPixelSize(); }
    }

    public string CameraHost
    {
        get => _settings.CameraHost;
        set { if (SetCameraSetting((value ?? "").Trim(), _settings.CameraHost, v => _settings.CameraHost = v)) ForgetPixelSize(); }
    }

    public int CameraPort
    {
        get => _settings.CameraPort;
        set => SetCameraSetting(Math.Clamp(value, 1, 65535), _settings.CameraPort, v => _settings.CameraPort = v);
    }

    public int CameraDevice
    {
        get => _settings.CameraDevice;
        set { if (SetCameraSetting(Math.Clamp(value, 0, 99), _settings.CameraDevice, v => _settings.CameraDevice = v)) ForgetPixelSize(); }
    }

    /// <summary>Each frame's exposure in seconds, within what the camera allows.</summary>
    public double CameraExposureSec
    {
        get => _settings.CameraExposureSec;
        set
        {
            double v = Math.Round(Math.Clamp(value, 0.001, 600), 3);
            if (CameraInfo is { } info) v = info.ClampExposure(v);
            if (SetCameraSetting(v, _settings.CameraExposureSec, x => _settings.CameraExposureSec = x)) OnCaptureSettingsChanged();
        }
    }

    /// <summary>The camera's gain; -1 for its own default.</summary>
    public int CameraGain
    {
        get => _settings.CameraGain;
        set
        {
            int v = value < 0 ? -1 : CameraInfo is { } info ? info.ClampGain(value) : value;
            if (SetCameraSetting(v, _settings.CameraGain, x => _settings.CameraGain = x)) OnCaptureSettingsChanged();
        }
    }

    /// <summary>The size of one picture pixel in sensor pixels (only the bins the camera allows).</summary>
    public int CameraBin
    {
        get => _settings.CameraBin;
        set
        {
            int v = CameraInfo is { } info ? FrameConverter.ClampBin(info.Layout, value) : Math.Clamp(value, 1, 4);
            if (SetCameraSetting(v, _settings.CameraBin, x => _settings.CameraBin = x)) OnCaptureSettingsChanged();
        }
    }

    /// <summary>The sensor's pixel size (µm) typed in; 0 to use the driver's.</summary>
    public double CameraPixelSizeUm
    {
        get => _settings.CameraPixelSizeUm;
        set
        {
            double v = value <= 0 || double.IsNaN(value) ? 0 : Math.Round(Math.Clamp(value, 0.5, 30), 2);
            if (SetCameraSetting(v, _settings.CameraPixelSizeUm, x => _settings.CameraPixelSizeUm = x)) OnFieldChanged();
        }
    }

    /// <summary>A focal reducer's factor (0.63 for the usual SCT reducer), 1 for none.</summary>
    public double ReducerFactor
    {
        get => _settings.ReducerFactor;
        set
        {
            double v = double.IsNaN(value) ? 1 : Math.Round(Math.Clamp(value, 0.2, 3), 3);
            if (SetCameraSetting(v, _settings.ReducerFactor, x => _settings.ReducerFactor = x)) OnFieldChanged();
        }
    }

    public bool CameraRejectOutliers
    {
        get => _settings.CameraRejectOutliers;
        set => SetCameraSetting(value, _settings.CameraRejectOutliers, x => _settings.CameraRejectOutliers = x);
    }

    public bool CameraRemoveGradient
    {
        get => _settings.CameraRemoveGradient;
        set { if (SetCameraSetting(value, _settings.CameraRemoveGradient, x => _settings.CameraRemoveGradient = x)) RerenderStack(); }
    }

    /// <summary>Where the picture puts the sky background, 0.02 (dark) to 0.6 (bright).</summary>
    public double StretchBrightness
    {
        get => _settings.StretchBrightness;
        set { if (SetCameraSetting(Math.Round(Math.Clamp(value, 0.02, 0.6), 3), _settings.StretchBrightness, x => _settings.StretchBrightness = x)) RerenderStack(); }
    }

    /// <summary>How far below the sky (noise levels) black sits, 0 to 10.</summary>
    public double StretchBlackClip
    {
        get => _settings.StretchBlackClip;
        set { if (SetCameraSetting(Math.Round(Math.Clamp(value, 0, 10), 2), _settings.StretchBlackClip, x => _settings.StretchBlackClip = x)) RerenderStack(); }
    }

    /// <summary>Colour saturation, 0 (grey) to 3.</summary>
    public double StretchSaturation
    {
        get => _settings.StretchSaturation;
        set { if (SetCameraSetting(Math.Round(Math.Clamp(value, 0, 3), 2), _settings.StretchSaturation, x => _settings.StretchSaturation = x)) RerenderStack(); }
    }

    public bool ResetStackOnSlew
    {
        get => _settings.ResetStackOnSlew;
        set => SetCameraSetting(value, _settings.ResetStackOnSlew, x => _settings.ResetStackOnSlew = x);
    }

    private bool SetCameraSetting<T>(T value, T current, Action<T> store, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(value, current)) return false;
        store(value);
        _settings.Save();
        OnPropertyChanged(name);
        return true;
    }

    /// <summary>A different camera: the pixel size typed for the old one no longer applies.</summary>
    private void ForgetPixelSize()
    {
        if (_settings.CameraPixelSizeUm == 0) return;
        _settings.CameraPixelSizeUm = 0;
        _settings.Save();
        OnPropertyChanged(nameof(CameraPixelSizeUm));
        OnFieldChanged();
    }

    private void OnFieldChanged()
    {
        OnPropertyChanged(nameof(CameraEffectivePixelUm));
        OnPropertyChanged(nameof(CameraField));
        OnPropertyChanged(nameof(StackFwhmArcsec));
    }

    /// <summary>Exposure, gain or bin changed: frames from before don't match the new ones, so a new stack begins.</summary>
    private void OnCaptureSettingsChanged()
    {
        OnFieldChanged();
        UpdateDarkState();
        if (_stackRunner.Stack.Frames > 0) ResetStack();
    }

    private StretchSettings CurrentStretch() =>
        new(_settings.StretchBrightness, _settings.StretchBlackClip, _settings.StretchSaturation);

    private DarkLibrary Darks => _darks ??= new DarkLibrary(Path.Combine(_settings.FolderPath, "camera-darks"));

    /// <summary>What the next exposures use, within what this camera allows.</summary>
    private (double Exposure, int Gain, int HardwareBin, int SoftBin) CaptureSettings(CameraInfo info)
    {
        double exposure = info.ClampExposure(_settings.CameraExposureSec);
        int gain = _settings.CameraGain < 0 ? info.GainDefault : info.ClampGain(_settings.CameraGain);
        int bin = FrameConverter.ClampBin(info.Layout, _settings.CameraBin);
        // A monochrome camera bins in hardware when it can; colour is binned here, after the colour is made.
        int hardware = info.Layout == PixelLayout.Mono && bin > 1 && bin <= info.MaxHardwareBin ? bin : 1;
        return (exposure, gain, hardware, hardware > 1 ? 1 : bin);
    }

    private void UpdateDarkState()
    {
        if (CameraInfo is not { } info) { CameraHasDark = false; return; }
        var (exposure, gain, hardware, _) = CaptureSettings(info);
        CameraHasDark = Darks.Has(new DarkKey(info.W / hardware, info.H / hardware, info.Layout, exposure, gain, hardware));
    }

    // --- connecting ----------------------------------------------------------------------------

    /// <summary>The ZWO SDK the session uses (tests set their own); ZWO's library when null.</summary>
    public IAsiApi? AsiApi { get; set; }

    // One camera for every mode: Connect turns it on, and switching between Deep sky, Planets and Daytime
    // opens it the way that mode needs (single exposures, or video) by itself.
    private readonly SemaphoreSlim _cameraSwitch = new(1, 1);

    /// <summary>Whether the camera is on: connected, in whichever way the mode uses it.</summary>
    [ObservableProperty] private bool _isCameraOn;

    /// <summary>The camera's name while it is on, e.g. "ZWO ASI662MC".</summary>
    [ObservableProperty] private string _cameraName = "";

    /// <summary>Set while the camera is being connected or switched to another mode.</summary>
    [ObservableProperty] private bool _isCameraBusy;

    [RelayCommand]
    private async Task ConnectCameraAsync()
    {
        if (IsCameraBusy) return;
        bool ok = await OpenCameraForModeAsync(quiet: false);
        if (_settings.CameraOn != ok)
        {
            _settings.CameraOn = ok;
            _settings.Save();
        }
    }

    /// <summary>Connects the camera again if it was on when the server last stopped (no dialog if it isn't there).</summary>
    public async Task ResumeCameraAsync()
    {
        if (!_settings.CameraOn || IsCameraOn || IsCameraBusy) return;
        AddLog("Connecting the camera again, as it was when the server stopped.");
        await OpenCameraForModeAsync(quiet: true);
    }

    /// <summary>
    /// Opens the camera the way the current mode uses it (letting go of the other way first). False when it
    /// couldn't: the reason goes to the log, and, unless <paramref name="quiet"/>, a dialog.
    /// </summary>
    private async Task<bool> OpenCameraForModeAsync(bool quiet)
    {
        await _cameraSwitch.WaitAsync();
        IsCameraBusy = true;
        CameraError = "";
        try
        {
            bool video = _settings.CameraMode != CameraMode.DeepSky;
            if (video)
            {
                if (_camera is not null) await ReleaseDeepSkyCameraAsync();
                if (_video is not null) { ApplyVideoControls(); return MarkCameraOn(_video.Description); }
                VideoState = "Looking for the camera...";
                var source = await CreateVideoSourceAsync();
                if (!await StartVideoSourceAsync(source, quiet)) return MarkCameraOff();
                return MarkCameraOn(source.Description);
            }
            if (_video is not null) await StopVideoAsync();
            if (_camera is not null) return MarkCameraOn(_camera.Info.Name);
            CameraState = "Looking for the camera...";
            var camera = await CreateCameraAsync();
            if (!await ConnectDeepSkyCameraAsync(camera, quiet)) return MarkCameraOff();
            return MarkCameraOn(camera.Info.Name);
        }
        catch (Exception e) when (e is InvalidOperationException or PlatformNotSupportedException or IOException)
        {
            CameraState = "Not connected";
            VideoState = "Not connected";
            ReportCameraProblem(e.Message, quiet);
            return MarkCameraOff();
        }
        finally
        {
            IsCameraBusy = false;
            _cameraSwitch.Release();
        }
    }

    private bool MarkCameraOn(string name)
    {
        IsCameraOn = true;
        CameraName = name;
        return true;
    }

    private bool MarkCameraOff()
    {
        IsCameraOn = false;
        CameraName = "";
        return false;
    }

    /// <summary>The mode changed: if the camera is on, it is opened the way the new mode uses it.</summary>
    private async Task SwitchCameraModeAsync(CameraMode from, CameraMode to)
    {
        if (!IsCameraOn)
        {
            // Not on (or put there by a test): just let go of what the new mode doesn't use.
            if (to != CameraMode.DeepSky && _camera is not null) await ReleaseDeepSkyCameraAsync();
            if (to == CameraMode.DeepSky && _video is not null) await StopVideoAsync();
            return;
        }
        if (from != CameraMode.DeepSky && to != CameraMode.DeepSky)
        {
            // Planets and Daytime share the video: only the exposure and gain change hands.
            CancelRecordingWith("The camera went to Daytime: the recording was stopped.");
            _liveDisc = null;
            ResetFocus();
            ApplyVideoControls();
            return;
        }
        if (!await OpenCameraForModeAsync(quiet: false))
            AddLog("The camera is off: press Connect camera to try again.");
    }

    /// <summary>The video camera for Planets and Daytime: the same camera as for deep sky where it streams video.</summary>
    private async Task<IVideoSource> CreateVideoSourceAsync()
    {
        var kind = _settings.CameraConnection;
        // ZWO's ASCOM driver can't run here, but its camera is reached through ZWO's library, as for deep sky.
        if (kind == CameraKind.AscomDriver && AscomInProcCheck.WouldCrash(_settings.CameraAscomDriver)) kind = CameraKind.Auto;
        switch (kind)
        {
            case CameraKind.Simulator:
                return NewSimulatedVideo();
            case CameraKind.Video:
                return _settings.VideoDevice switch
                {
                    "" => throw new InvalidOperationException("Choose the video camera under Other cameras first."),
                    SimulatedVideoId => NewSimulatedVideo(),
                    var id => VideoDevices.Create(id),
                };
            case CameraKind.AscomDriver:
            case CameraKind.Alpaca:
                throw new InvalidOperationException(
                    "An ASCOM camera takes single exposures only, so it can't stream the video Planets and Daytime use. " +
                    "Use Deep sky with it, or choose a ZWO or USB video camera under Other cameras.");
            default:
            {
                if (!VideoDevices.Supported) throw new PlatformNotSupportedException("Video works on Windows and Linux; macOS isn't supported yet.");
                var api = AsiApi ?? await Task.Run(() => AsiSdk.Shared);
                if (api is not null && await Task.Run(() => ZwoSource.List(api)) is { Count: > 0 } zwo)
                    return new ZwoSource(zwo[0].Id, zwo[0].Name, api);
                // A USB video camera chosen before Connect found cameras by itself.
                if (_settings.VideoDevice is { Length: > 0 } device)
                    return device == SimulatedVideoId ? NewSimulatedVideo() : VideoDevices.Create(device);
                throw new IOException("No ZWO camera was found for video. Check that it is plugged in. " +
                    (api is null ? ZwoSource.MissingLibraryMessage + " " : "") +
                    "For a USB video camera, choose it under Other cameras.");
            }
        }
    }

    private async Task<ICamera> CreateCameraAsync()
    {
        switch (_settings.CameraConnection)
        {
            case CameraKind.Simulator:
                return NewSimulatedCamera();
            case CameraKind.AscomDriver:
            {
                string driver = _settings.CameraAscomDriver;
                if (string.IsNullOrWhiteSpace(driver)) throw new InvalidOperationException("Choose the camera's ASCOM driver first.");
                // ZWO's ASCOM driver can't be loaded here (it would close the server), but its camera can be
                // reached through ZWO's own library instead: use that, and next time just find it.
                if (AscomInProcCheck.WouldCrash(driver))
                {
                    if (await Task.Run(() => ZwoCamera.List(AsiApi)) is { Count: > 0 } zwo)
                    {
                        AddLog($"{driver} can't run inside OpenGoTo, so the camera is reached through ZWO's own library instead.");
                        CameraConnection = CameraKind.Auto;
                        return new ZwoCamera(zwo[0].Id, AsiApi);
                    }
                    throw new InvalidOperationException(AscomInProcCheck.Message($"The camera's driver ({driver})") +
                        " If it is a ZWO camera, plug it in and choose Find automatically.");
                }
                return AscomCamera.ForDriver(driver);
            }
            case CameraKind.Alpaca:
                return string.IsNullOrWhiteSpace(_settings.CameraHost)
                    ? throw new InvalidOperationException("Enter the Alpaca camera's address first.")
                    : AscomCamera.ForAlpaca(_settings.CameraHost, _settings.CameraPort, _settings.CameraDevice);
            case CameraKind.Video:
                throw new InvalidOperationException("A USB video camera streams video only: use it in Planets or Daytime. " +
                    "For deep sky, choose another camera under Other cameras.");
            default:
                return await FindCameraAsync();
        }
    }

    /// <summary>One click: a ZWO camera plugged in, else the first Alpaca camera on the network.</summary>
    private async Task<ICamera> FindCameraAsync()
    {
        var api = AsiApi ?? await Task.Run(() => AsiSdk.Shared);
        if (api is not null && await Task.Run(() => ZwoCamera.List(api)) is { Count: > 0 } zwo)
        {
            if (zwo.Count > 1) AddLog($"{zwo.Count} ZWO cameras are plugged in: using {zwo[0].Name}.");
            return new ZwoCamera(zwo[0].Id, api);
        }
        IReadOnlyList<AlpacaCameraInfo> alpaca = [];
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            alpaca = await AscomCamera.DiscoverAlpacaAsync(cts.Token);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Nothing on the network, or no network.
        }
        if (alpaca.Count > 0)
        {
            var a = alpaca[0];
            return AscomCamera.ForAlpaca(a.Host, a.Port, a.DeviceNumber);
        }
        throw new IOException("No camera was found. Check that it is plugged in (and powered, for a cooled camera). " +
            (api is null ? ZwoSource.MissingLibraryMessage + " " : "") +
            "For a camera of another brand, choose it under Other cameras.");
    }

    /// <summary>Shows why the camera didn't connect: on the page, in the log, and (unless quiet) in a dialog.</summary>
    private void ReportCameraProblem(string message, bool quiet = false)
    {
        CameraError = message;
        AddLog(message, isError: true);
        if (!quiet) _prompt.Notify("Camera", message, PromptStyle.Warning);
    }

    /// <summary>Connects to <paramref name="camera"/> and makes it the session's camera for deep sky (tests pass their own).</summary>
    public async Task UseCameraAsync(ICamera camera)
    {
        if (await ConnectDeepSkyCameraAsync(camera, quiet: false)) MarkCameraOn(camera.Info.Name);
    }

    private async Task<bool> ConnectDeepSkyCameraAsync(ICamera camera, bool quiet)
    {
        if (_camera is not null) await ReleaseDeepSkyCameraAsync();
        // One way at a time: the video lets go of the camera.
        if (_video is not null) await StopVideoAsync();
        CameraError = "";
        CameraState = "Connecting...";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await camera.ConnectAsync(cts.Token);
        }
        catch (Exception e)
        {
            try { await camera.DisposeAsync(); } catch (Exception) { }
            CameraState = "Not connected";
            ReportCameraProblem($"The camera didn't connect: {e.Message}", quiet);
            return false;
        }

        _camera = camera;
        var info = camera.Info;
        // Keep the settings within what this camera can do.
        _settings.CameraBin = FrameConverter.ClampBin(info.Layout, _settings.CameraBin);
        _settings.CameraExposureSec = info.ClampExposure(_settings.CameraExposureSec);
        if (_settings.CameraGain >= 0) _settings.CameraGain = info.ClampGain(_settings.CameraGain);
        _settings.Save();
        ClearStack();
        IsCameraConnected = true;
        CameraDescription = camera.Description;
        CameraState = "Connected: press Start";
        foreach (var name in new[] { nameof(CameraExposureSec), nameof(CameraGain), nameof(CameraBin), nameof(CameraInfo), nameof(CameraBins) })
            OnPropertyChanged(name);
        OnFieldChanged();
        UpdateDarkState();
        string pixel = info.PixelUm is { } um ? $", {um:0.##} µm pixels" : ", pixel size not given";
        AddLog($"Camera connected: {camera.Description} ({info.W}×{info.H}, {info.LayoutText}{pixel}).");
        return true;
    }

    /// <summary>Turns the camera off, whichever way it is in use; it stays off when the server starts again.</summary>
    [RelayCommand]
    public async Task DisconnectCameraAsync()
    {
        await _cameraSwitch.WaitAsync();
        try
        {
            await ReleaseDeepSkyCameraAsync();
            if (_video is not null) await StopVideoAsync();
            MarkCameraOff();
        }
        finally
        {
            _cameraSwitch.Release();
        }
        if (_settings.CameraOn)
        {
            _settings.CameraOn = false;
            _settings.Save();
        }
    }

    /// <summary>Lets go of the camera's deep-sky connection (stopping the stack), e.g. for video.</summary>
    private async Task ReleaseDeepSkyCameraAsync()
    {
        _darkCts?.Cancel();
        await StopCaptureAsync();
        var camera = _camera;
        _camera = null;
        if (camera is not null)
        {
            try { await camera.DisposeAsync(); } catch (Exception) { }
            AddLog("Camera disconnected.");
        }
        IsCameraConnected = false;
        CameraDescription = "";
        CameraState = "Not connected";
        CameraHasDark = false;
        OnPropertyChanged(nameof(CameraInfo));
        OnPropertyChanged(nameof(CameraBins));
        OnFieldChanged();
    }

    private SimulatedCamera NewSimulatedCamera() =>
        new(CameraPointingNow, () => _settings.TelescopeFocalLengthMm * _settings.ReducerFactor, Catalog);

    /// <summary>Where the telescope points for the simulated camera: the mount's position, else what is selected.</summary>
    private CameraPointing CameraPointingNow()
    {
        var utc = DateTime.UtcNow;
        var site = Site;
        var at = _lastStatus?.Position ?? SelectedObject?.Object.GetPositionOfDate(utc, site) ?? DefaultCameraField;
        return new CameraPointing(at, utc, site, IsEquatorialMount);
    }

    // --- stacking ------------------------------------------------------------------------------

    [RelayCommand]
    private void StartStacking()
    {
        if (_camera is null) { AddLog("Connect the camera first.", isError: true); return; }
        if (_captureTask is not null || IsTakingDarks) return;
        var camera = _camera;
        var cts = new CancellationTokenSource();
        int run = ++_captureRun;
        _captureCts = cts;
        _stackEpoch = Volatile.Read(ref _slewEpoch);
        IsStacking = true;
        CameraError = "";
        CameraState = "Starting...";
        _captureTask = Task.Run(() => CaptureLoopAsync(camera, run, cts.Token));
    }

    [RelayCommand]
    private async Task PauseStackingAsync()
    {
        _darkCts?.Cancel();
        await StopCaptureAsync();
        if (_camera is not null) CameraState = "Paused";
    }

    private async Task StopCaptureAsync()
    {
        var cts = _captureCts;
        var task = _captureTask;
        _captureCts = null;
        _captureTask = null;
        _captureRun++; // anything the old loop still posts is ignored
        IsStacking = false;
        if (cts is null) return;
        cts.Cancel();
        try
        {
            if (task is not null) await task.WaitAsync(TimeSpan.FromSeconds(20));
        }
        catch (Exception)
        {
            // It stops on its own; a camera that doesn't answer the abort shouldn't hold the session.
        }
        cts.Dispose();
    }

    [RelayCommand]
    private void ResetStack()
    {
        ClearStack();
        if (IsCameraConnected) AddLog("Starting a new stack.");
    }

    private void ClearStack()
    {
        _stackRunner.Reset();
        Volatile.Write(ref _latestFrameJpeg, null);
        _stackStartUtc = null;
        StackStats = _stackRunner.Stack.Stats;
        LastFrameProblem = "";
        CameraFrameSeq++;
        OnPropertyChanged(nameof(StackFwhmArcsec));
    }

    /// <summary>Runs <paramref name="action"/> on the session thread, unless the capture run it belongs to has ended.</summary>
    private void PostForRun(int run, Action action) =>
        _context.Post(_ => { if (run == _captureRun) action(); }, null);

    private sealed record CapturedFrame(RawFrame Frame, int SoftBin, int Epoch);

    private async Task CaptureLoopAsync(ICamera camera, int run, CancellationToken ct)
    {
        var frames = Channel.CreateBounded<CapturedFrame>(new BoundedChannelOptions(1)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait,
        });
        // The next exposure runs while the last frame is lined up and stacked.
        var processing = Task.Run(() => ProcessLoopAsync(frames.Reader, run, ct));
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (_motionNow || Environment.TickCount64 < Volatile.Read(ref _motionEndedTicks) + MotionSettleMs)
                {
                    PostForRun(run, () => CameraState = "Paused while the telescope moves");
                    await Task.Delay(250, ct);
                    continue;
                }
                var (exposure, gain, hardware, soft) = CaptureSettings(camera.Info);
                int epoch = Volatile.Read(ref _slewEpoch);
                long started = Environment.TickCount64;
                PostForRun(run, () => CameraState = $"Exposing {FormatExposure(exposure)}");
                var frame = await camera.ExposeAsync(exposure, gain, hardware, ct);
                bool moved = _motionNow || Volatile.Read(ref _motionEndedTicks) + MotionSettleMs > started
                    || Volatile.Read(ref _slewEpoch) != epoch;
                if (moved)
                {
                    PostForRun(run, () => LastFrameProblem = "The telescope moved during this frame, so it was left out.");
                    continue;
                }
                await frames.Writer.WriteAsync(new CapturedFrame(frame, soft, epoch), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            PostForRun(run, () => _ = StopAfterCameraErrorAsync(e.Message));
        }
        finally
        {
            frames.Writer.TryComplete();
            try { await processing; } catch (Exception) { }
        }
    }

    private async Task StopAfterCameraErrorAsync(string message)
    {
        CameraError = $"The camera stopped: {message}";
        AddLog(CameraError, isError: true);
        await StopCaptureAsync();
        if (_camera is not null) CameraState = "Stopped";
    }

    private async Task ProcessLoopAsync(ChannelReader<CapturedFrame> reader, int run, CancellationToken ct)
    {
        await foreach (var captured in reader.ReadAllAsync(CancellationToken.None))
        {
            if (ct.IsCancellationRequested) continue;
            try
            {
                ProcessFrame(captured, run);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                PostForRun(run, () =>
                {
                    LastFrameProblem = $"This frame couldn't be used: {e.Message}";
                    AddLog(LastFrameProblem, isError: true);
                });
            }
        }
    }

    private void ProcessFrame(CapturedFrame captured, int run)
    {
        var frame = captured.Frame;
        bool slewReset = false;
        if (captured.Epoch != _stackEpoch)
        {
            _stackEpoch = captured.Epoch;
            if (_settings.ResetStackOnSlew && _stackRunner.Stack.Frames > 0)
            {
                _stackRunner.Reset();
                slewReset = true;
            }
        }
        var image = FrameConverter.ToImage(frame, captured.SoftBin, Darks.Get(DarkKey.Of(frame)));
        _stackRunner.Stack.RejectOutliers = _settings.CameraRejectOutliers;
        var result = _stackRunner.Add(image, frame.ExposureSec);
        var stretch = CurrentStretch();
        byte[]? jpeg = result.Added
            ? _stackRunner.Render(stretch, _settings.CameraRemoveGradient)
            : _stackRunner.Stack.Frames == 0
                // Nothing stacked yet (too few stars): show the frame itself, so there is something to focus on.
                ? JpegEncoder.Encode(Stretch.ToBytes(image, stretch, null), image.W, image.H, image.Channels)
                : null;
        if (jpeg is not null) Volatile.Write(ref _latestFrameJpeg, jpeg);
        var stats = _stackRunner.Stack.Stats;
        PostForRun(run, () =>
        {
            if (slewReset || stats.Frames == 1 && result.Added) _stackStartUtc = frame.StartUtc;
            if (slewReset) AddLog("The telescope moved: starting a new stack.");
            else if (result.Restarted) AddLog("The view changed: starting a new stack.");
            StackStats = stats;
            LastFrameProblem = result.Problem;
            if (jpeg is not null) CameraFrameSeq++;
            OnPropertyChanged(nameof(StackFwhmArcsec));
        });
    }

    /// <summary>Redraws the stack with new stretch settings, without waiting for the next frame.</summary>
    private void RerenderStack()
    {
        if (_stackRunner.Stack.Frames == 0) return;
        _renderAgain = true;
        if (Interlocked.Exchange(ref _rendering, 1) == 1) return;
        _ = Task.Run(() =>
        {
            try
            {
                while (_renderAgain)
                {
                    _renderAgain = false;
                    if (_stackRunner.Render(CurrentStretch(), _settings.CameraRemoveGradient) is not { } jpeg) continue;
                    Volatile.Write(ref _latestFrameJpeg, jpeg);
                    _context.Post(_ => CameraFrameSeq++, null);
                }
            }
            catch (Exception)
            {
                // The next frame draws it again.
            }
            finally
            {
                Volatile.Write(ref _rendering, 0);
            }
        });
    }

    private static string FormatExposure(double seconds) =>
        seconds >= 1 ? string.Create(CultureInfo.InvariantCulture, $"{seconds:0.#} s")
                     : string.Create(CultureInfo.InvariantCulture, $"{seconds * 1000:0.#} ms");

    // --- the telescope moving ------------------------------------------------------------------

    partial void OnIsSlewingChanged(bool value)
    {
        // A slew the arrow buttons didn't make is a GoTo (or a park): the view is somewhere new.
        if (value && _movingAxes.Count == 0 && Environment.TickCount64 - _lastArrowTicks > ArrowGraceMs)
            Interlocked.Increment(ref _slewEpoch);
        UpdateCameraMotion();
    }

    partial void OnIsFollowingChanged(bool value)
    {
        if (value) Interlocked.Increment(ref _slewEpoch);
        UpdateCameraMotion();
    }

    /// <summary>Called when a GoTo is sent, before the mount's status says it is slewing.</summary>
    private void NoteCameraGoto()
    {
        Interlocked.Increment(ref _slewEpoch);
        // Count it as moving for a moment, until the mount's status says it is slewing (or the slew was short).
        Volatile.Write(ref _motionEndedTicks, Environment.TickCount64 + 2000);
    }

    /// <summary>The arrow buttons started or stopped the telescope.</summary>
    private void NoteArrowMotion()
    {
        _lastArrowTicks = Environment.TickCount64;
        UpdateCameraMotion();
    }

    private void UpdateCameraMotion()
    {
        bool moving = IsSlewing || IsFollowing || _movingAxes.Count > 0;
        if (_motionNow && !moving) Volatile.Write(ref _motionEndedTicks, Environment.TickCount64);
        _motionNow = moving;
    }

    // --- darks ---------------------------------------------------------------------------------

    [RelayCommand]
    private async Task TakeDarksAsync()
    {
        if (_camera is not { } camera) { AddLog("Connect the camera first.", isError: true); return; }
        if (IsTakingDarks) return;
        var (exposure, gain, hardware, _) = CaptureSettings(camera.Info);
        double minutes = DarkFrameCount * exposure / 60;
        string time = minutes >= 1 ? $"about {Math.Ceiling(minutes):0} min" : "under a minute";
        if (!await _prompt.ConfirmAsync("Take darks",
                $"Cover the telescope (the lens cap or a cover over the front) so no light reaches the camera, then press Yes.\n\n" +
                $"{DarkFrameCount} frames of {FormatExposure(exposure)} take {time}. Darks are kept for this exposure, gain and bin, " +
                "and used from then on. Take them again if the night gets much warmer or colder.",
                PromptStyle.Question))
            return;
        if (_camera != camera) return;

        bool wasStacking = IsStacking;
        await StopCaptureAsync();
        var cts = new CancellationTokenSource();
        _darkCts = cts;
        IsTakingDarks = true;
        CameraError = "";
        try
        {
            var builder = new DarkLibrary.Builder();
            RawFrame? first = null;
            for (int i = 0; i < DarkFrameCount; i++)
            {
                CameraState = $"Dark {i + 1} of {DarkFrameCount}";
                var frame = await Task.Run(() => camera.ExposeAsync(exposure, gain, hardware, cts.Token));
                builder.Add(frame);
                first ??= frame;
            }
            var master = await Task.Run(builder.Master);
            var key = DarkKey.Of(first!);
            if (_settings.ReadOnly)
                AddLog("Darks taken, but not kept: this run doesn't save files.");
            else
            {
                Darks.Save(key, master);
                AddLog($"Darks taken ({DarkFrameCount} × {FormatExposure(exposure)}). Uncover the telescope.");
            }
            _prompt.Notify("Darks taken", "Uncover the telescope.", PromptStyle.Information);
            UpdateDarkState();
        }
        catch (OperationCanceledException)
        {
            AddLog("Darks stopped.");
        }
        catch (Exception e)
        {
            CameraError = $"Darks failed: {e.Message}";
            AddLog(CameraError, isError: true);
        }
        finally
        {
            IsTakingDarks = false;
            if (_darkCts == cts) _darkCts = null;
            cts.Dispose();
            if (_camera is not null) CameraState = "Paused";
        }
        if (wasStacking && _camera == camera) StartStacking();
    }

    // --- saving --------------------------------------------------------------------------------

    /// <summary>The linear stack as FITS, for Siril and the like; null before the first frame.</summary>
    public byte[]? StackFits() => _stackRunner.Fits(StackCards());

    /// <summary>A file name for the stack, e.g. "M 51 2026-12-06 2214.fits".</summary>
    public string StackFileName()
    {
        string what = SelectedObject?.Object.Name is { Length: > 0 } n ? n : "Stack";
        foreach (char c in Path.GetInvalidFileNameChars()) what = what.Replace(c, '-');
        var when = (_stackStartUtc ?? DateTime.UtcNow).ToLocalTime();
        return string.Create(CultureInfo.InvariantCulture, $"{what} {when:yyyy-MM-dd HHmm}.fits");
    }

    [RelayCommand]
    private async Task SaveStackAsync()
    {
        if (_stackRunner.Stack.Frames == 0) { AddLog("Nothing is stacked yet.", isError: true); return; }
        if (_settings.ReadOnly) { AddLog("This run doesn't save files.", isError: true); return; }
        string folder = Path.Combine(_settings.FolderPath, "camera-stacks");
        string path = Path.Combine(folder, StackFileName());
        try
        {
            var bytes = await Task.Run(StackFits);
            if (bytes is null) return;
            Directory.CreateDirectory(folder);
            await File.WriteAllBytesAsync(path, bytes);
            AddLog($"Stack saved: {path}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AddLog($"The stack couldn't be saved: {e.Message}", isError: true);
        }
    }

    private List<(string, object, string)> StackCards()
    {
        var stats = _stackRunner.Stack.Stats;
        var cards = new List<(string, object, string)>
        {
            ("EXPTIME", Math.Round(stats.TotalExposureSec, 3), "total exposure (s)"),
            ("STACKCNT", stats.Frames, "frames stacked"),
            ("FOCALLEN", Math.Round(_settings.TelescopeFocalLengthMm * _settings.ReducerFactor, 1), "effective focal length (mm)"),
        };
        if (_stackStartUtc is { } start)
            cards.Add(("DATE-OBS", start.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture), "UTC start of the first frame"));
        if (SelectedObject?.Object.Name is { Length: > 0 } name) cards.Add(("OBJECT", name, ""));
        if (_lastStatus?.Position is { } at)
        {
            cards.Add(("RA", Math.Round(at.RaHours * 15, 5), "telescope RA of date (deg)"));
            cards.Add(("DEC", Math.Round(at.DecDeg, 5), "telescope Dec of date (deg)"));
        }
        if (CameraInfo is { } info)
        {
            cards.Add(("INSTRUME", info.Name, ""));
            if (CameraEffectivePixelUm is { } um)
            {
                double binned = Math.Round(um * FrameConverter.ClampBin(info.Layout, _settings.CameraBin), 3);
                cards.Add(("XPIXSZ", binned, "pixel size with binning (um)"));
                cards.Add(("YPIXSZ", binned, "pixel size with binning (um)"));
            }
        }
        return cards;
    }

    /// <summary>Stops the camera when the telescope's session ends.</summary>
    private async Task ShutdownCameraAsync()
    {
        // Lets go without turning the camera off: it connects again when the server starts.
        if (_camera is null && _captureTask is null) return;
        await ReleaseDeepSkyCameraAsync();
    }
}
