using System.Buffers;
using OpenGoTo.Core.Camera.Video;
using OpenGoTo.Core.Imaging;
using OpenGoTo.Core.Session;

namespace OpenGoTo.Tests;

public class DaytimeTests
{
    private static readonly VideoControls Asi = new(0.032, 2000, true, 0, 600, 0, true);

    private static FrameLevels Levels(double mean, double clipped = 0) => new(mean, clipped, 0, 1, 1);

    [Fact]
    public void A_dark_picture_lengthens_the_exposure_up_to_the_cap_then_raises_the_gain()
    {
        // Far too dark: the exposure goes up, but no further than the cap (so boats don't smear).
        Assert.Equal((Daytime.ExposureCapMs, 0), Daytime.NextExposure(Levels(0.02), 0.18, 10, 0, Asi));
        // At the cap: the gain goes up instead.
        var next = Daytime.NextExposure(Levels(0.06), 0.18, Daytime.ExposureCapMs, 0, Asi);
        Assert.NotNull(next);
        Assert.Equal(Daytime.ExposureCapMs, next.Value.ExposureMs);
        Assert.InRange(next.Value.Gain, 1, 600);
        // Gain all the way up: longer still, but not past 100 ms, so the live view keeps moving.
        Assert.Equal((Daytime.LongestMs, 600), Daytime.NextExposure(Levels(0.01), 0.18, 60, 600, Asi));
        Assert.Null(Daytime.NextExposure(Levels(0.01), 0.18, Daytime.LongestMs, 600, Asi));
        // Near enough: left alone, so the picture doesn't flicker.
        Assert.Null(Daytime.NextExposure(Levels(0.19), 0.18, 10, 50, Asi));
    }

    [Fact]
    public void A_bright_picture_lowers_the_gain_first_then_shortens_the_exposure()
    {
        var next = Daytime.NextExposure(Levels(0.5, clipped: 0.3), 0.18, 10, 200, Asi);
        Assert.NotNull(next);
        Assert.Equal(10, next.Value.ExposureMs);
        Assert.True(next.Value.Gain < 200);

        next = Daytime.NextExposure(Levels(0.7, clipped: 0.3), 0.18, 10, 0, Asi);
        Assert.NotNull(next);
        Assert.True(next.Value.ExposureMs < 10);
        Assert.Equal(0, next.Value.Gain);

        // As short as it goes and still too bright: nothing more to do.
        Assert.Null(Daytime.NextExposure(Levels(0.9, clipped: 0.5), 0.18, 0.032, 0, Asi));
    }

    [Fact]
    public void A_camera_with_no_controls_is_left_alone()
    {
        var none = new VideoControls(0, 0, false, 0, 0, 0, false);
        Assert.Null(Daytime.NextExposure(Levels(0.02), 0.45, 33, 0, none));
    }

    [Fact]
    public void A_picture_the_camera_made_aims_brighter_than_a_raw_one()
    {
        Assert.Equal(0.18, Daytime.TargetFor(VideoFormat.Rggb8));
        Assert.Equal(0.18, Daytime.TargetFor(VideoFormat.Mono8));
        Assert.Equal(0.45, Daytime.TargetFor(VideoFormat.Mjpg));
    }

    private static VideoFrame Bayer(int w, int h, byte r, byte g, byte b)
    {
        var px = ArrayPool<byte>.Shared.Rent(w * h);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                px[y * w + x] = (y % 2, x % 2) switch { (0, 0) => r, (1, 1) => b, _ => g };
        return new VideoFrame(px, w * h, VideoFormat.Rggb8, w, h, 1, DateTime.UtcNow);
    }

    [Fact]
    public void The_colour_balance_makes_a_grey_scene_grey()
    {
        using var frame = Bayer(64, 48, r: 50, g: 100, b: 200);
        var (red, blue) = Daytime.GreyWorld(frame.Data, frame.W, frame.H, BayerPattern.RGGB);
        Assert.Equal(2, red, 2);
        Assert.Equal(0.5, blue, 2);

        var levels = Daytime.Measure(frame);
        double k = levels.Black * 255;
        Assert.Equal((100 - k) / (50 - k), levels.RedGain, 2);
        Assert.Equal((100 - k) / (200 - k), levels.BlueGain, 2);

        // Balanced and gamma encoded: grey, and brighter than the linear value.
        var pic = Daytime.Picture(frame, null, 0, red, blue);
        int mid = (pic.H / 2 * pic.W + pic.W / 2) * 3;
        byte pr = pic.Pixels[mid], pg = pic.Pixels[mid + 1], pb = pic.Pixels[mid + 2];
        Assert.InRange(Math.Abs(pr - pg), 0, 3);
        Assert.InRange(Math.Abs(pb - pg), 0, 3);
        Assert.True(pg > 150, $"green {pg}");
    }
}

[Collection(VideoCollection.Name)]
public class DaytimeSessionTests
{
    private static AppSettings TestSettings() => new()
    {
        ReadOnly = true,
        FolderPath = Path.Combine(Path.GetTempPath(), "opengoto-tests"),
        WeatherEnabled = false,
        LocationConfirmed = true,
        LatitudeDeg = 45,
        LongitudeDeg = -75,
        CameraConnection = CameraKind.Simulator,
        CameraMode = CameraMode.Daytime,
        VideoExposureMs = 5,
        TelescopeFocalLengthMm = 2032,
    };

    private static async Task WaitFor(SessionContext context, Func<bool> condition, int seconds, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!await context.InvokeAsync(condition))
        {
            if (DateTime.UtcNow > until) throw new TimeoutException($"Waited {seconds} s for {what}.");
            await Task.Delay(50);
        }
    }

    [Fact]
    public async Task One_connection_serves_every_mode_and_daytime_sets_its_own_exposure()
    {
        using var context = new SessionContext();
        var settings = TestSettings();
        var session = await context.InvokeAsync(() => new TelescopeSession(settings, new FixedAnswerPrompt(true)));
        try
        {
            await context.InvokeAsync(() => session.ConnectCameraCommand.ExecuteAsync(null));
            Assert.True(await context.InvokeAsync(() => session.IsCameraOn), await context.InvokeAsync(() => session.CameraError));
            Assert.True(await context.InvokeAsync(() => session.IsVideoConnected));
            Assert.True(settings.CameraOn);

            // The simulated sky is dark: Daytime brightens it by itself, and leaves the planet settings alone.
            await WaitFor(context, () => session.DaytimeExposureMs > 5 || session.DaytimeGain > 0, 15, "Daytime to brighten the picture");
            Assert.Equal(5, settings.VideoExposureMs);

            // Zoom shows the middle at twice the size.
            await WaitFor(context, () => session.LiveJpeg(false).Jpeg is not null, 10, "a live picture");
            var whole = OpenGoTo.Core.Imaging.JpegDecoder.ReadSize(session.LiveJpeg(false).Jpeg!);
            var zoomed = OpenGoTo.Core.Imaging.JpegDecoder.ReadSize(session.LiveJpeg(true).Jpeg!);
            Assert.Equal(whole.W / 2, zoomed.W);
            Assert.Equal(0xD8, session.DaytimePictureJpeg()![1]);

            // Turned a quarter: the live picture stands on its side.
            await context.InvokeAsync(() => session.VideoRotation = 90);
            var turned = OpenGoTo.Core.Imaging.JpegDecoder.ReadSize(session.LiveJpeg(false).Jpeg!);
            Assert.Equal((whole.H, whole.W), (turned.W, turned.H));
            await context.InvokeAsync(() => session.VideoRotation = 0);

            // The focus meter reads the live picture, and keeps the best.
            await WaitFor(context, () => session.FocusScore is not null, 10, "a focus reading");
            Assert.True(await context.InvokeAsync(() => session.FocusBest >= session.FocusScore));
            await context.InvokeAsync(() => { session.ResetFocusCommand.Execute(null); return true; });
            Assert.Null(await context.InvokeAsync(() => session.FocusBest));

            // Planets: the same video, no reconnecting; recording is refused in Daytime only.
            await context.InvokeAsync(() => session.CameraMode = CameraMode.Planets);
            Assert.True(await context.InvokeAsync(() => session.IsVideoConnected && session.IsCameraOn));

            // Deep sky: the camera turns to single exposures by itself, and back again.
            await context.InvokeAsync(() => session.CameraMode = CameraMode.DeepSky);
            await WaitFor(context, () => session.IsCameraConnected && !session.IsVideoConnected && !session.IsCameraBusy, 15, "the deep-sky camera");
            Assert.True(await context.InvokeAsync(() => session.IsCameraOn));
            await context.InvokeAsync(() => session.CameraMode = CameraMode.Daytime);
            await WaitFor(context, () => session.IsVideoConnected && !session.IsCameraConnected && !session.IsCameraBusy, 15, "the video again");

            // Disconnect turns it off for good (until Connect).
            await context.InvokeAsync(() => session.DisconnectCameraCommand.ExecuteAsync(null));
            Assert.False(await context.InvokeAsync(() => session.IsCameraOn || session.IsVideoConnected));
            Assert.False(settings.CameraOn);
        }
        finally
        {
            await context.InvokeAsync(session.ShutdownAsync);
        }
    }

    [Fact]
    public async Task The_camera_comes_back_on_when_the_server_starts_again()
    {
        using var context = new SessionContext();
        var settings = TestSettings();
        settings.CameraOn = true;
        var session = await context.InvokeAsync(() => new TelescopeSession(settings, new FixedAnswerPrompt(true)));
        try
        {
            await context.InvokeAsync(session.ResumeCameraAsync);
            Assert.True(await context.InvokeAsync(() => session.IsCameraOn && session.IsVideoConnected));
            // Shutting down keeps it on for next time.
            await context.InvokeAsync(session.ShutdownAsync);
            Assert.True(settings.CameraOn);
        }
        finally
        {
            await context.InvokeAsync(session.ShutdownAsync);
        }
    }
}

public class FocusTests
{
    private static float[] Checks(int w, int h, float dark, float light)
    {
        var g = new float[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                g[y * w + x] = (x / 20 + y / 20) % 2 == 0 ? dark : light;
        return g;
    }

    private static float[] Blur(float[] g, int w, int h, int r)
    {
        var o = new float[g.Length];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double s = 0;
                int n = 0;
                for (int dy = -r; dy <= r; dy++)
                    for (int dx = -r; dx <= r; dx++)
                    {
                        s += g[Math.Clamp(y + dy, 0, h - 1) * w + Math.Clamp(x + dx, 0, w - 1)];
                        n++;
                    }
                o[y * w + x] = (float)(s / n);
            }
        return o;
    }

    [Fact]
    public void A_sharper_picture_scores_higher_whatever_its_brightness()
    {
        const int w = 200, h = 120;
        var sharp = Checks(w, h, 40, 120);
        double s = Focus.Score(sharp, w, h)!.Value;
        double soft = Focus.Score(Blur(sharp, w, h, 3), w, h)!.Value;
        double softer = Focus.Score(Blur(sharp, w, h, 8), w, h)!.Value;
        Assert.True(s > soft && soft > softer, $"{s} > {soft} > {softer}");

        // Twice the exposure: the same score.
        Assert.Equal(s, Focus.Score(Checks(w, h, 80, 240), w, h)!.Value, 1);

        // No detail at all: below the "far out of focus" mark.
        Assert.True(Focus.Score(Enumerable.Repeat(100f, w * h).ToArray(), w, h) < Focus.NoDetail);
        // Too dark or too small to tell.
        Assert.Null(Focus.Score(new float[w * h], w, h));
        Assert.Null(Focus.Score(new float[10 * 10], 10, 10));
    }
}

public class PictureTurnTests
{
    // A 3×2 picture, one channel: 1 2 3 / 4 5 6.
    private static BytePicture Small() => new([1, 2, 3, 4, 5, 6], 3, 2, 1);

    [Theory]
    [InlineData(0, false, 3, 2, new byte[] { 1, 2, 3, 4, 5, 6 })]
    [InlineData(90, false, 2, 3, new byte[] { 4, 1, 5, 2, 6, 3 })]
    [InlineData(180, false, 3, 2, new byte[] { 6, 5, 4, 3, 2, 1 })]
    [InlineData(270, false, 2, 3, new byte[] { 3, 6, 2, 5, 1, 4 })]
    [InlineData(0, true, 3, 2, new byte[] { 3, 2, 1, 6, 5, 4 })]
    [InlineData(180, true, 3, 2, new byte[] { 4, 5, 6, 1, 2, 3 })]
    public void The_picture_turns_clockwise_and_mirrors(int degrees, bool mirror, int w, int h, byte[] expected)
    {
        var p = new PictureTurn(degrees, mirror).Apply(Small());
        Assert.Equal((w, h), (p.W, p.H));
        Assert.Equal(expected, p.Pixels);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(95, 90)]
    [InlineData(360, 0)]
    [InlineData(-90, 270)]
    [InlineData(450, 90)]
    public void Any_angle_is_taken_to_the_nearest_quarter_turn(int given, int expected) =>
        Assert.Equal(expected, PictureTurn.Normalize(given));
}

public class PictureFlipTests
{
    [Fact]
    public void A_picture_mirrors_top_to_bottom_before_it_turns()
    {
        var p = new BytePicture([1, 2, 3, 4, 5, 6], 3, 2, 1);
        Assert.Equal(new byte[] { 4, 5, 6, 1, 2, 3 }, new PictureTurn(0, false, Flip: true).Apply(p).Pixels);
        // Both mirrors are a half turn.
        Assert.Equal(new PictureTurn(180, false).Apply(p).Pixels, new PictureTurn(0, true, Flip: true).Apply(p).Pixels);
        // Flipped, then a quarter turn clockwise.
        var q = new PictureTurn(90, false, Flip: true).Apply(p);
        Assert.Equal((2, 3), (q.W, q.H));
        Assert.Equal(new byte[] { 1, 4, 2, 5, 3, 6 }, q.Pixels);
    }
}
