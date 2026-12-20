using System.Globalization;
using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Catalog;
using OpenGoTo.Core.DarkSky;
using OpenGoTo.Core.Map;
using OpenGoTo.Core.Session;
using OpenGoTo.Core.Weather;

namespace OpenGoTo.Server;

/// <summary>
/// What the browser's sky view draws. The catalogue and constellation figures come once (positions
/// precessed to today); the browser turns them to the observer's sky itself for any time on the slider.
/// The Sun, Moon and planets move, so the browser asks for them at the time shown.
/// </summary>
public static class SkyData
{
    public static void Map(RouteGroupBuilder desk)
    {
        desk.MapGet("/sky/catalog", (HttpContext c, CancellationToken _) =>
        {
            c.Response.Headers.CacheControl = "private, max-age=3600";
            return Results.Ok(Catalog(DeskApi.Of(c).Session.Catalog));
        });
        desk.MapGet("/sky/bodies", (HttpContext c, string? utc) =>
        {
            var rig = DeskApi.Of(c);
            var when = DateTime.TryParse(utc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
                ? t : DateTime.UtcNow;
            return rig.Context.InvokeAsync(() => Bodies(rig.Session.Site, when));
        });
        desk.MapGet("/sky/visibility", async (HttpContext c, string? utc) =>
        {
            var rig = DeskApi.Of(c);
            var when = DateTime.TryParse(utc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
                ? t : DateTime.UtcNow;
            var s = rig.Session;
            var (site, sky, apertureMm) = await rig.Context.InvokeAsync(() => (s.Site, s.SkyNow(when), s.ApertureMm));
            return Results.Ok(await Task.Run(() => Ratings(s.Catalog, site, when, sky, apertureMm)));
        });
        desk.MapGet("/sky/coastlines", (HttpContext c) =>
        {
            c.Response.Headers.CacheControl = "private, max-age=86400";
            return Results.Ok(new { lines = Coastlines.All });
        });
        desk.MapGet("/sky/system", (HttpContext _, string? utc) =>
        {
            var when = DateTime.TryParse(utc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
                ? t : DateTime.UtcNow;
            return Results.Ok(SolarSystemView(when));
        });
        desk.MapGet("/sky/weather", (HttpContext c, CancellationToken _) =>
        {
            var rig = DeskApi.Of(c);
            return rig.Context.InvokeAsync(() => Weather(rig.Session.Weather));
        });
        // The world's cloud cover at a time (on its 3-hour step), for the Earth seen from space: one byte per point
        // (GfsClouds.Decode), with the step and the model run it comes from in headers. Downloads only while
        // weather downloads are on.
        desk.MapGet("/sky/clouds", async (HttpContext c, string? utc, CancellationToken ct) =>
        {
            var rig = DeskApi.Of(c);
            if (!DateTime.TryParse(utc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var when)
                || Math.Abs((when - DateTime.UtcNow).TotalDays) > 2)
                return Results.NotFound();
            bool download = await rig.Context.InvokeAsync(() => rig.Session.WeatherEnabled);
            var frame = await CloudStore.Shared.GetAsync(when, download, ct);
            if (frame is null) return Results.NotFound();
            c.Response.Headers.CacheControl = "private, max-age=600";
            c.Response.Headers["X-Valid"] = frame.ValidUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            c.Response.Headers["X-Run"] = frame.RunUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            c.Response.Headers["X-Grid"] = $"{GfsClouds.Width}x{GfsClouds.Height}";
            return Results.Bytes(frame.Cover, "application/octet-stream");
        });
    }

    private static object? _catalog;
    private static readonly Lock Gate = new();

    /// <summary>
    /// Fixed objects as rows [id, name, kind, raHours, decDeg, mag, messier, starName, distLy, bv, sizeArcmin], RA/Dec of
    /// date, rounded to ~1″, with [minorArcmin, posAngleDeg] after them for the objects whose shape is known; and the
    /// constellation figures as flat [ra, dec, ra, dec, ...] lines.
    /// </summary>
    private static object Catalog(ObjectCatalog catalog)
    {
        lock (Gate)
        {
            if (_catalog is not null) return _catalog;
            var now = DateTime.UtcNow;
            var rows = new List<object?[]>();
            foreach (var o in catalog.Objects.OfType<FixedObject>())
            {
                bool isStar = o.Kind is ObjectKind.Star or ObjectKind.DoubleStar;
                string? messier = o.Aliases.FirstOrDefault(a => a.StartsWith("M ", StringComparison.Ordinal));
                string? starName = isStar && o.Name != o.Id && !o.Name.StartsWith("HR", StringComparison.Ordinal) ? o.Name : null;
                var eq = Transforms.PrecessFromJ2000(o.J2000, now);
                object?[] row = [o.Id, o.Name, o.Kind.ToString(), Math.Round(eq.RaHours, 6), Math.Round(eq.DecDeg, 5),
                    o.Magnitude is { } m ? Math.Round(m, 2) : null, messier, starName,
                    o.DistanceLy is { } d ? Math.Round(d, d < 100 ? 2 : 0) : null, o.ColorIndex, o.SizeArcmin];
                rows.Add(o.MinorArcmin is null && o.PositionAngleDeg is null ? row : [.. row, o.MinorArcmin, o.PositionAngleDeg]);
            }
            var lines = Constellations.All.SelectMany(f => f.Lines).Select(strip => strip.SelectMany(p =>
            {
                var eq = Transforms.PrecessFromJ2000(p, now);
                return new[] { Math.Round(eq.RaHours, 5), Math.Round(eq.DecDeg, 4) };
            }).ToArray()).ToList();
            var labels = Constellations.All.SelectMany(f => f.Labels).Select(l =>
            {
                var eq = Transforms.PrecessFromJ2000(l.Position, now);
                return new object[] { l.Name.ToUpperInvariant(), Math.Round(eq.RaHours, 4), Math.Round(eq.DecDeg, 3) };
            }).ToList();
            return _catalog = new { epochUtc = now, objects = rows, constellations = new { lines, labels } };
        }
    }

    /// <summary>
    /// The deep-sky objects up at <paramref name="utc"/> (or just below the horizon) by how well they will show:
    /// the ids rated Easy, Good and Challenging. Anything else is out of reach under this sky, or not rated.
    /// </summary>
    private static object Ratings(ObjectCatalog catalog, ObserverLocation site, DateTime utc, SkyConditions sky, double apertureMm)
    {
        var rated = TonightPlanner.RateDeepSky(catalog, site, utc, sky, apertureMm).ToList();
        List<string> Ids(Visibility level) => rated.Where(r => r.Rating.Level == level).Select(r => r.Object.Id).ToList();
        return new { utc, easy = Ids(Visibility.Easy), good = Ids(Visibility.Good), challenging = Ids(Visibility.Challenging) };
    }

    private static object Bodies(ObserverLocation site, DateTime utc) => new
    {
        utc,
        bodies = Enum.GetValues<SolarSystemBody>().Select(b =>
        {
            var p = SolarSystem.Compute(b, utc, site);
            var obj = new SolarSystemObject(b);
            return new
            {
                id = obj.Id,
                name = obj.Name,
                body = b.ToString(),
                ra = Math.Round(p.EquatorialOfDate.RaHours, 6),
                dec = Math.Round(p.EquatorialOfDate.DecDeg, 5),
                mag = Math.Round(p.Magnitude, 2),
                illum = Math.Round(p.IlluminatedFraction, 4),
                // The globe's apparent diameter (arc seconds), so the sky can draw it at its true size close in.
                diam = p.DistanceAu > 0 ? Math.Round(2 * Math.Atan(SolarSystem.EquatorialDiameterKm(b) / 2 / (p.DistanceAu * 149_597_870.7)) * 180 / Math.PI * 3600, 2) : 0,
            };
        }).ToList(),
    };

    /// <summary>
    /// The solar system for the zoomed-out view, in J2000 ecliptic coordinates (AU, x towards the March
    /// equinox, z towards the north ecliptic pole): each body seen from the Sun, the Moon seen from the
    /// Earth, and each orbit (the Earth's too) as flat x, y, z triples starting where the body is.
    /// </summary>
    private static object SolarSystemView(DateTime utc)
    {
        static double[] Xyz(Vec3 v, int digits) => [Math.Round(v.X, digits), Math.Round(v.Y, digits), Math.Round(v.Z, digits)];
        static double[] Flat(IReadOnlyList<Vec3> points) => points.SelectMany(p => Xyz(p, 5)).ToArray();
        var planets = Enum.GetValues<SolarSystemBody>().Where(b => b is not (SolarSystemBody.Sun or SolarSystemBody.Moon)).ToList();
        var orbits = planets.ToDictionary(b => b.ToString(), b => Flat(SolarSystem.Orbit(b, utc)!));
        orbits["Earth"] = Flat(SolarSystem.Orbit(null, utc)!);
        return new
        {
            utc,
            earth = Xyz(SolarSystem.EarthHeliocentric(utc), 7),
            moon = Xyz(SolarSystem.MoonGeocentricJ2000(utc), 8),
            bodies = Enum.GetValues<SolarSystemBody>().Select(b => new
            {
                body = b.ToString(),
                name = new SolarSystemObject(b).Name,
                xyz = Xyz(SolarSystem.Heliocentric(b, utc), 7),
                radiusKm = SolarSystem.EquatorialDiameterKm(b) / 2,
            }).ToList(),
            orbits,
        };
    }

    /// <summary>The hourly forecast, with how far the wind has carried the clouds by each hour (for their drift).</summary>
    private static object? Weather(WeatherForecast? f) => f is null ? null : new
    {
        hours = f.Hours.Select(h =>
        {
            var drift = f.DriftKm(h.TimeUtc);
            return new
            {
                t = h.TimeUtc,
                cover = h.CloudCoverPct, low = h.CloudLowPct, mid = h.CloudMidPct, high = h.CloudHighPct,
                visibility = h.VisibilityM, humidity = h.HumidityPct,
                precipProb = h.PrecipitationProbabilityPct, precipMm = h.PrecipitationMm,
                windKmh = h.WindSpeedKmh, windDir = h.WindDirectionDeg,
                foggy = h.IsFoggy, precipitating = h.IsPrecipitating, kind = h.PrecipitationKind.ToString(),
                line = WeatherFormat.SkyLine(h),
                driftE = Math.Round(drift.East, 3), driftN = Math.Round(drift.North, 3),
            };
        }).ToList(),
    };
}
