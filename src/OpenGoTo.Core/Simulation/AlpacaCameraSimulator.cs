using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace OpenGoTo.Core.Simulation;

/// <summary>
/// A tiny ASCOM Alpaca camera (device 0) on localhost, to test the camera's protocol path: a 64×48 sensor
/// whose pixels follow a known pattern, so the picture's orientation can be checked. In <see cref="ColourMode"/>
/// it behaves like a cheap eyepiece camera's bridge driver: 8-bit colour it made itself, and short exposures only.
/// </summary>
public sealed class AlpacaCameraSimulator(bool colourMode = false) : IAsyncDisposable
{
    public const int Width = 64, Height = 48;
    private const int NotImplemented = 0x400, InvalidValue = 0x401, NotConnected = 0x407, InvalidOperation = 0x40B;

    private readonly object _lock = new();
    private WebApplication? _app;
    private int _serverTransaction, _binX = 1, _numX = Width, _numY = Height;
    private DateTime _exposureStart, _exposureEnd;
    private bool _exposing, _ready;

    public bool ColourMode => colourMode;
    public int Port { get; private set; }
    public bool Connected { get; private set; }
    public int Gain { get; private set; } = 50;
    public double LastDuration { get; private set; }
    public double ExposureMax => colourMode ? 2 : 3600;
    public int MaxAdu => colourMode ? 255 : 65535;

    /// <summary>The value the simulated sensor gives at (x, y) in plane p (0 for a mono or mosaic sensor).</summary>
    public int ValueAt(int x, int y, int p) => colourMode ? (x * 3 + y * 5 + p * 40) % 256 : x + 100 * y;

    public async Task StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        app.MapMethods("/api/v1/camera/0/{member}", ["GET", "PUT"], HandleAsync);
        app.MapGet("/management/apiversions", () => Results.Json(new Dictionary<string, object?> { ["Value"] = new[] { 1 }, ["ErrorNumber"] = 0, ["ErrorMessage"] = "" }));
        await app.StartAsync().ConfigureAwait(false);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        Port = new Uri(address).Port;
        _app = app;
    }

    private async Task<IResult> HandleAsync(HttpContext context, string member)
    {
        var args = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in context.Request.Query) args[k] = v.ToString();
        if (HttpMethods.IsPut(context.Request.Method) && context.Request.HasFormContentType)
            foreach (var (k, v) in await context.Request.ReadFormAsync().ConfigureAwait(false)) args[k] = v.ToString();
        uint.TryParse(args.GetValueOrDefault("ClientTransactionID"), out uint clientTx);
        object? value;
        int error = 0;
        string message = "";
        var extra = new Dictionary<string, object?>();
        lock (_lock)
        {
            try
            {
                value = HttpMethods.IsPut(context.Request.Method) ? Put(member.ToLowerInvariant(), args) : Get(member.ToLowerInvariant(), extra);
            }
            catch (AlpacaError e)
            {
                value = null;
                error = e.Number;
                message = e.Message;
            }
        }
        var body = new Dictionary<string, object?>();
        foreach (var (k, v) in extra) body[k] = v;
        if (value is not NoValue) body["Value"] = value;
        body["ClientTransactionID"] = clientTx;
        body["ServerTransactionID"] = (uint)Interlocked.Increment(ref _serverTransaction);
        body["ErrorNumber"] = error;
        body["ErrorMessage"] = message;
        return Results.Json(body);
    }

    private object? Get(string member, Dictionary<string, object?> extra)
    {
        switch (member)
        {
            case "connected": return Connected;
            case "connecting": return false;
            case "name": return colourMode ? "Eyepiece camera simulator" : "Alpaca camera simulator";
            case "description": return "OpenGoTo's simulated Alpaca camera";
            case "driverinfo": return "OpenGoTo Alpaca camera simulator";
            case "driverversion": return "1.0";
            case "interfaceversion": return 3;
            case "supportedactions": return Array.Empty<string>();
        }
        if (!Connected) throw new AlpacaError(NotConnected, "Not connected");
        switch (member)
        {
            case "sensortype": return colourMode ? 1 : 2; // 1 Color, 2 RGGB
            case "bayeroffsetx" or "bayeroffsety":
                if (colourMode) throw new AlpacaError(NotImplemented, "No Bayer matrix");
                return 0;
            case "cameraxsize": return Width;
            case "cameraysize": return Height;
            case "pixelsizex" or "pixelsizey": return colourMode ? 2.0 : 2.9;
            case "maxadu": return MaxAdu;
            case "gainmin": return 0;
            case "gainmax": return 100;
            case "gain": return Gain;
            case "gains": throw new AlpacaError(NotImplemented, "Gain is a number");
            case "canabortexposure" or "canstopexposure": return true;
            case "canasymmetricbin": return false;
            case "maxbinx" or "maxbiny": return colourMode ? 1 : 2;
            case "binx" or "biny": return _binX;
            case "startx" or "starty": return 0;
            case "numx": return _numX;
            case "numy": return _numY;
            case "exposuremin": return 0.001;
            case "exposuremax": return ExposureMax;
            case "exposureresolution": return 0.001;
            case "camerastate": return _exposing ? (DateTime.UtcNow < _exposureEnd ? 2 : 0) : 0;
            case "imageready":
                if (_exposing && DateTime.UtcNow >= _exposureEnd) { _exposing = false; _ready = true; }
                return _ready;
            case "lastexposurestarttime": return _exposureStart.ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture);
            case "lastexposureduration": return LastDuration;
            case "imagearray":
            {
                if (_exposing && DateTime.UtcNow >= _exposureEnd) { _exposing = false; _ready = true; }
                if (!_ready) throw new AlpacaError(InvalidOperation, "No image is ready");
                int w = _numX, h = _numY;
                extra["Type"] = 2; // Int32
                extra["Rank"] = colourMode ? 3 : 2;
                if (colourMode)
                {
                    var a = new int[w][][];
                    for (int x = 0; x < w; x++)
                    {
                        a[x] = new int[h][];
                        for (int y = 0; y < h; y++) a[x][y] = [ValueAt(x, y, 0), ValueAt(x, y, 1), ValueAt(x, y, 2)];
                    }
                    return a;
                }
                var b = new int[w][];
                for (int x = 0; x < w; x++)
                {
                    b[x] = new int[h];
                    for (int y = 0; y < h; y++) b[x][y] = ValueAt(x * _binX, y * _binX, 0);
                }
                return b;
            }
            default: throw new AlpacaError(NotImplemented, $"{member} is not implemented");
        }
    }

    private object? Put(string member, Dictionary<string, string> args)
    {
        if (member == "connected") { Connected = bool.Parse(args.GetValueOrDefault("Connected") ?? "false"); return NoValue.Instance; }
        if (member == "connect") { Connected = true; return NoValue.Instance; }
        if (member == "disconnect") { Connected = false; return NoValue.Instance; }
        if (!Connected) throw new AlpacaError(NotConnected, "Not connected");
        switch (member)
        {
            case "binx" or "biny":
            {
                int b = Int(args, member == "binx" ? "BinX" : "BinY");
                if (b < 1 || b > (colourMode ? 1 : 2)) throw new AlpacaError(InvalidValue, $"Bin {b} is not allowed");
                _binX = b;
                return NoValue.Instance;
            }
            case "startx" or "starty": return NoValue.Instance;
            case "numx": _numX = Int(args, "NumX"); return NoValue.Instance;
            case "numy": _numY = Int(args, "NumY"); return NoValue.Instance;
            case "gain": Gain = Int(args, "Gain"); return NoValue.Instance;
            case "startexposure":
            {
                double d = double.Parse(args.GetValueOrDefault("Duration") ?? "0", CultureInfo.InvariantCulture);
                if (d > ExposureMax) throw new AlpacaError(InvalidValue, $"The longest exposure is {ExposureMax} s");
                LastDuration = d;
                _exposureStart = DateTime.UtcNow;
                _exposureEnd = _exposureStart + TimeSpan.FromSeconds(d);
                _exposing = true;
                _ready = false;
                return NoValue.Instance;
            }
            case "abortexposure" or "stopexposure": _exposing = false; return NoValue.Instance;
            default: throw new AlpacaError(NotImplemented, $"{member} is not implemented");
        }
    }

    private static int Int(Dictionary<string, string> args, string key) =>
        int.TryParse(args.GetValueOrDefault(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : throw new AlpacaError(InvalidValue, $"Bad {key}");

    public async ValueTask DisposeAsync()
    {
        if (_app is null) return;
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
        {
            try { await _app.StopAsync(cts.Token).ConfigureAwait(false); } catch (Exception) { }
        }
        await _app.DisposeAsync().ConfigureAwait(false);
        _app = null;
    }

    private sealed class AlpacaError(int number, string message) : Exception(message)
    {
        public int Number { get; } = number;
    }

    private sealed class NoValue
    {
        public static readonly NoValue Instance = new();
    }
}
