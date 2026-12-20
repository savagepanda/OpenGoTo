using System.Globalization;

namespace OpenGoTo.Core.Weather;

/// <summary>
/// The whole world's cloud cover from NOAA's GFS weather model (public domain), for the Earth seen from space:
/// total cloud cover on a 0.5° grid every 3 hours, from NOMADS' filter, which sends just that field (about 0.5 MB).
/// A time in the past comes from the run made just before it (3 or 6 hours ahead: as near the truth as the model
/// gets); a time to come from the latest run out, which appears about 4 hours after its hour.
/// </summary>
public static class GfsClouds
{
    public const string Attribution = "Clouds: NOAA GFS weather model";
    public const int StepHours = 3;
    public const int Width = 720, Height = 361;   // longitude 0 to 359.5° east, latitude 90° to -90°

    /// <summary>How long after its hour a run is usually out on NOMADS.</summary>
    public static readonly TimeSpan RunDelay = TimeSpan.FromHours(3.5);

    /// <summary>The times the model has, on the 3-hour steps.</summary>
    public static DateTime Step(DateTime utc, bool up = false)
    {
        long step = TimeSpan.FromHours(StepHours).Ticks, t = utc.ToUniversalTime().Ticks;
        long down = t - t % step;
        return new DateTime(up && down != t ? down + step : down, DateTimeKind.Utc);
    }

    /// <summary>A run's hour: 00, 06, 12 or 18 UTC.</summary>
    public static DateTime Run(DateTime utc)
    {
        long step = TimeSpan.FromHours(6).Ticks, t = utc.ToUniversalTime().Ticks;
        return new DateTime(t - t % step, DateTimeKind.Utc);
    }

    /// <summary>
    /// The runs to try for the time `valid` (on a 3-hour step), best first: the run before it that should be out by
    /// `now`, then older ones, in case NOMADS is late. Each with its forecast hour.
    /// </summary>
    public static IEnumerable<(DateTime Run, int Hour)> Runs(DateTime valid, DateTime now)
    {
        var latest = Run(now - RunDelay);
        var run = Run(valid - TimeSpan.FromHours(StepHours));
        if (run > latest) run = latest;
        for (int i = 0; i < 3; i++, run = run.AddHours(-6))
        {
            int hour = (int)Math.Round((valid - run).TotalHours);
            if (hour is >= 0 and <= 384 && hour % StepHours == 0) yield return (run, hour);
        }
    }

    public static Uri Url(DateTime run, int hour)
    {
        string day = run.ToString("yyyyMMdd", CultureInfo.InvariantCulture), hh = run.ToString("HH", CultureInfo.InvariantCulture);
        return new Uri(string.Create(CultureInfo.InvariantCulture,
            $"https://nomads.ncep.noaa.gov/cgi-bin/filter_gfs_0p50.pl?dir=%2Fgfs.{day}%2F{hh}%2Fatmos" +
            $"&file=gfs.t{hh}z.pgrb2full.0p50.f{hour:000}&var_TCDC=on&lev_entire_atmosphere=on"));
    }

    /// <summary>
    /// The cover at that moment (not the average over the hours before it, which the file has too) as one byte
    /// per point, 0 to 250 for 0 to 100%, Width × Height from the north pole down, each row from 0° east.
    /// </summary>
    public static byte[] Decode(ReadOnlySpan<byte> grib)
    {
        var fields = Grib2.Read(grib);
        var f = fields.FirstOrDefault(x => x.Category == 6 && x.Number == 1 && x.ProductTemplate == 0)
            ?? throw new FormatException("The file has no cloud cover.");
        if (f.Ni != Width || f.Nj != Height || f.Lat1Deg < f.Lat2Deg)
            throw new FormatException($"Unexpected grid {f.Ni}×{f.Nj}.");
        var bytes = new byte[f.Values.Length];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)Math.Clamp(Math.Round(f.Values[i] * 2.5), 0, 250);
        return bytes;
    }
}
