using System.Diagnostics;
using System.Text;
using OpenGoTo.Core.Camera;
using OpenGoTo.Core.Camera.Video;
using OpenGoTo.Core.Imaging;
using OpenGoTo.Core.Mount;
using OpenGoTo.Core.Optics;
using OpenGoTo.Core.Phone;
using OpenGoTo.Core.Session;

namespace OpenGoTo.Server;

/// <summary>
/// The camera for the browser UI: the live stack's picture, the cameras to choose from, and the stack as FITS.
/// Its buttons and settings go through the desk's command and set endpoints.
/// </summary>
public static class CameraApi
{
    public static void Map(RouteGroupBuilder desk)
    {
        // The newest picture; the page asks again whenever the state's frameSeq goes up.
        desk.MapGet("/camera/frame", IResult (HttpContext c) =>
            DeskApi.Of(c).Session.LatestFrameJpeg is { } jpeg ? Results.File(jpeg, "image/jpeg") : Results.NotFound());

        // The ASCOM camera drivers on this PC and the Alpaca cameras on the network (looking takes a moment).
        desk.MapGet("/camera/devices", async Task<IResult> (HttpContext c, CancellationToken ct) =>
        {
            IReadOnlyList<AscomCameraDriverInfo> drivers = [];
            string? note = null;
            if (OperatingSystem.IsWindows())
            {
                try { drivers = AscomCamera.InstalledDrivers(); }
                catch (Exception e) when (e is not OutOfMemoryException) { note = "The ASCOM Platform isn't installed (ascom-standards.org)."; }
            }
            IReadOnlyList<AlpacaCameraInfo> alpaca = [];
            try { alpaca = await AscomCamera.DiscoverAlpacaAsync(ct); }
            catch (Exception e) when (e is not OperationCanceledException) { }
            return Results.Json(new
            {
                // Drivers that would close the server if loaded (ZWO's, for one) are marked, and refused on Connect.
                ascom = drivers.Select(d => new { progId = d.ProgId, name = d.Name, cantRun = AscomInProcCheck.WouldCrash(d.ProgId) }),
                ascomNote = note ?? (OperatingSystem.IsWindows() ? null : "ASCOM drivers need Windows. Use ASCOM Alpaca on other systems."),
                alpaca = alpaca.Select(a => new { name = a.Name, host = a.Host, port = a.Port, device = a.DeviceNumber }),
            });
        });

        // The linear stack, for Siril and the like.
        desk.MapGet("/camera/stack.fits", async Task<IResult> (HttpContext c) =>
        {
            var rig = DeskApi.Of(c);
            var (bytes, name) = await rig.Context.InvokeAsync(() => (rig.Session.StackFits(), rig.Session.StackFileName()));
            return bytes is null ? Results.NotFound() : Results.File(bytes, "application/fits", name);
        });

        // The planetary camera's live video as MJPEG, which an <img> shows by itself. crop=1 sends just the box
        // round the planet at full resolution. At most LiveFps, and a slow client gets fewer frames, not a backlog.
        desk.MapGet("/camera/live", async Task (HttpContext c, int? crop, CancellationToken ct) =>
        {
            var session = DeskApi.Of(c).Session;
            c.Response.ContentType = "multipart/x-mixed-replace; boundary=frame";
            c.Response.Headers.CacheControl = "no-store";
            var gap = TimeSpan.FromSeconds(1.0 / LiveFps);
            long last = 0;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    long started = Stopwatch.GetTimestamp();
                    var (seq, jpeg) = session.LiveJpeg(crop == 1);
                    if (jpeg is null || seq == last)
                    {
                        await Task.Delay(30, ct);
                        continue;
                    }
                    last = seq;
                    var head = Encoding.ASCII.GetBytes($"--frame\r\nContent-Type: image/jpeg\r\nContent-Length: {jpeg.Length}\r\n\r\n");
                    await c.Response.Body.WriteAsync(head, ct);
                    await c.Response.Body.WriteAsync(jpeg, ct);
                    await c.Response.Body.WriteAsync("\r\n"u8.ToArray(), ct);
                    await c.Response.Body.FlushAsync(ct);
                    var wait = gap - Stopwatch.GetElapsedTime(started);
                    if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or IOException)
            {
                // The page went away.
            }
        });

        // The video cameras to choose from: the simulator, and the USB cameras this computer has.
        desk.MapGet("/camera/video-devices", IResult () =>
        {
            var list = new List<object> { new { id = TelescopeSession.SimulatedVideoId, name = "Simulated planet camera" } };
            string? note = VideoDevices.Supported ? null : "USB video cameras work on Windows and Linux; macOS isn't supported yet.";
            if (VideoDevices.Supported)
            {
                try { list.AddRange(VideoDevices.List().Select(d => new { id = d.Id, name = d.Name })); }
                catch (Exception e) when (e is not OutOfMemoryException) { note = $"The cameras couldn't be listed: {e.Message}"; }
            }
            return Results.Json(new { devices = list, note });
        });

        // Daytime: the live picture as a full-quality JPEG, to download.
        desk.MapGet("/camera/picture.jpg", async Task<IResult> (HttpContext c) =>
        {
            var jpeg = await Task.Run(DeskApi.Of(c).Session.DaytimePictureJpeg);
            return jpeg is null ? Results.NotFound() : Results.File(jpeg, "image/jpeg", TelescopeSession.DaytimePictureName(DateTime.Now));
        });

        // The last planet stack: as shown (JPEG), and as saved (16-bit PNG).
        desk.MapGet("/camera/planet", IResult (HttpContext c) =>
            DeskApi.Of(c).Session.PlanetJpeg is { } jpeg ? Results.File(jpeg, "image/jpeg") : Results.NotFound());

        desk.MapGet("/camera/planet.png", async Task<IResult> (HttpContext c) =>
        {
            var rig = DeskApi.Of(c);
            var name = await rig.Context.InvokeAsync(rig.Session.PlanetFileName);
            var png = await Task.Run(rig.Session.PlanetPng);
            return png is null ? Results.NotFound() : Results.File(png, "image/png", name);
        });

        // A drag on the live video: moves the telescope so what was grabbed goes where it was let go (camera pixels).
        // Answers after a moment if the move waits on a question (near the Sun, behind the skyline).
        desk.MapPost("/camera/move", async (HttpContext c, MoveRequest req) =>
        {
            var rig = DeskApi.Of(c);
            var task = rig.Context.InvokeAsync(() => rig.Session.MoveByPictureAsync(req.Dx, req.Dy));
            if (await Task.WhenAny(task, Task.Delay(1500)) != task)
            {
                _ = task.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                return new PhoneResult(true, "");
            }
            return await task;
        });
    }

    private sealed record MoveRequest(double Dx, double Dy);

    /// <summary>The most frames a second the live view sends.</summary>
    public const int LiveFps = 15;

    /// <summary>The camera's part of the desk state. Runs on the session's thread.</summary>
    public static DeskCamera Build(TelescopeSession s)
    {
        var info = s.CameraInfo;
        var field = s.CameraField;
        var stats = s.StackStats;
        var bins = s.CameraBins.Select(b => new DeskCameraBin(b, info is null ? null
            : SensorField.Of(info.W, info.H, s.CameraEffectivePixelUm, b, s.TelescopeFocalLengthMm, s.ReducerFactor)?.ArcsecPerPx)).ToList();
        return new DeskCamera(
            s.IsCameraConnected, s.CameraConnection.ToString(), s.CameraDescription, s.CameraState, s.CameraError, s.IsStacking, s.IsTakingDarks,
            s.CameraFrameSeq, s.LatestFrameJpeg is not null, stats.Frames, stats.Rejected, Math.Round(stats.TotalExposureSec, 1), stats.Stars,
            s.StackFwhmArcsec is { } fwhm ? Math.Round(fwhm, 2) : null, s.LastFrameProblem,
            field?.Text, field?.WidthDeg, field?.HeightDeg, s.CameraHasDark,
            new DeskCameraSettings(s.CameraAscomDriver, s.CameraHost, s.CameraPort, s.CameraDevice, s.CameraExposureSec, s.CameraGain,
                s.CameraBin, s.CameraPixelSizeUm, s.ReducerFactor, s.CameraRejectOutliers, s.CameraRemoveGradient,
                s.StretchBrightness, s.StretchBlackClip, s.StretchSaturation, s.ResetStackOnSlew),
            info?.LayoutText, info?.Layout == PixelLayout.Rgb, info?.ExposureMinSec, info?.ExposureMaxSec, info?.GainMin, info?.GainMax, info?.GainDefault,
            bins, info?.PixelUm, s.CameraEffectivePixelUm, OperatingSystem.IsWindows(),
            s.CameraMode.ToString(), BuildVideo(s), s.IsCameraOn, s.CameraName, s.IsCameraBusy);
    }

    private static DeskVideo BuildVideo(TelescopeSession s)
    {
        var v = s.VideoStats;
        var rec = s.RecordingStats;
        var c = s.VideoControls;
        var mode = s.VideoModeNow;
        return new DeskVideo(
            VideoDevices.Supported, s.IsVideoConnected, s.VideoDescription, s.VideoState, s.VideoError, s.VideoDevice, mode?.Key,
            s.VideoModes.Select(m => new DeskVideoMode(m.Key, m.Text)).ToList(), s.VideoExposureMs, s.VideoGain,
            c is { HasExposure: true } ? Math.Round(c.ExposureMinMs, 3) : null, c is { HasExposure: true } ? Math.Round(c.ExposureMaxMs, 1) : null,
            c is { HasGain: true } ? c.GainMin : null, c is { HasGain: true } ? c.GainMax : null, c is { HasGain: true } ? c.GainDefault : null,
            s.VideoPixelSizeUm, s.VideoRotation, s.VideoMirror,
            v.Fps, mode?.Fps, v.Dropped, v.PeakPercent, v.DiscPx, v.ArcsecPerPx, v.ScaleWarning,
            s.IsRecording, Math.Round(rec?.Progress ?? 0, 3), rec?.Graded ?? 0, rec?.Kept ?? 0, rec?.Skipped ?? 0, rec?.CropSize,
            s.PlanetClipSec, s.PlanetKeepPercent, s.PlanetSaveClip, s.PlanetClipBytes, s.CorrectDispersion,
            s.PlanetSeq, s.PlanetJpeg is not null, s.PlanetSummary,
            s.SharpenAmount, s.SharpenFine, s.SharpenMedium, s.SharpenCoarse, s.SelectedPlanet?.ToString(),
            s.DaytimeExposureMs is { } dms ? Math.Round(dms, 3) : null, s.DaytimeGain, s.FocusScore, s.FocusBest, s.VideoCameraPixelUm);
    }
}
