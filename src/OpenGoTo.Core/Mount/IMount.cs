using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Tracking;

namespace OpenGoTo.Core.Mount;

public enum MountAxis { Azimuth, Altitude }

public sealed record MountStatus(
    /// Where the telescope is pointing, equinox of date.
    EquatorialCoordinates Position,
    HorizontalCoordinates Horizontal,
    bool IsSlewing,
    bool IsTracking,
    bool IsAligned,
    /// Human-readable alignment state, e.g. "Aligned by hand controller" or "2-star model, RMS 4.1'".
    string AlignmentInfo,
    /// How fast the arrow buttons are moving the telescope across the sky, when the mount knows; null otherwise.
    HorizontalRate? Rate = null,
    /// The mount's own battery (the Evolution's built-in one), when it has one; null otherwise.
    MountBattery? Battery = null);

/// <summary>Speed across the sky, degrees per second (azimuth: increasing eastwards).</summary>
public sealed record HorizontalRate(double AltDegPerSec, double AzDegPerSec);

public enum BatteryLevel { Low, Medium, High, Unknown }

/// <summary>
/// The Evolution's built-in battery as its power controller reports it: the voltage, a coarse level
/// and whether it is charging. The controller gives no percentage; <see cref="Percent"/> estimates one
/// from the voltage.
/// </summary>
public sealed record MountBattery(double Volts, BatteryLevel Level, bool Charging)
{
    // A 3-cell lithium iron phosphate pack (9.6 V nominal): its voltage at rest for 100%, 90%, ... 0%.
    // The curve is flat in the middle, so the estimate is rough there, and lower while the motors draw current.
    private static readonly double[] VoltsAtTenths = [10.20, 10.05, 9.96, 9.90, 9.81, 9.78, 9.75, 9.66, 9.60, 9.00, 7.50];

    /// <summary>
    /// The charge left estimated from the voltage (0-100), or null when the voltage says nothing about
    /// it: while charging (the charger holds it up), or when it isn't that kind of pack.
    /// </summary>
    public int? Percent
    {
        get
        {
            if (Charging || Volts < 6 || Volts > 11.5) return null;
            if (Volts >= VoltsAtTenths[0]) return 100;
            for (int i = 1; i < VoltsAtTenths.Length; i++)
            {
                if (Volts < VoltsAtTenths[i]) continue;
                double hi = VoltsAtTenths[i - 1], lo = VoltsAtTenths[i];
                double tenths = 10 - i + (Volts - lo) / (hi - lo);
                return (int)Math.Round(tenths * 10);
            }
            return 0;
        }
    }

    /// <summary>
    /// Decodes the reply to <see cref="AuxCommand.BatteryGetVoltage"/>: charging (0/1), level
    /// (0 low, 1 medium, 2 high), then the voltage in microvolts (32-bit, most significant byte first).
    /// </summary>
    public static MountBattery? FromAux(byte[] data)
    {
        if (data.Length < 6) return null;
        uint microvolts = (uint)(data[2] << 24 | data[3] << 16 | data[4] << 8 | data[5]);
        var level = data[1] switch { 0 => BatteryLevel.Low, 1 => BatteryLevel.Medium, 2 => BatteryLevel.High, _ => BatteryLevel.Unknown };
        return new MountBattery(microvolts / 1e6, level, data[0] != 0);
    }

    /// <summary>The reply <see cref="FromAux"/> decodes (for the simulator).</summary>
    public byte[] ToAux()
    {
        uint microvolts = (uint)Math.Round(Volts * 1e6);
        byte level = Level switch { BatteryLevel.Low => 0, BatteryLevel.Medium => 1, BatteryLevel.High => 2, _ => 3 };
        return [Charging ? (byte)1 : (byte)0, level, (byte)(microvolts >> 24), (byte)(microvolts >> 16), (byte)(microvolts >> 8), (byte)microvolts];
    }

    /// <summary>"72%", or the level when there is no estimate ("Charging", "High").</summary>
    public string Text => Charging ? "Charging" : Percent is { } p ? $"{p}%" : Level == BatteryLevel.Unknown ? $"{Volts:0.00} V" : Level.ToString();

    /// <summary>A line with everything known, for a tooltip.</summary>
    public string Details
    {
        get
        {
            string level = Level == BatteryLevel.Unknown ? "" : $"; the mount rates it {Level.ToString().ToLowerInvariant()}";
            string estimate = Percent is null ? "" : " The percentage is estimated from the voltage, so it is rough, and reads lower while the motors are running.";
            return $"Mount battery: {Volts:0.00} V{level}{(Charging ? ", charging" : "")}.{estimate}";
        }
    }
}

/// <summary>
/// A GoTo or follow was given up before the telescope set off, because Stop or a newer command came while
/// it was getting ready. Nothing went wrong: the newer command has the telescope.
/// </summary>
public sealed class MotionOvertakenException(string message) : OperationCanceledException(message);

/// <summary>
/// A telescope mount. Coordinates passed in and out are apparent coordinates referred to the
/// equinox of date ("JNow"), which is what the Celestron hand controller uses.
/// </summary>
public interface IMount : IAsyncDisposable
{
    /// <summary>E.g. "NexStar+ HC v5.35 via COM3".</summary>
    string Description { get; }

    bool IsConnected { get; }

    /// <summary>The mount turns on RA/Dec axes rather than azimuth/altitude (known once connected).</summary>
    bool IsEquatorial => false;

    /// <summary>Raised from a background thread when the connection drops unexpectedly.</summary>
    event EventHandler<Exception>? ConnectionLost;

    Task ConnectAsync(CancellationToken ct);
    Task<MountStatus> GetStatusAsync(CancellationToken ct);
    Task GotoAsync(EquatorialCoordinates target, CancellationToken ct);

    /// <summary>Tells the mount it is now centred on <paramref name="actual"/> (alignment / pointing correction).</summary>
    Task SyncAsync(EquatorialCoordinates actual, CancellationToken ct);

    /// <summary>Starts moving an axis at a fixed rate (-9..9, sign = direction, 0 = stop).</summary>
    Task MoveAxisAsync(MountAxis axis, int rate, CancellationToken ct);

    /// <summary>Stops all motion, including a GoTo in progress.</summary>
    Task AbortAsync(CancellationToken ct);

    Task SetTrackingAsync(bool enabled, CancellationToken ct);

    /// <summary>
    /// Removes alignment / sync points kept by this app and stops the telescope, which no longer knows where it
    /// points (no effect on hand-controller alignment, or the motion of a mount that keeps its own).
    /// </summary>
    Task ClearAlignmentAsync(CancellationToken ct);

    /// <summary>Why this connection can't follow satellites and aircraft, or null if it can.</summary>
    string? FollowUnsupportedReason =>
        "Following satellites and aircraft needs the Evolution WiFi or AUX connection, which drives the motors directly.";

    /// <summary>What the telescope is following, while it is (also after it ended, until the next command).</summary>
    TargetFollower? Follower => null;

    /// <summary>
    /// Starts following something moving fast (a satellite or an aircraft): stops any GoTo and
    /// tracking and drives the axes itself. GoTo, the arrow buttons, Stop, Align and tracking all stop it.
    /// </summary>
    Task StartFollowingAsync(IMovingTarget target, FollowLimits limits) =>
        throw new InvalidOperationException(FollowUnsupportedReason);

    /// <summary>Stops following (if it is) and goes back to tracking the sky where the telescope points.</summary>
    Task StopFollowingAsync() => Task.CompletedTask;
}
