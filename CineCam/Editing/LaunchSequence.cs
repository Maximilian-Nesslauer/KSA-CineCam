using CineCam.Director;
using CineCam.Director.Assembly;
using CineCam.Director.Countdown;

namespace CineCam.Editing;

/// <summary>The parts of a launch sequence. Each part can be turned off, and the take that it makes can be edited by hand.</summary>
public sealed class LaunchSequenceOptions
{
    public const double MinHold = 0.0;
    public const double MaxHold = 60.0;
    public const double MinAfterLiftoff = 5.0;
    public const double MaxAfterLiftoff = 600.0;

    /// <summary>Builds the vehicle piece by piece with the automatic assembly camera first.</summary>
    public bool Assembly { get; set; } = true;

    /// <summary>The seconds that the assembly lasts.</summary>
    public double AssemblyLength { get; set; } = 40.0;

    /// <summary>The seconds on the finished vehicle before the countdown starts.</summary>
    public double Hold { get; set; } = 4.0;

    public bool Countdown { get; set; } = true;

    public double CountdownLength { get; set; } = LaunchCountdown.DefaultLength;

    /// <summary>The countdown starts the engines at T-0. A flight computer that publishes its launch time always launches itself.</summary>
    public bool Ignite { get; set; }

    public CountdownStyle Style { get; set; } = CountdownStyle.Minimal;

    /// <summary>A ground camera near the pad through the lift-off, then a chase. Off ends the take soon after the lift-off.</summary>
    public bool LaunchCameras { get; set; } = true;

    /// <summary>The seconds after the lift-off at which the take ends.</summary>
    public double AfterLiftoff { get; set; } = 30.0;

    /// <summary>Off by default, so the buttons of the Quick page that hand the camera over stay in reach.</summary>
    public bool HideUi { get; set; }

    public LaunchSequenceOptions Clone() => (LaunchSequenceOptions)MemberwiseClone();
}

/// <summary>
/// The vehicle when the sequence is made. <see cref="Vehicle"/> is the vehicle frame in the world point frame (+X
/// toward the nose, origin at the base), as for <see cref="PresetInput"/>. <see cref="ProviderT0"/> is the time in
/// seconds from now to the launch time that a flight computer published, or null when none did.
/// </summary>
public readonly record struct LaunchSequenceInput(double Height, double Width, Basis3 Vehicle, double? ProviderT0);

/// <summary>The take of a launch sequence and its times in take seconds.</summary>
public sealed record LaunchSequenceResult(Take Take, double AssemblyLength, double CountdownAt, double T0, IReadOnlyList<string> Notes);

/// <summary>
/// Makes the take of a launch sequence: the assembly with its automatic camera, a hold on the finished vehicle, the
/// launch countdown with two shots of the vehicle on the pad, a ground camera near the pad that looks up through the
/// ignition and the lift-off, and a chase that ends a fixed time after the lift-off. The shots after T-0 start on the
/// lift-off event, so a launch that comes late, by hand or from a flight computer, is still followed: the ground
/// camera stands still and waits for it. Nothing here touches the game.
/// </summary>
public static class LaunchSequence
{
    public const string TakeName = "launch-sequence";

    /// <summary>The chase starts this many seconds after the lift-off, about when the vehicle has cleared the pad.</summary>
    public const double ChaseDelay = 3.0;

    /// <summary>Without the launch cameras the take ends this many seconds after the lift-off.</summary>
    public const double EndAfterLiftoff = 2.0;

    /// <summary>The ground camera starts this many seconds before T-0, or at half the count for a shorter count.</summary>
    public const double GroundLead = 5.0;

    // The shortest opening shot without an assembly, so the take does not start with a cut into the count.
    private const double MinOpening = 2.0;

    // The count gets a wide shot and a crane when it has at least this many seconds before the ground camera.
    private const double TwoShotCount = 8.0;

    public static LaunchSequenceResult Build(LaunchSequenceOptions options, LaunchSequenceInput input, string name = TakeName)
    {
        var notes = new List<string>();
        double hold = Math.Clamp(options.Hold, LaunchSequenceOptions.MinHold, LaunchSequenceOptions.MaxHold);
        double assembly = options.Assembly ? Math.Clamp(options.AssemblyLength, TakeAssembly.MinTargetDuration, TakeAssembly.MaxTargetDuration) : 0.0;
        double count = options.Countdown ? Math.Clamp(options.CountdownLength, LaunchCountdown.MinLength, LaunchCountdown.MaxLength) : 0.0;
        double Opening() => assembly > 0.0 ? assembly + hold : Math.Max(hold, MinOpening);

        double countAt = Opening();
        double t0 = countAt + count;
        bool provider = options.Countdown && input.ProviderT0 is double;
        if (provider)
        {
            double planned = Math.Max(input.ProviderT0!.Value, 0.0);
            if (planned < Opening() + count && assembly > 0.0)
            {
                double room = planned - count - hold;
                if (room >= TakeAssembly.MinTargetDuration)
                {
                    assembly = room;
                    notes.Add(UiText.Format("sequence.note_assembly_short", $"The assembly lasts {room:0.#} s, so the countdown ends at the launch time of the flight computer."));
                }
                else
                {
                    assembly = 0.0;
                    notes.Add(UiText.MessageText("sequence.note_assembly_off", "The launch time of the flight computer is too close for the assembly, so the sequence starts with the countdown."));
                }
            }

            t0 = planned;
            countAt = Math.Max(Math.Min(Opening(), planned), planned - count);
            if (planned < count)
                notes.Add(UiText.Format("sequence.note_count_short", $"The flight computer launches in {planned:0.#} s, so the countdown is shorter."));
        }

        double h = Math.Max(input.Height, 8.0);
        double reach = Math.Max(h, 3.0 * Math.Max(input.Width, 1.0));
        Basis3 v = input.Vehicle;
        var take = new Take { Name = name, IsDefault = true };

        if (assembly > 0.0)
            take.Assembly = new TakeAssembly { At = Trigger.AtTime(0.0), TargetDuration = Math.Round(assembly, 2), Camera = AssemblyCameraMode.Auto, HideVehicle = true };

        // The opening turns slowly about the vehicle. The automatic assembly camera moves the camera while the assembly
        // plays and keeps turning about the whole vehicle after it until the count starts, so the shot shows only when the
        // assembly is off.
        Shot opening = ShotEdit.NewShot(ShotType.Orbit);
        opening.Name = "opening";
        opening.Target = ShotTarget.Vehicle;
        opening.Center = V3.Zero;
        opening.Radius = Round(reach * 1.8);
        opening.Height = Round(h * 0.35);
        opening.LookAt = new V3(Round(h * 0.45), 0.0, 0.0);
        opening.StartDeg = 200.0;
        opening.DegPerSec = 3.0;
        opening.Fov = 40.0;
        opening.Duration = Round(Math.Max(countAt, 1.0));
        take.Shots.Add(opening);

        double ground = t0;
        if (options.Countdown)
        {
            take.Countdown = new LaunchCountdown
            {
                Length = count,
                At = Trigger.AtTime(Round(countAt)),
                Ignite = options.Ignite && !provider,
                T0 = provider ? CountdownT0Source.LaunchProvider : CountdownT0Source.Take,
                Overlay = new CountdownOverlaySpec { Style = options.Style },
            };
            ground = Math.Max(countAt, t0 - Math.Min(GroundLead, 0.5 * (t0 - countAt)));
            double span = ground - countAt;
            if (span >= TwoShotCount)
            {
                take.Shots.Add(CountWide(h, reach, Round(countAt), Round(span * 0.5)));
                take.Shots.Add(CountCrane(h, reach, null, Round(span - Round(span * 0.5))));
            }
            else if (span > 0.5)
            {
                take.Shots.Add(CountCrane(h, reach, Round(countAt), Round(span)));
            }
        }

        // A camera on the ground near the pad that looks up along the vehicle. It holds until the chase starts, so it
        // waits for a launch that comes late.
        Shot pad = ShotEdit.NewShot(ShotType.Tripod);
        pad.Name = "ground-up";
        pad.Target = ShotTarget.Site;
        pad.Position = Round(v.ToParent(new V3(1.5, -reach * 0.55, -reach * 0.45)));
        pad.LookAt = Round(v.ToParent(new V3(h * 0.65, 0.0, 0.0)));
        pad.Fov = 62.0;
        pad.At = Trigger.AtTime(Round(ground));
        // Without the chase the take ends with the last shot, so the ground camera ends soon after T-0 as well.
        pad.Duration = Round(Math.Max(t0 - ground, 0.0) + (options.LaunchCameras ? ChaseDelay : EndAfterLiftoff));
        take.Shots.Add(pad);

        double after = Math.Clamp(options.AfterLiftoff, LaunchSequenceOptions.MinAfterLiftoff, LaunchSequenceOptions.MaxAfterLiftoff);
        if (options.LaunchCameras)
        {
            Shot chase = ShotEdit.NewShot(ShotType.Chase);
            chase.Name = "chase";
            chase.Frame = ShotFrame.Vehicle;
            chase.Offset = new V3(Round(-h * 0.9), Round(reach * 0.3), Round(-reach * 0.45));
            chase.LookAt = new V3(Round(h * 0.3), 0.0, 0.0);
            chase.Smoothing = 0.8;
            chase.Fov = 45.0;
            chase.Transition = new Transition { Kind = TransitionKind.Blend, Seconds = 1.5 };
            chase.At = Trigger.OnEvent("liftoff", ChaseDelay);
            chase.Duration = Math.Max(after - ChaseDelay, 2.0);
            take.Shots.Add(chase);
        }
        else
        {
            // The same picture as the ground camera, so the cut does not show. It ends the take soon after the lift-off.
            Shot end = ShotEdit.NewShot(ShotType.Tripod);
            end.Name = "liftoff";
            end.Target = ShotTarget.Site;
            end.Position = pad.Position;
            end.LookAt = pad.LookAt;
            end.Fov = pad.Fov;
            end.At = Trigger.OnEvent("liftoff");
            end.Duration = EndAfterLiftoff;
            take.Shots.Add(end);
        }

        return new LaunchSequenceResult(take, assembly, countAt, t0, notes);
    }

    /// <summary>
    /// The reason to end a take of the sequence after its count was aborted, or null. The shots after T-0 wait for the
    /// lift-off, so without this end the take would run until the player stops it. The take ends once the clock has
    /// shown ABORT, so a new start of the count in that time keeps the take, and a lift-off that came is still followed.
    /// </summary>
    public static string? AbortEnd(CountdownMachine machine, bool liftoffSeen) =>
        machine.AbortShown && !liftoffSeen ? UiText.Format("sequence.end_abort", $"the countdown was aborted: {machine.AbortReason}") : null;

    /// <summary>A shot file with the take alone, for a run that does not change the file of the editor.</summary>
    public static ShotFile File(Take take, bool hideUi)
    {
        var file = new ShotFile { HideUi = hideUi, UsesTakeList = true };
        take.IsDefault = true;
        file.Takes.Add(take);
        return file;
    }

    // A low wide arc of the vehicle on the pad.
    private static Shot CountWide(double h, double reach, double at, double duration)
    {
        Shot shot = ShotEdit.NewShot(ShotType.Orbit);
        shot.Name = "count-wide";
        shot.Target = ShotTarget.Vehicle;
        shot.Center = V3.Zero;
        shot.Radius = Round(reach * 2.2);
        shot.Height = Round(h * 0.12);
        shot.LookAt = new V3(Round(h * 0.5), 0.0, 0.0);
        shot.StartDeg = 230.0;
        shot.DegPerSec = 1.5;
        shot.Fov = 38.0;
        shot.At = Trigger.AtTime(at);
        shot.Duration = duration;
        return shot;
    }

    // A crane that rises along the vehicle. Null for the start follows the shot before.
    private static Shot CountCrane(double h, double reach, double? at, double duration)
    {
        Shot shot = ShotEdit.NewShot(ShotType.Crane);
        shot.Name = "count-crane";
        shot.Target = ShotTarget.Vehicle;
        shot.From = Round(h * 0.2);
        shot.To = Round(h * 0.85);
        shot.Radius = Round(reach * 1.5);
        shot.Azimuth = 300.0;
        shot.Fov = 40.0;
        shot.Ease = Ease.InOut;
        if (at is double start)
            shot.At = Trigger.AtTime(start);
        shot.Duration = duration;
        return shot;
    }

    private static double Round(double value) => Math.Round(value, 2);

    private static V3 Round(V3 v) => new(Round(v.X), Round(v.Y), Round(v.Z));
}
