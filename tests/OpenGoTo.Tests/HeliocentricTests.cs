using OpenGoTo.Core.Astronomy;

namespace OpenGoTo.Tests;

public class HeliocentricTests
{
    private static readonly DateTime When = new(2026, 12, 8, 4, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Earth_IsAboutOneAuFromTheSun()
    {
        for (int day = 0; day < 365; day += 7)
            Assert.InRange(SolarSystem.EarthHeliocentric(When.AddDays(day)).Length, 0.983, 1.017);
        // In early January the Earth is closest (perihelion), in early July furthest.
        Assert.True(SolarSystem.EarthHeliocentric(new DateTime(2027, 1, 3, 0, 0, 0, DateTimeKind.Utc)).Length < 0.984);
        Assert.True(SolarSystem.EarthHeliocentric(new DateTime(2027, 7, 5, 0, 0, 0, DateTimeKind.Utc)).Length > 1.016);
    }

    [Theory]
    [InlineData(SolarSystemBody.Moon)]
    [InlineData(SolarSystemBody.Mercury)]
    [InlineData(SolarSystemBody.Venus)]
    [InlineData(SolarSystemBody.Mars)]
    [InlineData(SolarSystemBody.Jupiter)]
    [InlineData(SolarSystemBody.Saturn)]
    [InlineData(SolarSystemBody.Uranus)]
    [InlineData(SolarSystemBody.Neptune)]
    public void SeenFromTheEarth_MatchesTheSkyPosition(SolarSystemBody body)
    {
        // Planet minus Earth, turned to equatorial, is where the sky view puts it (J2000).
        var fromEarth = SolarSystem.Heliocentric(body, When) - SolarSystem.EarthHeliocentric(When);
        var eq = SkyFrames.Inverse(SkyFrames.EquatorialToEcliptic).Transform(fromEarth);
        var (lon, lat) = SkyFrames.ToSpherical(eq);
        var sky = Transforms.PrecessToJ2000(SolarSystem.Compute(body, When).EquatorialOfDate, When);
        double sepArcsec = AstroMath.AngularSeparation(lon, lat, sky.RaDeg, sky.DecDeg) * 3600;
        Assert.True(sepArcsec < 30, $"{body}: {sepArcsec:0.0}″ apart");
        Assert.Equal(SolarSystem.Compute(body, When).DistanceAu, fromEarth.Length, body == SolarSystemBody.Moon ? 6 : 4);
    }

    [Fact]
    public void Orbits_CloseOnThemselvesAndStartWhereTheBodyIs()
    {
        foreach (var body in new SolarSystemBody?[] { null, SolarSystemBody.Mercury, SolarSystemBody.Mars, SolarSystemBody.Neptune })
        {
            var orbit = SolarSystem.Orbit(body, When)!;
            Assert.Equal(181, orbit.Count);
            Assert.Equal(0, (orbit[0] - orbit[^1]).Length, 9);
            var now = body is { } b ? SolarSystem.Heliocentric(b, When) : SolarSystem.EarthHeliocentric(When);
            // The perturbations of the outer planets move them off the plain ellipse a little.
            Assert.True((orbit[0] - now).Length < 0.01 * now.Length, $"{body}: {(orbit[0] - now).Length:0.0000} AU off");
        }
        Assert.Null(SolarSystem.Orbit(SolarSystemBody.Moon, When));
        Assert.Equal(new Vec3(0, 0, 0), SolarSystem.Heliocentric(SolarSystemBody.Sun, When));
    }
}
