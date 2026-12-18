using System.Runtime.InteropServices;
using System.Text;
using OpenGoTo.Core.Imaging;

namespace OpenGoTo.Core.Camera.Video;

/// <summary>What a ZWO SDK call returns (ASI_ERROR_CODE).</summary>
public enum AsiError
{
    Success = 0,
    InvalidIndex,
    InvalidId,
    InvalidControlType,
    CameraClosed,
    CameraRemoved,
    InvalidPath,
    InvalidFileFormat,
    InvalidSize,
    InvalidImageType,
    OutOfBoundary,
    Timeout,
    InvalidSequence,
    BufferTooSmall,
    VideoModeActive,
    ExposureInProgress,
    GeneralError,
    InvalidMode,
}

/// <summary>The camera settings OpenGoTo uses (ASI_CONTROL_TYPE).</summary>
public enum AsiControlType
{
    Gain = 0,
    Exposure = 1,
    Gamma = 2,
    WhiteBalanceRed = 3,
    WhiteBalanceBlue = 4,
    Offset = 5,
    BandwidthOverload = 6,
    Overclock = 7,
    Temperature = 8,
    Flip = 9,
    HighSpeedMode = 14,
}

/// <summary>How the camera sends a picture (ASI_IMG_TYPE).</summary>
public enum AsiImageType { Raw8 = 0, Rgb24 = 1, Raw16 = 2, Y8 = 3, End = -1 }

/// <summary>A connected camera, as the SDK describes it.</summary>
/// <param name="CameraId">The SDK's id for it while it stays plugged in (not stable across replugging).</param>
/// <param name="Usb3">Whether it is a USB 3 camera on a USB 3 port.</param>
/// <param name="Bins">The binnings the camera does itself (1 always); null when not known.</param>
public sealed record AsiCameraInfo(
    int CameraId, string Name, int MaxWidth, int MaxHeight, bool IsColor, BayerPattern Bayer,
    IReadOnlyList<AsiImageType> VideoFormats, double PixelSizeUm, bool Usb3, IReadOnlyList<int>? Bins = null);

/// <summary>Where a single exposure is (ASI_EXPOSURE_STATUS).</summary>
public enum AsiExposureStatus { Idle = 0, Working = 1, Success = 2, Failed = 3 }

/// <summary>One of a camera's settings and its range.</summary>
public sealed record AsiControlCaps(AsiControlType Type, string Name, long Min, long Max, long Default, bool CanAuto, bool Writable);

/// <summary>
/// The parts of ZWO's camera SDK (ASICamera2) that <see cref="ZwoSource"/> uses. It is an interface so the
/// tests can stand in a camera of their own.
/// </summary>
public interface IAsiApi
{
    int CameraCount();

    /// <summary>The camera at <paramref name="index"/> (0..<see cref="CameraCount"/>-1), or null.</summary>
    AsiCameraInfo? Camera(int index);

    AsiError Open(int cameraId);
    AsiError Init(int cameraId);
    AsiError Close(int cameraId);
    IReadOnlyList<AsiControlCaps> Controls(int cameraId);
    AsiError GetControl(int cameraId, AsiControlType type, out long value, out bool auto);
    AsiError SetControl(int cameraId, AsiControlType type, long value, bool auto);
    AsiError SetRoi(int cameraId, int w, int h, int bin, AsiImageType type);
    AsiError SetStartPos(int cameraId, int x, int y);
    AsiError StartVideo(int cameraId);
    AsiError StopVideo(int cameraId);

    /// <summary>Waits up to <paramref name="waitMs"/> for the next frame and copies it into <paramref name="buffer"/>.</summary>
    AsiError GetVideoData(int cameraId, Span<byte> buffer, int waitMs);

    // Single exposures, for deep sky.
    AsiError StartExposure(int cameraId);
    AsiError StopExposure(int cameraId);
    AsiError GetExposureStatus(int cameraId, out AsiExposureStatus status);

    /// <summary>Copies the finished exposure into <paramref name="buffer"/>.</summary>
    AsiError GetDataAfterExposure(int cameraId, Span<byte> buffer);
}

/// <summary>
/// ZWO's camera SDK library, loaded when it is first needed. OpenGoTo doesn't ship it: on Windows it uses the
/// copy that ZWO's ASCOM driver installs, and on Linux the libASICamera2 that ZWO's SDK or INDI installs.
/// A copy next to OpenGoTo comes first, on either.
/// </summary>
public sealed unsafe class AsiSdk : IAsiApi
{
    private static readonly Lazy<AsiSdk?> s_shared = new(Load);

    /// <summary>The library, or null when it isn't installed (or can't be loaded).</summary>
    public static AsiSdk? Shared => s_shared.Value;

    /// <summary>Where the library came from.</summary>
    public string LibraryPath { get; }

    private readonly delegate* unmanaged<int> _count;
    private readonly delegate* unmanaged<CameraInfo*, int, int> _property;
    private readonly delegate* unmanaged<int, int> _open, _init, _close, _startVideo, _stopVideo;
    private readonly delegate* unmanaged<int, int*, int> _numControls;
    private readonly delegate* unmanaged<int, int, ControlCaps*, int> _controlCaps;
    private readonly delegate* unmanaged<int, int, CLong*, int*, int> _getControl;
    private readonly delegate* unmanaged<int, int, CLong, int, int> _setControl;
    private readonly delegate* unmanaged<int, int, int, int, int, int> _setRoi;
    private readonly delegate* unmanaged<int, int, int, int> _setStartPos;
    private readonly delegate* unmanaged<int, byte*, CLong, int, int> _getVideoData;
    private readonly delegate* unmanaged<int, int, int> _startExposure;
    private readonly delegate* unmanaged<int, int> _stopExposure;
    private readonly delegate* unmanaged<int, int*, int> _expStatus;
    private readonly delegate* unmanaged<int, byte*, CLong, int> _dataAfterExp;

    private AsiSdk(nint lib, string path)
    {
        LibraryPath = path;
        nint Need(string name) => NativeLibrary.GetExport(lib, name);
        _count = (delegate* unmanaged<int>)Need("ASIGetNumOfConnectedCameras");
        _property = (delegate* unmanaged<CameraInfo*, int, int>)Need("ASIGetCameraProperty");
        _open = (delegate* unmanaged<int, int>)Need("ASIOpenCamera");
        _init = (delegate* unmanaged<int, int>)Need("ASIInitCamera");
        _close = (delegate* unmanaged<int, int>)Need("ASICloseCamera");
        _numControls = (delegate* unmanaged<int, int*, int>)Need("ASIGetNumOfControls");
        _controlCaps = (delegate* unmanaged<int, int, ControlCaps*, int>)Need("ASIGetControlCaps");
        _getControl = (delegate* unmanaged<int, int, CLong*, int*, int>)Need("ASIGetControlValue");
        _setControl = (delegate* unmanaged<int, int, CLong, int, int>)Need("ASISetControlValue");
        _setRoi = (delegate* unmanaged<int, int, int, int, int, int>)Need("ASISetROIFormat");
        _setStartPos = (delegate* unmanaged<int, int, int, int>)Need("ASISetStartPos");
        _startVideo = (delegate* unmanaged<int, int>)Need("ASIStartVideoCapture");
        _stopVideo = (delegate* unmanaged<int, int>)Need("ASIStopVideoCapture");
        _getVideoData = (delegate* unmanaged<int, byte*, CLong, int, int>)Need("ASIGetVideoData");
        _startExposure = (delegate* unmanaged<int, int, int>)Need("ASIStartExposure");
        _stopExposure = (delegate* unmanaged<int, int>)Need("ASIStopExposure");
        _expStatus = (delegate* unmanaged<int, int*, int>)Need("ASIGetExpStatus");
        _dataAfterExp = (delegate* unmanaged<int, byte*, CLong, int>)Need("ASIGetDataAfterExp");
    }

    /// <summary>The places looked in for the library, first to last.</summary>
    public static IEnumerable<string> Candidates()
    {
        string here = AppContext.BaseDirectory;
        if (OperatingSystem.IsWindows())
        {
            yield return Path.Combine(here, "ASICamera2.dll");
            // ZWO's ASCOM driver puts the SDK here under its own name.
            string ascom = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86), "ASCOM", "ZWO");
            yield return Path.Combine(ascom, Environment.Is64BitProcess ? "ASICamera2_ASCOM_x64.dll" : "ASICamera2_ASCOM.dll");
            yield return "ASICamera2.dll"; // on the PATH
        }
        else if (OperatingSystem.IsLinux())
        {
            yield return Path.Combine(here, "libASICamera2.so");
            yield return "libASICamera2.so"; // the loader's own search: /usr/lib, /usr/local/lib, LD_LIBRARY_PATH
            yield return "libASICamera2.so.1";
            yield return "/usr/local/lib/libASICamera2.so";
        }
    }

    private static AsiSdk? Load()
    {
        foreach (var path in Candidates())
        {
            if (Path.IsPathRooted(path) && !File.Exists(path)) continue;
            if (!NativeLibrary.TryLoad(path, out nint lib)) continue;
            try
            {
                return new AsiSdk(lib, path);
            }
            catch (EntryPointNotFoundException)
            {
                NativeLibrary.Free(lib); // not ZWO's SDK, or too old
            }
        }
        return null;
    }

    public int CameraCount() => _count();

    public AsiCameraInfo? Camera(int index)
    {
        var info = default(CameraInfo);
        if ((AsiError)_property(&info, index) != AsiError.Success) return null;
        var formats = new List<AsiImageType>();
        for (int i = 0; i < 8 && info.SupportedVideoFormat[i] != (int)AsiImageType.End; i++) formats.Add((AsiImageType)info.SupportedVideoFormat[i]);
        var bayer = info.BayerPattern switch
        {
            1 => BayerPattern.BGGR,
            2 => BayerPattern.GRBG,
            3 => BayerPattern.GBRG,
            _ => BayerPattern.RGGB,
        };
        var bins = new List<int>();
        for (int i = 0; i < 16 && info.SupportedBins[i] > 0; i++) bins.Add(info.SupportedBins[i]);
        return new AsiCameraInfo(
            info.CameraId, Text(info.Name, 64), (int)info.MaxWidth.Value, (int)info.MaxHeight.Value, info.IsColorCam != 0, bayer,
            formats, info.PixelSize, info.IsUsb3Camera != 0 && info.IsUsb3Host != 0, bins);
    }

    public AsiError Open(int cameraId) => (AsiError)_open(cameraId);
    public AsiError Init(int cameraId) => (AsiError)_init(cameraId);
    public AsiError Close(int cameraId) => (AsiError)_close(cameraId);

    public IReadOnlyList<AsiControlCaps> Controls(int cameraId)
    {
        int n = 0;
        if ((AsiError)_numControls(cameraId, &n) != AsiError.Success) return [];
        var list = new List<AsiControlCaps>(n);
        for (int i = 0; i < n; i++)
        {
            var c = default(ControlCaps);
            if ((AsiError)_controlCaps(cameraId, i, &c) != AsiError.Success) continue;
            list.Add(new AsiControlCaps(
                (AsiControlType)c.ControlType, Text(c.Name, 64), c.MinValue.Value, c.MaxValue.Value, c.DefaultValue.Value,
                c.IsAutoSupported != 0, c.IsWritable != 0));
        }
        return list;
    }

    public AsiError GetControl(int cameraId, AsiControlType type, out long value, out bool auto)
    {
        CLong v = default;
        int a = 0;
        var e = (AsiError)_getControl(cameraId, (int)type, &v, &a);
        value = v.Value;
        auto = a != 0;
        return e;
    }

    public AsiError SetControl(int cameraId, AsiControlType type, long value, bool auto) =>
        (AsiError)_setControl(cameraId, (int)type, new CLong(checked((nint)value)), auto ? 1 : 0);

    public AsiError SetRoi(int cameraId, int w, int h, int bin, AsiImageType type) => (AsiError)_setRoi(cameraId, w, h, bin, (int)type);
    public AsiError SetStartPos(int cameraId, int x, int y) => (AsiError)_setStartPos(cameraId, x, y);
    public AsiError StartVideo(int cameraId) => (AsiError)_startVideo(cameraId);
    public AsiError StopVideo(int cameraId) => (AsiError)_stopVideo(cameraId);

    public AsiError GetVideoData(int cameraId, Span<byte> buffer, int waitMs)
    {
        fixed (byte* p = buffer) return (AsiError)_getVideoData(cameraId, p, new CLong(buffer.Length), waitMs);
    }

    public AsiError StartExposure(int cameraId) => (AsiError)_startExposure(cameraId, 0);
    public AsiError StopExposure(int cameraId) => (AsiError)_stopExposure(cameraId);

    public AsiError GetExposureStatus(int cameraId, out AsiExposureStatus status)
    {
        int s = 0;
        var e = (AsiError)_expStatus(cameraId, &s);
        status = (AsiExposureStatus)s;
        return e;
    }

    public AsiError GetDataAfterExposure(int cameraId, Span<byte> buffer)
    {
        fixed (byte* p = buffer) return (AsiError)_dataAfterExp(cameraId, p, new CLong(buffer.Length));
    }

    private static string Text(byte* s, int max)
    {
        var span = new ReadOnlySpan<byte>(s, max);
        int end = span.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? span : span[..end]).Trim();
    }

    // ---- structs (ASICamera2.h). C's long is 4 bytes on Windows and 8 on 64-bit Linux: CLong follows it. ----

    [StructLayout(LayoutKind.Sequential)]
    private struct CameraInfo
    {
        public fixed byte Name[64];
        public int CameraId;
        public CLong MaxHeight;
        public CLong MaxWidth;
        public int IsColorCam;
        public int BayerPattern;
        public fixed int SupportedBins[16];
        public fixed int SupportedVideoFormat[8];
        public double PixelSize;
        public int MechanicalShutter;
        public int St4Port;
        public int IsCoolerCam;
        public int IsUsb3Host;
        public int IsUsb3Camera;
        public float ElecPerAdu;
        public int BitDepth;
        public int IsTriggerCam;
        public fixed byte Unused[16];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ControlCaps
    {
        public fixed byte Name[64];
        public fixed byte Description[128];
        public CLong MaxValue;
        public CLong MinValue;
        public CLong DefaultValue;
        public int IsAutoSupported;
        public int IsWritable;
        public int ControlType;
        public fixed byte Unused[32];
    }

    /// <summary>The struct sizes on this system, so a test can pin them to the SDK's.</summary>
    public static IReadOnlyDictionary<string, int> Sizes => new Dictionary<string, int>
    {
        ["ASI_CAMERA_INFO"] = sizeof(CameraInfo),
        ["ASI_CONTROL_CAPS"] = sizeof(ControlCaps),
    };
}
