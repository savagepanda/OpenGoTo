using System.Runtime.InteropServices;
using OpenGoTo.Core.Camera.Video;
using OpenGoTo.Core.Imaging;

namespace OpenGoTo.Core.Camera;

/// <summary>
/// A ZWO ASI camera for live stacking, read through ZWO's own SDK (the library its ASCOM driver installs),
/// one 16-bit exposure at a time. Talking to the SDK directly is what makes connecting one click, and it
/// avoids ZWO's ASCOM driver, which can't be loaded into OpenGoTo (see <see cref="Mount.AscomInProcCheck"/>).
/// </summary>
public sealed class ZwoCamera : ICamera
{
    /// <summary>How often a running exposure is asked whether it has finished.</summary>
    private const int PollMs = 50;

    private readonly IAsiApi? _api;
    private readonly string? _id;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CameraInfo? _info;
    private AsiImageType _type = AsiImageType.Raw16;
    private int _cameraId = -1, _bin;
    private bool _hasGain;

    /// <param name="id">The camera's id from <see cref="List"/>; null for the first one plugged in.</param>
    /// <param name="api">The SDK (tests pass their own); ZWO's own library when null.</param>
    public ZwoCamera(string? id = null, IAsiApi? api = null)
    {
        _id = id;
        _api = api ?? AsiSdk.Shared;
    }

    /// <summary>The ZWO cameras plugged in; empty when ZWO's library isn't installed.</summary>
    public static List<VideoDeviceInfo> List(IAsiApi? api = null) => ZwoSource.List(api);

    public string Description => _info is { } i ? $"{i.Name} (ZWO)" : "ZWO camera";
    public CameraInfo Info => _info ?? throw new InvalidOperationException("The camera is not connected.");

    public Task ConnectAsync(CancellationToken ct) => Task.Run(() =>
    {
        var api = _api ?? throw new InvalidOperationException(ZwoSource.MissingLibraryMessage);
        var cams = ZwoSource.Cameras(api);
        var (_, asi) = _id is null ? cams.FirstOrDefault() : cams.FirstOrDefault(c => c.Id == _id);
        if (asi is null)
            throw new IOException(_id is null ? "No ZWO camera is plugged in." : $"{ZwoSource.Name(_id)} isn't there: is it plugged in?");
        var e = api.Open(asi.CameraId);
        if (e != AsiError.Success) throw new IOException(ZwoSource.InUseMessage(asi.Name, e));
        try
        {
            Check(api.Init(asi.CameraId), "start the camera");
            _cameraId = asi.CameraId;
            _info = Setup(api, asi);
        }
        catch
        {
            _cameraId = -1;
            api.Close(asi.CameraId);
            throw;
        }
    }, ct);

    private CameraInfo Setup(IAsiApi api, AsiCameraInfo asi)
    {
        int id = asi.CameraId;
        var caps = api.Controls(id);
        var exp = caps.FirstOrDefault(c => c.Type == AsiControlType.Exposure && c.Writable);
        var gain = caps.FirstOrDefault(c => c.Type == AsiControlType.Gain && c.Writable);
        _hasGain = gain is not null;
        // Full 16-bit readout: "high speed mode" cuts the cameras to 10 bits, fine for video, not for faint things.
        if (caps.Any(c => c.Type == AsiControlType.HighSpeedMode && c.Writable)) api.SetControl(id, AsiControlType.HighSpeedMode, 0, false);
        foreach (var type in new[] { AsiControlType.Exposure, AsiControlType.Gain })
            if (caps.Any(c => c.Type == type && c.CanAuto) && api.GetControl(id, type, out long v, out bool auto) == AsiError.Success && auto)
                api.SetControl(id, type, v, false);

        _type = asi.VideoFormats.Contains(AsiImageType.Raw16) ? AsiImageType.Raw16 : AsiImageType.Raw8;
        int maxBin = Math.Clamp(asi.Bins is { Count: > 0 } b ? b.Where(x => x <= 4).DefaultIfEmpty(1).Max() : 1, 1, 4);
        // The SDK wants a width that is a multiple of 8 and an even height at every bin.
        int w = asi.MaxWidth / (8 * maxBin) * (8 * maxBin), h = asi.MaxHeight / (2 * maxBin) * (2 * maxBin);
        // Exposure is in microseconds.
        double expMin = exp is null ? 0.001 : Math.Max(0.000032, exp.Min / 1e6), expMax = exp is null ? 3600 : Math.Min(3600, exp.Max / 1e6);
        int gainDefault = 0;
        if (_hasGain) gainDefault = (int)Math.Clamp(gain!.Default, gain.Min, gain.Max);
        _bin = 0;
        return new CameraInfo(
            asi.Name, w, h, asi.PixelSizeUm > 0 ? asi.PixelSizeUm : null,
            asi.IsColor ? PixelLayout.Mosaic : PixelLayout.Mono, asi.Bayer,
            // RAW16 is scaled to the whole 16 bits, whatever the camera's own bit depth.
            _type == AsiImageType.Raw16 ? 65535 : 255,
            (int)(gain?.Min ?? 0), (int)(gain?.Max ?? 0), gainDefault, maxBin, expMin, expMax);
    }

    public async Task<RawFrame> ExposeAsync(double seconds, int gain, int hardwareBin, CancellationToken ct)
    {
        var info = Info;
        var api = _api!;
        seconds = info.ClampExposure(seconds);
        hardwareBin = Math.Clamp(hardwareBin, 1, info.MaxHardwareBin);
        int w = info.W / hardwareBin, h = info.H / hardwareBin;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            int id = CameraId;
            await Task.Run(() =>
            {
                if (_bin != hardwareBin)
                {
                    Check(api.SetRoi(id, w, h, hardwareBin, _type), "set the picture size");
                    Check(api.SetStartPos(id, 0, 0), "set where the picture starts");
                    _bin = hardwareBin;
                }
                Check(api.SetControl(id, AsiControlType.Exposure, Math.Max(1, (long)Math.Round(seconds * 1e6)), false), "set the exposure");
                if (_hasGain) api.SetControl(id, AsiControlType.Gain, info.ClampGain(gain), false);
                Check(api.StartExposure(id), "start the exposure");
            }, ct).ConfigureAwait(false);
            var started = DateTime.UtcNow;

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds * 0.95), ct).ConfigureAwait(false);
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(Math.Max(30, seconds));
                while (true)
                {
                    var e = api.GetExposureStatus(id, out var status);
                    if (e != AsiError.Success) Check(e, "read the exposure");
                    if (status == AsiExposureStatus.Success) break;
                    if (status == AsiExposureStatus.Failed) throw new IOException($"{info.Name} couldn't take the exposure.");
                    if (status == AsiExposureStatus.Idle) throw new IOException($"{info.Name} stopped the exposure.");
                    if (DateTime.UtcNow > deadline) throw new TimeoutException($"{info.Name} took too long to deliver the picture.");
                    await Task.Delay(PollMs, ct).ConfigureAwait(false);
                }
            }
            catch
            {
                // Cancelled, or the camera failed: don't leave it exposing.
                api.StopExposure(id);
                throw;
            }

            return await Task.Run(() =>
            {
                int bytesPerPixel = _type == AsiImageType.Raw16 ? 2 : 1;
                var buffer = new byte[w * h * bytesPerPixel];
                Check(api.GetDataAfterExposure(id, buffer), "read the picture");
                var data = new ushort[w * h];
                if (bytesPerPixel == 2)
                {
                    // Little-endian 16-bit pixels, as every system this runs on is.
                    MemoryMarshal.Cast<byte, ushort>(buffer).CopyTo(data);
                    if (!BitConverter.IsLittleEndian)
                        for (int i = 0; i < data.Length; i++) data[i] = (ushort)(data[i] << 8 | data[i] >> 8);
                }
                else
                    for (int i = 0; i < data.Length; i++) data[i] = buffer[i];
                return new RawFrame(data, w, h, info.Layout, info.Bayer, info.MaxAdu, started, seconds, gain, hardwareBin);
            }, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private int CameraId => _cameraId >= 0 ? _cameraId : throw new IOException("The camera is not connected.");

    private static bool Gone(AsiError e) => e is AsiError.CameraRemoved or AsiError.CameraClosed or AsiError.InvalidId;

    private static void Check(AsiError e, string what)
    {
        if (e == AsiError.Success) return;
        throw Gone(e) ? new IOException($"Couldn't {what}: the camera was unplugged.") : new IOException($"Couldn't {what} ({e}).");
    }

    public async ValueTask DisposeAsync()
    {
        int id = _cameraId;
        _cameraId = -1;
        if (id < 0 || _api is null) return;
        var api = _api;
        await Task.Run(() =>
        {
            try { api.StopExposure(id); } catch (Exception) { }
            try { api.Close(id); } catch (Exception) { }
        }).ConfigureAwait(false);
    }
}
