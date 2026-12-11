using CineCam.Director;
using CineCam.Editing;
using CineCam.Features.Quick;
using CineCam.Features.Takes;

namespace CineCam.Features.Ui;

/// <summary>The launch sequence on the Quick page, and the template of it for a new take in the editor.</summary>
internal static class LaunchSequencePanel
{
    public static readonly string NewTakeTip = UiText.MessageText("sequence.new_take_tip",
        "Adds a take for the vehicle where it stands now: the assembly, a hold, the launch countdown, a ground camera and a chase. Change any shot or part of it by hand.");

    public static void DrawQuick()
    {
        Widgets.Section(UiText.MessageText("sequence.title", "Launch sequence"));
        LaunchSequenceOptions o = QuickSequence.Options;
        bool running = QuickSequence.IsRunning;

        string? block = running ? null : QuickSequence.Block();
        if (running)
        {
            if (Widgets.Button(UiText.MessageText("sequence.stop", "STOP SEQUENCE"), true,
                    UiText.MessageText("sequence.stop_tip", "Ends the take of the sequence and gives the camera back. The start and stop key does the same."), Widgets.Tone.Danger))
                QuickSequence.Stop();
            Widgets.SameLine();
            bool free = TakeRunner.FreeCameraOn;
            if (Widgets.Button(free ? UiText.MessageText("sequence.camera_back", "SEQUENCE CAMERA") : UiText.MessageText("sequence.camera_mine", "MY CAMERA"), true,
                    free ? UiText.MessageText("sequence.camera_back_tip", "The cameras of the sequence move the camera again.")
                    : UiText.MessageText("sequence.camera_mine_tip", "Gives you the free camera of the game while the sequence goes on: the assembly, the countdown and the launch go on, and only the camera is yours.")))
                TakeRunner.RequestFreeCamera(!free);
            if (TakeRunner.Current?.LaunchCountdown is { } run)
            {
                CountdownPanel.DrawControls(run, TakeRunner.RequestCountdown, "q3");
                Widgets.Label(CountdownPanel.ClockLine(run.View(TakeRunner.Current.Seconds)), Widgets.GoodColor);
            }
        }
        else if (Widgets.Button(UiText.MessageText("sequence.start", "START SEQUENCE"), block == null,
                     block ?? UiText.MessageText("sequence.start_tip", "Plays the parts that are on below as one take for the vehicle on the pad."), Widgets.Tone.Primary))
        {
            QuickSequence.Start();
        }

        if (!running)
        {
            // After a launch the vehicle is in the air, so the take that ran goes to the editor, which its replay plays.
            Take? ran = block != null ? QuickSequence.LastTake : null;
            Widgets.SameLine();
            if (Widgets.Button(UiText.MessageText("sequence.to_editor", "COPY TO EDITOR"), block == null || ran != null,
                    ran != null ? UiText.MessageText("sequence.to_editor_ran_tip", "Adds the take of the last sequence to the shot file of the Editor, so the replay of its recording can play it and every shot can be changed by hand.")
                    : block ?? UiText.MessageText("sequence.to_editor_tip", "Adds the same take to the shot file of the Editor, where every shot, time and part can be changed by hand.")))
            {
                if (ran != null)
                    CopyRan(CineCamWindow.EditorSession, ran);
                else
                    AddToEditor(CineCamWindow.EditorSession);
            }
        }

        if (QuickSequence.Status.Length > 0)
            Widgets.Muted(QuickSequence.Status);

        bool assembly = o.Assembly;
        if (Widgets.Check(UiText.MessageText("sequence.assembly", "Build the vehicle first"), ref assembly,
                UiText.MessageText("sequence.assembly_tip", "The assembly with its automatic camera, as the Assembly camera shows it.")))
            o.Assembly = assembly;
        if (o.Assembly)
        {
            double length = o.AssemblyLength;
            if (Widgets.Num(UiText.MessageText("sequence.assembly_length", "Assembly length (s)"), ref length, 0.5f, Director.Assembly.TakeAssembly.MinTargetDuration, 600.0, "%.0f"))
                o.AssemblyLength = length;
        }

        double hold = o.Hold;
        if (Widgets.Num(UiText.MessageText("sequence.hold", "Hold on the vehicle (s)"), ref hold, 0.1f, LaunchSequenceOptions.MinHold, LaunchSequenceOptions.MaxHold, "%.1f",
                UiText.MessageText("sequence.hold_tip", "The seconds on the finished vehicle before the countdown starts.")))
            o.Hold = hold;
        bool countdown = o.Countdown;
        if (Widgets.Check(UiText.MessageText("sequence.countdown", "Launch countdown"), ref countdown,
                UiText.MessageText("sequence.countdown_tip", "The length, the clock look and the engine start come from the Launch countdown settings above.")))
            o.Countdown = countdown;
        bool cameras = o.LaunchCameras;
        if (Widgets.Check(UiText.MessageText("sequence.cameras", "Launch cameras"), ref cameras,
                UiText.MessageText("sequence.cameras_tip", "A ground camera near the pad that looks up through the lift-off, then a chase. Off ends the sequence two seconds after the lift-off.")))
            o.LaunchCameras = cameras;
        if (o.LaunchCameras)
        {
            double after = o.AfterLiftoff;
            if (Widgets.Num(UiText.MessageText("sequence.after", "End after the lift-off (s)"), ref after, 0.5f, LaunchSequenceOptions.MinAfterLiftoff, LaunchSequenceOptions.MaxAfterLiftoff, "%.0f"))
                o.AfterLiftoff = after;
        }

        bool hide = o.HideUi;
        if (Widgets.Check(UiText.MessageText("sequence.hide_ui", "Hide the game interface"), ref hide,
                UiText.MessageText("sequence.hide_ui_tip", "Hides the game interface and this window while the sequence runs. The keys and the console command cinecam_camera still work.")))
            o.HideUi = hide;

        // The same check as QuickSequence.Make, so the note says what the sequence will do.
        Api.CineCamEvents.PlannedLaunchValue launch = Api.CineCamEvents.PlannedLaunch;
        double now = KSA.Universe.GetElapsedSeconds();
        Widgets.Muted(launch.SecondsAhead(now) != null
            ? UiText.Format("text.sequence_provider_note", $"{launch.Source} published a launch time, so the countdown ends there and the flight computer launches.")
            : launch.HasPassed(now) && CineCam.Core.CineCamSettings.QuickCountdownIgnite
            ? UiText.Format("text.sequence_provider_passed_ignite_note", $"{launch.Source} published a launch time that has passed. While that time stays published, the countdown does not start the engines and stops as aborted at T-0.")
            : launch.HasPassed(now)
            ? UiText.Format("text.sequence_provider_passed_note", $"{launch.Source} published a launch time that has passed, so the countdown does not end there. Launch by hand at T-0.")
            : CineCam.Core.CineCamSettings.QuickCountdownIgnite
                ? UiText.MessageText("sequence.ignite_note", "The countdown starts the engines at T-0.")
                : UiText.MessageText("sequence.manual_note", "Launch by hand at T-0, or let a flight computer launch. The countdown waits for the ignition."));
        Widgets.Muted(UiText.MessageText("sequence.manual_help", "While it runs, the countdown key holds and resumes the count, and the start and stop key ends the sequence."));
    }

    private static void CopyRan(EditSession session, Take ran)
    {
        Take copy = ShotEdit.Clone(ran, ran.Name);
        session.AddMadeTake(copy);
        session.SetMessage(UiText.Format("text.sequence_added", $"Added the take \"{copy.Name}\". Save to keep it."), false);
    }

    /// <summary>Adds the take of a launch sequence for the controlled vehicle to the editor and selects it.</summary>
    public static void AddToEditor(EditSession session)
    {
        if (QuickSequence.Block() is { } block)
        {
            session.SetMessage(block, true);
            return;
        }

        LaunchSequenceResult? made = QuickSequence.Make(LaunchSequence.TakeName, out string problem);
        if (made == null)
        {
            session.SetMessage(problem, true);
            return;
        }

        session.AddMadeTake(made.Take);
        string added = UiText.Format("text.sequence_added", $"Added the take \"{made.Take.Name}\". Save to keep it.");
        session.SetMessage(made.Notes.Count > 0 ? UiText.Concat(UiText.Concat(added, " "), string.Join(" ", made.Notes)) : added, false);
    }
}
