using System.Collections.Concurrent;
using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Tracking;

namespace OpenGoTo.Core.Mount;

/// <summary>
/// Drives the Evolution's motor controllers directly over the AUX bus: through the built-in
/// WiFi (TCP, 1.2.3.4:2000 in direct-connect mode) or a serial AUX/PC port (19200 baud).
/// <para>
/// On the AUX bus the motors only know their own shaft angles, so this class keeps its own
/// pointing model (<see cref="AlignmentModel"/>) built from Sync points, and does alt-az
/// tracking itself by continuously updating the motor guide rates.
/// </para>
/// </summary>
public sealed class AuxMount : IMount
{
    public const string DefaultWifiHost = "1.2.3.4";
    public const int DefaultWifiPort = 2000;
    public const int DefaultSerialBaudRate = 19200;

    private const double DegPerStep = 360.0 / AuxPacket.StepsPerRevolution;
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromMilliseconds(1500);
    private const double TrackingLeadSeconds = 2.0;
    /// <summary>Fastest guide rate sent: the 24-bit rate (1/1024″/s) tops out at 4.55°/s.</summary>
    private const double MaxGuideRateDegPerSec = 4.4;
    private const double MaxTrackRateArcsecPerSec = MaxGuideRateDegPerSec * 3600;
    /// <summary>How often the arrow buttons and following are checked against the altitude limits.</summary>
    private static readonly TimeSpan LimitCheckInterval = TimeSpan.FromMilliseconds(250);
    /// <summary>An arrow move stops where it would be this far ahead, so it halts before the limit, not after.</summary>
    private const double LimitLookAheadSeconds = 0.5;
    /// <summary>How far past its altitude limits following may overshoot before it is stopped.</summary>
    private const double FollowLimitMarginDeg = 2;

    private readonly ITransport _transport;
    private readonly Func<ObserverLocation> _site;
    private readonly Func<DateTime> _clock;
    /// <summary>A position read this recently, with nothing moving the telescope, is good enough to check an arrow move against the limits.</summary>
    private static readonly TimeSpan RecentAnglesMaxAge = TimeSpan.FromSeconds(1);

    private readonly PriorityGate _requestGate = new();
    private readonly AuxPacketParser _parser = new();
    private readonly ConcurrentDictionary<(byte Device, byte Command), TaskCompletionSource<AuxPacket>> _pending = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly int[] _axisRates = new int[2];
    private readonly int[] _lastGuideRate = [int.MinValue, int.MinValue];
    // Each arrow move or stop of an axis gets a new number, so a start that is still on its way when a
    // stop comes in can tell it was overtaken and doesn't set the motor going after the stop.
    private readonly Lock _moveSync = new();
    private readonly int[] _moveGeneration = new int[2];
    // The same for the telescope as a whole: every GoTo, follow, arrow start, Stop and cleared alignment
    // takes a number, and a GoTo or follow still getting ready gives up when a newer one has been taken.
    private int _motionTicket;
    private volatile AnglesReading? _lastAngles;
    private ByteInbox? _inbox;
    private Task? _trackingLoop;
    private Task? _limitLoop;
    private CancellationTokenSource? _gotoCts;
    private Task _gotoTask = Task.CompletedTask;
    private volatile bool _trackingEnabled = true;
    // Boxed so that reads/writes from the tracking thread are atomic.
    private volatile TrackTarget? _track;
    private string _versions = "";
    private TargetFollower? _follower;
    private volatile bool _following;
    /// <summary>The battery controller answered when connecting (only the Evolution has one).</summary>
    private bool _hasBattery;
    private volatile MountBattery? _battery;
    private long _batteryReadTick;
    /// <summary>The battery changes slowly: it is read this often, between position readings.</summary>
    private static readonly TimeSpan BatteryReadInterval = TimeSpan.FromSeconds(30);
    /// <summary>Short and asked once, so a mount without a battery controller holds up the bus only briefly.</summary>
    private static readonly TimeSpan BatteryReplyTimeout = TimeSpan.FromMilliseconds(600);

    public AuxMount(ITransport transport, Func<ObserverLocation> site, Func<DateTime>? clock = null)
    {
        _transport = transport;
        _site = site;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    public AlignmentModel Alignment { get; } = new();

    /// <summary>Lowest altitude a GoTo may aim at.</summary>
    public double MinGotoAltitudeDeg { get; set; } = 0;

    /// <summary>Highest altitude a GoTo may aim at.</summary>
    public double MaxGotoAltitudeDeg { get; set; } = 90;

    /// <summary>
    /// Stop the arrow buttons, tracking and following at the GoTo altitude limits (once aligned, when
    /// the telescope knows where it points). Off, only GoTo keeps to them.
    /// </summary>
    public bool StopAtAltitudeLimits { get; set; } = true;

    /// <summary>Refuse an alignment point that makes the model implausible (<see cref="AlignmentModel.Implausibility"/>).</summary>
    public bool CheckAlignment { get; set; } = true;

    /// <summary>Raised (from a background thread) with progress and errors of background GoTo/tracking work.</summary>
    public event EventHandler<string>? Log;

    public string Description => $"Evolution motors (AUX) via {_transport.Description} {_versions}".TrimEnd();
    public bool IsConnected { get; private set; }
    public bool IsGotoInProgress => !_gotoTask.IsCompleted;
    public event EventHandler<Exception>? ConnectionLost;

    public async Task ConnectAsync(CancellationToken ct)
    {
        await _transport.OpenAsync(ct).ConfigureAwait(false);
        _inbox = new ByteInbox(_transport);
        _inbox.BytesReceived += OnBytes;
        _inbox.Closed += ex => { IsConnected = false; ConnectionLost?.Invoke(this, ex); };
        _inbox.Start();

        try
        {
            var azm = await RequestAsync(AuxDevice.AzmMotor, AuxCommand.GetVersion, [], ct).ConfigureAwait(false);
            var alt = await RequestAsync(AuxDevice.AltMotor, AuxCommand.GetVersion, [], ct).ConfigureAwait(false);
            _versions = $"(AZM v{FormatVersion(azm.Data)}, ALT v{FormatVersion(alt.Data)})";
        }
        catch (TimeoutException)
        {
            throw new IOException("Connected, but the motor controllers did not answer. Make sure the mount is switched on " +
                                  "and nothing else (e.g. the SkyPortal app) is connected to it.");
        }

        _hasBattery = await ReadBatteryAsync(ct).ConfigureAwait(false);

        IsConnected = true;
        _trackingLoop = Task.Run(() => TrackingLoopAsync(_lifetime.Token));
        _limitLoop = Task.Run(() => LimitLoopAsync(_lifetime.Token));
    }

    private static string FormatVersion(byte[] d) => d.Length >= 2 ? $"{d[0]}.{d[1]:00}" : "?";

    public async Task<MountStatus> GetStatusAsync(CancellationToken ct)
    {
        var (motorAz, motorAlt) = await GetMotorAnglesAsync(ct).ConfigureAwait(false);
        var utc = _clock();
        var apparent = Alignment.MotorToSky(motorAz, motorAlt);
        var hz = RemoveRefraction(apparent);
        var eq = Transforms.ToEquatorial(hz, _site(), utc);
        bool slewing = IsGotoInProgress || _axisRates[0] != 0 || _axisRates[1] != 0;
        bool tracking = _trackingEnabled && _track is not null && !slewing;
        long lastRead = Interlocked.Read(ref _batteryReadTick), now = Environment.TickCount64;
        // Claimed first, so two status readings at once don't both ask.
        if (_hasBattery && now - lastRead >= BatteryReadInterval.TotalMilliseconds
            && Interlocked.CompareExchange(ref _batteryReadTick, now, lastRead) == lastRead)
            await ReadBatteryAsync(ct).ConfigureAwait(false);
        return new MountStatus(eq, hz, slewing, tracking, Alignment.IsAligned, Alignment.Describe(), ArrowRate(motorAz, motorAlt, hz), _battery);
    }

    /// <summary>
    /// Asks the battery controller for its state, once. Returns whether it answered; when it doesn't,
    /// the last reading stays (a missed reply now and then is no reason to hide the battery).
    /// </summary>
    private async Task<bool> ReadBatteryAsync(CancellationToken ct)
    {
        Interlocked.Exchange(ref _batteryReadTick, Environment.TickCount64);
        try
        {
            var reply = await RequestCoreAsync(AuxDevice.Battery, AuxCommand.BatteryGetVoltage, [], false, null, ct,
                attempts: 1, timeout: BatteryReplyTimeout).ConfigureAwait(false);
            if (MountBattery.FromAux(reply!.Data) is not { } battery) return false;
            _battery = battery;
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    /// <summary>
    /// How fast an arrow-button move is carrying the telescope across the sky from here (the motors'
    /// speeds through the pointing model), so a display can move it smoothly between readings. Null when
    /// no arrow move is running.
    /// </summary>
    private HorizontalRate? ArrowRate(double motorAz, double motorAlt, HorizontalCoordinates hz)
    {
        int azRate = _axisRates[0], altRate = _axisRates[1];
        if (IsGotoInProgress || (azRate == 0 && altRate == 0)) return null;
        const double dt = 0.5;
        double azSpeed = Math.Sign(azRate) * AscomMount.SpeedDegPerSec[Math.Abs(azRate)];
        double altSpeed = Math.Sign(altRate) * AscomMount.SpeedDegPerSec[Math.Abs(altRate)];
        var ahead = RemoveRefraction(Alignment.MotorToSky(motorAz + azSpeed * dt, motorAlt + altSpeed * dt));
        return new HorizontalRate((ahead.AltDeg - hz.AltDeg) / dt, AstroMath.Normalize180(ahead.AzDeg - hz.AzDeg) / dt);
    }

    public async Task GotoAsync(EquatorialCoordinates target, CancellationToken ct)
    {
        if (!Alignment.IsAligned)
            throw new InvalidOperationException("Sync on at least one star before using GoTo in WiFi/AUX mode " +
                                                "(slew to a bright star with the arrow buttons, centre it, select it and press Align on selected).");
        var hz = Transforms.ToHorizontal(target, _site(), _clock());
        if (GotoAltitudeLimits.Problem(hz.AltDeg, MinGotoAltitudeDeg, MaxGotoAltitudeDeg) is { } problem)
            throw new InvalidOperationException($"Target is {problem} (altitude {hz.AltDeg:0.0}°).");

        await StartSlewAsync(TakeMotionTicket(), token => RunGotoAsync(target, token), ct).ConfigureAwait(false);
    }

    /// <summary>Stops whatever the telescope is doing and sets a slew going in the background, unless a command newer than <paramref name="ticket"/> has come.</summary>
    private async Task StartSlewAsync(int ticket, Func<CancellationToken, Task> run, CancellationToken ct)
    {
        await StopFollowingAsync().ConfigureAwait(false);
        await StopGotoAsync().ConfigureAwait(false);
        await StopMotionAsync(ct, ticket).ConfigureAwait(false);
        lock (_moveSync)
        {
            // Looked at and started in one step: a Stop either got its number first, or finds this slew to cancel.
            ThrowIfOvertaken(ticket);
            _track = null;
            _gotoCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            var token = _gotoCts.Token;
            _gotoTask = Task.Run(() => run(token), CancellationToken.None);
        }
    }

    private int TakeMotionTicket()
    {
        lock (_moveSync) return ++_motionTicket;
    }

    /// <summary>Throws if a newer command has taken over since <paramref name="ticket"/>. Call with <see cref="_moveSync"/> held.</summary>
    private void ThrowIfOvertaken(int ticket)
    {
        if (_motionTicket != ticket)
            throw new MotionOvertakenException("Cancelled before the telescope set off: Stop or another command came first.");
    }

    private async Task RunGotoAsync(EquatorialCoordinates target, CancellationToken ct)
    {
        try
        {
            // Fast slew to where the target will be, then a slow approach to where it is now.
            foreach (bool fast in new[] { true, false })
            {
                var (azSteps, altSteps) = TargetSteps(target);
                await GotoStepsAsync(fast ? AuxCommand.GotoFast : AuxCommand.GotoSlow, azSteps, altSteps, ct).ConfigureAwait(false);
                await WaitForSlewDoneAsync(TimeSpan.FromMinutes(fast ? 4 : 1), ct).ConfigureAwait(false);
            }
            _lastGuideRate[0] = _lastGuideRate[1] = int.MinValue;
            _track = new TrackTarget(target);
            Log?.Invoke(this, "GoTo complete.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log?.Invoke(this, $"GoTo failed: {ex.Message}");
            try { await StopMotionAsync(CancellationToken.None).ConfigureAwait(false); } catch (Exception) { }
        }
    }

    /// <summary>The lowest the tube may be turned to by <see cref="MoveByAsync"/>: something on the ground seen from above is a little below level.</summary>
    public const double MoveByMinAltDeg = -10;

    /// <summary>
    /// Turns the telescope <paramref name="upDeg"/> up and <paramref name="rightDeg"/> to the right (across the view,
    /// towards larger azimuth) from where it points, by the motors' own angles, so it needs no alignment: before one,
    /// the motors' angles are all there is. A degree across is more azimuth the higher the tube points, and the motor
    /// altitude stands for the tube's (it is, near enough, if the mount started level). The telescope then holds still:
    /// without an alignment it can't track the sky.
    /// </summary>
    public async Task MoveByAsync(double upDeg, double rightDeg, CancellationToken ct)
    {
        int ticket = TakeMotionTicket();
        var (motorAz, motorAlt) = await GetMotorAnglesAsync(ct).ConfigureAwait(false);
        double alt = motorAlt + upDeg;
        if (upDeg > 0 && alt > MaxGotoAltitudeDeg)
            throw new InvalidOperationException($"That is above the GoTo limit of {MaxGotoAltitudeDeg:0}° (too close to overhead).");
        if (upDeg < 0 && alt < MoveByMinAltDeg)
            throw new InvalidOperationException($"That is more than {-MoveByMinAltDeg:0}° below level: too low to point the telescope at.");
        double cosAlt = Math.Max(Math.Cos(motorAlt * Math.PI / 180), 0.05);
        double az = motorAz + Alignment.AzimuthSign * rightDeg / cosAlt;

        await StartSlewAsync(ticket, token => RunMoveAsync(DegreesToSteps(az), DegreesToSteps(alt), token), ct).ConfigureAwait(false);
    }

    private async Task RunMoveAsync(int azSteps, int altSteps, CancellationToken ct)
    {
        try
        {
            // Fast there, then a slow approach to settle exactly.
            foreach (byte command in new[] { AuxCommand.GotoFast, AuxCommand.GotoSlow })
            {
                await GotoStepsAsync(command, azSteps, altSteps, ct).ConfigureAwait(false);
                await WaitForSlewDoneAsync(TimeSpan.FromMinutes(1), ct).ConfigureAwait(false);
            }
            _lastGuideRate[0] = _lastGuideRate[1] = int.MinValue;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log?.Invoke(this, $"The move failed: {ex.Message}");
            try { await StopMotionAsync(CancellationToken.None).ConfigureAwait(false); } catch (Exception) { }
        }
    }

    private (int az, int alt) TargetSteps(EquatorialCoordinates target)
    {
        var hz = Transforms.ToHorizontal(target, _site(), _clock());
        var (motorAz, motorAlt) = Alignment.SkyToMotor(AddRefraction(hz));
        return (DegreesToSteps(motorAz), DegreesToSteps(motorAlt));
    }

    private async Task WaitForSlewDoneAsync(TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            await Task.Delay(400, ct).ConfigureAwait(false);
            var az = await RequestAsync(AuxDevice.AzmMotor, AuxCommand.SlewDone, [], ct).ConfigureAwait(false);
            var alt = await RequestAsync(AuxDevice.AltMotor, AuxCommand.SlewDone, [], ct).ConfigureAwait(false);
            if (IsDone(az) && IsDone(alt)) return;
            if (DateTime.UtcNow > deadline) throw new TimeoutException("The slew did not finish in time.");
        }

        static bool IsDone(AuxPacket p) => p.Data.Length > 0 && p.Data[0] != 0;
    }

    public async Task SyncAsync(EquatorialCoordinates actual, CancellationToken ct)
    {
        await StopFollowingAsync().ConfigureAwait(false);
        var (motorAz, motorAlt) = await GetMotorAnglesAsync(ct).ConfigureAwait(false);
        var hz = Transforms.ToHorizontal(actual, _site(), _clock());
        var apparent = AddRefraction(hz);
        if (AddAlignmentPoint(new AlignmentModel.Point(motorAz, motorAlt, apparent.AzDeg, apparent.AltDeg, "")) is { } why)
        {
            throw new InvalidOperationException(
                $"Not aligned: {why}. That object is probably not the one centred in the eyepiece, or an earlier alignment " +
                "was on the wrong star. Check which star is centred, or clear the alignment and start again. " +
                "(This check can be turned off under Safety in Settings.)");
        }
        _lastGuideRate[0] = _lastGuideRate[1] = int.MinValue;
        _track = new TrackTarget(actual);
        Log?.Invoke(this, $"Synced. {Alignment.Describe()}");
    }

    /// <summary>
    /// Adds a sync point, or with <see cref="CheckAlignment"/> refuses one that makes the model implausible
    /// (returning why). Refused, it is never in the model: the tracking and limit loops, which read it on
    /// their own threads, can't point the telescope with it even for a moment.
    /// </summary>
    private string? AddAlignmentPoint(AlignmentModel.Point point)
    {
        if (CheckAlignment) return Alignment.AddPointIfPlausible(point);
        Alignment.AddPoint(point);
        return null;
    }

    /// <summary>
    /// Syncs on something on the ground centred in the eyepiece, seen in direction <paramref name="apparent"/>
    /// (as it appears: no starlight refraction is added). The telescope then stays still instead of
    /// tracking the sky, which would carry it off the landmark.
    /// </summary>
    public async Task SyncOnLandmarkAsync(HorizontalCoordinates apparent, string label, CancellationToken ct)
    {
        await StopFollowingAsync().ConfigureAwait(false);
        var (motorAz, motorAlt) = await GetMotorAnglesAsync(ct).ConfigureAwait(false);
        if (AddAlignmentPoint(new AlignmentModel.Point(motorAz, motorAlt, apparent.AzDeg, apparent.AltDeg, label, IsLandmark: true)) is { } why)
        {
            throw new InvalidOperationException(
                $"Not aligned: {why}. That landmark is probably not the one centred in the eyepiece, its position on the map is off, " +
                "or an earlier alignment was on the wrong object. Check which one is centred, or clear the alignment and start again. " +
                "(This check can be turned off under Safety in Settings.)");
        }
        _lastGuideRate[0] = _lastGuideRate[1] = int.MinValue;
        _track = null;
        await SetGuideRateAsync(AuxDevice.AzmMotor, 0, ct).ConfigureAwait(false);
        await SetGuideRateAsync(AuxDevice.AltMotor, 0, ct).ConfigureAwait(false);
        Log?.Invoke(this, $"Synced on {label}. {Alignment.Describe()}");
    }

    /// <summary>
    /// The lowest saved landmark's altitude, or +infinity. The arrow buttons may take the telescope down
    /// to just below it, though it is below the lowest GoTo altitude, so a landmark low on the horizon can
    /// still be centred once aligned.
    /// </summary>
    public double LowestLandmarkAltDeg { get; set; } = double.PositiveInfinity;

    private double ArrowMinAltitudeDeg => Math.Min(MinGotoAltitudeDeg, LowestLandmarkAltDeg - 1);

    /// <summary>
    /// Starts (rate ±1..9) or stops (0) an axis for the arrow buttons. Each call overtakes the ones before
    /// it for that axis: starting takes several requests, and on a slow link the button can be let go
    /// before they are done. The stop is sent at once, and the start then gives up instead of setting
    /// the motor going after it.
    /// </summary>
    public async Task MoveAxisAsync(MountAxis axis, int rate, CancellationToken ct)
    {
        rate = Math.Clamp(rate, -9, 9);
        int a = (int)axis;
        byte device = axis == MountAxis.Azimuth ? AuxDevice.AzmMotor : AuxDevice.AltMotor;
        int generation;
        lock (_moveSync) generation = ++_moveGeneration[a];
        bool StillWanted()
        {
            lock (_moveSync) return _moveGeneration[a] == generation;
        }

        if (rate == 0)
        {
            await RequestAsync(device, AuxCommand.MovePos, [0], ct, urgent: true).ConfigureAwait(false);
            lock (_moveSync)
            {
                if (_moveGeneration[a] != generation) return; // pressed again meanwhile: that start owns the axis now
                _axisRates[a] = 0;
            }
            if (_axisRates[0] == 0 && _axisRates[1] == 0)
                await TrackCurrentPositionAsync(ct).ConfigureAwait(false);
            return;
        }

        await StopFollowingAsync().ConfigureAwait(false);
        if (StopAtAltitudeLimits && Alignment.IsAligned)
        {
            var (motorAz, motorAlt) = await GetRecentMotorAnglesAsync(ct).ConfigureAwait(false);
            if (MoveLimitProblem(axis, rate, motorAz, motorAlt) is { } problem)
            {
                Log?.Invoke(this, $"Not moving: {problem}");
                return;
            }
        }
        lock (_moveSync)
        {
            if (_moveGeneration[a] != generation) return;
            _motionTicket++; // a GoTo still getting ready gives up
        }
        await StopGotoAsync().ConfigureAwait(false);
        lock (_moveSync)
        {
            if (_moveGeneration[a] != generation) return;
            _axisRates[a] = rate; // tracking leaves this axis alone from here on
        }
        await SetGuideRateAsync(device, 0, ct, urgent: true).ConfigureAwait(false);
        byte cmd = rate > 0 ? AuxCommand.MovePos : AuxCommand.MoveNeg;
        // Checked once the connection is ours, so nothing for this axis can slip in between.
        if (await RequestCoreAsync(device, cmd, [(byte)Math.Abs(rate)], urgent: true, StillWanted, ct).ConfigureAwait(false) is null)
            return; // let go meanwhile: the stop that overtook this start has the last word
        _track = null;
    }

    public async Task AbortAsync(CancellationToken ct)
    {
        TakeMotionTicket();
        await StopFollowingAsync().ConfigureAwait(false);
        await StopGotoAsync().ConfigureAwait(false);
        await StopMotionAsync(ct).ConfigureAwait(false);
        await TrackCurrentPositionAsync(ct).ConfigureAwait(false);
    }

    public async Task SetTrackingAsync(bool enabled, CancellationToken ct)
    {
        await StopFollowingAsync().ConfigureAwait(false);
        _trackingEnabled = enabled;
        if (!enabled)
        {
            await SetGuideRateAsync(AuxDevice.AzmMotor, 0, ct).ConfigureAwait(false);
            await SetGuideRateAsync(AuxDevice.AltMotor, 0, ct).ConfigureAwait(false);
        }
        else if (_track is null && Alignment.IsAligned)
        {
            await TrackCurrentPositionAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Sets the alignment's manual correction (arcminutes, see <see cref="AlignmentModel"/>) and moves
    /// the telescope by the change, so the object it is on stays put in the model while the eyepiece
    /// view shifts. While tracking, the tracking loop re-points by itself within a couple of seconds;
    /// otherwise a slow GoTo goes back to where it was pointing, with the new correction.
    /// </summary>
    public async Task SetPointingCorrectionAsync(double altArcmin, double azArcmin, CancellationToken ct)
    {
        if (!Alignment.IsAligned)
            throw new InvalidOperationException("Align on a star before fine-tuning the pointing.");
        Alignment.SetCorrection(altArcmin, azArcmin);
        _lastGuideRate[0] = _lastGuideRate[1] = int.MinValue; // send fresh tracking rates
        if (_track is not { } target || IsGotoInProgress || _axisRates[0] != 0 || _axisRates[1] != 0) return;
        if (_trackingEnabled) return;
        var (azSteps, altSteps) = TargetSteps(target.Coordinates);
        await GotoStepsAsync(AuxCommand.GotoSlow, azSteps, altSteps, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Forgets the alignment and stops the telescope: without a model it can't tell where it points, so it
    /// can't track, finish a GoTo or keep to the altitude limits. The alignment is gone even if stopping fails.
    /// </summary>
    public async Task ClearAlignmentAsync(CancellationToken ct)
    {
        TakeMotionTicket();
        await StopFollowingAsync().ConfigureAwait(false);
        await StopGotoAsync().ConfigureAwait(false);
        Alignment.Clear();
        _track = null;
        await StopMotionAsync(ct).ConfigureAwait(false);
    }

    // --- following satellites and aircraft -------------------------------------------------------

    public string? FollowUnsupportedReason => null;

    public TargetFollower? Follower => _follower;

    public async Task StartFollowingAsync(IMovingTarget target, FollowLimits limits)
    {
        if (!Alignment.IsAligned)
            throw new InvalidOperationException("Align on a star before following anything (the telescope needs to know where it points).");
        int ticket = TakeMotionTicket();
        await StopFollowingAsync().ConfigureAwait(false);
        var follower = new TargetFollower(new FollowDrive(this), target, limits, _clock, _lifetime.Token);
        follower.Log += (_, msg) => Log?.Invoke(this, msg);
        lock (_moveSync)
        {
            ThrowIfOvertaken(ticket);
            _follower = follower;
            follower.Start();
        }
    }

    public async Task StopFollowingAsync()
    {
        if (_follower is not { IsRunning: true } follower) return;
        await follower.StopAsync().ConfigureAwait(false);
    }

    /// <summary>The motors as the follower drives them: motor angles and guide rates, through the alignment model.</summary>
    private sealed class FollowDrive(AuxMount m) : IFollowDrive
    {
        public double MaxRateDegPerSec => MaxGuideRateDegPerSec;

        public async Task BeginAsync(CancellationToken ct)
        {
            if (!m.Alignment.IsAligned) throw new InvalidOperationException("Align on a star first.");
            await m.StopGotoAsync().ConfigureAwait(false);
            m._following = true;
            m._track = null;
            await m.StopMotionAsync(ct).ConfigureAwait(false);
        }

        public async Task EndAsync(CancellationToken ct)
        {
            try
            {
                await m.StopMotionAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                m._following = false;
            }
            await m.TrackCurrentPositionAsync(ct).ConfigureAwait(false);
        }

        public (double Az, double Alt) ToAxes(HorizontalCoordinates sky) => m.Alignment.SkyToMotor(AddRefraction(sky));

        public Task<(double Az, double Alt)> ReadAxesAsync(CancellationToken ct) => m.GetMotorAnglesAsync(ct);

        public async Task SetRatesAsync(double azDegPerSec, double altDegPerSec, CancellationToken ct)
        {
            await m.SetGuideRateAsync(AuxDevice.AzmMotor, azDegPerSec * 3600, ct).ConfigureAwait(false);
            await m.SetGuideRateAsync(AuxDevice.AltMotor, altDegPerSec * 3600, ct).ConfigureAwait(false);
        }

        public async Task StartSlewAsync(double az, double alt, CancellationToken ct)
        {
            await m.SetGuideRateAsync(AuxDevice.AzmMotor, 0, ct).ConfigureAwait(false);
            await m.SetGuideRateAsync(AuxDevice.AltMotor, 0, ct).ConfigureAwait(false);
            await m.GotoStepsAsync(AuxCommand.GotoFast, DegreesToSteps(az), DegreesToSteps(alt), ct).ConfigureAwait(false);
            m._lastGuideRate[0] = m._lastGuideRate[1] = int.MinValue; // a GoTo resets the guide rates
        }

        public async Task<bool> IsSlewDoneAsync(CancellationToken ct)
        {
            var az = await m.RequestAsync(AuxDevice.AzmMotor, AuxCommand.SlewDone, [], ct).ConfigureAwait(false);
            var alt = await m.RequestAsync(AuxDevice.AltMotor, AuxCommand.SlewDone, [], ct).ConfigureAwait(false);
            return az.Data.Length > 0 && az.Data[0] != 0 && alt.Data.Length > 0 && alt.Data[0] != 0;
        }
    }

    private async Task TrackCurrentPositionAsync(CancellationToken ct)
    {
        if (!Alignment.IsAligned) { _track = null; return; }
        var status = await GetStatusAsync(ct).ConfigureAwait(false);
        _lastGuideRate[0] = _lastGuideRate[1] = int.MinValue;
        _track = Alignment.IsAligned ? new TrackTarget(status.Position) : null; // (cleared while reading)
    }

    /// <summary>Cancels a GoTo and waits until it has let go of the motors. Several callers may do so at once.</summary>
    private async Task StopGotoAsync()
    {
        CancellationTokenSource? cts;
        Task task;
        lock (_moveSync) (cts, task) = (_gotoCts, _gotoTask);
        if (cts is null) return;
        try { await cts.CancelAsync().ConfigureAwait(false); }
        catch (ObjectDisposedException) { } // another caller has just finished stopping it
        try { await task.ConfigureAwait(false); } catch (Exception) { }
        lock (_moveSync)
        {
            if (!ReferenceEquals(_gotoCts, cts)) return; // another caller tidied up, or a new GoTo has begun
            _gotoCts = null;
        }
        cts.Dispose();
    }

    /// <summary>
    /// Stops both motors. With <paramref name="ticket"/> (a GoTo making ready), only if no newer command has
    /// taken over: it throws then, and leaves the motors to that one.
    /// </summary>
    private async Task StopMotionAsync(CancellationToken ct, int? ticket = null)
    {
        // An arrow move still on its way gives up rather than starting the motor again afterwards.
        int[] generation;
        lock (_moveSync)
        {
            if (ticket is { } t) ThrowIfOvertaken(t);
            generation = [++_moveGeneration[0], ++_moveGeneration[1]];
        }
        foreach (byte device in new[] { AuxDevice.AzmMotor, AuxDevice.AltMotor })
        {
            await RequestAsync(device, AuxCommand.MovePos, [0], ct, urgent: true).ConfigureAwait(false);
            await SetGuideRateAsync(device, 0, ct, urgent: true).ConfigureAwait(false);
        }
        lock (_moveSync)
        {
            // An arrow pressed meanwhile owns its axis: marked as still, tracking and the limits would forget it is moving.
            for (int a = 0; a < 2; a++)
                if (_moveGeneration[a] == generation[a]) _axisRates[a] = 0;
        }
    }

    // --- tracking -------------------------------------------------------------------------

    private sealed record TrackTarget(EquatorialCoordinates Coordinates);

    private bool ShouldTrack => _trackingEnabled && Alignment.IsAligned && !_following && !IsGotoInProgress && _axisRates[0] == 0 && _axisRates[1] == 0;

    private async Task TrackingLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(1000, ct).ConfigureAwait(false);
                var target = _track;
                if (target is null || !ShouldTrack) continue;
                await UpdateTrackingRatesAsync(target, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                Log?.Invoke(this, $"Tracking update failed: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Sets each motor's rate so it reaches the target's position <see cref="TrackingLeadSeconds"/> from now.
    /// Repeating this every second both follows the sky and removes any accumulated error.
    /// </summary>
    private async Task UpdateTrackingRatesAsync(TrackTarget track, CancellationToken ct)
    {
        var (curAz, curAlt) = await GetMotorAnglesAsync(ct).ConfigureAwait(false);
        var future = Transforms.ToHorizontal(track.Coordinates, _site(), _clock().AddSeconds(TrackingLeadSeconds));

        // Following the sky down into the ground (or up into the mount) is what the limits are there to stop.
        if (StopAtAltitudeLimits && GotoAltitudeLimits.Problem(future.AltDeg, MinGotoAltitudeDeg, MaxGotoAltitudeDeg) is { } problem)
        {
            if (!ReferenceEquals(_track, track)) return; // a new target meanwhile
            _track = null;
            await SetGuideRateAsync(AuxDevice.AzmMotor, 0, ct).ConfigureAwait(false);
            await SetGuideRateAsync(AuxDevice.AltMotor, 0, ct).ConfigureAwait(false);
            Log?.Invoke(this, $"Tracking stopped: the telescope would go {problem} (altitude {future.AltDeg:0.0}°).");
            return;
        }
        var (wantAz, wantAlt) = Alignment.SkyToMotor(AddRefraction(future));

        if (!ShouldTrack) return; // a slew started while we were reading the motors
        double azRate = AstroMath.Normalize180(wantAz - curAz) * 3600 / TrackingLeadSeconds;
        double altRate = AstroMath.Normalize180(wantAlt - curAlt) * 3600 / TrackingLeadSeconds;
        // Checked again once the connection is ours: a rate must not follow the zero sent by whatever ended this tracking.
        bool StillTracking() => ShouldTrack && ReferenceEquals(_track, track);
        await SetGuideRateAsync(AuxDevice.AzmMotor, azRate, ct, onlyIf: StillTracking).ConfigureAwait(false);
        await SetGuideRateAsync(AuxDevice.AltMotor, altRate, ct, onlyIf: StillTracking).ConfigureAwait(false);
    }

    /// <summary>Guide rates are 24-bit magnitudes in units of 1/1024 arcsec per second; the command gives the sign.</summary>
    private async Task SetGuideRateAsync(byte device, double arcsecPerSec, CancellationToken ct, bool urgent = false, Func<bool>? onlyIf = null)
    {
        arcsecPerSec = Math.Clamp(arcsecPerSec, -MaxTrackRateArcsecPerSec, MaxTrackRateArcsecPerSec);
        int value = (int)Math.Round(arcsecPerSec * 1024);
        int index = device == AuxDevice.AzmMotor ? 0 : 1;
        byte cmd = value < 0 ? AuxCommand.SetNegGuideRate : AuxCommand.SetPosGuideRate;
        // Compared, sent and noted while the connection is ours, so it can't be compared with a rate about to change.
        await _requestGate.WaitAsync(urgent, ct).ConfigureAwait(false);
        try
        {
            if (value == _lastGuideRate[index] || (onlyIf is not null && !onlyIf())) return;
            // Unknown until the reply: the motor may have taken a rate whose reply was lost, and the next one must be sent.
            _lastGuideRate[index] = int.MinValue;
            await ExchangeAsync(device, cmd, AuxPacket.Int24(Math.Min(Math.Abs(value), 0xFFFFF0)), ct).ConfigureAwait(false);
            _lastGuideRate[index] = value;
        }
        finally
        {
            _requestGate.Release();
        }
    }

    // --- altitude limits for the arrow buttons and following -------------------------------

    /// <summary>
    /// Stops an arrow-button move before it takes the telescope past the GoTo altitude limits, and
    /// following that has gone well past them. Needs the alignment, to know the altitude.
    /// </summary>
    private async Task LimitLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(LimitCheckInterval, ct).ConfigureAwait(false);
                if (!StopAtAltitudeLimits || !Alignment.IsAligned) continue;
                var follower = _following ? _follower : null;
                if (_axisRates[0] == 0 && _axisRates[1] == 0 && follower is null) continue;
                var (motorAz, motorAlt) = await GetMotorAnglesAsync(ct).ConfigureAwait(false);

                foreach (var axis in new[] { MountAxis.Azimuth, MountAxis.Altitude })
                {
                    int a = (int)axis;
                    int rate, generation;
                    lock (_moveSync) (rate, generation) = (_axisRates[a], _moveGeneration[a]);
                    if (rate == 0 || MoveLimitProblem(axis, rate, motorAz, motorAlt) is not { } problem) continue;
                    // The button can be let go, pressed again or turned round while this was deciding. A newer
                    // press was checked against the limits itself and owns the axis: this stop must not end it,
                    // nor mark the axis as still once it has set it going.
                    bool StillThatMove()
                    {
                        lock (_moveSync) return _moveGeneration[a] == generation;
                    }
                    byte device = axis == MountAxis.Azimuth ? AuxDevice.AzmMotor : AuxDevice.AltMotor;
                    if (await RequestCoreAsync(device, AuxCommand.MovePos, [0], urgent: true, StillThatMove, ct).ConfigureAwait(false) is null)
                        continue;
                    lock (_moveSync)
                    {
                        if (_moveGeneration[a] != generation) continue;
                        _axisRates[a] = 0;
                    }
                    Log?.Invoke(this, $"Stopped: {problem}");
                    if (_axisRates[0] == 0 && _axisRates[1] == 0) await TrackCurrentPositionAsync(ct).ConfigureAwait(false);
                }

                if (follower is { IsRunning: true } && _following)
                {
                    double alt = SkyAltitude(motorAz, motorAlt);
                    if (alt < follower.Limits.MinAltDeg - FollowLimitMarginDeg || alt > follower.Limits.MaxAltDeg + FollowLimitMarginDeg)
                    {
                        Log?.Invoke(this, $"Stopped following {follower.Target.Name}: the telescope went outside the GoTo altitude limits (altitude {alt:0.0}°).");
                        await StopFollowingAsync().ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                Log?.Invoke(this, $"Altitude limit check failed: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Why moving an axis at an arrow-button rate from here would take the telescope past an altitude
    /// limit (looking a moment ahead, so it stops in time), or null. Moving back towards the allowed
    /// range is always fine.
    /// </summary>
    private string? MoveLimitProblem(MountAxis axis, int rate, double motorAz, double motorAlt)
    {
        if (rate == 0) return null;
        double ahead = Math.Sign(rate) * Math.Max(AscomMount.SpeedDegPerSec[Math.Min(Math.Abs(rate), 9)] * LimitLookAheadSeconds, 0.05);
        double now = SkyAltitude(motorAz, motorAlt);
        double next = axis == MountAxis.Azimuth ? SkyAltitude(motorAz + ahead, motorAlt) : SkyAltitude(motorAz, motorAlt + ahead);
        if (next < ArrowMinAltitudeDeg && next < now) return $"the telescope is at the lowest GoTo altitude ({ArrowMinAltitudeDeg:0}°).";
        if (next > MaxGotoAltitudeDeg && next > now) return $"the telescope is at the highest GoTo altitude ({MaxGotoAltitudeDeg:0}°).";
        return null;
    }

    /// <summary>The altitude (true, without refraction) the telescope points at for motor angles.</summary>
    private double SkyAltitude(double motorAz, double motorAlt) => RemoveRefraction(Alignment.MotorToSky(motorAz, motorAlt)).AltDeg;

    // --- GoTo without going the long way round ------------------------------------------------

    private const int HalfTurnSteps = AuxPacket.StepsPerRevolution / 2;

    /// <summary>
    /// Sends both motors to positions (24-bit counts of a turn). The counts wrap round: 0 and 2^24 are
    /// the same place. Whether a motor controller's GoTo takes the short way across that point, or
    /// treats the count as a plain number (or a signed one, wrapping at half a turn) and turns nearly a
    /// whole turn the other way, isn't documented, and on the altitude axis the long way drives the tube
    /// into the mount. So a GoTo that crosses either point is first driven across it with a fixed-rate
    /// move, whose direction is never in doubt.
    /// </summary>
    private async Task GotoStepsAsync(byte command, int azSteps, int altSteps, CancellationToken ct)
    {
        await CrossWrapPointAsync(AuxDevice.AltMotor, altSteps, ct).ConfigureAwait(false);
        await CrossWrapPointAsync(AuxDevice.AzmMotor, azSteps, ct).ConfigureAwait(false);
        await RequestAsync(AuxDevice.AzmMotor, command, AuxPacket.Int24(azSteps), ct).ConfigureAwait(false);
        await RequestAsync(AuxDevice.AltMotor, command, AuxPacket.Int24(altSteps), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// True if a GoTo from one count to another would go the long way round on a controller that
    /// reads counts as plain numbers (wrapping at 0) or as signed ones (wrapping at half a turn).
    /// </summary>
    public static bool MightGoTheLongWay(int fromSteps, int toSteps)
    {
        static int Signed(int s) => s >= HalfTurnSteps ? s - AuxPacket.StepsPerRevolution : s;
        return Math.Abs(toSteps - fromSteps) > HalfTurnSteps || Math.Abs(Signed(toSteps) - Signed(fromSteps)) > HalfTurnSteps;
    }

    /// <summary>The short way from one count to another, in counts (sign = direction).</summary>
    private static int ShortSteps(int fromSteps, int toSteps)
    {
        int d = (toSteps - fromSteps) & (AuxPacket.StepsPerRevolution - 1);
        return d >= HalfTurnSteps ? d - AuxPacket.StepsPerRevolution : d;
    }

    private async Task<int> GetStepsAsync(byte device, CancellationToken ct) =>
        (await RequestAsync(device, AuxCommand.GetPosition, [], ct).ConfigureAwait(false)).DataAsInt() & (AuxPacket.StepsPerRevolution - 1);

    /// <summary>Turns a motor the short way past the wrap-around points between it and <paramref name="target"/>, if any.</summary>
    private async Task CrossWrapPointAsync(byte device, int target, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            int pos = await GetStepsAsync(device, ct).ConfigureAwait(false);
            if (!MightGoTheLongWay(pos, target)) return;
            int delta = ShortSteps(pos, target);
            double remainingDeg = Math.Abs(delta) * DegPerStep;
            int rate = remainingDeg > 10 ? 9 : remainingDeg > 3 ? 8 : 7;
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2 * remainingDeg / AscomMount.SpeedDegPerSec[rate] + 10);
            await RequestAsync(device, delta > 0 ? AuxCommand.MovePos : AuxCommand.MoveNeg, [(byte)rate], ct).ConfigureAwait(false);
            try
            {
                while (true)
                {
                    await Task.Delay(100, ct).ConfigureAwait(false);
                    pos = await GetStepsAsync(device, ct).ConfigureAwait(false);
                    if (!MightGoTheLongWay(pos, target) || Math.Sign(ShortSteps(pos, target)) != Math.Sign(delta)) break;
                    if (DateTime.UtcNow > deadline) throw new TimeoutException("the motor did not turn past its wrap-around point in time.");
                }
            }
            finally
            {
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await RequestAsync(device, AuxCommand.MovePos, [0], stop.Token, urgent: true).ConfigureAwait(false);
            }
        }
        throw new InvalidOperationException("GoTo stopped: could not turn the motor the short way to the target.");
    }

    // --- motor angles -----------------------------------------------------------------------

    private sealed record AnglesReading(double Az, double Alt, long Tick, bool AtRest);

    private bool TelescopeAtRest => !IsGotoInProgress && !_following && _axisRates[0] == 0 && _axisRates[1] == 0;

    private async Task<(double az, double alt)> GetMotorAnglesAsync(CancellationToken ct)
    {
        bool atRest = TelescopeAtRest;
        var az = await RequestAsync(AuxDevice.AzmMotor, AuxCommand.GetPosition, [], ct).ConfigureAwait(false);
        var alt = await RequestAsync(AuxDevice.AltMotor, AuxCommand.GetPosition, [], ct).ConfigureAwait(false);
        var angles = (StepsToDegrees(az.DataAsInt()), AstroMath.Normalize180(StepsToDegrees(alt.DataAsInt())));
        _lastAngles = new AnglesReading(angles.Item1, angles.Item2, Environment.TickCount64, atRest && TelescopeAtRest);
        return angles;
    }

    /// <summary>
    /// The motor angles, from the last reading if it is under a second old and nothing was moving the
    /// telescope then or since (tracking is slow enough not to matter). Saves an arrow press two round
    /// trips on a slow link; the limit check while moving reads the motors afresh.
    /// </summary>
    private Task<(double az, double alt)> GetRecentMotorAnglesAsync(CancellationToken ct)
    {
        if (_lastAngles is { AtRest: true } last && TelescopeAtRest &&
            Environment.TickCount64 - last.Tick < RecentAnglesMaxAge.TotalMilliseconds)
            return Task.FromResult((last.Az, last.Alt));
        return GetMotorAnglesAsync(ct);
    }

    public static double StepsToDegrees(int steps) => AstroMath.Normalize360(steps * DegPerStep);

    public static int DegreesToSteps(double deg) =>
        (int)Math.Round(AstroMath.Normalize360(deg) / DegPerStep) & (AuxPacket.StepsPerRevolution - 1);

    private static HorizontalCoordinates AddRefraction(HorizontalCoordinates hz) =>
        hz with { AltDeg = hz.AltDeg + Transforms.RefractionDeg(hz.AltDeg) };

    private static HorizontalCoordinates RemoveRefraction(HorizontalCoordinates apparent) =>
        apparent with { AltDeg = Transforms.TrueAltitudeDeg(apparent.AltDeg) };

    // --- request / response -----------------------------------------------------------------

    private void OnBytes(ReadOnlyMemory<byte> data)
    {
        IReadOnlyList<AuxPacket> packets;
        lock (_parser) packets = _parser.Feed(data.Span);
        foreach (var p in packets)
        {
            // The WiFi module echoes everything on the bus, including our own requests (source = App).
            if (p.Destination != AuxDevice.App || p.Source == AuxDevice.App) continue;
            if (_pending.TryRemove((p.Source, p.Command), out var tcs)) tcs.TrySetResult(p);
        }
    }

    private async Task<AuxPacket> RequestAsync(byte device, byte command, byte[] data, CancellationToken ct, bool urgent = false) =>
        (await RequestCoreAsync(device, command, data, urgent, null, ct).ConfigureAwait(false))!;

    /// <summary>
    /// Sends a request and waits for its reply, one request at a time. <paramref name="urgent"/> ones
    /// (moving and stopping) go ahead of the others waiting. With <paramref name="onlyIf"/>, that is
    /// asked once the connection is free, and if it says no, nothing is sent and the result is null.
    /// </summary>
    private async Task<AuxPacket?> RequestCoreAsync(byte device, byte command, byte[] data, bool urgent, Func<bool>? onlyIf, CancellationToken ct,
        int attempts = 3, TimeSpan? timeout = null)
    {
        await _requestGate.WaitAsync(urgent, ct).ConfigureAwait(false);
        try
        {
            if (onlyIf is not null && !onlyIf()) return null;
            return await ExchangeAsync(device, command, data, ct, attempts, timeout).ConfigureAwait(false);
        }
        finally
        {
            _requestGate.Release();
        }
    }

    /// <summary>Sends a request and waits for its reply, asking again if none comes. The caller holds <see cref="_requestGate"/>.</summary>
    private async Task<AuxPacket> ExchangeAsync(byte device, byte command, byte[] data, CancellationToken ct, int attempts = 3, TimeSpan? timeout = null)
    {
        for (int attempt = 1; ; attempt++)
        {
            var tcs = new TaskCompletionSource<AuxPacket>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[(device, command)] = tcs;
            await _transport.WriteAsync(new AuxPacket(AuxDevice.App, device, command, data).Encode(), ct).ConfigureAwait(false);
            try
            {
                return await tcs.Task.WaitAsync(timeout ?? ReplyTimeout, ct).ConfigureAwait(false);
            }
            catch (TimeoutException) when (attempt < attempts)
            {
                // retry
            }
            finally
            {
                _pending.TryRemove(new KeyValuePair<(byte, byte), TaskCompletionSource<AuxPacket>>((device, command), tcs));
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (IsConnected)
        {
            // Leave the motors stopped rather than running at the last tracking rate.
            TakeMotionTicket();
            await StopFollowingAsync().ConfigureAwait(false);
            await StopGotoAsync().ConfigureAwait(false);
            _track = null;
            try
            {
                using var stopTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await StopMotionAsync(stopTimeout.Token).ConfigureAwait(false);
            }
            catch (Exception) { /* connection may already be gone */ }
        }
        IsConnected = false;
        await _lifetime.CancelAsync().ConfigureAwait(false);
        if (IsGotoInProgress) { try { await _gotoTask.ConfigureAwait(false); } catch (Exception) { } }
        if (_trackingLoop is not null) { try { await _trackingLoop.ConfigureAwait(false); } catch (Exception) { } }
        if (_limitLoop is not null) { try { await _limitLoop.ConfigureAwait(false); } catch (Exception) { } }
        if (_inbox is not null) await _inbox.DisposeAsync().ConfigureAwait(false);
        await _transport.DisposeAsync().ConfigureAwait(false);
        _lifetime.Dispose();
    }
}
