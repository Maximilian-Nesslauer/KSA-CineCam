using CineCam.Director.Replay;

namespace CineCam.Director.Countdown;

/// <summary>Where the clock of a replay comes from.</summary>
public enum CountdownSource
{
    /// <summary>The steps that the recording kept.</summary>
    Recorded,

    /// <summary>The recorded ignition is T-0, and the count runs back from it.</summary>
    Ignition,

    /// <summary>The recording has no ignition, so the count starts at the trigger of the take.</summary>
    Trigger,
}

public sealed record CountdownPlan(LaunchCountdown Spec, CountdownTrack Track, CountdownSource Source);

/// <summary>
/// Builds the countdown track of a replay before it plays, so a seek is a look-up. The recorded steps win,
/// because they hold the holds and the aborts of the live count; without them T-0 lands exactly on the
/// recorded ignition; without an ignition the count runs from the trigger of the take to its timeout.
/// </summary>
public static class CountdownReplay
{
    /// <param name="takeTime">Maps a recording time to the take time, see <see cref="ReplayTakePlan.TakeTime"/>.</param>
    /// <param name="end">The take time to which the track is built.</param>
    public static CountdownPlan? Build(LaunchCountdown? spec, IReadOnlyList<ReplayCountdownStep>? recorded,
        IReadOnlyDictionary<string, double> eventTimes, IReadOnlyDictionary<string, string> aliases, Func<double, double> takeTime, double end)
    {
        if (spec == null)
            return null;
        if (recorded is { Count: > 0 } && recorded.Any(step => step.Step == CountdownSteps.Start))
            return new CountdownPlan(spec, FromSteps(spec, recorded, takeTime), CountdownSource.Recorded);

        var machine = new CountdownMachine(spec, mayIgnite: false);
        double finish = end + spec.Length + spec.HoldSeconds + spec.WaitTimeout + spec.ShowAfter + CountdownMachine.AbortShowSeconds + 1.0;
        // Engines that run at the take start give a live count no clock, so the replay shows none either.
        if (eventTimes.TryGetValue("ignition", out double ignition) && ignition <= 0.0)
            return null;
        if (eventTimes.ContainsKey("ignition"))
        {
            double start = ignition - spec.Length - spec.HoldSeconds;
            machine.Update(new CountdownInput(start, StartDue: true));
            machine.Update(new CountdownInput(ignition, Ignition: true));
            if (eventTimes.TryGetValue("liftoff", out double liftoff) && liftoff >= ignition)
                machine.Update(new CountdownInput(liftoff, Liftoff: true));
            machine.Update(new CountdownInput(Math.Max(finish, ignition + spec.ShowAfter + 1.0)));
            return new CountdownPlan(spec, machine.Track, CountdownSource.Ignition);
        }

        if (StartTime(spec, eventTimes, aliases) is not double begin)
            return null;
        machine.Update(new CountdownInput(begin, StartDue: true));
        machine.Update(new CountdownInput(Math.Max(finish, begin + 1.0)));
        return new CountdownPlan(spec, machine.Track, CountdownSource.Trigger);
    }

    /// <summary>The take time at which the trigger of the count is reached, or null for a manual start or an event that did not come.</summary>
    public static double? StartTime(LaunchCountdown spec, IReadOnlyDictionary<string, double> eventTimes, IReadOnlyDictionary<string, string> aliases)
    {
        switch (spec.At)
        {
            case null:
                return null;
            case { Kind: TriggerKind.Event } trigger:
                return EventName.TryResolve(trigger.Event, aliases, out EventName name, out _) && eventTimes.TryGetValue(name.Canonical, out double time)
                    ? time + Math.Max(trigger.Delay, 0.0) : null;
            default:
                return Math.Max(spec.At.Time, 0.0);
        }
    }

    // Between two recorded steps a count runs at the pace that brings it from the value of the first step to the
    // value of the next one, so a speed track of the replay take still lands each step on its recorded moment.
    private static CountdownTrack FromSteps(LaunchCountdown spec, IReadOnlyList<ReplayCountdownStep> recorded, Func<double, double> takeTime)
    {
        var steps = recorded.Select(step => new CountdownStep(step.Step, takeTime(step.Time), step.Value)).ToList();
        double length = -steps.First(step => step.Name == CountdownSteps.Start).Value;
        var track = new CountdownTrack(length > 0.0 ? length : spec.Length);
        double shownAt = steps[0].Time;
        double t0 = double.NaN;
        bool sentEarly = false;
        CountdownStatus status = CountdownStatus.Armed;
        for (int i = 0; i < steps.Count; i++)
        {
            CountdownStep step = steps[i];
            track.AddStep(step);
            double value = step.Value;
            switch (step.Name)
            {
                case CountdownSteps.Start:
                    shownAt = step.Time;
                    status = CountdownStatus.Counting;
                    sentEarly = false;
                    break;
                case CountdownSteps.Resume:
                    status = CountdownStatus.Counting;
                    break;
                case CountdownSteps.Hold:
                    status = CountdownStatus.Hold;
                    break;
                case CountdownSteps.Standby:
                    status = CountdownStatus.Standby;
                    break;
                case CountdownSteps.Retime:
                    status = CountdownStatus.Counting;
                    break;
                // After an engine start before T-0 the clock shows the ignition at T-0, as the live count did.
                case CountdownSteps.T0:
                    status = sentEarly ? CountdownStatus.Igniting : CountdownStatus.Waiting;
                    value = 0.0;
                    break;
                case CountdownSteps.Ignite when status == CountdownStatus.Counting && value < 0.0:
                    sentEarly = true;
                    break;
                case CountdownSteps.Ignite:
                    status = CountdownStatus.Igniting;
                    value = 0.0;
                    break;
                case CountdownSteps.Early:
                case CountdownSteps.Ignition:
                    status = CountdownStatus.Flight;
                    value = 0.0;
                    t0 = step.Time;
                    break;
                case CountdownSteps.Liftoff:
                    status = CountdownStatus.Liftoff;
                    value = double.IsNaN(t0) ? 0.0 : step.Time - t0;
                    break;
                case CountdownSteps.Abort:
                    status = CountdownStatus.Aborted;
                    break;
            }

            double rate = status switch
            {
                CountdownStatus.Counting => Pace(steps, i),
                CountdownStatus.Flight or CountdownStatus.Liftoff => 1.0,
                _ => 0.0,
            };
            track.Add(new CountdownKey(step.Time, value, rate, status, shownAt));

            // The clock fades after the time it shows after the ignition or after an abort, unless the next count starts first.
            double fade = status switch
            {
                CountdownStatus.Aborted => step.Time + CountdownMachine.AbortShowSeconds,
                CountdownStatus.Flight or CountdownStatus.Liftoff => t0 + spec.ShowAfter,
                _ => double.NaN,
            };
            double next = i + 1 < steps.Count ? steps[i + 1].Time : double.PositiveInfinity;
            if (!double.IsNaN(fade) && fade < next)
            {
                track.Add(new CountdownKey(Math.Max(fade, step.Time), status == CountdownStatus.Aborted ? value : fade - t0, 0.0, CountdownStatus.Done, shownAt));
                status = CountdownStatus.Done;
            }
        }

        return track;
    }

    private static double Pace(List<CountdownStep> steps, int index)
    {
        CountdownStep from = steps[index];
        for (int j = index + 1; j < steps.Count; j++)
        {
            CountdownStep to = steps[j];
            // A new launch time moves the value, so the value just before it is not known and the count runs at its own pace.
            if (to.Name == CountdownSteps.Retime)
                return 1.0;
            if (to.Name is CountdownSteps.Hold or CountdownSteps.Standby or CountdownSteps.T0 or CountdownSteps.Early or CountdownSteps.Abort or CountdownSteps.Ignition)
            {
                double target = to.Name is CountdownSteps.T0 or CountdownSteps.Ignition ? 0.0 : to.Value;
                double span = to.Time - from.Time;
                double pace = span > 1e-9 ? (target - from.Value) / span : 1.0;
                return pace > 0.0 && double.IsFinite(pace) ? Math.Min(pace, 1000.0) : 1.0;
            }

            if (to.Name == CountdownSteps.Start)
                break;
        }

        return 1.0;
    }
}
