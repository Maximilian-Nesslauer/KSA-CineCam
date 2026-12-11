using System.Globalization;
using Brutal.GlfwApi;
using CineCam.Director;
using CineCam.Director.Countdown;
using KSA;

namespace CineCam.Features.Countdown;

/// <summary>
/// One live countdown: the machine and the game time of T-0. A live take and the Quick page each run one, on
/// their own clock.
/// </summary>
internal sealed class CountdownRun
{
    private int _providerVersion = -1;
    private bool _providerSeen;

    /// <param name="vehicle">The name of the vehicle, under which the frames of its engine start are kept.</param>
    public CountdownRun(LaunchCountdown spec, bool mayIgnite, string vehicle)
    {
        Machine = new CountdownMachine(spec, mayIgnite);
        VehicleName = vehicle;
        Timing = new IgnitionTiming(IgnitionTiming.FramesFor(vehicle, spec.IgniteLead));
    }

    public CountdownMachine Machine { get; }

    public LaunchCountdown Spec => Machine.Spec;

    /// <summary>The game seconds of T-0 or of the ignition, once it came.</summary>
    public double? T0GameSeconds { get; private set; }

    /// <summary>Set once the warning before an engine start that cannot work was given.</summary>
    public bool IgniteWarned { get; set; }

    public string VehicleName { get; }

    /// <summary>Set once the note that the launch provider owns T-0 was given for a refused hold.</summary>
    public bool RefusalNoted { get; set; }

    public IgnitionTiming Timing { get; }

    /// <summary>
    /// Counts the frame and gives the input with the lead of the engine start. With the first thrust after the engine
    /// start of CineCam, <paramref name="measured"/> gives the frames between them, else null.
    /// </summary>
    public CountdownInput Frame(CountdownInput input, out int? measured)
    {
        Timing.Frame(input.Time);
        measured = input.Ignition && Machine.HasIgnited && Timing.MeasuredFrames == null ? Timing.Thrust(VehicleName) : null;
        return input with
        {
            IgniteLead = Machine.Spec.OwnsIgnition ? Timing.LeadSeconds : 0.0,
            FrameSeconds = Timing.FrameSeconds,
            Planned = PlannedValue(),
            FollowFreely = Universe.GetSimulationSpeed() is var speed && speed > 0.0 && speed != 1.0,
        };
    }

    /// <summary>
    /// For a count with T-0 from the launch provider: the game seconds from the published launch time to now, negative
    /// before it, or null without one. A jump of the game time, as in a time warp, moves the count with it.
    /// </summary>
    public double? PlannedValue()
    {
        double planned = Api.CineCamEvents.PlannedLaunchGameSeconds;
        if (Spec.T0 != CountdownT0Source.LaunchProvider || !double.IsFinite(planned))
            return null;
        return Universe.GetElapsedSeconds() - planned;
    }

    /// <summary>The detail of a row for a new launch time of the provider since the last call, or null when it did not change.</summary>
    public string? ProviderChange()
    {
        Api.CineCamEvents.PlannedLaunchValue launch = Api.CineCamEvents.PlannedLaunch;
        if (Spec.T0 != CountdownT0Source.LaunchProvider || _providerVersion == launch.Version)
            return null;
        _providerVersion = launch.Version;
        double planned = launch.GameSeconds;
        if (!double.IsFinite(planned))
        {
            // No row for a time that was never there in this count.
            bool seen = _providerSeen;
            _providerSeen = false;
            return seen ? "cleared" : null;
        }

        _providerSeen = true;
        return string.Create(CultureInfo.InvariantCulture, $"source={launch.Source}; gameSeconds={planned:F3}; inSeconds={planned - Universe.GetElapsedSeconds():F3}");
    }

    /// <summary>The detail of the ignite step and the log: the sequence and the lead.</summary>
    public string IgniteDetail(int sequence) => Machine.Status == CountdownStatus.Counting
        ? string.Create(CultureInfo.InvariantCulture, $"fires sequence {sequence}; lead={Timing.Frames} frames")
        : string.Create(CultureInfo.InvariantCulture, $"fires sequence {sequence}");

    /// <summary>Keeps the game time of T-0 from the steps of the frame.</summary>
    public void AfterUpdate(IReadOnlyList<CountdownStep> steps, double time)
    {
        foreach (CountdownStep step in steps)
        {
            // T-0 holds until an ignition comes, which then is the zero of the time after T-0.
            double game = Universe.GetElapsedSeconds() - (time - step.Time) * Universe.GetSimulationSpeed();
            if (step.Name == CountdownSteps.T0)
                T0GameSeconds ??= game;
            else if (step.Name is CountdownSteps.Early or CountdownSteps.Ignition)
                T0GameSeconds = game;
            else if (step.Name == CountdownSteps.Start)
                T0GameSeconds = null;
        }
    }

    public CountdownView View(double time) =>
        Machine.Status == CountdownStatus.Armed ? new CountdownView(CountdownStatus.Armed, CountdownStatus.Armed, -Spec.Length, 0.0, Spec.Length)
            : Machine.Track.At(time);

    /// <summary>The game seconds of T-0 for other mods: a forecast while the count runs, the moment itself after it, NaN in a hold.</summary>
    public double T0ForApi(double now) => Machine.Status switch
    {
        CountdownStatus.Counting => Universe.GetElapsedSeconds() - Machine.Value * Math.Max(Universe.GetSimulationSpeed(), 0.0),
        CountdownStatus.Waiting or CountdownStatus.Igniting or CountdownStatus.Flight or CountdownStatus.Liftoff => T0GameSeconds ?? double.NaN,
        _ => double.NaN,
    };
}

/// <summary>The engine start at T-0, with the checks that keep it from firing into a launch that another owner runs.</summary>
internal static class CountdownIgnition
{
    /// <summary>
    /// Why the engine start must not be sent now, or null. Each check stands for a state in which the staging key
    /// would not light the first stage on the pad, or would fight a flight computer that launches by itself.
    /// Vehicle.HasLaunched is no check, because Universe.AssignStartingCrew marks the stock demo vehicles as
    /// launched while they still stand on the pad. Vehicle.IsAnyEngineActive is no check either, because the stock
    /// Rocket stands on the pad with an active engine controller and no thrust.
    /// </summary>
    public static string? Block(Vehicle vehicle, int? sequence, StageGuard guard, double now, out int next)
    {
        SequenceList list = vehicle.Parts.SequenceList;
        next = list.GetNextSequenceNumber();
        if (Api.CineCamEvents.PlannedLaunchSource.Length > 0)
            return "a flight computer has published a launch time, so it owns the launch";
        if (!vehicle.Situation.HasAnyContact())
            return "the vehicle is not on the ground";
        if (list.ActiveSequence != 0 || next < 1)
            return "a sequence has fired already, or no sequence is left";
        if (vehicle.ComputeLiveThrust() > 0f)
            return "an engine runs already";
        if (vehicle.FlightComputer.BurnMode != FlightComputerBurnMode.Manual)
            return "the burn mode is not manual, so a flight computer owns the engines";
        if (ControlBlock(vehicle) is { } control)
            return control;
        if (Universe.GetSimulationSpeed() != 1.0)
            return string.Create(CultureInfo.InvariantCulture, $"the sim speed is {Universe.GetSimulationSpeed()}x, not 1x");
        if (vehicle.GetManualThrottle() <= 0f)
            return "the throttle is 0";
        StageDecision decision = guard.Decide(sequence, next, list.ActiveSequence, now);
        return decision.Verdict switch
        {
            StageVerdict.Fire => null,
            StageVerdict.Wait => "the staging key of an action is still in the input queue",
            _ => decision.Reason,
        };
    }

    /// <summary>
    /// Why the game would undo an engine start or must not see a staging key now, or null. CineCam posts its keys into
    /// InputEvents.VehicleInputBuffer, which Vehicle.ProcessInput applies without the control check of
    /// Vehicle.OnKey (ControlsLockout.AlertIfNoFullControl). After a loss of signal Vehicle.HoldWithoutSignal posts
    /// MainEngineShutdown each frame while the engines are on, so the vehicle would stage on the pad with its engines
    /// off. Vehicle.Signal says only Lost after a comms solve, and CommsNetwork.Explain finds the cause.
    /// </summary>
    public static string? ControlBlock(Vehicle vehicle)
    {
        ControlAuthority authority = vehicle.Authority;
        return authority == ControlAuthority.Full ? null
            : CountdownText.NoFullControl(authority.ToString(), CommsNetwork.Explain(vehicle).Status.ToString());
    }

    /// <summary>The warning a few seconds before T-0 when the engine start cannot light the engines, or null.</summary>
    public static string? Warning(Vehicle vehicle)
    {
        if (Api.CineCamEvents.PlannedLaunchSource.Length > 0)
            return "a flight computer has published a launch time, so the countdown will not start the engines";
        if (ControlBlock(vehicle) is { } control)
            return control;
        if (vehicle.GetManualThrottle() <= 0f)
            return "the throttle is 0, so the engine start at T-0 gives no thrust";
        if (vehicle.FlightComputer.BurnMode != FlightComputerBurnMode.Manual)
            return "the burn mode is not manual, so the countdown will not start the engines";
        return null;
    }

    /// <summary>
    /// Posts the engine start and the staging key into the vehicle input queue in one frame.
    /// Vehicle.ProcessInput sets the engine-on input on the press of InputAction.MainEngineStartup and calls
    /// SequenceList.ActivateNextSequence on the release of InputAction.CameraUp, so the engines of the first
    /// sequence are active and allowed to burn at the same step, as after the keys of the player.
    /// </summary>
    public static void Send(Vehicle vehicle)
    {
        InputEvents.VehicleInputBuffer.Add(new InputEvents.VehicleInputData
        {
            Vehicle = vehicle,
            Action = InputAction.MainEngineStartup,
            KeyAction = GlfwKeyAction.Press,
            Modifiers = default,
        });
        SendStageKey(vehicle);
    }

    // The same input as a release of the staging key of the player, so it stages at the same place in the frame.
    public static void SendStageKey(Vehicle vehicle) =>
        InputEvents.VehicleInputBuffer.Add(new InputEvents.VehicleInputData
        {
            Vehicle = vehicle,
            Action = InputAction.CameraUp,
            KeyAction = GlfwKeyAction.Release,
            Modifiers = default,
        });
}
