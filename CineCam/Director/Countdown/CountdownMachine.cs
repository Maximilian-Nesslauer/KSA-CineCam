using System.Globalization;

namespace CineCam.Director.Countdown;

public enum CountdownRequest { None, Start, Hold, Resume, Abort }

/// <param name="Time">Take seconds. It must not go back.</param>
/// <param name="Running">False while the sim stands still, so the count holds without a step.</param>
/// <param name="StartDue">True when the trigger of the countdown is reached.</param>
/// <param name="Ignition">True in the frame in which the first ignition of the vehicle was seen.</param>
/// <param name="StartAt">The take time at which the trigger came, when it is known exactly. A trigger is found in the
/// first frame after it, so the count starts at this time and not at the frame.</param>
/// <param name="IgniteLead">Take seconds from the engine start of CineCam to the first thrust. The engine start goes out
/// this long before T-0, so that the thrust lands on T-0; 0 sends it at T-0.</param>
/// <param name="FrameSeconds">Take seconds of one frame. The engine start goes out in the frame nearest to its moment.</param>
/// <param name="Planned">For a count with T-0 from the launch provider: the game seconds from the published launch
/// time to now, negative before it, or null while no launch time is published.</param>
/// <param name="FollowFreely">True while the sim runs at another speed than 1x, as in a time warp of the flight
/// computer: the count then takes the value of the launch time in each frame without a retime step, and gives one
/// retime step when the sim is back at 1x.</param>
public readonly record struct CountdownInput(double Time, bool Running = true, bool StartDue = false, bool Ignition = false,
    bool Liftoff = false, CountdownRequest Request = CountdownRequest.None, double? StartAt = null, double IgniteLead = 0.0,
    double FrameSeconds = 0.0, double? Planned = null, bool FollowFreely = false);

/// <summary>
/// The launch countdown without game access. It keeps its own count clock, which follows the take time while
/// the sim runs and stands still while it does not, and it finds the moments between two updates at which a
/// scripted hold, T-0 or a timeout falls, so the steps have exact times at any frame rate. Each change goes
/// into <see cref="Track"/>, which the overlay reads.
/// </summary>
public sealed class CountdownMachine
{
    /// <summary>Seconds after the engine start of CineCam within which the ignition must come.</summary>
    public const double IgniteTimeout = 5.0;

    /// <summary>Seconds that the clock shows ABORT before it fades.</summary>
    public const double AbortShowSeconds = 6.0;

    // An ignition this close before T-0 counts as an ignition at T-0, because a replay puts T-0 on the ignition
    // and the sum of the count steps can miss it by a rounding error.
    private const double EarlyTolerance = 1e-6;

    private const double DeadlineTolerance = 1e-6;

    // A launch time that moves T-0 by more than this is a new time with a step of its own. A smaller move only
    // corrects the clock, so the clock does not jump with the frame times.
    private const double RetimeTolerance = 0.25;

    private const double ShiftTolerance = 0.02;

    /// <summary>
    /// A flight computer that takes its launch time back this close before the time, or after it, has launched, so the
    /// count keeps T-0 and waits for the ignition. An earlier clear stops the count in standby.
    /// </summary>
    public const double LaunchedClearSeconds = 0.5;

    private readonly LaunchCountdown _spec;
    private readonly bool _ignite;
    private readonly bool _provider;
    private readonly List<CountdownHold> _holds;
    private readonly List<CountdownStep> _new = new();
    private bool _started;
    private bool _running = true;
    private bool _flown;
    private double _time;
    private double _clock;
    private double _value;
    private double _phaseClock;
    private double _holdUntil = double.PositiveInfinity;
    private int _nextHold;
    private double _t0Clock;
    private double _shownAt;
    private bool _sentEarly;
    private bool _thrustEarly;
    private bool _shifted;
    private bool _launched;
    private bool _followedFreely;

    /// <param name="mayIgnite">False for a dry run and a replay, which never start the engines.</param>
    public CountdownMachine(LaunchCountdown spec, bool mayIgnite)
    {
        _spec = spec;
        _provider = spec.T0 == CountdownT0Source.LaunchProvider;
        _ignite = spec.OwnsIgnition && mayIgnite;
        // The launch provider owns the time of T-0, so the scripted holds of the take do not apply.
        _holds = _provider ? new List<CountdownHold>() : spec.Holds.Where(h => h.At >= -spec.Length && h.At < 0.0).OrderBy(h => h.At).ToList();
        Track = new CountdownTrack(spec.Length);
    }

    public LaunchCountdown Spec => _spec;

    public CountdownStatus Status { get; private set; } = CountdownStatus.Armed;

    public CountdownTrack Track { get; }

    /// <summary>The countdown value at the last update.</summary>
    public double Value => _value;

    /// <summary>
    /// True for the result of the update in which the engine start is due: while the count runs, the frame nearest to
    /// T-0 minus <see cref="CountdownInput.IgniteLead"/>; otherwise the frame of T-0, with the status
    /// <see cref="CountdownStatus.Igniting"/>. The caller then checks the guards and calls <see cref="IgniteSent"/> or <see cref="Abort"/>.
    /// </summary>
    public bool WantsIgnite { get; private set; }

    /// <summary>Set once CineCam sent the engine start. It is never cleared, so a restart never sends it again.</summary>
    public bool HasIgnited { get; private set; }

    /// <summary>The take time of T-0 or of the ignition that ended the count, or null.</summary>
    public double? T0Time { get; private set; }

    public string AbortReason { get; private set; } = "";

    /// <summary>True for the result of an update that refused a hold or a resume, because the launch provider owns T-0.</summary>
    public bool RefusedRequest { get; private set; }

    /// <summary>True while a count runs or waits at T-0, so the player can hold or abort it.</summary>
    public bool IsCounting => Status is CountdownStatus.Counting or CountdownStatus.Hold or CountdownStatus.Standby or CountdownStatus.Waiting or CountdownStatus.Igniting;

    /// <summary>
    /// True while the player can hold the count: it runs, the launch time is not the one of a flight computer, and
    /// CineCam has not sent the engine start before T-0, after which the engines light whatever the clock does.
    /// </summary>
    public bool CanHold => Status == CountdownStatus.Counting && !_provider && !_sentEarly;

    public bool CanStart => Status == CountdownStatus.Armed || (!_flown && Status is CountdownStatus.Aborted or CountdownStatus.Done);

    /// <summary>True once an aborted count has shown ABORT for <see cref="AbortShowSeconds"/> and was not started again.</summary>
    public bool AbortShown => Status == CountdownStatus.Done && AbortReason.Length > 0;

    public IReadOnlyList<CountdownStep> Update(CountdownInput input)
    {
        _new.Clear();
        WantsIgnite = false;
        RefusedRequest = false;
        if (!_started)
        {
            _started = true;
            _time = input.Time;
            _running = input.Running;
        }

        if (_provider && Status is CountdownStatus.Counting or CountdownStatus.Waiting or CountdownStatus.Standby)
            FollowProvider(input);
        double dt = Math.Max(input.Time - _time, 0.0);
        double target = _clock + (_running ? dt : 0.0);
        // A frame that lands on a deadline, as the pictures of an offline capture do on whole seconds, takes it in
        // that frame and not one frame later because of a rounding error of the sum of the frame steps.
        while (NextDeadline() is var deadline && deadline <= target + DeadlineTolerance)
        {
            double at = _time + (deadline - _clock);
            Move(deadline, at);
            Fire(at);
        }

        Move(target, Math.Max(input.Time, _time));
        if (_shifted)
        {
            _shifted = false;
            AddKey(_time);
        }

        // A long frame can pass T-0 and the timeout of the engine start in one update.
        WantsIgnite &= Status == CountdownStatus.Igniting;
        if (input.Running != _running)
        {
            _running = input.Running;
            if (Status != CountdownStatus.Armed)
                AddKey(_time);
        }

        double now = _time;
        if (input.Ignition || (input.Liftoff && Status != CountdownStatus.Flight && Status != CountdownStatus.Liftoff))
            OnIgnition(now, input.Liftoff);
        if (input.Liftoff && Status == CountdownStatus.Flight)
        {
            Emit(CountdownSteps.Liftoff, now, _value);
            Set(CountdownStatus.Liftoff, now);
        }

        switch (input.Request)
        {
            case CountdownRequest.Hold or CountdownRequest.Resume when (_provider || _sentEarly) && IsCounting:
                RefusedRequest = true;
                break;
            case CountdownRequest.Abort when IsCounting:
                AbortCore(now, UiText.MessageText("text.09d5f0796eec", "stopped by the player"));
                break;
            case CountdownRequest.Hold when CanHold:
                _holdUntil = double.PositiveInfinity;
                Emit(CountdownSteps.Hold, now, _value, "by the player");
                Set(CountdownStatus.Hold, now);
                break;
            case CountdownRequest.Resume when Status == CountdownStatus.Hold:
                Emit(CountdownSteps.Resume, now, _value, "by the player");
                Set(CountdownStatus.Counting, now);
                break;
        }

        if (input.StartDue && Status == CountdownStatus.Armed)
            Start(now, input.StartAt, input.Planned);
        else if (input.Request == CountdownRequest.Start && CanStart)
            Start(now, null, input.Planned);
        if (SendDue(input))
            WantsIgnite = true;
        return _new;
    }

    // The engine start goes out after the last scripted hold, in the frame nearest to T-0 minus the lead, so a frame
    // that comes up to half a frame early or late still lands the thrust within one frame of T-0.
    private bool SendDue(CountdownInput input) =>
        Status == CountdownStatus.Counting && _running && input.IgniteLead > 0.0 && _ignite && !HasIgnited
        && _nextHold >= _holds.Count && _value >= -input.IgniteLead - Math.Max(input.FrameSeconds, 0.0) * 0.5 - DeadlineTolerance;

    /// <summary>Ends the count as aborted, for example when a guard of the ignition failed.</summary>
    public IReadOnlyList<CountdownStep> Abort(double time, string reason)
    {
        _new.Clear();
        WantsIgnite = false;
        if (IsCounting)
            AbortCore(Math.Max(time, _time), reason);
        return _new;
    }

    /// <summary>
    /// Records that the caller sent the engine start. At T-0 the wait for the ignition starts now; before T-0 the count
    /// goes on and the wait starts at T-0. The step has the countdown value of the send.
    /// </summary>
    public IReadOnlyList<CountdownStep> IgniteSent(double time, string detail = "")
    {
        _new.Clear();
        WantsIgnite = false;
        if (Status is CountdownStatus.Igniting or CountdownStatus.Counting && !HasIgnited)
        {
            HasIgnited = true;
            if (Status == CountdownStatus.Igniting)
                _phaseClock = _clock;
            else
                _sentEarly = true;
            Emit(CountdownSteps.Ignite, Math.Max(time, _time), _value, detail);
        }

        return _new;
    }

    // The value follows the launch time of the provider: a new time is a retime step, a small move corrects the clock
    // without a step, and a time taken back holds the count in standby until a time comes or the wait times out. A
    // flight computer takes its time back as it launches, so a clear just before the time, or after it, keeps T-0.
    private void FollowProvider(CountdownInput input)
    {
        double now = Math.Max(input.Time, _time);
        double dt = now - _time;
        double expected = Status == CountdownStatus.Counting && _running ? _value + dt : _value;
        if (input.Planned is not double planned || !double.IsFinite(planned))
        {
            if (Status is CountdownStatus.Standby or CountdownStatus.Waiting || _launched)
                return;
            if (expected >= -LaunchedClearSeconds - DeadlineTolerance)
            {
                _launched = true;
                return;
            }

            Move(_clock + (_running ? dt : 0.0), now);
            Emit(CountdownSteps.Standby, now, _value, "the flight computer has no launch time");
            Set(CountdownStatus.Standby, now);
            return;
        }

        _launched = false;
        double value = Math.Min(planned, 0.0);
        if (input.FollowFreely && Status == CountdownStatus.Counting)
        {
            // In a time warp the launch time moves by more than a frame each frame, so the clock takes it without steps.
            _followedFreely = true;
            if (Math.Abs(value - expected) > ShiftTolerance)
            {
                _value += value - expected;
                _shifted = true;
            }

            return;
        }

        bool retime = Status switch
        {
            CountdownStatus.Standby => true,
            CountdownStatus.Waiting => planned < -RetimeTolerance,
            _ => _followedFreely || Math.Abs(value - expected) > RetimeTolerance,
        };
        _followedFreely = false;
        if (retime)
        {
            Move(_clock + (_running ? dt : 0.0), now);
            _value = value;
            Emit(CountdownSteps.Retime, now, _value);
            Set(CountdownStatus.Counting, now);
        }
        else if (Status == CountdownStatus.Counting && Math.Abs(value - expected) > ShiftTolerance)
        {
            _value += value - expected;
            _shifted = true;
        }
    }

    // A start time before the frame counts the seconds between it and the frame at once, while the sim runs. A count
    // with T-0 from the launch provider starts at the value of the launch time, or in standby without one.
    private void Start(double now, double? at, double? planned)
    {
        double from = at is double time && time <= now ? Math.Max(Math.Max(time, 0.0), now - _spec.Length) : now;
        _value = -_spec.Length;
        _nextHold = 0;
        _shownAt = from;
        _sentEarly = false;
        _thrustEarly = false;
        _launched = false;
        _followedFreely = false;
        AbortReason = "";
        T0Time = null;
        Emit(CountdownSteps.Start, from, _value, string.Create(CultureInfo.InvariantCulture, $"length={_spec.Length}; holds={_holds.Count}; ignite={_ignite}; t0={(_provider ? "launchProvider" : "take")}"));
        if (_provider)
        {
            if (planned is double p && double.IsFinite(p))
            {
                _value = Math.Min(p, 0.0);
                Emit(CountdownSteps.Retime, now, _value);
                Set(CountdownStatus.Counting, now);
            }
            else
            {
                Set(CountdownStatus.Counting, from);
                Emit(CountdownSteps.Standby, now, _value, "the flight computer has no launch time");
                Set(CountdownStatus.Standby, now);
            }

            return;
        }

        Set(CountdownStatus.Counting, from);
        if (_running)
            _value += now - from;
    }

    private void OnIgnition(double now, bool liftoff)
    {
        switch (Status)
        {
            // The thrust of an engine start before T-0 came sooner than its lead, so T-0 stays where it is and the
            // ignition is T-0. A lift-off before T-0 cannot wait for T-0, so it ends the count as early.
            case CountdownStatus.Counting when _sentEarly && !liftoff:
                _thrustEarly = true;
                break;
            case CountdownStatus.Counting or CountdownStatus.Hold or CountdownStatus.Standby when _value < -EarlyTolerance:
                Emit(CountdownSteps.Early, now, _value);
                EnterFlight(now);
                break;
            case CountdownStatus.Counting or CountdownStatus.Hold or CountdownStatus.Standby:
                _value = 0.0;
                Emit(CountdownSteps.T0, now, 0.0);
                Emit(CountdownSteps.Ignition, now, 0.0);
                EnterFlight(now);
                break;
            case CountdownStatus.Waiting or CountdownStatus.Igniting:
                Emit(CountdownSteps.Ignition, now, 0.0);
                EnterFlight(now);
                break;
            case CountdownStatus.Armed:
                // The engines run before the count started, so a count would show a time that means nothing.
                _flown = true;
                Status = CountdownStatus.Done;
                break;
        }
    }

    private void EnterFlight(double now)
    {
        _flown = true;
        _value = 0.0;
        _t0Clock = _clock;
        T0Time = now;
        Set(CountdownStatus.Flight, now);
    }

    private void AbortCore(double now, string reason)
    {
        AbortReason = reason;
        Emit(CountdownSteps.Abort, now, _value, reason);
        Set(CountdownStatus.Aborted, now);
    }

    private double NextDeadline() => Status switch
    {
        CountdownStatus.Counting => Math.Min(
            _nextHold < _holds.Count ? _clock + Math.Max(_holds[_nextHold].At - _value, 0.0) : double.PositiveInfinity,
            _clock + Math.Max(-_value, 0.0)),
        CountdownStatus.Hold => _holdUntil,
        CountdownStatus.Waiting or CountdownStatus.Standby => _phaseClock + _spec.WaitTimeout,
        CountdownStatus.Igniting => _phaseClock + IgniteTimeout,
        CountdownStatus.Flight or CountdownStatus.Liftoff => _t0Clock + _spec.ShowAfter,
        CountdownStatus.Aborted => _phaseClock + AbortShowSeconds,
        _ => double.PositiveInfinity,
    };

    private void Fire(double at)
    {
        switch (Status)
        {
            case CountdownStatus.Counting when _nextHold < _holds.Count && _value >= _holds[_nextHold].At - 1e-9:
            {
                CountdownHold hold = _holds[_nextHold++];
                _value = hold.At;
                _holdUntil = _clock + hold.Seconds;
                Emit(CountdownSteps.Hold, at, _value, string.Create(CultureInfo.InvariantCulture, $"scripted; seconds={hold.Seconds}"));
                Set(CountdownStatus.Hold, at);
                break;
            }
            case CountdownStatus.Counting:
                _value = 0.0;
                Emit(CountdownSteps.T0, at, 0.0);
                if (_thrustEarly)
                {
                    Emit(CountdownSteps.Ignition, at, 0.0, "the thrust came before T-0");
                    EnterFlight(at);
                }
                else if (_sentEarly)
                {
                    Set(CountdownStatus.Igniting, at);
                }
                else if (_ignite && !HasIgnited)
                {
                    WantsIgnite = true;
                    Set(CountdownStatus.Igniting, at);
                }
                else
                {
                    Set(CountdownStatus.Waiting, at);
                }

                break;
            case CountdownStatus.Hold:
                _holdUntil = double.PositiveInfinity;
                Emit(CountdownSteps.Resume, at, _value, "scripted");
                Set(CountdownStatus.Counting, at);
                break;
            case CountdownStatus.Waiting:
                AbortCore(at, UiText.MessageText("text.countdown_no_ignition", "no ignition"));
                break;
            case CountdownStatus.Standby:
                AbortCore(at, UiText.MessageText("text.countdown_no_launch_time", "no launch time from the flight computer"));
                break;
            case CountdownStatus.Igniting:
                AbortCore(at, UiText.MessageText("text.countdown_no_ignition_after_start", "no ignition after the engine start"));
                break;
            default:
                Set(CountdownStatus.Done, at);
                break;
        }
    }

    // Only a count and the time after the ignition go on with the clock.
    private void Move(double clock, double time)
    {
        if (Status is CountdownStatus.Counting or CountdownStatus.Flight or CountdownStatus.Liftoff)
            _value += clock - _clock;
        _clock = clock;
        _time = time;
    }

    private void Set(CountdownStatus status, double time)
    {
        Status = status;
        _phaseClock = _clock;
        AddKey(time);
    }

    private void AddKey(double time)
    {
        bool moves = _running && Status is CountdownStatus.Counting or CountdownStatus.Flight or CountdownStatus.Liftoff;
        Track.Add(new CountdownKey(time, _value, moves ? 1.0 : 0.0, Status, _shownAt));
    }

    private void Emit(string name, double time, double value, string detail = "")
    {
        var step = new CountdownStep(name, time, value, detail);
        _new.Add(step);
        Track.AddStep(step);
    }
}
