using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Catalog;
using OpenGoTo.Core.Mount;
using OpenGoTo.Core.Session;
using OpenGoTo.Core.Simulation;

namespace OpenGoTo.Tests;

/// <summary>
/// Commands that cross on their way to the motors: whatever the timing, Stop wins, only the newest GoTo
/// runs, and nothing is left turning that the program thinks is still.
/// </summary>
public class MotionTests
{
    private static readonly ObserverLocation Site = new(40, -75);

    private static EquatorialCoordinates SkyAt(double alt, double az) =>
        Transforms.ToEquatorial(new HorizontalCoordinates(alt, az), Site, DateTime.UtcNow);

    /// <summary>A mount aligned on alt 40°, az 90°, over a link that takes <paramref name="latencyMs"/> per packet.</summary>
    private static async Task<(AuxSimulator Sim, AuxMount Mount)> AlignedAsync(int latencyMs, Func<ITransport, ITransport>? wrap = null)
    {
        var sim = new AuxSimulator();
        sim.Start();
        sim.SetMotorDegrees(MountAxis.Azimuth, 90);
        sim.SetMotorDegrees(MountAxis.Altitude, 40);
        ITransport link = new TcpTransport("127.0.0.1", sim.Port);
        var mount = new AuxMount(wrap?.Invoke(link) ?? link, () => Site);
        await mount.ConnectAsync(CancellationToken.None);
        await mount.SyncAsync(SkyAt(40, 90), CancellationToken.None);
        sim.Latency = TimeSpan.FromMilliseconds(latencyMs);
        return (sim, mount);
    }

    /// <summary>How far the azimuth motor turns in a second and a half (tracking the sky is about 0.005°).</summary>
    private static async Task<double> TurnsAsync(AuxSimulator sim)
    {
        double before = sim.GetMotorDegrees(MountAxis.Azimuth);
        await Task.Delay(1500);
        return Math.Abs(AstroMath.Normalize180(sim.GetMotorDegrees(MountAxis.Azimuth) - before));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // a drag on the camera's picture, by the motors' own angles
    public async Task Stop_wins_over_a_GoTo_still_getting_ready(bool byDrag)
    {
        // Stop at every stage of the GoTo's start: before, between and after its first requests.
        await Task.WhenAll(Enumerable.Range(0, 12).Select(async i =>
        {
            var (sim, mount) = await AlignedAsync(40);
            await using var _ = sim;
            await using var __ = mount;
            var start = byDrag ? mount.MoveByAsync(0, 50, CancellationToken.None) : mount.GotoAsync(SkyAt(40, 160), CancellationToken.None);
            await Task.Delay(i * 25);
            await mount.AbortAsync(CancellationToken.None);
            try { await start; } catch (MotionOvertakenException) { }

            double turned = await TurnsAsync(sim);
            Assert.False(mount.IsGotoInProgress, $"Stop {i * 25} ms after GoTo: still slewing");
            Assert.True(turned < 0.1, $"Stop {i * 25} ms after GoTo: turned {turned:0.00}° afterwards");
        }));
    }

    [Fact]
    public async Task Of_two_GoTos_at_once_only_the_newer_runs_and_Stop_stops_it()
    {
        var (sim, mount) = await AlignedAsync(20);
        await using var _ = sim;
        await using var __ = mount;

        var first = mount.GotoAsync(SkyAt(40, 20), CancellationToken.None);
        var second = mount.GotoAsync(SkyAt(40, 160), CancellationToken.None);
        await Assert.ThrowsAsync<MotionOvertakenException>(() => first);
        await second;
        await Task.Delay(1000);
        Assert.True(sim.GetMotorDegrees(MountAxis.Azimuth) > 91, "the newer GoTo should be on its way");

        await mount.AbortAsync(CancellationToken.None);
        double turned = await TurnsAsync(sim);
        Assert.False(mount.IsGotoInProgress);
        Assert.True(turned < 0.1, $"turned {turned:0.00}° after Stop");
    }

    [Fact]
    public async Task An_arrow_press_wins_over_a_GoTo_still_getting_ready()
    {
        var (sim, mount) = await AlignedAsync(40);
        await using var _ = sim;
        await using var __ = mount;

        var start = mount.GotoAsync(SkyAt(40, 160), CancellationToken.None);
        await Task.Delay(60);
        await mount.MoveAxisAsync(MountAxis.Altitude, 5, CancellationToken.None);
        await Assert.ThrowsAsync<MotionOvertakenException>(() => start);
        await mount.MoveAxisAsync(MountAxis.Altitude, 0, CancellationToken.None);
        Assert.True(await TurnsAsync(sim) < 0.1);
        Assert.False(sim.IsMoving(MountAxis.Altitude));
    }

    [Fact]
    public async Task Several_Stops_at_once_all_succeed()
    {
        for (int i = 0; i < 10; i++)
        {
            var (sim, mount) = await AlignedAsync(2);
            await using var _ = sim;
            await using var __ = mount;
            await mount.GotoAsync(SkyAt(40, 160), CancellationToken.None);
            await Task.Delay(150);
            await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(() => mount.AbortAsync(CancellationToken.None))));
            Assert.False(mount.IsGotoInProgress);
            Assert.False(sim.IsMoving(MountAxis.Azimuth));
        }
    }

    [Fact]
    public async Task Clearing_the_alignment_stops_the_motors()
    {
        var (sim, mount) = await AlignedAsync(0);
        await using var _ = sim;
        await using var __ = mount;
        await Task.Delay(2500);
        Assert.NotEqual(0, sim.GetGuideRateArcsecPerSec(MountAxis.Altitude)); // tracking

        await mount.ClearAlignmentAsync(CancellationToken.None);
        await Task.Delay(1500); // the tracking loop comes round again
        Assert.Equal(0, sim.GetGuideRateArcsecPerSec(MountAxis.Azimuth));
        Assert.Equal(0, sim.GetGuideRateArcsecPerSec(MountAxis.Altitude));
        Assert.False(mount.Alignment.IsAligned);
    }

    [Fact]
    public async Task Clearing_the_alignment_stops_a_GoTo()
    {
        var (sim, mount) = await AlignedAsync(0);
        await using var _ = sim;
        await using var __ = mount;
        await mount.GotoAsync(SkyAt(40, 160), CancellationToken.None);
        await Task.Delay(500);
        await mount.ClearAlignmentAsync(CancellationToken.None);
        Assert.True(await TurnsAsync(sim) < 0.001);
        Assert.False(mount.IsGotoInProgress);
    }

    [Fact]
    public async Task A_rate_whose_reply_was_lost_is_still_set_back_to_zero()
    {
        DeafTransport? link = null;
        var (sim, mount) = await AlignedAsync(0, t => link = new DeafTransport(t));
        await using var _ = sim;
        await using var __ = mount;
        await mount.SetTrackingAsync(false, CancellationToken.None);
        Assert.Equal(0, sim.GetGuideRateArcsecPerSec(MountAxis.Altitude));

        // Tracking comes on and sets a rate; the motor takes it, but the reply never arrives.
        link!.DropRateReplies = true;
        await mount.SetTrackingAsync(true, CancellationToken.None);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (sim.GetGuideRateArcsecPerSec(MountAxis.Azimuth) == 0 && DateTime.UtcNow < deadline) await Task.Delay(20);
        Assert.NotEqual(0, sim.GetGuideRateArcsecPerSec(MountAxis.Azimuth));
        await Task.Delay(100);
        link.DropRateReplies = false;

        await mount.SetTrackingAsync(false, CancellationToken.None);
        await Task.Delay(300);
        Assert.Equal(0, sim.GetGuideRateArcsecPerSec(MountAxis.Azimuth));
        Assert.Equal(0, sim.GetGuideRateArcsecPerSec(MountAxis.Altitude));
    }

    /// <summary>A link that can lose the replies to guide rate commands (the mount still acts on them).</summary>
    private sealed class DeafTransport(ITransport inner) : ITransport
    {
        private volatile bool _drop, _rateSent;
        public bool DropRateReplies { set => _drop = value; }
        public string Description => inner.Description;
        public bool IsOpen => inner.IsOpen;
        public Task OpenAsync(CancellationToken ct) => inner.OpenAsync(ct);

        public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
        {
            // Start byte, length, source, destination, command.
            _rateSent = data.Span[4] is AuxCommand.SetPosGuideRate or AuxCommand.SetNegGuideRate;
            return inner.WriteAsync(data, ct);
        }

        public async Task<int> ReadAsync(Memory<byte> buffer, CancellationToken ct)
        {
            while (true)
            {
                int n = await inner.ReadAsync(buffer, ct);
                if (n == 0 || !_drop || !_rateSent) return n;
            }
        }

        public void DiscardInput() => inner.DiscardInput();
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}

/// <summary>Sun protection in the session, against a simulated mount with the Sun well up.</summary>
public class SunProtectionTests
{
    /// <summary>Says yes to aligning and no to a solar filter being fitted.</summary>
    private sealed class NoFilterPrompt : IUserPrompt
    {
        public Task<bool> ConfirmAsync(string title, string message, PromptStyle style) => Task.FromResult(!message.Contains("solar filter"));
        public void Notify(string title, string message, PromptStyle style) { }
    }

    private static HorizontalCoordinates SunFrom(ObserverLocation site) =>
        new SolarSystemObject(SolarSystemBody.Sun).GetHorizontal(DateTime.UtcNow, site);

    /// <summary>Somewhere the Sun is about 45° up at the moment.</summary>
    private static ObserverLocation SunnySite() =>
        Enumerable.Range(-36, 72).Select(i => new ObserverLocation(10, i * 5)).MinBy(s => Math.Abs(SunFrom(s).AltDeg - 45))!;

    private static double SunDistance(AuxSimulator sim, ObserverLocation site) =>
        new HorizontalCoordinates(sim.GetMotorDegrees(MountAxis.Altitude), sim.GetMotorDegrees(MountAxis.Azimuth)).SeparationTo(SunFrom(site));

    private static void PointBeside(AuxSimulator sim, ObserverLocation site, double azOffsetDeg)
    {
        var sun = SunFrom(site);
        sim.SetMotorDegrees(MountAxis.Azimuth, sun.AzDeg + azOffsetDeg);
        sim.SetMotorDegrees(MountAxis.Altitude, sun.AltDeg);
    }

    /// <summary>A session connected to <paramref name="sim"/>, aligned (motor angles = sky) if asked, 32° of azimuth before the Sun.</summary>
    private static async Task<TelescopeSession> ConnectAsync(SessionContext context, AuxSimulator sim, ObserverLocation site, bool align)
    {
        sim.Start();
        var settings = new AppSettings
        {
            ReadOnly = true, WeatherEnabled = false, LocationConfirmed = true, SlewRate = 9,
            LatitudeDeg = site.LatitudeDeg, LongitudeDeg = site.LongitudeDeg,
            Connection = ConnectionKind.WifiAux, Host = "127.0.0.1", Port = sim.Port,
        };
        var session = await context.InvokeAsync(() => new TelescopeSession(settings, new NoFilterPrompt()));
        if (align)
        {
            var star = session.Catalog.Objects.OfType<FixedObject>()
                .First(o => o.Kind == ObjectKind.Star && o.GetHorizontal(DateTime.UtcNow, site) is { AltDeg: > 30 and < 60 } hz && hz.SeparationTo(SunFrom(site)) > 30);
            await context.InvokeAsync(() => session.ConnectCommand.ExecuteAsync(null));
            var at = star.GetHorizontal(DateTime.UtcNow, site);
            sim.SetMotorDegrees(MountAxis.Azimuth, at.AzDeg);
            sim.SetMotorDegrees(MountAxis.Altitude, at.AltDeg + Transforms.RefractionDeg(at.AltDeg));
            await context.InvokeAsync(async () =>
            {
                session.SelectObject(star);
                await session.SyncCommand.ExecuteAsync(null);
            });
            Assert.Single(await context.InvokeAsync(() => session.SyncPoints.ToList()));
            PointBeside(sim, site, -32);
            // The tracking loop would take it back to the star: track here instead.
            await context.InvokeAsync(() => session.AbortCommand.ExecuteAsync(null));
        }
        else
        {
            await context.InvokeAsync(() => session.ConnectCommand.ExecuteAsync(null));
            PointBeside(sim, site, -32);
        }
        await Task.Delay(1500); // a status or two
        return session;
    }

    /// <summary>Holds an arrow for a while; returns the closest the telescope came to the Sun.</summary>
    private static async Task<double> HoldAsync(SessionContext context, TelescopeSession session, AuxSimulator sim, ObserverLocation site, int direction, double seconds)
    {
        double closest = double.MaxValue;
        await context.InvokeAsync(() => session.StartMoveAsync(MountAxis.Azimuth, direction));
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end)
        {
            closest = Math.Min(closest, SunDistance(sim, site));
            await Task.Delay(30);
        }
        await context.InvokeAsync(() => session.StopMoveAsync(MountAxis.Azimuth));
        await Task.Delay(300);
        return closest;
    }

    [Fact]
    public async Task Pressing_the_arrow_again_does_not_carry_the_telescope_into_the_Sun()
    {
        var site = SunnySite();
        using var context = new SessionContext();
        await using var sim = new AuxSimulator();
        var session = await ConnectAsync(context, sim, site, align: true);
        try
        {
            Assert.InRange(await HoldAsync(context, session, sim, site, 1, 5), 12, 15.5);
            for (int press = 2; press <= 4; press++)
            {
                double closest = await HoldAsync(context, session, sim, site, 1, 1.5);
                Assert.True(closest > 12, $"press {press} came within {closest:0.0}° of the Sun");
            }
            Assert.True(await context.InvokeAsync(() => session.Log.Any(l => l.Message.StartsWith("Not moving"))));

            // Away from the Sun it goes, without being stopped.
            double before = SunDistance(sim, site);
            await HoldAsync(context, session, sim, site, -1, 2);
            Assert.True(SunDistance(sim, site) > before + 3, $"from {before:0.0}° only to {SunDistance(sim, site):0.0}°");
        }
        finally
        {
            await context.InvokeAsync(session.ShutdownAsync);
        }
    }

    /// <summary>
    /// The arrows refuse the move before it starts, but something else can carry the telescope closer once it is
    /// inside the limit (a mount on RA/Dec axes, a GoTo): the watch on the position stops that each time.
    /// </summary>
    [Fact]
    public async Task Getting_closer_inside_the_limit_is_stopped_every_time()
    {
        var site = SunnySite();
        using var context = new SessionContext();
        await using var sim = new AuxSimulator();
        var session = await ConnectAsync(context, sim, site, align: true);
        try
        {
            await HoldAsync(context, session, sim, site, 1, 5);
            var mount = (AuxMount)typeof(TelescopeSession).GetField("_mount", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(session)!;
            for (int i = 0; i < 2; i++)
            {
                double before = SunDistance(sim, site);
                await mount.MoveAxisAsync(MountAxis.Azimuth, 6, CancellationToken.None); // 0.5°/s
                await Task.Delay(3500);
                Assert.False(sim.IsMoving(MountAxis.Azimuth));
                Assert.InRange(before - SunDistance(sim, site), 0.05, 1.5);
            }
        }
        finally
        {
            await context.InvokeAsync(session.ShutdownAsync);
        }
    }

    [Fact]
    public async Task Before_alignment_it_says_it_cannot_protect_and_does_not_stop_the_arrows()
    {
        var site = SunnySite();
        using var context = new SessionContext();
        await using var sim = new AuxSimulator();
        var session = await ConnectAsync(context, sim, site, align: false);
        try
        {
            await HoldAsync(context, session, sim, site, 1, 3);
            var log = await context.InvokeAsync(() => session.Log.Select(l => l.Message).ToList());
            Assert.Single(log, m => m.Contains("Sun protection can't work until the telescope is aligned"));
            Assert.DoesNotContain(log, m => m.StartsWith("Stopped the telescope"));
        }
        finally
        {
            await context.InvokeAsync(session.ShutdownAsync);
        }
    }
}
