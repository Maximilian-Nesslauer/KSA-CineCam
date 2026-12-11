using CineCam.Director;
using CineCam.Director.Assembly;
using CineCam.Director.Countdown;
using CineCam.Editing;

namespace CineCam.Tests;

/// <summary>Tests of the take that the launch sequence makes: its times, the parts that turn off, and the file it is in.</summary>
internal static class LaunchSequenceTests
{
    // A vehicle of 40 m that stands at a point of the world point frame, +X up.
    private static readonly LaunchSequenceInput Standing = new(40.0, 4.0, new Basis3(new V3(0.0, 10.0, -5.0), V3.UnitX, V3.UnitY, V3.UnitZ), null);

    public static void Run(Action<string, Action> check, Action<bool, string> expect)
    {
        check("launch sequence: the assembly, a hold, the count and the launch cameras follow each other", () =>
        {
            LaunchSequenceResult r = LaunchSequence.Build(new LaunchSequenceOptions(), Standing);
            Take take = r.Take;
            expect(take.Name == LaunchSequence.TakeName && take.IsDefault, "name");
            expect(take.Assembly is { TargetDuration: 40.0, Camera: AssemblyCameraMode.Auto, HideVehicle: true } a && a.At.Kind == TriggerKind.Time && a.At.Time == 0.0, "assembly");
            expect(r.CountdownAt == 44.0 && r.T0 == 54.0, $"count at {r.CountdownAt}, T-0 at {r.T0}");
            LaunchCountdown count = take.Countdown!;
            expect(count.Length == 10.0 && count.At!.Time == 44.0 && !count.Ignite && count.T0 == CountdownT0Source.Take, "countdown");
            expect(count.Overlay.Style == CountdownStyle.Minimal && count.Overlay.IsDefault, "the default clock");
            expect(string.Join(",", take.Shots.Select(s => s.Name)) == "opening,count-crane,ground-up,chase", string.Join(",", take.Shots.Select(s => s.Name)));
            expect(take.Shots[0].Duration == 44.0, "the opening lasts to the count");
            Shot pad = take.Shots[2];
            expect(pad.At.Time == 49.0 && pad.Duration == 5.0 + LaunchSequence.ChaseDelay && pad.Target == ShotTarget.Site, $"ground camera at {pad.At.Time} for {pad.Duration}");
            expect(pad.Position.Y < 10.0 && pad.Position.Z < -5.0 && pad.LookAt == new V3(26.0, 10.0, -5.0), "the ground camera stands beside the vehicle and looks up along it");
            Shot chase = take.Shots[3];
            expect(chase.At.Kind == TriggerKind.Event && chase.At.Event == "liftoff" && chase.At.Delay == LaunchSequence.ChaseDelay, "the chase starts on the lift-off");
            expect(chase.Duration == 30.0 - LaunchSequence.ChaseDelay && chase.Transition.Kind == TransitionKind.Blend, "the chase ends 30 s after the lift-off");
            expect(r.Notes.Count == 0, "notes");
        });

        check("launch sequence: a long count has a wide shot and a crane before the ground camera", () =>
        {
            LaunchSequenceResult r = LaunchSequence.Build(new LaunchSequenceOptions { CountdownLength = 30.0 }, Standing);
            expect(string.Join(",", r.Take.Shots.Select(s => s.Name)) == "opening,count-wide,count-crane,ground-up,chase", string.Join(",", r.Take.Shots.Select(s => s.Name)));
            expect(r.Take.Shots[1].At.Time == 44.0 && r.Take.Shots[2].At.Kind == TriggerKind.After, "the crane follows the wide shot");
            expect(Math.Abs(r.Take.Shots[1].Duration + r.Take.Shots[2].Duration - 25.0) < 1e-9 && r.Take.Shots[3].At.Time == 69.0, "the count shots end at the ground camera");
        });

        check("launch sequence: a launch time of a flight computer sets T-0 and never lets CineCam start the engines", () =>
        {
            var options = new LaunchSequenceOptions { Ignite = true };
            LaunchSequenceResult far = LaunchSequence.Build(options, Standing with { ProviderT0 = 120.0 });
            expect(far.T0 == 120.0 && far.CountdownAt == 110.0 && far.Take.Assembly!.TargetDuration == 40.0, $"far: count at {far.CountdownAt}");
            expect(far.Take.Countdown is { T0: CountdownT0Source.LaunchProvider, Ignite: false }, "the provider launches");
            expect(far.Take.Shots[0].Duration == 110.0, "the opening lasts to the count");

            LaunchSequenceResult near = LaunchSequence.Build(new LaunchSequenceOptions(), Standing with { ProviderT0 = 30.0 });
            expect(near.AssemblyLength == 16.0 && near.Take.Assembly!.TargetDuration == 16.0 && near.CountdownAt == 20.0 && near.T0 == 30.0, $"near: assembly {near.AssemblyLength}, count at {near.CountdownAt}");
            expect(near.Notes.Count == 1, "a note says that the assembly is shorter");

            LaunchSequenceResult close = LaunchSequence.Build(new LaunchSequenceOptions(), Standing with { ProviderT0 = 12.0 });
            expect(close.Take.Assembly == null && close.AssemblyLength == 0.0 && close.CountdownAt == 4.0 && close.T0 == 12.0, $"close: count at {close.CountdownAt}");

            LaunchSequenceResult now = LaunchSequence.Build(new LaunchSequenceOptions(), Standing with { ProviderT0 = 6.0 });
            expect(now.Take.Assembly == null && now.CountdownAt == 4.0 && now.T0 == 6.0 && now.Notes.Count == 2, $"now: count at {now.CountdownAt}, notes {now.Notes.Count}");
        });

        check("launch sequence: without the take's own T-0 the countdown can start the engines when the player asks", () =>
        {
            LaunchSequenceResult r = LaunchSequence.Build(new LaunchSequenceOptions { Ignite = true }, Standing);
            expect(r.Take.Countdown is { Ignite: true, T0: CountdownT0Source.Take, OwnsIgnition: true }, "ignite");
        });

        check("launch sequence: each part turns off", () =>
        {
            LaunchSequenceResult bare = LaunchSequence.Build(new LaunchSequenceOptions { Assembly = false, Countdown = false, Hold = 3.0 }, Standing);
            expect(bare.Take.Assembly == null && bare.Take.Countdown == null, "no assembly and no count");
            expect(string.Join(",", bare.Take.Shots.Select(s => s.Name)) == "opening,ground-up,chase" && bare.Take.Shots[1].At.Time == 3.0, "the ground camera after the opening");

            LaunchSequenceResult own = LaunchSequence.Build(new LaunchSequenceOptions { LaunchCameras = false }, Standing);
            Shot last = own.Take.Shots[^1];
            expect(last.Name == "liftoff" && last.At.Event == "liftoff" && last.Duration == 2.0 && last.Position == own.Take.Shots[^2].Position, "the take ends soon after the lift-off on the picture of the ground camera");
            expect(own.Take.Shots[^2].Duration == 5.0 + LaunchSequence.EndAfterLiftoff, "the ground camera ends soon after T-0 too, so the take ends soon after an on-time lift-off");
        });

        check("launch sequence: an aborted count ends the take after the clock showed ABORT, unless a new count or a lift-off came", () =>
        {
            LaunchCountdown spec = LaunchSequence.Build(new LaunchSequenceOptions(), Standing).Take.Countdown!;
            var machine = new CountdownMachine(spec, mayIgnite: false);
            machine.Update(new CountdownInput(44.0, StartDue: true, StartAt: 44.0));
            expect(LaunchSequence.AbortEnd(machine, liftoffSeen: false) == null, "a running count");
            machine.Update(new CountdownInput(46.0, Request: CountdownRequest.Abort));
            expect(machine.Status == CountdownStatus.Aborted && LaunchSequence.AbortEnd(machine, false) == null, "the clock still shows ABORT");
            machine.Update(new CountdownInput(46.0 + CountdownMachine.AbortShowSeconds + 0.1));
            expect(LaunchSequence.AbortEnd(machine, false) is { } reason && reason.Contains(machine.AbortReason, StringComparison.Ordinal), "the take ends after the grace");
            expect(LaunchSequence.AbortEnd(machine, liftoffSeen: true) == null, "a lift-off is still followed");

            var restarted = new CountdownMachine(spec, mayIgnite: false);
            restarted.Update(new CountdownInput(44.0, StartDue: true, StartAt: 44.0));
            restarted.Update(new CountdownInput(46.0, Request: CountdownRequest.Abort));
            restarted.Update(new CountdownInput(48.0, Request: CountdownRequest.Start));
            restarted.Update(new CountdownInput(53.0));
            expect(restarted.Status == CountdownStatus.Counting && LaunchSequence.AbortEnd(restarted, false) == null, "a new count keeps the take");

            // A count that waits at T-0 for a hand launch ends as aborted after the wait.
            var waited = new CountdownMachine(spec, mayIgnite: false);
            waited.Update(new CountdownInput(44.0, StartDue: true, StartAt: 44.0));
            waited.Update(new CountdownInput(54.0 + spec.WaitTimeout + CountdownMachine.AbortShowSeconds + 0.1));
            expect(LaunchSequence.AbortEnd(waited, false) != null, $"the wait timed out: {waited.Status} {waited.AbortReason}");

            var flown = new CountdownMachine(spec, mayIgnite: false);
            flown.Update(new CountdownInput(44.0, StartDue: true, StartAt: 44.0));
            flown.Update(new CountdownInput(55.0, Ignition: true, Liftoff: true));
            flown.Update(new CountdownInput(55.0 + spec.ShowAfter + 1.0));
            expect(flown.Status == CountdownStatus.Done && LaunchSequence.AbortEnd(flown, false) == null, "a flown count is no abort");
        });

        check("launch sequence: the take is valid, plays in the director and keeps its fields in the shot file", () =>
        {
            foreach (LaunchSequenceOptions options in new[]
            {
                new LaunchSequenceOptions(), new LaunchSequenceOptions { CountdownLength = 60.0, Style = CountdownStyle.Webcast },
                new LaunchSequenceOptions { Assembly = false, LaunchCameras = false, HideUi = true },
            })
            {
                Take take = LaunchSequence.Build(options, Standing).Take;
                ShotFile file = LaunchSequence.File(take, options.HideUi);
                ValidationResult valid = ShotFileValidator.Validate(file);
                expect(valid.IsValid, string.Join("; ", valid.Errors));
                _ = new TakeDirector(take, file);
                string text = ShotFileJson.Write(file);
                ShotFile back = ShotFileJson.Parse(text).File;
                expect(ShotFileJson.Write(back) == text, "the file text changed");
                expect(back.HideUi == options.HideUi && back.DefaultTake.Name == LaunchSequence.TakeName, "file fields");
                expect(back.DefaultTake.Countdown?.Overlay.Style == options.Style, "clock style");
            }
        });
    }
}
