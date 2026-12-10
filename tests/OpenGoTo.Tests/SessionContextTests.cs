using OpenGoTo.Core.Session;

namespace OpenGoTo.Tests;

public class SessionContextTests
{
    [Fact]
    public async Task Work_for_a_disposed_session_fails_at_once()
    {
        var context = new SessionContext();
        Assert.Equal(2, await context.InvokeAsync(() => 1 + 1));
        context.Dispose();

        // A removed telescope's requests fail instead of waiting forever.
        var task = context.InvokeAsync(() => 42);
        Assert.True(task.IsCompleted);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => task);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => context.InvokeAsync(() => Task.FromResult(1)));

        // Posts from timers and awaits are dropped quietly: throwing there would bring the process down.
        context.Post(_ => { }, null);
        Assert.False(context.TryPost(_ => { }, null));
    }

    [Fact]
    public async Task Session_keeps_the_selected_objects_details_up_to_date()
    {
        using var context = new SessionContext();
        var settings = new AppSettings
        {
            ReadOnly = true, FolderPath = Path.Combine(Path.GetTempPath(), "opengoto-tests"),
            WeatherEnabled = false, SatellitesEnabled = false, AircraftEnabled = false, MapTilesEnabled = false, LocationConfirmed = true,
        };
        var session = await context.InvokeAsync(() => new TelescopeSession(settings, new FixedAnswerPrompt(true)));
        try
        {
            await context.InvokeAsync(() =>
            {
                Assert.Equal(TimeSpan.FromMinutes(1), session.PositionsRefreshInterval);
                session.SelectObject(session.Catalog.Find("M 31")!);
                session.PositionsRefreshInterval = TimeSpan.FromMilliseconds(100);
                Assert.Contains("Altitude", session.SelectedDetails);
                session.SelectedDetails = "out of date"; // as it would be an hour after picking it
                return true;
            });

            var until = DateTime.UtcNow.AddSeconds(5);
            while (await context.InvokeAsync(() => session.SelectedDetails) == "out of date" && DateTime.UtcNow < until) await Task.Delay(50);
            Assert.Contains("Altitude", await context.InvokeAsync(() => session.SelectedDetails));
        }
        finally
        {
            await context.InvokeAsync(session.ShutdownAsync);
        }
    }
}
