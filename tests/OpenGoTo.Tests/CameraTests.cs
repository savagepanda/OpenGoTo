using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Camera;
using OpenGoTo.Core.Imaging;
using OpenGoTo.Core.Simulation;

namespace OpenGoTo.Tests;

public class CameraTests
{
    private static readonly ObserverLocation Site = new(40.0, -75.0);
    private static readonly DateTime Night = new(2026, 4, 15, 3, 0, 0, DateTimeKind.Utc);
    private static readonly EquatorialCoordinates M51 = Transforms.PrecessFromJ2000(new EquatorialCoordinates(13.4979, 47.1952), Night);

    [Fact]
    public async Task AscomCamera_ReadsAMosaicTheRightWayUp()
    {
        await using var sim = new AlpacaCameraSimulator();
        await sim.StartAsync();
        await using var cam = AscomCamera.ForAlpaca("127.0.0.1", sim.Port, 0);
        await cam.ConnectAsync(CancellationToken.None);

        Assert.Equal(PixelLayout.Mosaic, cam.Info.Layout);
        Assert.Equal(BayerPattern.RGGB, cam.Info.Bayer);
        Assert.Equal((64, 48, 65535), (cam.Info.W, cam.Info.H, cam.Info.MaxAdu));
        Assert.Equal(2.9, cam.Info.PixelUm);

        var frame = await cam.ExposeAsync(0.05, 70, 1, CancellationToken.None);
        Assert.Equal((64, 48, PixelLayout.Mosaic), (frame.W, frame.H, frame.Layout));
        Assert.Equal(70, sim.Gain);
        foreach (var (x, y) in new[] { (0, 0), (63, 0), (0, 47), (10, 20), (63, 47) })
            Assert.Equal(sim.ValueAt(x, y, 0), frame.Data[y * frame.W + x]);

        // The camera's own 2×2 binning.
        frame = await cam.ExposeAsync(0.05, 70, 2, CancellationToken.None);
        Assert.Equal((32, 24, 2), (frame.W, frame.H, frame.Bin));
        Assert.Equal(sim.ValueAt(10, 20, 0), frame.Data[10 * 32 + 5]);
    }

    [Fact]
    public async Task AscomCamera_TakesColourTheCameraMade_AndKeepsToItsExposureLimit()
    {
        await using var sim = new AlpacaCameraSimulator(colourMode: true);
        await sim.StartAsync();
        await using var cam = AscomCamera.ForAlpaca("127.0.0.1", sim.Port, 0);
        await cam.ConnectAsync(CancellationToken.None);

        Assert.Equal(PixelLayout.Rgb, cam.Info.Layout);
        Assert.Equal(255, cam.Info.MaxAdu);
        Assert.Equal(2, cam.Info.ExposureMaxSec);
        Assert.Equal(2, cam.Info.ClampExposure(10));

        var frame = await cam.ExposeAsync(0.02, 50, 1, CancellationToken.None);
        Assert.Equal(PixelLayout.Rgb, frame.Layout);
        Assert.Equal(3 * 64 * 48, frame.Data.Length);
        int n = 64 * 48;
        foreach (var (x, y) in new[] { (0, 0), (63, 0), (5, 40) })
            for (int p = 0; p < 3; p++)
                Assert.Equal(sim.ValueAt(x, y, p), frame.Data[p * n + y * 64 + x]);
    }

    [Fact]
    public void BayerOffsets_GiveThePattern()
    {
        Assert.Equal(BayerPattern.RGGB, AscomCamera.PatternFromOffsets(0, 0));
        Assert.Equal(BayerPattern.GRBG, AscomCamera.PatternFromOffsets(1, 0));
        Assert.Equal(BayerPattern.GBRG, AscomCamera.PatternFromOffsets(0, 1));
        Assert.Equal(BayerPattern.BGGR, AscomCamera.PatternFromOffsets(1, 1));
    }

    [Fact]
    public void ImageArray_RankDecidesTheLayout()
    {
        var two = new int[3, 2];
        two[2, 1] = 70000; // clipped to 16 bits
        var (data, w, h, rgb) = AscomCamera.ToRows(two);
        Assert.Equal((3, 2, false), (w, h, rgb));
        Assert.Equal(65535, data[1 * 3 + 2]);

        var three = new int[2, 2, 3];
        three[1, 0, 2] = 9;
        (data, w, h, rgb) = AscomCamera.ToRows(three);
        Assert.True(rgb);
        Assert.Equal(9, data[2 * 4 + 0 * 2 + 1]);

        var json = """{"Type":2,"Rank":3,"Value":[[[1,2,3],[4,5,6]],[[7,8,9],[10,11,12]],[[13,14,15],[16,17,18]]],"ErrorNumber":0,"ErrorMessage":""}"""u8;
        var parsed = AlpacaImageReader.Parse(json);
        Assert.Equal((3, 2, true), (parsed.W, parsed.H, parsed.Rgb));
        Assert.Equal(16, parsed.Data[0 * 6 + 1 * 3 + 2]); // x 2, y 1, plane 0
        Assert.Equal(18, parsed.Data[2 * 6 + 1 * 3 + 2]);

        var shorts = new short[2, 2];
        shorts[1, 1] = 5;
        Assert.Equal(5, AscomCamera.ToRows(shorts).Data[3]);
    }

    private static SimulatedCamera Sim(Func<CameraPointing?> pointing, int seed = 1) =>
        new(pointing, () => 1280, sensor: new SimulatedSensor(1280, 720, 8.7, PixelLayout.Mono), seed: seed)
        {
            TimeScale = 0, DriftPx = 0, SeeingArcsec = 3.5, SkyMagPerArcsec2 = 20.5,
        };

    private static List<StarSpot> Stars(RawFrame f)
    {
        var img = FrameConverter.ToImage(f, 1);
        var bg = new SkyBackground(img.Luminance, img.W, img.H);
        return StarSpots.Find(img.Luminance, bg);
    }

    [Fact]
    public async Task SimulatedCamera_ShowsTheSameStarsForTheSamePointing()
    {
        var pointing = new CameraPointing(M51, Night, Site, Equatorial: false);
        var a = await Sim(() => pointing, 1).ExposeAsync(5, 100, 1, CancellationToken.None);
        var b = await Sim(() => pointing, 2).ExposeAsync(5, 100, 1, CancellationToken.None);
        var stars = Stars(a);
        Assert.True(stars.Count >= 15, $"only {stars.Count} stars");
        var (al, problem) = new FrameAligner(stars).Align(Stars(b));
        Assert.True(al is not null, problem);
        Assert.True(al!.Map(640, 360).Real is > 639.8 and < 640.2);
        Assert.Equal(0, al.RotationDeg, 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SimulatedCamera_FieldTurnsWithTheParallacticAngle_OnlyOnAltAz(bool equatorial)
    {
        var later = Night.AddMinutes(40);
        CameraPointing? now = new(M51, Night, Site, equatorial);
        var sim = new SimulatedCamera(() => now, () => 1280, sensor: new SimulatedSensor(1280, 720, 8.7, PixelLayout.Mono))
        {
            TimeScale = 0, DriftPx = 0, SeeingArcsec = 3.5, SkyMagPerArcsec2 = 20.5,
        };
        var a = await sim.ExposeAsync(5, 100, 1, CancellationToken.None);
        now = new(M51, later, Site, equatorial);
        var b = await sim.ExposeAsync(5, 100, 1, CancellationToken.None);

        var (al, problem) = new FrameAligner(Stars(a)).Align(Stars(b));
        Assert.True(al is not null, problem);
        // The sky turns by the change in parallactic angle; with the picture's y axis pointing down, that shows
        // as a turn the other way in picture coordinates.
        double expected = equatorial ? 0
            : Transforms.ParallacticAngleDeg(M51, Site, Night) - Transforms.ParallacticAngleDeg(M51, Site, later);
        Assert.Equal(expected, al!.RotationDeg, 0.05);
        if (!equatorial) Assert.True(Math.Abs(expected) > 1, $"the test needs more rotation than {expected:0.00}°");
    }
}
