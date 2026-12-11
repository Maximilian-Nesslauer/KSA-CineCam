using System.Globalization;
using Brutal.Logging;
using CineCam.Core;
using CineCam.Director;
using CineCam.Director.Countdown;
using CineCam.Features.Replay;
using CineCam.Features.Takes;
using KSA;

namespace CineCam.Features.Countdown;

/// <summary>
/// The launch countdown of the Quick page: the same machine as a take, on a real-time clock of its own and
/// without an event log. Its steps go to a flight recording when one runs. A take or a replay ends it.
/// </summary>
internal static class QuickCountdown
{
    // The rise above the ground after which the vehicle counts as lifted off, as for the lift-off event of a take.
    private const double LiftoffRise = 0.5;

    private static CountdownRun? _run;
    private static Vehicle? _vehicle;
    private static double _clockStart;
    private static CountdownRequest _request;
    private static bool _ignitionSeen;
    private static bool _liftoffSeen;
    private static double _groundAltitude;
    private static readonly StageGuard Guard = new();

    public static CountdownRun? Current => _run;

    /// <summary>The next count ends at the launch time of the flight computer, for this game.</summary>
    public static bool UseLaunchProvider { get; set; }

    /// <summary>The seconds of the clock of the countdown.</summary>
    public static double Seconds => _run == null ? 0.0 : TakeRunner.ClockSeconds - _clockStart;

    /// <summary>The last thing that happened, for the Quick page.</summary>
    public static string Status { get; private set; } = "";

    /// <summary>Why a countdown cannot start now, or null.</summary>
    public static string? StartBlock()
    {
        if (TakeRunner.IsRunning)
            return UiText.MessageText("text.countdown_quick_take", "A take runs. Its own countdown is in its take setup.");
        if (ReplaySession.IsPlayingBack)
            return UiText.MessageText("text.countdown_quick_replay", "A replay is open.");
        if (Program.Editor != null || Program.ControlledVehicle is not { IsDisposed: false })
            return UiText.MessageText("text.d2d6a7832312", "Select a vehicle in flight.");
        return null;
    }

    public static void Request(CountdownRequest request)
    {
        if (request == CountdownRequest.Start && (_run == null || _run.Machine.CanStart))
        {
            Begin();
            return;
        }

        if (_run != null)
            _request = request;
    }

    public static void Toggle()
    {
        CountdownStatus status = _run?.Machine.Status ?? CountdownStatus.Off;
        Request(status switch
        {
            CountdownStatus.Counting when _run!.Machine.CanHold => CountdownRequest.Hold,
            CountdownStatus.Counting => CountdownRequest.None,
            CountdownStatus.Hold => CountdownRequest.Resume,
            CountdownStatus.Standby or CountdownStatus.Waiting or CountdownStatus.Igniting or CountdownStatus.Flight or CountdownStatus.Liftoff => CountdownRequest.None,
            _ => CountdownRequest.Start,
        });
    }

    public static void Stop(string reason)
    {
        if (_run == null)
            return;
        _run = null;
        _vehicle = null;
        _request = CountdownRequest.None;
        CineCam.Api.CineCamEvents.SetCountdown("", 0.0, 0.0, 0.0);
        Status = UiText.Concat(UiText.MessageText("text.countdown_quick_stopped", "Countdown stopped: "), reason);
    }

    /// <summary>Runs at the end of each frame, after the game stepped.</summary>
    public static void OnFrameEnd()
    {
        if (_run is not { } run)
            return;
        try
        {
            Tick(run);
        }
        catch (Exception ex)
        {
            LogHelper.ErrorOnce("quick-countdown", $"[CineCam] Error in the countdown of the Quick page: {ex}");
            Stop(UiText.MessageText("text.6c0dc760e83d", "an error, see the log"));
        }
    }

    // Must not touch ImGui. It runs when the mod unloads.
    public static void Shutdown()
    {
        Stop(UiText.MessageText("text.980de862a114", "the mod unloaded"));
        Status = "";
    }

    private static void Begin()
    {
        if (StartBlock() is { } block)
        {
            Status = block;
            return;
        }

        var spec = new LaunchCountdown
        {
            Length = CineCamSettings.QuickCountdownLength, Ignite = CineCamSettings.QuickCountdownIgnite, At = null,
            T0 = UseLaunchProvider ? CountdownT0Source.LaunchProvider : CountdownT0Source.Take,
        };
        _run = new CountdownRun(spec, mayIgnite: true, Program.ControlledVehicle?.Id ?? "");
        _vehicle = Program.ControlledVehicle;
        _clockStart = TakeRunner.ClockSeconds;
        _request = CountdownRequest.Start;
        _ignitionSeen = false;
        _liftoffSeen = false;
        _groundAltitude = _vehicle!.GetBarometricAltitude();
        Guard.Reset();
        Status = "";
        if (spec.OwnsIgnition)
            DefaultCategory.Log.Info("[CineCam] The countdown of the Quick page starts the engines at T-0. Do not use it together with a flight computer that launches by itself.");
    }

    private static void Tick(CountdownRun run)
    {
        Vehicle? vehicle = _vehicle;
        if (TakeRunner.IsRunning || ReplaySession.IsPlayingBack || Program.Editor != null || vehicle == null || vehicle.IsDisposed
            || !ReferenceEquals(Program.ControlledVehicle, vehicle))
        {
            Stop(UiText.MessageText("text.countdown_quick_vehicle", "the vehicle, the scene or the camera changed"));
            return;
        }

        double t = Seconds;
        bool ignition = false, liftoff = false;
        if (!_ignitionSeen && vehicle.ComputeLiveThrust() > 0f)
            _ignitionSeen = ignition = true;
        bool contact = vehicle.Situation.HasAnyContact();
        double altitude = vehicle.GetBarometricAltitude();
        if (contact)
            _groundAltitude = altitude;
        else if (_ignitionSeen && !_liftoffSeen && altitude - _groundAltitude >= LiftoffRise)
            _liftoffSeen = liftoff = true;

        CountdownRequest request = _request;
        _request = CountdownRequest.None;
        bool running = Universe.GetSimulationSpeed() > 0.0;
        CountdownInput input = run.Frame(new CountdownInput(t, running, Ignition: ignition, Liftoff: liftoff, Request: request), out int? measured);
        if (measured is int frames)
            DefaultCategory.Log.Info(FormattableString.Invariant($"[CineCam] The first thrust came {frames} frames after the engine start of the Quick countdown, which went out {run.Timing.Frames} frames before T-0."));
        if (run.ProviderChange() is { } provider)
            DefaultCategory.Log.Info($"[CineCam] Quick countdown: the launch time of the flight computer: {provider}.");
        Handle(run, run.Machine.Update(input), t);
        if (!ReferenceEquals(_run, run))
            return;
        if (run.Machine.RefusedRequest)
            Status = UiText.MessageText("text.countdown_provider_no_hold_quick", "The flight computer sets T-0, so the countdown does not hold.");
        if (run.Machine.WantsIgnite)
        {
            if (CountdownIgnition.Block(vehicle, null, Guard, t, out int next) is { } block)
            {
                Status = UiText.Concat(UiText.MessageText("text.countdown_quick_no_ignite", "The countdown did not start the engines: "), block);
                DefaultCategory.Log.Warning($"[CineCam] The countdown of the Quick page did not start the engines: {block}.");
                Handle(run, run.Machine.Abort(t, block), t);
            }
            else
            {
                CountdownIgnition.Send(vehicle);
                run.Timing.Sent();
                Handle(run, run.Machine.IgniteSent(t, run.IgniteDetail(next)), t);
            }

            if (!ReferenceEquals(_run, run))
                return;
        }

        if (run.Spec.OwnsIgnition && !run.IgniteWarned && run.Machine.Status == CountdownStatus.Counting && run.Machine.Value >= Math.Max(-10.0, -run.Spec.Length)
            && CountdownIgnition.Warning(vehicle) is { } warning)
        {
            run.IgniteWarned = true;
            Status = UiText.Concat(UiText.MessageText("text.countdown_quick_warning", "Countdown: "), warning);
            DefaultCategory.Log.Warning($"[CineCam] Countdown: {warning}.");
        }

        CountdownView view = run.View(t);
        CineCam.Api.CineCamEvents.SetCountdown(view.Visible ? CountdownText.StatusName(view.Status == CountdownStatus.Done ? view.Face : view.Status) : "",
            view.Value, view.Length, run.T0ForApi(t));
        if (run.Machine.Status == CountdownStatus.Done && !view.Visible)
            Stop(UiText.MessageText("text.countdown_quick_done", "the clock is done"));
    }

    private static void Handle(CountdownRun run, IReadOnlyList<CountdownStep> steps, double t)
    {
        if (steps.Count == 0)
            return;
        var copy = steps.ToList();
        run.AfterUpdate(copy, t);
        double speed = Universe.GetSimulationSpeed();
        foreach (CountdownStep step in copy)
        {
            DefaultCategory.Log.Info(string.Create(CultureInfo.InvariantCulture,
                $"[CineCam] Quick countdown {step.Name} at {CountdownText.Clock(step.Value, step.Name is CountdownSteps.Liftoff)}{(step.Detail.Length > 0 ? ": " + step.Detail : "")}."));
            ReplaySession.AddCountdownStep(step.Name, step.Value, (t - step.Time) * speed);
            ApiFeed.QuickCountdown(step);
            if (!ReferenceEquals(_run, run))
                return;
        }
    }
}
