using System.Globalization;
using Brutal.Logging;
using CineCam.Director;
using CineCam.Director.Countdown;
using CineCam.Features.Countdown;
using CineCam.Core;
using CineCam.Features.Replay;
using KSA;

namespace CineCam.Features.Takes;

internal static partial class TakeRunner
{
    #region Launch countdown

    // A warning before T-0 leaves the player time to raise the throttle.
    private const double IgniteWarningValue = -10.0;

    private static CountdownRequest _countdownRequest;

    /// <summary>True while a take runs whose launch countdown takes requests.</summary>
    public static bool HasLaunchCountdown => _take is { Preview: null, LaunchCountdown: not null };

    /// <summary>A request from a key, the console or a button. Without a take countdown it goes to the Quick page.</summary>
    public static void RequestCountdown(CountdownRequest request)
    {
        if (HasLaunchCountdown)
            _countdownRequest = request;
        else
            QuickCountdown.Request(request);
    }

    /// <summary>The countdown key: it starts a count that waits for the player, holds a running one and resumes a held one.</summary>
    public static void ToggleCountdown()
    {
        if (_take is { Preview: null, LaunchCountdown: { } run })
        {
            _countdownRequest = run.Machine.Status switch
            {
                CountdownStatus.Counting when run.Machine.CanHold => CountdownRequest.Hold,
                CountdownStatus.Counting => CountdownRequest.None,
                CountdownStatus.Hold => CountdownRequest.Resume,
                _ when run.Machine.CanStart => CountdownRequest.Start,
                _ => CountdownRequest.None,
            };
            return;
        }

        if (_take == null)
            QuickCountdown.Toggle();
    }

    private static void StartLaunchCountdown(ActiveTake take)
    {
        if (take.Take.Countdown is not { } spec || take.Preview != null)
            return;
        QuickCountdown.Stop("a take starts");
        _countdownRequest = CountdownRequest.None;
        take.LaunchCountdown = new CountdownRun(spec, mayIgnite: !take.DryRun, take.Vehicle.Vehicle.Id ?? "");
        string start = spec.At == null ? "manual" : spec.At.Kind == TriggerKind.Event
            ? string.Create(CultureInfo.InvariantCulture, $"event {spec.At.Event} + {spec.At.Delay} s") : string.Create(CultureInfo.InvariantCulture, $"{spec.At.Time} s");
        WriteRow(take, "info", "countdown", string.Create(CultureInfo.InvariantCulture,
            $"length={spec.Length}; start={start}; t0={ShotFileJson.T0Text(spec.T0)}; ignite={spec.OwnsIgnition && !take.DryRun}; lead={take.LaunchCountdown.Timing.Frames}; holds={spec.Holds.Count}"));
        if (spec.T0 == CountdownT0Source.LaunchProvider)
            DefaultCategory.Log.Info("[CineCam] The countdown of the take ends at the launch time of the flight computer. It does not start the engines, and it does not hold.");
        else if (spec.Ignite && !take.DryRun)
            DefaultCategory.Log.Info(FormattableString.Invariant($"[CineCam] The countdown of the take starts the engines {take.LaunchCountdown.Timing.Frames} frames before T-0, so that they push at T-0. Do not use it together with a flight computer that launches by itself."));
    }

    // Runs in the frame of the director after the flight events, so the API gives the events, then the
    // countdown steps, then the shots and the cues.
    private static void TickLaunchCountdown(ActiveTake take, double t, DirectorFrame frame)
    {
        if (take.LaunchCountdown is not { } run)
            return;
        CountdownRequest request = _countdownRequest;
        _countdownRequest = CountdownRequest.None;
        double? due = StartDue(take, run.Spec, t);
        var input = new CountdownInput(t,
            Running: Universe.GetSimulationSpeed() > 0.0,
            StartDue: due != null,
            Ignition: frame.NewEvents.Any(e => e.Name == "ignition"),
            Liftoff: frame.NewEvents.Any(e => e.Name == "liftoff"),
            Request: request,
            StartAt: due);
        input = run.Frame(input, out int? measured);
        if (run.ProviderChange() is { } provider)
        {
            WriteRow(take, "countdown", "provider", provider, t);
            DefaultCategory.Log.Info($"[CineCam] Countdown: the launch time of the flight computer: {provider}.");
        }

        if (measured is int frames)
        {
            string lead = FormattableString.Invariant($"frames={frames}; lead={run.Timing.Frames}");
            WriteRow(take, "info", "ignitionLead", lead, t);
            DefaultCategory.Log.Info(FormattableString.Invariant($"[CineCam] The first thrust came {frames} frames after the engine start of the countdown, which went out {run.Timing.Frames} frames before T-0."));
        }

        if (!HandleSteps(take, run, run.Machine.Update(input), t))
            return;
        if (run.Machine.RefusedRequest && !run.RefusalNoted)
        {
            run.RefusalNoted = true;
            string note = UiText.MessageText("text.countdown_provider_no_hold", "the flight computer sets T-0, so the countdown does not hold");
            DefaultCategory.Log.Info($"[CineCam] Countdown: {note}.");
            WriteRow(take, "warning", "countdown", note, t);
        }

        if (run.Machine.WantsIgnite && !HandleSteps(take, run, Ignite(take, run, t), t))
            return;

        if (run.Spec.OwnsIgnition && !take.DryRun && !run.IgniteWarned && run.Machine.Status == CountdownStatus.Counting
            && run.Machine.Value >= Math.Max(IgniteWarningValue, -run.Spec.Length) && CountdownIgnition.Warning(take.Vehicle.Vehicle) is { } warning)
        {
            run.IgniteWarned = true;
            DefaultCategory.Log.Warning($"[CineCam] Countdown: {warning}.");
            WriteRow(take, "warning", "countdown", warning, t);
        }

        ApiFeed.CountdownState(run.View(t), run.T0ForApi(t));
    }

    // Returns false when a handler of another mod ended the take.
    private static bool HandleSteps(ActiveTake take, CountdownRun run, IReadOnlyList<CountdownStep> steps, double t)
    {
        if (steps.Count == 0)
            return true;
        var copy = steps.ToList();
        run.AfterUpdate(copy, t);
        double speed = Universe.GetSimulationSpeed();
        foreach (CountdownStep step in copy)
        {
            string detail = string.Create(CultureInfo.InvariantCulture, $"value={step.Value:F3}{(step.Detail.Length > 0 ? "; " + step.Detail : "")}");
            WriteRow(take, "countdown", step.Name, detail, step.Time);
            DefaultCategory.Log.Info(string.Create(CultureInfo.InvariantCulture, $"[CineCam] Countdown {step.Name} at {CountdownText.Clock(step.Value, step.Name is CountdownSteps.Liftoff)}{(step.Detail.Length > 0 ? ": " + step.Detail : "")}."));
            if (!take.DryRun)
                ReplaySession.AddCountdownStep(step.Name, step.Value, (t - step.Time) * speed);
            ApiFeed.LiveCountdown(step);
            if (!ReferenceEquals(_take, take))
                return false;
        }

        return true;
    }

    // Every check runs in the frame of the send, because the state of the vehicle can change during the count.
    private static IReadOnlyList<CountdownStep> Ignite(ActiveTake take, CountdownRun run, double t)
    {
        Vehicle vehicle = take.Vehicle.Vehicle;
        if (vehicle.IsDisposed)
            return run.Machine.Abort(t, "the vehicle of the take is gone");
        if (CountdownIgnition.Block(vehicle, run.Spec.Sequence, take.StageGuard, t, out int next) is { } block)
        {
            DefaultCategory.Log.Warning($"[CineCam] The countdown did not start the engines: {block}.");
            return run.Machine.Abort(t, block);
        }

        CountdownIgnition.Send(vehicle);
        run.Timing.Sent();
        string detail = run.IgniteDetail(next);
        DefaultCategory.Log.Info(string.Create(CultureInfo.InvariantCulture,
            $"[CineCam] The countdown sent the engine start and the staging key for sequence {next} at {CountdownText.Clock(run.Machine.Value, false)}."));
        return run.Machine.IgniteSent(t, detail);
    }

    // The reason to end a take of a launch sequence whose count was aborted, or null. It also goes to the Quick page.
    private static string? AbortEnd(ActiveTake take)
    {
        if (!take.EndWhenAborted || take.LaunchCountdown is not { } run
            || Editing.LaunchSequence.AbortEnd(run.Machine, take.Director.Events.Seen.ContainsKey("liftoff")) is not { } reason)
            return null;
        if (!take.DryRun)
            MadeFileNote = (take.File, UiText.Format("sequence.status_abort", $"The countdown was aborted ({run.Machine.AbortReason}), so the sequence ended."));
        return reason;
    }

    // The take time at which the trigger of the count came, once it came, or null.
    private static double? StartDue(ActiveTake take, LaunchCountdown spec, double t)
    {
        switch (spec.At)
        {
            case null:
                return null;
            case { Kind: TriggerKind.Event } trigger:
                return EventName.TryResolve(trigger.Event, take.File.Events, out EventName name, out _)
                    && take.Director.Events.Seen.TryGetValue(name.Canonical, out double seen) && t >= seen + trigger.Delay
                    ? Math.Max(seen + trigger.Delay, 0.0) : null;
            default:
                return t >= spec.At.Time ? Math.Max(spec.At.Time, 0.0) : null;
        }
    }

    private static void EndLaunchCountdown(ActiveTake take)
    {
        _countdownRequest = CountdownRequest.None;
        take.LaunchCountdown = null;
    }

    #endregion
}
