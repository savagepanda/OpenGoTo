using OpenGoTo.Core.Camera;
using OpenGoTo.Core.Imaging;
using OpenGoTo.Core.Optics;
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
                ascom = drivers.Select(d => new { progId = d.ProgId, name = d.Name }),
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
    }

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
            bins, info?.PixelUm, s.CameraEffectivePixelUm, OperatingSystem.IsWindows());
    }
}
