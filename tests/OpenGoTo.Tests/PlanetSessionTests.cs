using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Camera.Video;
using OpenGoTo.Core.Session;

namespace OpenGoTo.Tests;

/// <summary>
/// Tests that stream simulated video: they keep a core busy, so they run on their own rather than beside
/// the tests that time the simulated mounts.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class VideoCollection
{
    public const string Name = "Simulated video";
}

[Collection(VideoCollection.Name)]
public class PlanetSessionTests
{
    private static readonly VideoMode Cropped = new(640, 480, VideoFormat.Mjpg, 15);
    private static readonly VideoMode Shrunk = new(640, 480, VideoFormat.Yuy2, 15);

    private static SimulatedVideoSource Camera(TelescopeSession session) =>
        new(() => SolarSystemBody.Jupiter, () => 2032, modes: [new(Cropped, 1), new(Shrunk, 2)]) { SeeingArcsec = 1.2 };

    private static AppSettings TestSettings() => new()
    {
        ReadOnly = true,
        FolderPath = Path.Combine(Path.GetTempPath(), "opengoto-tests"),
        WeatherEnabled = false,
        LocationConfirmed = true,
        LatitudeDeg = 45,
        LongitudeDeg = -75,
        Connection = ConnectionKind.SimulatorAux,
        TelescopeFocalLengthMm = 2032,
        VideoMode = Cropped.Key,
        PlanetClipSec = 5,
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
    public async Task A_recording_is_stacked_resharpened_and_stopped_by_a_goto()
    {
        using var context = new SessionContext();
        var session = await context.InvokeAsync(() => new TelescopeSession(TestSettings(), new FixedAnswerPrompt(true)));
        try
        {
            await context.InvokeAsync(() => session.UseVideoAsync(Camera(session)));
            Assert.True(await context.InvokeAsync(() => session.IsVideoConnected), await context.InvokeAsync(() => session.VideoError));
            Assert.Equal(Cropped, await context.InvokeAsync(() => session.VideoModeNow));

            // The live view finds Jupiter and measures the scale the sensor and focal length give (2 µm at 2032 mm).
            await WaitFor(context, () => session.VideoStats.ArcsecPerPx is not null, 15, "the planet in the live view");
            var stats = await context.InvokeAsync(() => session.VideoStats);
            Assert.InRange(stats.ArcsecPerPx!.Value, 0.203 * 0.9, 0.203 * 1.1);
            Assert.Equal("", stats.ScaleWarning);
            Assert.InRange(stats.PeakPercent!.Value, 10, 100);
            Assert.True(stats.Fps > 0);

            var (seq, whole) = session.LiveJpeg(crop: false);
            var (_, crop) = session.LiveJpeg(crop: true);
            Assert.True(seq > 0);
            Assert.Equal(new byte[] { 0xFF, 0xD8 }, whole![..2]);
            Assert.Equal(new byte[] { 0xFF, 0xD8 }, crop![..2]);
            Assert.True(OpenGoTo.Core.Imaging.JpegDecoder.ReadSize(crop).W < 640);

            // Record 5 s: graded, kept, stacked and sharpened.
            await context.InvokeAsync(() => { session.RecordPlanetCommand.Execute(null); return true; });
            Assert.True(await context.InvokeAsync(() => session.IsRecording));
            await WaitFor(context, () => session.PlanetSeq > 0, 60, "the stacked planet");
            Assert.False(await context.InvokeAsync(() => session.IsRecording));
            Assert.Contains("stacked", await context.InvokeAsync(() => session.PlanetSummary));
            Assert.Equal(new byte[] { 0xFF, 0xD8 }, session.PlanetJpeg![..2]);
            Assert.Equal(0x89, (await context.InvokeAsync(session.PlanetPng))![0]);

            int before = await context.InvokeAsync(() => session.PlanetSeq);
            await context.InvokeAsync(() => session.SharpenAmount = 1.0);
            await WaitFor(context, () => session.PlanetSeq > before, 20, "the planet sharpened again");

            // A GoTo during a recording stops it.
            await context.InvokeAsync(() => session.ConnectCommand.ExecuteAsync(null));
            await context.InvokeAsync(async () =>
            {
                session.SelectedObject = session.AlignmentStars[0];
                await session.SyncCommand.ExecuteAsync(null);
            });
            await context.InvokeAsync(() => session.PlanetClipSec = 60);
            await context.InvokeAsync(() => { session.RecordPlanetCommand.Execute(null); return true; });
            Assert.True(await context.InvokeAsync(() => session.IsRecording));
            await context.InvokeAsync(async () =>
            {
                var now = DateTime.UtcNow;
                var from = session.AlignmentStars[0].Object.GetHorizontal(now, session.Site);
                session.SelectedObject = session.AlignmentStars.Skip(1)
                    .MinBy(r => r.Object.GetHorizontal(now, session.Site).SeparationTo(from));
                await session.GotoCommand.ExecuteAsync(null);
            });
            await WaitFor(context, () => !session.IsRecording, 20, "the recording to stop");
            Assert.Contains(await context.InvokeAsync(() => session.Log.ToList()),
                e => e.Message.Contains("recording was stopped", StringComparison.Ordinal));

            // A mode that shrinks the picture instead of cropping the sensor is caught by the scale check.
            await context.InvokeAsync(() => session.VideoMode = Shrunk.Key);
            await WaitFor(context, () => session.VideoStats.ScaleWarning.Length > 0, 15, "the scaling warning");
            Assert.InRange((await context.InvokeAsync(() => session.VideoStats)).ArcsecPerPx!.Value, 0.36, 0.45);
        }
        finally
        {
            await context.InvokeAsync(session.ShutdownAsync);
        }
        Assert.False(session.IsVideoConnected);
    }
}
