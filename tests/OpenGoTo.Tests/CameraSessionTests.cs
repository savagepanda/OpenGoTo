using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Camera;
using OpenGoTo.Core.Imaging;
using OpenGoTo.Core.Session;

namespace OpenGoTo.Tests;

public class CameraSessionTests
{
    private static readonly ObserverLocation Site = new(40.0, -75.0);
    private static readonly DateTime Night = new(2026, 4, 15, 3, 0, 0, DateTimeKind.Utc);
    private static readonly EquatorialCoordinates M51 = Transforms.PrecessFromJ2000(new EquatorialCoordinates(13.4979, 47.1952), Night);
    private static readonly EquatorialCoordinates M3 = Transforms.PrecessFromJ2000(new EquatorialCoordinates(13.7032, 28.3773), Night);

    private static SimulatedCamera FastCamera(Func<CameraPointing?> pointing) =>
        new(pointing, () => 1280, sensor: new SimulatedSensor(1280, 720, 8.7, PixelLayout.Mono))
        {
            TimeScale = 0, SeeingArcsec = 3.5, SkyMagPerArcsec2 = 20.5,
        };

    private static async Task<RgbImage> Frame(ICamera camera) =>
        FrameConverter.ToImage(await camera.ExposeAsync(5, 100, 1, CancellationToken.None), 1);

    [Fact]
    public async Task Runner_StacksFrames_AndStartsAgainWhenTheViewChanges()
    {
        var at = M51;
        var camera = FastCamera(() => new CameraPointing(at, Night, Site, Equatorial: true));
        var runner = new LiveStackRunner();

        for (int i = 0; i < 3; i++)
        {
            var r = runner.Add(await Frame(camera), 5);
            Assert.True(r.Added, r.Problem);
            Assert.False(r.Restarted);
        }
        Assert.Equal(3, runner.Stack.Frames);
        Assert.Equal(15, runner.Stack.Stats.TotalExposureSec, 6);

        var jpeg = runner.Render(new StretchSettings(), removeGradient: true);
        Assert.NotNull(jpeg);
        Assert.Equal(new byte[] { 0xFF, 0xD8 }, jpeg![..2]);

        // Somewhere else: two frames don't line up and are left out, the third starts a new stack.
        at = M3;
        for (int i = 0; i < LiveStackRunner.FailuresBeforeRestart - 1; i++)
        {
            var r = runner.Add(await Frame(camera), 5);
            Assert.False(r.Added);
            Assert.Contains("line", r.Problem);
        }
        var restart = runner.Add(await Frame(camera), 5);
        Assert.True(restart.Added && restart.Restarted, restart.Problem);
        Assert.Equal(1, runner.Stack.Frames);
    }

    [Fact]
    public void Runner_SaysWhenTooFewStarsShow()
    {
        var blank = new RgbImage(320, 200, [Enumerable.Repeat(0.1f, 320 * 200).ToArray()]);
        var r = new LiveStackRunner().Add(blank, 5);
        Assert.False(r.Added);
        Assert.Contains("stars", r.Problem);
    }

    private static AppSettings TestSettings() => new()
    {
        ReadOnly = true,
        FolderPath = Path.Combine(Path.GetTempPath(), "opengoto-tests"),
        WeatherEnabled = false,
        LocationConfirmed = true,
        LatitudeDeg = 45,
        LongitudeDeg = -75,
        Connection = ConnectionKind.SimulatorAux,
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
    public async Task Session_StacksWhileStill_AndStartsANewStackAfterAGoTo()
    {
        using var context = new SessionContext();
        var prompt = new FixedAnswerPrompt(true);
        var session = await context.InvokeAsync(() => new TelescopeSession(TestSettings(), prompt));
        try
        {
            await context.InvokeAsync(() => session.ConnectCommand.ExecuteAsync(null));
            Assert.True(await context.InvokeAsync(() => session.IsConnected));
            await context.InvokeAsync(async () =>
            {
                session.SelectedObject = session.AlignmentStars[0];
                await session.SyncCommand.ExecuteAsync(null);
            });

            // The camera sees wherever the simulated mount points.
            var camera = FastCamera(() => session.LastMountStatus is { } s
                ? new CameraPointing(s.Position, DateTime.UtcNow, Site, Equatorial: false) : null);
            await context.InvokeAsync(() => session.UseCameraAsync(camera));
            Assert.True(await context.InvokeAsync(() => session.IsCameraConnected), await context.InvokeAsync(() => session.CameraError));
            Assert.Equal([1, 2, 3, 4], await context.InvokeAsync(() => session.CameraBins));
            Assert.NotNull(await context.InvokeAsync(() => session.CameraField));

            await context.InvokeAsync(() => session.CameraBin = 1);
            await context.InvokeAsync(() => { session.StartStackingCommand.Execute(null); return true; });
            await WaitFor(context, () => session.StackStats.Frames >= 3, 30, "three frames");
            Assert.NotNull(session.LatestFrameJpeg);
            Assert.True(await context.InvokeAsync(() => session.CameraFrameSeq) > 0);

            await context.InvokeAsync(async () =>
            {
                // The nearest other star, so the slew is short.
                var now = DateTime.UtcNow;
                var from = session.AlignmentStars[0].Object.GetHorizontal(now, session.Site);
                session.SelectedObject = session.AlignmentStars.Skip(1)
                    .MinBy(r => r.Object.GetHorizontal(now, session.Site).SeparationTo(from));
                await session.GotoCommand.ExecuteAsync(null);
            });
            await WaitFor(context, () => session.Log.Any(e => e.Message.Contains("starting a new stack", StringComparison.Ordinal)),
                60, "a new stack after the GoTo");

            await context.InvokeAsync(() => session.PauseStackingCommand.ExecuteAsync(null));
            Assert.False(await context.InvokeAsync(() => session.IsStacking));
            Assert.Equal("Paused", await context.InvokeAsync(() => session.CameraState));
            Assert.NotNull(await context.InvokeAsync(session.StackFits));
        }
        finally
        {
            await context.InvokeAsync(session.ShutdownAsync);
        }
        Assert.False(session.IsCameraConnected);
    }
}
