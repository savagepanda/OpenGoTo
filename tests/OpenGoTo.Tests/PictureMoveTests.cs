using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Session;

namespace OpenGoTo.Tests;

/// <summary>Moving the telescope by dragging the live video.</summary>
public class PictureMoveTests
{
    [Fact]
    public void An_offset_across_the_picture_is_more_azimuth_higher_up()
    {
        var low = TelescopeSession.OffsetBy(new HorizontalCoordinates(0, 100), upDeg: 0.5, rightDeg: 1);
        Assert.Equal(0.5, low.AltDeg, 9);
        Assert.Equal(101, low.AzDeg, 9);

        var high = TelescopeSession.OffsetBy(new HorizontalCoordinates(60, 359.5), upDeg: -1, rightDeg: 1);
        Assert.Equal(59, high.AltDeg, 9);
        Assert.Equal(1.5, high.AzDeg, 6); // 2° of azimuth at 60° up, past north

        // Near the zenith the azimuth step is held back rather than going wild.
        var top = TelescopeSession.OffsetBy(new HorizontalCoordinates(89.99, 0), upDeg: 1, rightDeg: 0.1);
        Assert.Equal(90, top.AltDeg, 9);
        Assert.InRange(top.AzDeg, 1.9, 2.1);
    }

    private static AppSettings Settings() => new()
    {
        ReadOnly = true,
        FolderPath = Path.Combine(Path.GetTempPath(), "opengoto-tests"),
        WeatherEnabled = false,
        LocationConfirmed = true,
        LatitudeDeg = 45,
        LongitudeDeg = -75,
        Connection = ConnectionKind.SimulatorAux,
        TelescopeFocalLengthMm = 2000,
        VideoPixelSizeUm = 2.0,
    };

    [Fact]
    public async Task Before_aligning_the_motors_turn_by_the_angle_dragged_and_then_hold_still()
    {
        using var context = new SessionContext();
        var session = await context.InvokeAsync(() => new TelescopeSession(Settings(), new FixedAnswerPrompt(true)));
        try
        {
            await context.InvokeAsync(() => session.ConnectCommand.ExecuteAsync(null));
            await Task.Delay(1500); // the first position read
            var (from, scale) = await context.InvokeAsync(() => (session.TelescopePosition!.Value, session.VideoArcsecPerPx!.Value));
            // Unaligned, the position is the motors' angles (less refraction, as for any altitude).
            double motorAlt = from.AltDeg + Transforms.RefractionDeg(from.AltDeg);

            // Pulled 1.5° down and 0.5° left: 1.5° up, and 0.5° to the right at the motors' altitude.
            double up = 1.5, right = 0.5;
            var first = await context.InvokeAsync(() => session.MoveByPictureAsync(-right * 3600 / scale, up * 3600 / scale));
            Assert.True(first.Ok, first.Message);
            Assert.Contains("isn't aligned", first.Message, StringComparison.Ordinal); // said once
            var expected = new HorizontalCoordinates(Transforms.TrueAltitudeDeg(motorAlt + up),
                AstroMath.Normalize360(from.AzDeg + right / Math.Cos(motorAlt * Math.PI / 180)));

            var until = DateTime.UtcNow.AddSeconds(30);
            double off;
            do
            {
                await Task.Delay(200);
                off = (await context.InvokeAsync(() => session.TelescopePosition!.Value)).SeparationTo(expected);
            } while ((off > 0.01 || await context.InvokeAsync(() => session.IsSlewing)) && DateTime.UtcNow < until);
            Assert.True(off <= 0.01, $"The telescope ended {off:0.000}° from where the drag aimed it.");

            // It holds still there: no tracking without an alignment.
            await Task.Delay(2500);
            Assert.True((await context.InvokeAsync(() => session.TelescopePosition!.Value)).SeparationTo(expected) <= 0.01);

            // The next move goes quietly; one too far below level is refused.
            var second = await context.InvokeAsync(() => session.MoveByPictureAsync(10, 0));
            Assert.Equal((true, ""), (second.Ok, second.Message));
            var tooLow = await context.InvokeAsync(() => session.MoveByPictureAsync(0, -20 * 3600 / scale));
            Assert.False(tooLow.Ok);
            Assert.Contains("below level", tooLow.Message, StringComparison.Ordinal);
        }
        finally
        {
            await context.InvokeAsync(session.ShutdownAsync);
        }
    }

    [Fact]
    public async Task Dragging_the_picture_down_and_left_turns_the_telescope_up_and_right()
    {
        using var context = new SessionContext();
        var session = await context.InvokeAsync(() => new TelescopeSession(Settings(), new FixedAnswerPrompt(true)));
        try
        {
            // No telescope yet: it says so.
            Assert.False((await context.InvokeAsync(() => session.MoveByPictureAsync(10, 10))).Ok);

            await context.InvokeAsync(() => session.ConnectCommand.ExecuteAsync(null));
            await context.InvokeAsync(async () =>
            {
                session.SelectedObject = session.AlignmentStars.First(r => r.Object.GetHorizontal(DateTime.UtcNow, session.Site).AltDeg is > 20 and < 70);
                await session.SyncCommand.ExecuteAsync(null);
            });
            await Task.Delay(1500); // the position read after the sync
            var (from, scale) = await context.InvokeAsync(() => (session.TelescopePosition!.Value, session.VideoArcsecPerPx!.Value));
            Assert.Equal(206.265 * 2.0 / 2000, scale, 6);

            // The picture pulled 0.4° down and 0.3° left: the telescope looks 0.4° higher and 0.3° to the right.
            double up = 0.4, right = 0.3;
            var result = await context.InvokeAsync(() => session.MoveByPictureAsync(-right * 3600 / scale, up * 3600 / scale));
            Assert.True(result.Ok, result.Message);
            var aimedAt = Transforms.ToEquatorial(TelescopeSession.OffsetBy(from, up, right), session.Site, DateTime.UtcNow);

            var until = DateTime.UtcNow.AddSeconds(30);
            double off;
            do
            {
                await Task.Delay(200);
                var now = DateTime.UtcNow;
                off = (await context.InvokeAsync(() => session.TelescopePosition!.Value)).SeparationTo(Transforms.ToHorizontal(aimedAt, session.Site, now));
            } while ((off > 0.02 || await context.InvokeAsync(() => session.IsSlewing)) && DateTime.UtcNow < until);
            Assert.True(off <= 0.02, $"The telescope ended {off:0.000}° from where the drag aimed it.");
        }
        finally
        {
            await context.InvokeAsync(session.ShutdownAsync);
        }
    }
}
