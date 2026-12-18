using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenGoTo.Core.Aircraft;
using OpenGoTo.Core.Mount;
using OpenGoTo.Core.Tracking;

namespace OpenGoTo.Core.Session;

public enum ConnectionKind
{
    WifiAux,
    HandControllerUsb,
    AuxSerial,
    NexStarTcp,
    SimulatorAux,
    SimulatorHandController,
    // Saved settings store the number, so new kinds go at the end.
    AscomDriver,
    Alpaca,
    SimulatorAlpaca,
}

public sealed record ConnectionOption(ConnectionKind Kind, string Label, string Help)
{
    public bool UsesNetwork => Kind is ConnectionKind.WifiAux or ConnectionKind.NexStarTcp or ConnectionKind.Alpaca;
    public bool UsesSerial => Kind is ConnectionKind.HandControllerUsb or ConnectionKind.AuxSerial;
    public bool IsAux => Kind is ConnectionKind.WifiAux or ConnectionKind.AuxSerial or ConnectionKind.SimulatorAux;
    public bool UsesAscomDriver => Kind is ConnectionKind.AscomDriver;
    public bool UsesAlpaca => Kind is ConnectionKind.Alpaca;

    /// <summary>The usual address for this connection type, or null when it has none.</summary>
    public (string Host, int Port)? DefaultAddress => Kind switch
    {
        ConnectionKind.WifiAux => (AuxMount.DefaultWifiHost, AuxMount.DefaultWifiPort),
        ConnectionKind.NexStarTcp => ("1.2.3.4", 4030),
        ConnectionKind.Alpaca => ("localhost", AscomMount.DefaultAlpacaPort),
        _ => null,
    };

    public static IReadOnlyList<ConnectionOption> All { get; } =
    [
        new(ConnectionKind.WifiAux, "Evolution WiFi (built-in)",
            "Join the telescope's own CELESTRON-xx WiFi network (Direct Connect, host 1.2.3.4). If the mount is on your router instead " +
            "(Celestron's Access Point mode, set up in SkyPortal), use the address the router gave it. " +
            "This app drives the motors itself, so align on 1-3 bright stars before using GoTo. Close SkyPortal first."),
        new(ConnectionKind.HandControllerUsb, "Hand controller USB / serial",
            "USB cable to the NexStar+ hand controller (9600 baud). Align with the hand controller first (e.g. SkyAlign); " +
            "this app then uses the hand controller's own pointing model."),
        new(ConnectionKind.AuxSerial, "AUX / PC port on the mount (serial)",
            "Serial cable to the mount's AUX or PC port (19200 baud). Like WiFi, this app drives the motors and keeps its own alignment."),
        new(ConnectionKind.NexStarTcp, "NexStar protocol over TCP (SkyFi etc.)",
            "A serial-to-WiFi bridge attached to the hand controller, e.g. SkyFi (port 4030)."),
        new(ConnectionKind.AscomDriver, "ASCOM driver (other brands)",
            "Meade, Sky-Watcher, iOptron or any mount with an ASCOM driver installed on this PC (needs the free ASCOM Platform from ascom-standards.org). " +
            "Pick the driver and use its Settings to choose the port and mount model. The mount or its driver keeps the alignment; " +
            "Align here sends it a sync."),
        new(ConnectionKind.Alpaca, "ASCOM Alpaca (network)",
            "A mount or program that serves ASCOM Alpaca on the network, e.g. ASCOM Remote, OnStep or a mount with Alpaca built in. " +
            "Press Find to look for one, or enter its address, port (usually 11111) and device number."),
        new(ConnectionKind.SimulatorAux, "Simulator - Evolution WiFi",
            "Built-in simulated Evolution motors, for trying the app without the telescope."),
        new(ConnectionKind.SimulatorHandController, "Simulator - hand controller",
            "Built-in simulated, already-aligned NexStar+ hand controller."),
        new(ConnectionKind.SimulatorAlpaca, "Simulator - ASCOM equatorial mount",
            "Built-in simulated German equatorial mount, reached through ASCOM Alpaca like a real one. It starts parked."),
    ];
}

/// <summary>Which camera the Camera page uses. Saved settings store the number, so new kinds go at the end.</summary>
public enum CameraKind
{
    None = 0,
    Simulator = 1,
    AscomDriver = 2,
    Alpaca = 3,
    /// <summary>Find the camera: a ZWO camera plugged in, else an Alpaca camera on the network.</summary>
    Auto = 4,
    /// <summary>A USB video camera (<see cref="AppSettings.VideoDevice"/>): Planets and Daytime only.</summary>
    Video = 5,
}

/// <summary>What the Camera page does with the camera: live stacking of faint things, planetary video, or a daytime live view.</summary>
public enum CameraMode
{
    DeepSky = 0,
    Planets = 1,
    /// <summary>Video with the brightness and colour set by themselves: boats, birds, a distant hillside.</summary>
    Daytime = 2,
}

/// <summary>The size steps of the Sky view's map, smallest first.</summary>
public enum MiniMapSize
{
    VerySmall,
    Small,
    Large,
}

public sealed class AppSettings
{
    /// <summary>The telescope's name, shown when one server runs several (e.g. "Ann's 8SE").</summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// On a server driving several telescopes: show where this one points to the others that share theirs,
    /// and see them in this one's sky. Off until the owner turns it on.
    /// </summary>
    public bool ShareActivity { get; set; }

    public double LatitudeDeg { get; set; } = 40.0;
    public double LongitudeDeg { get; set; } = -75.0;
    public double ElevationM { get; set; }
    public bool LocationConfirmed { get; set; }

    public ConnectionKind Connection { get; set; } = ConnectionKind.WifiAux;
    public string Host { get; set; } = AuxMount.DefaultWifiHost;
    public int Port { get; set; } = AuxMount.DefaultWifiPort;
    public string SerialPort { get; set; } = "COM3";

    /// <summary>ProgID of the ASCOM driver last used, e.g. "ASCOM.Celestron.Telescope".</summary>
    public string AscomDriver { get; set; } = "";

    /// <summary>Alpaca device number on the server at Host:Port.</summary>
    public int AlpacaDevice { get; set; }

    public int SlewRate { get; set; } = 7;
    public bool ReverseAzimuthButtons { get; set; }
    public bool ReverseAltitudeButtons { get; set; }
    public double MinGotoAltitudeDeg { get; set; } = GotoAltitudeLimits.DefaultMinDeg;
    public double MaxGotoAltitudeDeg { get; set; } = GotoAltitudeLimits.DefaultMaxDeg;

    /// <summary>Safety: stop the arrow buttons, tracking and following at the GoTo altitude limits (direct motor control).</summary>
    public bool StopAtAltitudeLimits { get; set; } = true;

    /// <summary>Safety: refuse an alignment that only fits with a wrong star.</summary>
    public bool CheckAlignmentStars { get; set; } = true;
    public bool NightMode { get; set; }

    /// <summary>The main window's left (telescope) panel is hidden.</summary>
    public bool LeftPanelCollapsed { get; set; }

    /// <summary>The telescope's aperture (mm); an 8-inch SCT until set.</summary>
    public double ApertureMm { get; set; } = 203;

    /// <summary>The telescope's focal length (mm); an 8-inch f/10 SCT until set.</summary>
    public double TelescopeFocalLengthMm { get; set; } = 2032;

    /// <summary>The eyepieces to suggest from; the 25 mm that comes with most Celestron telescopes until set.</summary>
    public List<Optics.Eyepiece> Eyepieces { get; set; } = [new(25, 50)];

    /// <summary>The eyepiece in the telescope, by its label ("25 mm Plössl"); null for the one suggested for what is selected.</summary>
    public string? EyepieceInUse { get; set; }

    /// <summary>
    /// The site's sky on a dark moonless night (mag/arcsec²), as set by hand or from a star count; null to use
    /// the light-pollution atlas for the location.
    /// </summary>
    public double? SkySqm { get; set; }

    /// <summary>Where <see cref="SkySqm"/> came from (set by hand or a star count).</summary>
    public DarkSky.SkySource SkySqmSource { get; set; } = DarkSky.SkySource.Manual;

    /// <summary>Where <see cref="SkySqm"/> was set: it is only used near there.</summary>
    public double SkySqmLatitudeDeg { get; set; }
    public double SkySqmLongitudeDeg { get; set; }

    /// <summary>Tonight chooses by what the sky and telescope show, not by <see cref="PlannerMagnitudeLimit"/>.</summary>
    public bool PlannerAutoLimit { get; set; } = true;

    public double PlannerMinAltitudeDeg { get; set; } = 20;
    public double PlannerMagnitudeLimit { get; set; } = 10;
    public bool PlannerMessierOnly { get; set; }

    /// <summary>Tonight leaves out anything rated harder than this; null lists every rating.</summary>
    public DarkSky.Visibility? PlannerHardestVisibility { get; set; }

    /// <summary>Download the weather forecast for the observing location from Open-Meteo.</summary>
    public bool WeatherEnabled { get; set; } = true;

    /// <summary>Download OpenStreetMap tiles for the Sky view's map.</summary>
    public bool MapTilesEnabled { get; set; } = true;

    /// <summary>Size of the Sky view's map.</summary>
    public MiniMapSize MapSize { get; set; } = MiniMapSize.Small;

    /// <summary>Download satellite orbits (no location is sent).</summary>
    public bool SatellitesEnabled { get; set; } = true;

    /// <summary>Download aircraft positions around the observing location (off until turned on, as it sends the location).</summary>
    public bool AircraftEnabled { get; set; }

    public AircraftSource AircraftSource { get; set; } = AircraftSource.AdsbLol;

    /// <summary>Address of the user's own ADS-B receiver (dump1090 / readsb), for <see cref="AircraftSource.LocalReceiver"/>.</summary>
    public string AircraftReceiverUrl { get; set; } = "";

    /// <summary>Look up each aircraft's model and route at adsbdb.com (sends its address and callsign, not the location).</summary>
    public bool AircraftLookupsEnabled { get; set; } = true;

    /// <summary>How far around the observer aircraft are listed (km).</summary>
    public double AircraftRadiusKm { get; set; } = 80;

    /// <summary>The fastest the mount is asked to turn while following a satellite or aircraft (°/s, per axis).</summary>
    public double FollowMaxRateDegPerSec { get; set; } = FollowLimits.DefaultMaxRateDegPerSec;

    /// <summary>The camera for live stacking.</summary>
    public CameraKind CameraConnection { get; set; } = CameraKind.Auto;

    /// <summary>ProgID of the ASCOM camera driver last used.</summary>
    public string CameraAscomDriver { get; set; } = "";

    public string CameraHost { get; set; } = "localhost";
    public int CameraPort { get; set; } = AscomMount.DefaultAlpacaPort;
    public int CameraDevice { get; set; }

    /// <summary>Each frame's exposure (s).</summary>
    public double CameraExposureSec { get; set; } = 5;

    /// <summary>The camera's gain; -1 for the camera's own default.</summary>
    public int CameraGain { get; set; } = -1;

    /// <summary>The size of one picture pixel, in sensor pixels.</summary>
    public int CameraBin { get; set; } = 2;

    /// <summary>The sensor's pixel size (µm) when the driver's is wrong or missing; 0 to use the driver's.</summary>
    public double CameraPixelSizeUm { get; set; }

    /// <summary>A focal reducer's factor (0.63 for the usual SCT reducer); 1 for none.</summary>
    public double ReducerFactor { get; set; } = 1.0;

    /// <summary>Leave satellites, planes and cosmic rays out of the stack.</summary>
    public bool CameraRejectOutliers { get; set; } = true;

    /// <summary>Take the light-pollution glow out of the stacked picture.</summary>
    public bool CameraRemoveGradient { get; set; } = true;

    /// <summary>Where the stretched picture puts the sky background (0..1).</summary>
    public double StretchBrightness { get; set; } = 0.2;

    /// <summary>How far below the sky background (in noise levels) the stretch puts black.</summary>
    public double StretchBlackClip { get; set; } = 2.8;

    public double StretchSaturation { get; set; } = 1.3;

    /// <summary>Start a new stack after a GoTo.</summary>
    public bool ResetStackOnSlew { get; set; } = true;

    /// <summary>Deep sky (live stacking), planets (video) or daytime (video, set by itself).</summary>
    public CameraMode CameraMode { get; set; } = CameraMode.DeepSky;

    /// <summary>Whether the camera was connected: it connects again when the server starts.</summary>
    public bool CameraOn { get; set; }

    /// <summary>The USB video camera (<see cref="CameraKind.Video"/>): its stable id, or "simulator"; empty for none.</summary>
    public string VideoDevice { get; set; } = "";

    /// <summary>The video mode last used, as <c>VideoMode.Key</c> (e.g. "1920x1080-Mjpg-60").</summary>
    public string VideoMode { get; set; } = "";

    /// <summary>Each video frame's exposure (ms).</summary>
    public double VideoExposureMs { get; set; } = 10;

    /// <summary>The video camera's gain; -1 for its own default.</summary>
    public int VideoGain { get; set; } = -1;

    /// <summary>The video camera's pixel size (µm), for the scale check; 0 when not known.</summary>
    public double VideoPixelSizeUm { get; set; }

    /// <summary>How the video picture is turned for the eye: 0, 90, 180 or 270° clockwise.</summary>
    public int VideoRotation { get; set; }

    /// <summary>Whether the video picture is mirrored left to right (before turning).</summary>
    public bool VideoMirror { get; set; }

    /// <summary>Whether the video picture is mirrored top to bottom (before turning).</summary>
    public bool VideoFlip { get; set; }

    /// <summary>How long a planet recording runs (s).</summary>
    public int PlanetClipSec { get; set; } = 60;

    /// <summary>The share of a recording's frames that are stacked (%), the sharpest.</summary>
    public double PlanetKeepPercent { get; set; } = 15;

    /// <summary>The most memory the kept frames may take (MB).</summary>
    public int PlanetMemoryMb { get; set; } = 256;

    /// <summary>Also save each recording (the box round the planet) as SER, for AutoStakkert and the like.</summary>
    public bool PlanetSaveClip { get; set; }

    /// <summary>Line up red and blue on green in the stack (low planets show coloured fringes).</summary>
    public bool CorrectDispersion { get; set; } = true;

    public double SharpenAmount { get; set; } = 0.5;
    public double SharpenFine { get; set; } = 1.0;
    public double SharpenMedium { get; set; } = 0.6;
    public double SharpenCoarse { get; set; } = 0.25;

    /// <summary>The telescope's key, in its link and QR code: only browsers and phones given it can use the telescope.</summary>
    public string PhoneKey { get; set; } = "";

    /// <summary>When set (screenshot/demo runs), nothing is written to disk.</summary>
    [JsonIgnore]
    public bool ReadOnly { get; set; }

    /// <summary>
    /// OpenGoTo's folder in the user's application data (%APPDATA%\OpenGoTo on Windows, ~/.config/OpenGoTo
    /// on Linux). The server keeps its data in a folder inside it; the old desktop app kept its settings here.
    /// </summary>
    public static string Folder =>
        AppFolders.Roaming;

    /// <summary>
    /// The folder these settings were loaded from and are saved to, with this telescope's skyline next to them.
    /// Resolved only when used, so a settings object made for another folder never touches (or moves) the user's.
    /// </summary>
    [JsonIgnore]
    public string FolderPath
    {
        get => _folderPath ??= Folder;
        set => _folderPath = value;
    }

    private string? _folderPath;

    private string FilePath => Path.Combine(FolderPath, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <param name="folder">The folder holding settings.json; <see cref="Folder"/> when null.</param>
    public static AppSettings Load(string? folder = null)
    {
        folder ??= Folder;
        var settings = new AppSettings { FolderPath = folder };
        try
        {
            if (File.Exists(settings.FilePath))
                settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(settings.FilePath), JsonOptions) ?? settings;
        }
        catch (Exception)
        {
            // Corrupt or unreadable settings: start from defaults.
        }
        settings.FolderPath = folder;
        return settings;
    }

    public void Save()
    {
        if (ReadOnly) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
