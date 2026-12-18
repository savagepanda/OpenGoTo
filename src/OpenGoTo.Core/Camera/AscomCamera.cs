using System.Globalization;
using ASCOM.Alpaca.Clients;
using ASCOM.Alpaca.Discovery;
using ASCOM.Common;
using ASCOM.Common.Alpaca;
using ASCOM.Common.DeviceInterfaces;
using OpenGoTo.Core.Imaging;
using OpenGoTo.Core.Mount;

namespace OpenGoTo.Core.Camera;

/// <summary>An ASCOM camera driver installed on this PC.</summary>
public sealed record AscomCameraDriverInfo(string ProgId, string Name);

/// <summary>An ASCOM Alpaca camera found on the network.</summary>
public sealed record AlpacaCameraInfo(string Name, string Host, int Port, int DeviceNumber);

/// <summary>Any camera with an ASCOM driver: one installed on this PC (COM, Windows only), or an Alpaca device on the network.</summary>
public sealed class AscomCamera : ICamera
{
    private readonly Func<ICameraV3> _create;
    private readonly string _where;
    private readonly bool _isCom;
    private readonly (string Host, int Port, int Device)? _alpaca;
    private AscomDriverThread? _thread;
    private ICameraV3? _c;
    private CameraInfo? _info;
    private bool _canAbort, _canStop, _gainSettable;
    private int _bin = 1;

    private AscomCamera(Func<ICameraV3> create, string where, bool isCom, (string, int, int)? alpaca = null)
    {
        _create = create;
        _where = where;
        _isCom = isCom;
        _alpaca = alpaca;
    }

    public static AscomCamera ForDriver(string progId)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("ASCOM camera drivers need Windows. Use an Alpaca camera on other systems.");
        if (AscomInProcCheck.WouldCrash(progId))
            throw new InvalidOperationException(AscomInProcCheck.Message($"The camera's driver ({progId})"));
#pragma warning disable CA1416 // checked above
        return new AscomCamera(() => new ASCOM.Com.DriverAccess.Camera(progId), $"ASCOM driver {progId}", isCom: true);
#pragma warning restore CA1416
    }

    public static AscomCamera ForAlpaca(string host, int port, int deviceNumber) =>
        new(() => new AlpacaCamera(ServiceType.Http, host, port, deviceNumber,
                establishConnectionTimeout: 5, standardDeviceResponseTimeout: 10, longDeviceResponseTimeout: 120,
                clientNumber: 1, imageArrayTransferType: ImageArrayTransferType.BestAvailable,
                imageArrayCompression: ImageArrayCompression.None, userAgentProductName: "OpenGoTo"),
            $"Alpaca {host}:{port} camera {deviceNumber}", isCom: false, (host, port, deviceNumber));

    public static IReadOnlyList<AscomCameraDriverInfo> InstalledDrivers()
    {
        if (!OperatingSystem.IsWindows()) return [];
        try
        {
            return ASCOM.Com.Profile.GetDrivers(DeviceTypes.Camera)
                .Select(r => new AscomCameraDriverInfo(r.ProgID, string.IsNullOrWhiteSpace(r.Name) ? r.ProgID : r.Name))
                .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }

    public static async Task<IReadOnlyList<AlpacaCameraInfo>> DiscoverAlpacaAsync(CancellationToken ct)
    {
        var devices = await AlpacaDiscovery.GetAscomDevicesAsync(DeviceTypes.Camera, numberOfPolls: 2, pollInterval: 200,
            discoveryDuration: 2, cancellationToken: ct).ConfigureAwait(false);
        return devices
            .Select(d => new AlpacaCameraInfo(d.AscomDeviceName, d.HostName is { Length: > 0 } h ? h : d.IpAddress, d.IpPort, d.AlpacaDeviceNumber))
            .Distinct()
            .ToList();
    }

    public string Description => $"{_info?.Name ?? "ASCOM camera"} via {_where}";
    public CameraInfo Info => _info ?? throw new InvalidOperationException("The camera is not connected.");

    public async Task ConnectAsync(CancellationToken ct)
    {
        _thread = new AscomDriverThread("ASCOM camera", sta: _isCom, "The camera is not connected.");
        _info = await RunAsync(() =>
        {
            _c = _create();
            _c.Connected = true;
            var c = _c;
            string name = Try(() => c.Name, "") is { Length: > 0 } n ? n.Trim() : "ASCOM camera";
            var sensor = Try(() => c.SensorType, SensorType.Monochrome);
            var (layout, bayer) = sensor switch
            {
                SensorType.Monochrome => (PixelLayout.Mono, BayerPattern.RGGB),
                SensorType.RGGB => (PixelLayout.Mosaic, PatternFromOffsets(Try(() => c.BayerOffsetX, (short)0), Try(() => c.BayerOffsetY, (short)0))),
                SensorType.Color => (PixelLayout.Rgb, BayerPattern.RGGB),
                _ => throw new InvalidOperationException(
                    $"{name} has a {sensor} sensor, which OpenGoTo can't turn into colour. Cameras with an RGGB, colour or monochrome sensor work."),
            };
            int gainMin = 0, gainMax = 0, gainDefault = 0;
            _gainSettable = false;
            try
            {
                gainMin = c.GainMin;
                gainMax = c.GainMax;
                gainDefault = Try(() => (int)c.Gain, gainMin);
                _gainSettable = true;
            }
            catch (Exception)
            {
                // Some drivers list named gains instead: use their index.
                var gains = Try(() => c.Gains?.Count ?? 0, 0);
                if (gains > 0)
                {
                    gainMax = gains - 1;
                    gainDefault = Try(() => (int)c.Gain, 0);
                    _gainSettable = true;
                }
            }
            _canAbort = Try(() => c.CanAbortExposure, false);
            _canStop = Try(() => c.CanStopExposure, false);
            double? pixel = Try<double?>(() => c.PixelSizeX, null);
            return new CameraInfo(name, c.CameraXSize, c.CameraYSize, pixel is > 0 ? pixel : null, layout, bayer,
                Math.Max(1, Try(() => c.MaxADU, 65535)), gainMin, gainMax, gainDefault,
                Math.Max(1, (int)Try(() => c.MaxBinX, (short)1)),
                Math.Max(0, Try(() => c.ExposureMin, 0.0)), Try(() => c.ExposureMax, 3600.0));
        }, ct).ConfigureAwait(false);
    }

    /// <summary>The mosaic's pattern from where the driver says its top-left pixel sits in an RGGB cell.</summary>
    public static BayerPattern PatternFromOffsets(int x, int y) => ((x & 1) << 1 | (y & 1)) switch
    {
        0 => BayerPattern.RGGB, // (0, 0)
        2 => BayerPattern.GRBG, // (1, 0)
        1 => BayerPattern.GBRG, // (0, 1)
        _ => BayerPattern.BGGR, // (1, 1)
    };

    public async Task<RawFrame> ExposeAsync(double seconds, int gain, int hardwareBin, CancellationToken ct)
    {
        var info = Info;
        seconds = info.ClampExposure(seconds);
        hardwareBin = Math.Clamp(hardwareBin, 1, info.MaxHardwareBin);
        var started = DateTime.UtcNow;
        await RunAsync(() =>
        {
            var c = Camera;
            if (_bin != hardwareBin || Try(() => c.NumX, 0) != info.W / hardwareBin)
            {
                c.BinX = (short)hardwareBin;
                c.BinY = (short)hardwareBin;
                c.StartX = 0;
                c.StartY = 0;
                c.NumX = info.W / hardwareBin;
                c.NumY = info.H / hardwareBin;
                _bin = hardwareBin;
            }
            if (_gainSettable) Try(() => { c.Gain = (short)info.ClampGain(gain); return true; }, false);
            c.StartExposure(seconds, true);
            return true;
        }, ct).ConfigureAwait(false);

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds * 0.95), ct).ConfigureAwait(false);
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(Math.Max(30, seconds));
            while (!await RunAsync(() => Camera.ImageReady, ct).ConfigureAwait(false))
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException($"{info.Name} took too long to deliver the picture.");
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            _ = RunAsync(() =>
            {
                if (_canAbort) Try(() => { Camera.AbortExposure(); return true; }, false);
                else if (_canStop) Try(() => { Camera.StopExposure(); return true; }, false);
                return true;
            }, CancellationToken.None);
            throw;
        }

        // The ASCOM client library mixes up three-plane images, so read those from an Alpaca camera directly.
        (ushort[] Data, int W, int H, bool Rgb)? direct = null;
        if (_alpaca is { } a && info.Layout == PixelLayout.Rgb)
            direct = await AlpacaImageReader.ReadAsync(a.Host, a.Port, a.Device, ct).ConfigureAwait(false);
        return await RunAsync(() =>
        {
            var c = Camera;
            var start = Try(() => DateTime.TryParse(c.LastExposureStartTime, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : started, started);
            var (data, w, h, rgb) = direct ?? ToRows(c.ImageArray);
            var layout = rgb ? PixelLayout.Rgb : info.Layout == PixelLayout.Rgb ? PixelLayout.Mono : info.Layout;
            return new RawFrame(data, w, h, layout, info.Bayer, info.MaxAdu, start, seconds, gain, hardwareBin);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// ASCOM's ImageArray, indexed [x, y] (or [x, y, plane] for colour made by the camera), as rows of ushort
    /// (planes one after another). The array's rank decides, not the driver's sensor type, which some drivers get wrong.
    /// </summary>
    public static (ushort[] Data, int W, int H, bool Rgb) ToRows(object imageArray)
    {
        switch (imageArray)
        {
            case int[,] a2:
            {
                int w = a2.GetLength(0), h = a2.GetLength(1);
                var data = new ushort[w * h];
                for (int x = 0; x < w; x++)
                    for (int y = 0; y < h; y++)
                        data[y * w + x] = (ushort)Math.Clamp(a2[x, y], 0, 65535);
                return (data, w, h, false);
            }
            case int[,,] a3:
            {
                int w = a3.GetLength(0), h = a3.GetLength(1), planes = Math.Min(3, a3.GetLength(2)), n = w * h;
                var data = new ushort[3 * n];
                for (int p = 0; p < 3; p++)
                    for (int x = 0; x < w; x++)
                        for (int y = 0; y < h; y++)
                            data[p * n + y * w + x] = (ushort)Math.Clamp(a3[x, y, Math.Min(p, planes - 1)], 0, 65535);
                return (data, w, h, true);
            }
            case Array a when a.Rank is 2 or 3:
            {
                int w = a.GetLength(0), h = a.GetLength(1), n = w * h;
                bool rgb = a.Rank == 3;
                var data = new ushort[(rgb ? 3 : 1) * n];
                for (int p = 0; p < (rgb ? 3 : 1); p++)
                    for (int x = 0; x < w; x++)
                        for (int y = 0; y < h; y++)
                        {
                            object? v = rgb ? a.GetValue(x, y, Math.Min(p, a.GetLength(2) - 1)) : a.GetValue(x, y);
                            data[p * n + y * w + x] = (ushort)Math.Clamp(Convert.ToInt64(v, CultureInfo.InvariantCulture), 0, 65535);
                        }
                return (data, w, h, rgb);
            }
            default:
                throw new InvalidOperationException("The camera sent a picture in a form OpenGoTo doesn't read.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        var thread = _thread;
        _thread = null;
        if (thread is null) return;
        try
        {
            await thread.RunAsync(() =>
            {
                if (_c is null) return true;
                try { _c.Connected = false; } catch (Exception) { }
                try { _c.Dispose(); } catch (Exception) { }
                _c = null;
                return true;
            }).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A hung driver: leave its (background) thread behind.
        }
        thread.Dispose();
    }

    private ICameraV3 Camera => _c ?? throw new IOException("The camera is not connected.");

    private static T Try<T>(Func<T> get, T fallback)
    {
        try { return get(); }
        catch (Exception) { return fallback; }
    }

    private Task<T> RunAsync<T>(Func<T> call, CancellationToken ct)
    {
        var thread = _thread ?? throw new IOException("The camera is not connected.");
        ct.ThrowIfCancellationRequested();
        return AscomDriverThread.Translate(thread.RunAsync(call), _info?.Name ?? "The camera").WaitAsync(ct);
    }
}
