using OpenGoTo.Core.Phone;

namespace OpenGoTo.Server;

// What the browser UI (desk.html) shows: its panels, as JSON.

public sealed record DeskState(
    string Name,
    DeskTelescope Telescope,
    DeskConnection Connection,
    DeskSelected? Selected,
    int SelectionSeq,
    DeskAlignment Alignment,
    DeskSettings Settings,
    DeskField Field,
    DeskSite Site,
    DeskClock Clock,
    DeskWeatherLine Weather,
    string HorizonStatus,
    bool HasHorizon,
    int HorizonSeq,
    DeskMovers Movers,
    DeskCamera Camera,
    string LastMessage,
    int LogSeq,
    IReadOnlyList<PhonePrompt> Prompts);

public sealed record DeskTelescope(
    bool Connected, bool Busy, bool CanConnect, string ConnectionStatus, string State, bool Tracking, bool Slewing,
    string Ra, string Dec, string Alt, string Az, double? AltDeg, double? AzDeg, string AlignmentInfo, int Rate,
    bool IsAux, bool Equatorial, string PadUp, string PadDown, string PadLeft, string PadRight,
    bool Following, string FollowText, string? FollowTargetId, string? FollowUnsupported,
    // While the arrow buttons move it: its speed across the sky (°/s) and how old AltDeg/AzDeg are (ms), so the view can keep up.
    double? AltRate, double? AzRate, int PositionAgeMs,
    // The mount's battery, when it reports one: "72%" (or "Charging", "High"), the estimate for a gauge, the mount's own level (Low/Medium/High) and a line with all of it.
    string? Battery, int? BatteryPercent, string? BatteryLevel, string? BatteryDetails);

public sealed record DeskConnectionOption(string Kind, string Label, string Help, bool UsesNetwork, bool UsesSerial, bool UsesAscomDriver, bool UsesAlpaca, bool Available);

public sealed record DeskConnection(
    string Kind, IReadOnlyList<DeskConnectionOption> Options, string Host, string Port, string SerialPort, IReadOnlyList<string> SerialPorts,
    IReadOnlyList<AscomDriverRow> AscomDrivers, string? AscomDriver, string AscomNote,
    IReadOnlyList<string> AlpacaFound, int AlpacaFoundIndex, string AlpacaDevice, string AlpacaNote, bool FindingAlpaca,
    IReadOnlyList<string> MountsFound, int MountsFoundIndex, string MountsNote, bool FindingMounts);

public sealed record AscomDriverRow(string ProgId, string Name);

public sealed record DeskSelected(string Id, string Title, string Details, double AltDeg, double AzDeg, double RaHours, double DecDeg, string? GotoProblem);

public sealed record DeskAlignment(
    string Info, IReadOnlyList<string> Points, IReadOnlyList<DeskNameValue> Values, bool CanFineTune,
    string AltCorrection, string AzCorrection, IReadOnlyList<string> StepLabels, int StepIndex);

public sealed record DeskNameValue(string Name, string Value);

public sealed record DeskSettings(
    string Latitude, string Longitude, string Elevation, bool LocationConfirmed, double MinGotoAltitude, double MaxGotoAltitude,
    bool ReverseAzimuthButtons, bool ReverseAltitudeButtons, bool NightMode, bool WeatherEnabled, bool MapTilesEnabled, string MapSize,
    bool ShareActivity,
    bool SunProtection, bool StopAtAltitudeLimits, bool CheckAlignmentStars,
    double ApertureMm, double FocalLengthMm, string Eyepieces, string OpticsSummary,
    string SkyQuality, string SkyInput);

/// <summary>
/// The eyepieces to choose from (label, and a short line with power and field), the one in use (empty for
/// the suggested one), and the field the sky draws around where the telescope points.
/// </summary>
public sealed record DeskField(
    IReadOnlyList<DeskNameValue> Eyepieces, string InUse, string? Suggested,
    string? Label, double? FieldDeg, double? Magnification);

public sealed record DeskSite(double LatitudeDeg, double LongitudeDeg, double ElevationM);

public sealed record DeskClock(string LocalTime, string SiderealTime, string SkyCondition);

public sealed record DeskWeatherLine(bool Enabled, bool Fetching, string Summary, string Status, string Outlook);

/// <summary>Satellites, aircraft and following: the settings and status lines (the lists come separately).</summary>
public sealed record DeskMovers(
    bool SatellitesEnabled, string SatelliteStatus, int SatellitePassesSeq, bool AircraftEnabled, string AircraftStatus,
    string AircraftSource, string AircraftReceiverUrl, double AircraftRadiusKm, double FollowMaxRate, bool AircraftLookupsEnabled);

/// <summary>The camera and its live stack (the picture itself comes from camera/frame).</summary>
public sealed record DeskCamera(
    bool Connected, string Kind, string Description, string State, string Error, bool Stacking, bool TakingDarks,
    int FrameSeq, bool HasPicture, int Frames, int Rejected, double TotalExposureSec, int Stars, double? FwhmArcsec, string Problem,
    // What the camera sees (null without a pixel size): for the status line and the sky view's frame.
    string? FieldText, double? FieldWidthDeg, double? FieldHeightDeg, bool HasDark,
    DeskCameraSettings Settings,
    // The camera's limits, once connected.
    string? Layout, bool CameraMadeColour, double? ExposureMinSec, double? ExposureMaxSec, int? GainMin, int? GainMax, int? GainDefault,
    IReadOnlyList<DeskCameraBin> Bins, double? DriverPixelUm, double? EffectivePixelUm, bool AscomAvailable,
    // Planetary video (the live view comes from camera/live, the result from camera/planet).
    string Mode, DeskVideo Video,
    // The one camera, whichever mode uses it: on, its name, and whether it is connecting or switching modes.
    bool On, string Name, bool Busy);

/// <summary>Planetary video: the stream, the planet in view, a recording, and the last result.</summary>
public sealed record DeskVideo(
    bool Supported, bool Connected, string Description, string State, string Error, string Device, string? ModeNow,
    IReadOnlyList<DeskVideoMode> Modes, double ExposureMs, int Gain, double? ExposureMinMs, double? ExposureMaxMs,
    int? GainMin, int? GainMax, int? GainDefault, double PixelSizeUm, int Rotation, bool Mirror,
    double Fps, double? ModeFps, long Dropped, double? PeakPercent, double? DiscPx, double? ArcsecPerPx, string ScaleWarning,
    bool Recording, double Progress, int Graded, int Kept, int Skipped, int? CropSize,
    int ClipSec, double KeepPercent, bool SaveClip, long? ClipBytes, bool CorrectDispersion,
    int PlanetSeq, bool HasPlanet, string PlanetSummary,
    double SharpenAmount, double SharpenFine, double SharpenMedium, double SharpenCoarse, string? Planet,
    // Daytime: the exposure and gain it set by itself.
    double? DayExposureMs, int? DayGain,
    // The focus meter: how sharp the middle of the picture is now, and the best since it was reset.
    double? Focus, double? FocusBest,
    // The pixel size the camera gives (a ZWO camera does), used when none is typed in.
    double? CameraPixelUm);

/// <summary>A video mode the camera offers: its key (for the setting) and how it reads.</summary>
public sealed record DeskVideoMode(string Key, string Text);

public sealed record DeskCameraSettings(
    string AscomDriver, string Host, int Port, int Device, double ExposureSec, int Gain, int Bin, double PixelSizeUm, double Reducer,
    bool RejectOutliers, bool RemoveGradient, double StretchBrightness, double StretchBlackClip, double StretchSaturation, bool ResetOnSlew);

/// <summary>A bin the camera allows, and the sky each picture pixel then covers (null without a pixel size).</summary>
public sealed record DeskCameraBin(int Bin, double? ArcsecPerPx);
