using OpenGoTo.Core.Camera;
using OpenGoTo.Core.Camera.Video;
using OpenGoTo.Core.Imaging;
using OpenGoTo.Core.Mount;
using OpenGoTo.Core.Session;

namespace OpenGoTo.Tests;

/// <summary>A ZWO camera as the SDK shows it, sending a planet-like disc on raw Bayer frames.</summary>
internal sealed class FakeAsi : IAsiApi
{
    public readonly List<AsiCameraInfo> Cams = [];
    public readonly Dictionary<AsiControlType, (long Value, bool Auto)> Values = new()
    {
        [AsiControlType.Exposure] = (10_000, true),
        [AsiControlType.Gain] = (100, true),
        [AsiControlType.WhiteBalanceRed] = (52, true),
        [AsiControlType.WhiteBalanceBlue] = (95, true),
        [AsiControlType.HighSpeedMode] = (0, false),
    };
    public readonly object Gate = new();
    public bool Opened, Initialised, Streaming, Closed;
    public volatile bool Unplugged;
    public (int W, int H, int Bin, AsiImageType Type) Roi;
    public (int X, int Y) Start;
    public (byte R, byte G, byte B) Disc = (200, 150, 90);
    public int FrameMs = 66;

    public static AsiCameraInfo Asi662(int id = 0, int w = 640, int h = 480) =>
        new(id, "ZWO ASI662MC", w, h, true, BayerPattern.RGGB, [AsiImageType.Raw8, AsiImageType.Rgb24, AsiImageType.Raw16, AsiImageType.Y8], 2.9, true);

    public int CameraCount() => Unplugged ? 0 : Cams.Count;
    public AsiCameraInfo? Camera(int index) => index < CameraCount() ? Cams[index] : null;

    public AsiError Open(int cameraId) { Opened = true; return Unplugged ? AsiError.CameraRemoved : AsiError.Success; }
    public AsiError Init(int cameraId) { Initialised = true; return AsiError.Success; }
    public AsiError Close(int cameraId) { Closed = true; return AsiError.Success; }

    public IReadOnlyList<AsiControlCaps> Controls(int cameraId) =>
    [
        new(AsiControlType.Gain, "Gain", 0, 600, 100, true, true),
        new(AsiControlType.Exposure, "Exposure", 32, 2_000_000_000, 10_000, true, true),
        new(AsiControlType.WhiteBalanceRed, "WB_R", 1, 99, 52, true, true),
        new(AsiControlType.WhiteBalanceBlue, "WB_B", 1, 99, 95, true, true),
        new(AsiControlType.HighSpeedMode, "HighSpeedMode", 0, 1, 0, false, true),
        new(AsiControlType.Temperature, "Temperature", -500, 1000, 20, false, false),
    ];

    public AsiError GetControl(int cameraId, AsiControlType type, out long value, out bool auto)
    {
        lock (Gate) (value, auto) = Values.GetValueOrDefault(type);
        return Unplugged ? AsiError.CameraRemoved : AsiError.Success;
    }

    public AsiError SetControl(int cameraId, AsiControlType type, long value, bool auto)
    {
        lock (Gate) Values[type] = (value, auto);
        return AsiError.Success;
    }

    public AsiError SetRoi(int cameraId, int w, int h, int bin, AsiImageType type) { Roi = (w, h, bin, type); return AsiError.Success; }
    public AsiError SetStartPos(int cameraId, int x, int y) { Start = (x, y); return AsiError.Success; }
    public AsiError StartVideo(int cameraId) { Streaming = true; return AsiError.Success; }
    public AsiError StopVideo(int cameraId) { Streaming = false; return AsiError.Success; }

    // Single exposures: a star field-ish frame of 16-bit pixels, ready after the exposure set.
    public int Exposures, Stops;
    public bool ExposureFails;
    private long _exposureEnds;

    public AsiError StartExposure(int cameraId)
    {
        if (Unplugged) return AsiError.CameraRemoved;
        Exposures++;
        long us = Values.GetValueOrDefault(AsiControlType.Exposure).Value;
        _exposureEnds = Environment.TickCount64 + Math.Max(1, us / 1000);
        return AsiError.Success;
    }

    public AsiError StopExposure(int cameraId) { Stops++; _exposureEnds = 0; return AsiError.Success; }

    public AsiError GetExposureStatus(int cameraId, out AsiExposureStatus status)
    {
        status = _exposureEnds == 0 ? AsiExposureStatus.Idle
            : ExposureFails ? AsiExposureStatus.Failed
            : Environment.TickCount64 >= _exposureEnds ? AsiExposureStatus.Success : AsiExposureStatus.Working;
        return Unplugged ? AsiError.CameraRemoved : AsiError.Success;
    }

    public AsiError GetDataAfterExposure(int cameraId, Span<byte> buffer)
    {
        int bpp = Roi.Type == AsiImageType.Raw16 ? 2 : 1;
        if (buffer.Length < Roi.W * Roi.H * bpp) return AsiError.BufferTooSmall;
        // Each pixel's value is its column, in the high bits as ZWO's RAW16 has it.
        for (int y = 0; y < Roi.H; y++)
            for (int x = 0; x < Roi.W; x++)
            {
                ushort v = (ushort)(x << 4);
                int i = (y * Roi.W + x) * bpp;
                if (bpp == 2) { buffer[i] = (byte)v; buffer[i + 1] = (byte)(v >> 8); }
                else buffer[i] = (byte)x;
            }
        _exposureEnds = 0;
        return AsiError.Success;
    }

    private int _frame;

    public AsiError GetVideoData(int cameraId, Span<byte> buffer, int waitMs)
    {
        if (Unplugged) return AsiError.Timeout; // what the SDK does: it just stops sending
        if (!Streaming) return AsiError.InvalidSequence;
        Thread.Sleep(FrameMs);
        if (buffer.Length < Roi.W * Roi.H) return AsiError.BufferTooSmall;
        // A disc in the middle of the frame, wandering by a pixel or two as seeing does.
        int k = _frame++;
        Mosaic(buffer, Roi.W, Roi.H, Roi.W / 2 + k % 3 - 1, Roi.H / 2 + k % 2, Math.Min(Roi.W, Roi.H) / 8, Disc);
        return AsiError.Success;
    }

    /// <summary>An RGGB mosaic of a disc of <paramref name="colour"/> on a dark sky.</summary>
    public static void Mosaic(Span<byte> px, int w, int h, int cx, int cy, int radius, (byte R, byte G, byte B) colour)
    {
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                double inside = Math.Clamp(radius + 0.5 - d, 0, 1) * (1 - 0.3 * d / radius); // a darker limb
                byte c = (y & 1, x & 1) switch { (0, 0) => colour.R, (1, 1) => colour.B, _ => colour.G };
                px[y * w + x] = (byte)(8 + inside * (c - 8));
            }
    }
}

public class ZwoCameraTests
{
    [Fact]
    public void Asi_structs_are_the_sdks()
    {
        // ASICamera2.h: C's long is 4 bytes on Windows, 8 on 64-bit Linux.
        var sizes = AsiSdk.Sizes;
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(240, sizes["ASI_CAMERA_INFO"]);
            Assert.Equal(248, sizes["ASI_CONTROL_CAPS"]);
        }
        else if (OperatingSystem.IsLinux())
        {
            Assert.Equal(248, sizes["ASI_CAMERA_INFO"]);
            Assert.Equal(264, sizes["ASI_CONTROL_CAPS"]);
        }
    }

    [Fact]
    public void The_zwo_cameras_can_be_listed()
    {
        // Lists only, and only where ZWO's library is installed (not on CI).
        Assert.All(ZwoSource.List(), d => Assert.StartsWith(ZwoSource.IdPrefix, d.Id));
    }

    [Theory]
    [InlineData(BayerPattern.RGGB)]
    [InlineData(BayerPattern.BGGR)]
    [InlineData(BayerPattern.GRBG)]
    [InlineData(BayerPattern.GBRG)]
    public void A_bayer_mosaic_of_one_colour_comes_out_that_colour(BayerPattern pattern)
    {
        const int w = 10, h = 8;
        var px = new byte[w * h];
        int rx = pattern is BayerPattern.RGGB or BayerPattern.GBRG ? 0 : 1, ry = pattern is BayerPattern.RGGB or BayerPattern.GRBG ? 0 : 1;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                px[y * w + x] = ((x & 1) == rx, (y & 1) == ry) switch { (true, true) => 200, (false, false) => 40, _ => 120 };

        var rgb = VideoPixels.BayerToRgb(px, w, h, pattern);
        Assert.Equal((w, h, 3), (rgb.W, rgb.H, rgb.Channels));
        for (int i = 0; i < w * h; i++) Assert.Equal((200, 120, 40), (rgb.Pixels[3 * i], rgb.Pixels[3 * i + 1], rgb.Pixels[3 * i + 2]));
    }

    [Fact]
    public void A_bayer_region_is_the_same_as_cut_from_the_whole()
    {
        const int w = 64, h = 48;
        var px = new byte[w * h];
        FakeAsi.Mosaic(px, w, h, 30, 20, 12, (220, 140, 60));
        var whole = VideoPixels.BayerToRgb(px, w, h, BayerPattern.RGGB);
        // An odd corner too: the colours must stay where they are.
        foreach (var rect in new[] { new PixelRect(0, 0, 16, 16), new PixelRect(21, 13, 20, 15), new PixelRect(50, 40, 20, 20) })
        {
            var part = VideoPixels.BayerToRgb(px, w, h, BayerPattern.RGGB, rect);
            var r = rect.ClampTo(w, h);
            for (int y = 0; y < r.H; y++)
                for (int x = 0; x < r.W; x++)
                    for (int c = 0; c < 3; c++)
                        Assert.Equal(whole.Pixels[((r.Y + y) * w + r.X + x) * 3 + c], part.Pixels[(y * r.W + x) * 3 + c]);
        }
        // The disc's middle is its colour (less the darker limb's little), the sky dark.
        int mid = (20 * w + 30) * 3;
        Assert.True(whole.Pixels[mid] > whole.Pixels[mid + 1] && whole.Pixels[mid + 1] > whole.Pixels[mid + 2]);
        Assert.True(whole.Pixels[0] < 20);
    }

    [Fact]
    public void Mono_frames_are_grey_and_raw_thumbnails_are_block_means()
    {
        const int w = 16, h = 8;
        var px = new byte[w * h];
        for (int i = 0; i < px.Length; i++) px[i] = (byte)(i % w < 8 ? 10 : 210);
        var rgb = VideoPixels.MonoToRgb(px, w, h, new PixelRect(6, 2, 4, 2));
        Assert.Equal(new byte[] { 10, 10, 10, 10, 10, 10, 210, 210, 210, 210, 210, 210 }, rgb.Pixels[..12]);
        var thumb = VideoPixels.RawThumbnail(px, w, h);
        Assert.Equal(new byte[] { 10, 210 }, thumb.Pixels);
    }

    [Fact]
    public void The_modes_are_the_whole_sensor_and_sizes_cut_from_its_middle()
    {
        var modes = ZwoSource.ModesFor(FakeAsi.Asi662(w: 1920, h: 1080));
        Assert.Equal(new VideoMode(1920, 1080, VideoFormat.Rggb8, 106), modes[0]);
        Assert.Equal(["1920×1080", "1280×960", "1280×720", "1024×768", "640×480", "320×240"], modes.Select(m => $"{m.W}×{m.H}"));
        Assert.All(modes, m => Assert.InRange(m.Fps, 25, ZwoSource.MaxFps));
        Assert.Equal("1920×1080 RAW8 106 fps", modes[0].Text);

        // A mono camera on USB 2, with an odd-sized sensor: a width the SDK takes.
        var mono = ZwoSource.ModesFor(FakeAsi.Asi662(w: 1304, h: 977) with { IsColor = false, Usb3 = false });
        Assert.Equal(new VideoMode(1304, 976, VideoFormat.Mono8, 31), mono[0]);
        Assert.Equal("MONO8", mono[0].Format.Label());

        Assert.Empty(ZwoSource.ModesFor(FakeAsi.Asi662() with { VideoFormats = [AsiImageType.Raw16] }));
    }

    [Fact]
    public void Two_cameras_of_one_model_get_ids_of_their_own()
    {
        var api = new FakeAsi();
        api.Cams.AddRange([FakeAsi.Asi662(0), FakeAsi.Asi662(1), FakeAsi.Asi662(2) with { Name = "ZWO ASI585MC" }]);
        Assert.Equal(["zwo:ZWO ASI662MC", "zwo:ZWO ASI662MC#2", "zwo:ZWO ASI585MC"], ZwoSource.List(api).Select(d => d.Id));
    }

    [Fact]
    public async Task A_missing_camera_or_library_says_so()
    {
        var api = new FakeAsi();
        await using var missing = new ZwoSource("zwo:ZWO ASI662MC", api: api);
        var e = await Assert.ThrowsAsync<IOException>(() => missing.OpenAsync(default));
        Assert.Contains("plugged in", e.Message);
        Assert.False(api.Opened);
    }
}

/// <summary>A ZWO camera for deep sky: single 16-bit exposures through the SDK, found with one click.</summary>
public class ZwoDeepSkyTests
{
    [Fact]
    public async Task Takes_16_bit_exposures_of_the_whole_sensor_at_full_bit_depth()
    {
        var api = new FakeAsi();
        api.Cams.Add(FakeAsi.Asi662(w: 1925, h: 1081) with { Bins = [1, 2, 3, 4] });
        api.Values[AsiControlType.HighSpeedMode] = (1, false);
        await using var camera = new ZwoCamera(api: api);
        await camera.ConnectAsync(default);

        var info = camera.Info;
        Assert.Equal("ZWO ASI662MC (ZWO)", camera.Description);
        // Cut to a width that is a multiple of 8 and an even height at every bin up to 4.
        Assert.Equal((1920, 1080), (info.W, info.H));
        Assert.Equal((PixelLayout.Mosaic, BayerPattern.RGGB, 65535, 4), (info.Layout, info.Bayer, info.MaxAdu, info.MaxHardwareBin));
        Assert.Equal((0, 600, 100), (info.GainMin, info.GainMax, info.GainDefault));
        Assert.Equal(2.9, info.PixelUm);
        Assert.Equal(0, api.Values[AsiControlType.HighSpeedMode].Value); // full bit depth, not video's 10
        Assert.False(api.Values[AsiControlType.Gain].Auto);

        var frame = await camera.ExposeAsync(0.05, 250, 1, default);
        Assert.Equal((1920, 1080, 1, AsiImageType.Raw16), api.Roi);
        Assert.Equal((50_000, 250), (api.Values[AsiControlType.Exposure].Value, api.Values[AsiControlType.Gain].Value));
        Assert.Equal((1920, 1080, PixelLayout.Mosaic, 1), (frame.W, frame.H, frame.Layout, frame.Bin));
        Assert.Equal(100 << 4, frame.Data[5 * 1920 + 100]);

        // Binning in the camera (the session asks for it only from a mono one).
        var binned = await camera.ExposeAsync(0.01, 100, 2, default);
        Assert.Equal((960, 540, 2), (api.Roi.W, api.Roi.H, api.Roi.Bin));
        Assert.Equal((960, 540, 2), (binned.W, binned.H, binned.Bin));
    }

    [Fact]
    public async Task A_failed_or_cancelled_exposure_is_stopped()
    {
        var api = new FakeAsi();
        api.Cams.Add(FakeAsi.Asi662());
        await using var camera = new ZwoCamera(api: api);
        await camera.ConnectAsync(default);

        api.ExposureFails = true;
        await Assert.ThrowsAsync<IOException>(() => camera.ExposeAsync(0.01, 100, 1, default));
        Assert.Equal(1, api.Stops);

        api.ExposureFails = false;
        // Cancel once the camera is exposing: any sooner (a busy computer) and there would be nothing to stop.
        using var cts = new CancellationTokenSource();
        var exposing = camera.ExposeAsync(30, 100, 1, cts.Token);
        for (int i = 0; i < 2000 && Volatile.Read(ref api.Exposures) < 2; i++) await Task.Delay(10);
        Assert.Equal(2, api.Exposures);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => exposing);
        Assert.Equal(2, api.Stops);
    }

    [Fact]
    public async Task No_camera_plugged_in_says_so()
    {
        await using var camera = new ZwoCamera(api: new FakeAsi());
        var e = await Assert.ThrowsAsync<IOException>(() => camera.ConnectAsync(default));
        Assert.Contains("No ZWO camera", e.Message);
    }

    [Fact]
    public async Task One_click_connects_the_zwo_camera_and_a_failure_shows_a_dialog()
    {
        var api = new FakeAsi();
        var prompt = new FixedAnswerPrompt(true);
        var settings = new AppSettings
        {
            ReadOnly = true,
            FolderPath = Path.Combine(Path.GetTempPath(), "opengoto-tests"),
            WeatherEnabled = false,
            LocationConfirmed = true,
            LatitudeDeg = 45,
            LongitudeDeg = -75,
        };
        Assert.Equal(CameraKind.Auto, settings.CameraConnection);
        using var context = new SessionContext();
        var session = await context.InvokeAsync(() => new TelescopeSession(settings, prompt) { AsiApi = api });
        try
        {
            // An ASCOM driver that would close the server is refused (where ZWO's is installed), with a dialog, not a crash.
            if (AscomInProcCheck.WouldCrash(ZwoAscomProgId))
            {
                await context.InvokeAsync(() =>
                {
                    session.CameraConnection = CameraKind.AscomDriver;
                    session.CameraAscomDriver = ZwoAscomProgId;
                    return session.ConnectCameraCommand.ExecuteAsync(null);
                });
                Assert.False(await context.InvokeAsync(() => session.IsCameraConnected));
                Assert.Contains("can't host it", Assert.Single(prompt.Asked));
                prompt.Asked.Clear();
            }

            // Nothing plugged in (and no Alpaca camera on the test machine's network, as a rule).
            await context.InvokeAsync(() =>
            {
                session.CameraConnection = CameraKind.Auto;
                return session.ConnectCameraCommand.ExecuteAsync(null);
            });
            if (!await context.InvokeAsync(() => session.IsCameraConnected))
            {
                Assert.Contains("No camera was found", Assert.Single(prompt.Asked));
                Assert.Contains("No camera was found", await context.InvokeAsync(() => session.CameraError));
            }
            await context.InvokeAsync(session.DisconnectCameraAsync);

            api.Cams.Add(FakeAsi.Asi662());
            await context.InvokeAsync(() => session.ConnectCameraCommand.ExecuteAsync(null));
            Assert.True(await context.InvokeAsync(() => session.IsCameraConnected), await context.InvokeAsync(() => session.CameraError));
            Assert.Equal("ZWO ASI662MC (ZWO)", await context.InvokeAsync(() => session.CameraDescription));
        }
        finally
        {
            await context.InvokeAsync(session.ShutdownAsync);
        }
        Assert.True(api.Closed);
    }

    /// <summary>ZWO's ASCOM camera driver: a .NET Framework DLL.</summary>
    private const string ZwoAscomProgId = "ASCOM.ASICamera2.Camera";

    [Theory]
    [InlineData(@"C:\Windows\System32\mscoree.dll", true)]
    [InlineData("\"mscoree.dll\"", true)]
    [InlineData("MSCOREE.DLL", true)]
    [InlineData(@"C:\Program Files\Vendor\driver.dll", false)]
    public void Net_framework_com_dlls_are_spotted(string server, bool framework) =>
        Assert.Equal(framework, AscomInProcCheck.IsFrameworkShim(server));

    [Fact]
    public void Drivers_that_run_as_their_own_program_are_fine()
    {
        Assert.False(AscomInProcCheck.WouldCrash(""));
        Assert.False(AscomInProcCheck.WouldCrash("No.Such.Driver"));
    }
}

[Collection(VideoCollection.Name)]
public class ZwoStreamingTests
{
    [Fact]
    public async Task Streams_raw_frames_from_the_middle_of_the_sensor_with_everything_manual()
    {
        var api = new FakeAsi();
        api.Cams.Add(FakeAsi.Asi662(w: 1920, h: 1080));
        var source = new ZwoSource("zwo:ZWO ASI662MC", api: api);
        await source.OpenAsync(default);
        Assert.True(api.Opened && api.Initialised);
        Assert.Equal("ZWO ASI662MC", source.Description);
        Assert.Equal((0.032, 2000.0, true), (source.Controls.ExposureMinMs, source.Controls.ExposureMaxMs, source.Controls.HasExposure));
        Assert.Equal((0, 600, 100), (source.Controls.GainMin, source.Controls.GainMax, source.Controls.GainDefault));
        Assert.Equal(2.9, source.PixelSizeUm); // the scale for dragging the picture, without typing it in

        var mode = source.Modes.Single(m => m.W == 640);
        await source.StartAsync(mode, default);
        Assert.Equal((640, 480, 1, AsiImageType.Raw8), api.Roi);
        Assert.Equal((640, 300), api.Start); // centred, at even places
        Assert.All(new[] { AsiControlType.Exposure, AsiControlType.Gain, AsiControlType.WhiteBalanceRed, AsiControlType.WhiteBalanceBlue },
            t => Assert.False(api.Values[t].Auto));
        Assert.Equal(1, api.Values[AsiControlType.HighSpeedMode].Value);

        // Milliseconds to the SDK's microseconds and back.
        Assert.Equal(12.5, source.SetExposure(12.5));
        Assert.Equal(12_500, api.Values[AsiControlType.Exposure].Value);
        Assert.Equal(600, source.SetGain(900));

        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        {
            using var f = await source.Frames.ReadAsync(cts.Token);
            Assert.Equal((VideoFormat.Rggb8, 640, 480, 640 * 480), (f.Format, f.W, f.H, f.Length));
            var look = FramePictures.Look(f);
            Assert.NotNull(look);
            Assert.InRange(look.Disc.X, 310, 330);
            Assert.InRange(look.Disc.Y, 230, 250);
            Assert.InRange(look.DiameterPx, 100, 130);
            // The disc's colour, through the debayering: red brightest, blue least.
            var middle = FramePictures.Region(f, PixelRect.Around(320, 240, 10));
            int r = 0, g = 0, b = 0;
            for (int i = 0; i < middle.Pixels.Length; i += 3) { r += middle.Pixels[i]; g += middle.Pixels[i + 1]; b += middle.Pixels[i + 2]; }
            Assert.True(r > g && g > b, $"{r} {g} {b}");
        }

        await source.StopAsync();
        Assert.False(api.Streaming);
        Assert.Null(source.Mode);
        await source.DisposeAsync();
        Assert.True(api.Closed);
    }

    [Fact]
    public async Task Unplugging_the_camera_is_noticed()
    {
        var api = new FakeAsi();
        api.Cams.Add(FakeAsi.Asi662());
        await using var source = new ZwoSource("zwo:ZWO ASI662MC", api: api);
        await source.OpenAsync(default);
        // A short exposure, so the quiet that tells is 5 s.
        source.SetExposure(5);
        var lost = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.ConnectionLost += (_, e) => lost.TrySetResult(e);
        await source.StartAsync(source.Modes[0], default);
        using (var f = await source.Frames.ReadAsync()) Assert.Equal(VideoFormat.Rggb8, f.Format);
        api.Unplugged = true;
        var e = await lost.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Contains("unplugged", e.Message);
    }

    [Fact]
    public async Task A_planet_recording_from_a_zwo_camera_is_stacked()
    {
        var api = new FakeAsi();
        api.Cams.Add(FakeAsi.Asi662());
        var settings = new AppSettings
        {
            ReadOnly = true,
            FolderPath = Path.Combine(Path.GetTempPath(), "opengoto-tests"),
            WeatherEnabled = false,
            LocationConfirmed = true,
            LatitudeDeg = 45,
            LongitudeDeg = -75,
            Connection = ConnectionKind.SimulatorAux,
            PlanetClipSec = 3,
        };
        using var context = new SessionContext();
        var session = await context.InvokeAsync(() => new TelescopeSession(settings, new FixedAnswerPrompt(true)));
        try
        {
            await context.InvokeAsync(() => session.UseVideoAsync(new ZwoSource("zwo:ZWO ASI662MC", api: api)));
            Assert.True(await context.InvokeAsync(() => session.IsVideoConnected), await context.InvokeAsync(() => session.VideoError));
            // With no mode saved it starts in the largest at 25 fps or more: the whole sensor.
            Assert.Equal(new VideoMode(640, 480, VideoFormat.Rggb8, ZwoSource.MaxFps), await context.InvokeAsync(() => session.VideoModeNow));

            await Wait(context, () => session.VideoStats.PeakPercent is not null, 15, "the planet in the live view");
            Assert.InRange((await context.InvokeAsync(() => session.VideoStats)).PeakPercent!.Value, 60, 90);
            var (_, jpeg) = session.LiveJpeg(crop: true);
            Assert.Equal(new byte[] { 0xFF, 0xD8 }, jpeg![..2]);

            await context.InvokeAsync(() => { session.RecordPlanetCommand.Execute(null); return true; });
            await Wait(context, () => session.PlanetSeq > 0, 60, "the stacked planet");
            Assert.Contains("stacked", await context.InvokeAsync(() => session.PlanetSummary));
        }
        finally
        {
            await context.InvokeAsync(session.ShutdownAsync);
        }
        Assert.True(api.Closed);
    }

    private static async Task Wait(SessionContext context, Func<bool> condition, int seconds, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!await context.InvokeAsync(condition))
        {
            if (DateTime.UtcNow > until) throw new TimeoutException($"Waited {seconds} s for {what}.");
            await Task.Delay(50);
        }
    }
}
