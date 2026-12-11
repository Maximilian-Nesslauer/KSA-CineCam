using System.Text.Json;
using CineCam.Director;
using CineCam.Director.Countdown;
using CineCam.Director.Replay;

/// <summary>The launch countdown: the shot file, the state machine, its track, the text, and the replay.</summary>
static class CountdownTests
{
    public static void Run(Action<string, Action> check, Action<bool, string> expect)
    {
        static bool Near(double a, double b, double tolerance = 1e-6) => Math.Abs(a - b) <= tolerance;

        static string Names(IEnumerable<CountdownStep> steps) => string.Join(",", steps.Select(s => s.Name));

        // Runs a machine at a fixed frame step from 0 to the end and gives the steps with their times.
        static List<CountdownStep> Drive(CountdownMachine machine, double step, double end, Func<double, CountdownInput>? input = null)
        {
            var steps = new List<CountdownStep>();
            for (int k = 0; ; k++)
            {
                double t = Math.Min(k * step, end);
                CountdownInput frame = input?.Invoke(t) ?? new CountdownInput(t, StartDue: t >= 0.0);
                steps.AddRange(machine.Update(frame with { Time = t }));
                if (t >= end)
                    break;
            }

            return steps;
        }

        static LaunchCountdown Spec(double length = 10.0, params (double At, double Seconds)[] holds)
        {
            var spec = new LaunchCountdown { Length = length };
            foreach (var (at, seconds) in holds)
                spec.Holds.Add(new CountdownHold { At = at, Seconds = seconds });
            return spec;
        }

        #region Shot file

        const string full = """
        {
          "formatVersion": 2,
          "takes": [
            {
              "name": "launch",
              "camera": [ { "type": "tripod", "position": [1, 2, 3], "lookAt": [0, 0, 0], "duration": 5 } ],
              "countdown": {
                "length": 30,
                "at": { "event": "mark", "delay": 2 },
                "ignite": true,
                "sequence": 1,
                "holds": [ { "at": -10, "seconds": 8, "note": "kept" } ],
                "showAfter": 12,
                "waitTimeout": 15,
                "voice": "archive",
                "chatter": false,
                "volume": 0.5,
                "overlay": { "show": true, "position": "bottom-left", "style": "glass", "scale": 1.5, "caption": false, "tint": "kept" },
                "future": { "kept": true }
              }
            }
          ]
        }
        """;

        check("countdown: the shot file reads every field and keeps the unknown ones", () =>
        {
            Take take = ShotFileJson.Parse(full).File.Takes[0];
            LaunchCountdown c = take.Countdown ?? throw new InvalidOperationException("no countdown");
            expect(c.Length == 30 && c.At is { Kind: TriggerKind.Event, Event: "mark", Delay: 2 } && c.Ignite && c.Sequence == 1, "count and trigger");
            expect(c.Holds.Count == 1 && c.Holds[0].At == -10 && c.Holds[0].Seconds == 8 && c.Holds[0].Extras.ContainsKey("note"), "hold");
            expect(c.ShowAfter == 12 && c.WaitTimeout == 15, "times");
            expect(c.Overlay is { Position: CountdownPosition.BottomLeft, Style: CountdownStyle.Glass, Scale: 1.5 } && c.Overlay.Extras.ContainsKey("tint"), "overlay");
            expect(c.Extras.ContainsKey("future"), "unknown field of the countdown");
            expect(!take.Extras.ContainsKey("countdown"), "the countdown is no unknown field of the take");
        });

        check("countdown: a written file reads back the same and keeps the format version", () =>
        {
            ShotFile file = ShotFileJson.Parse(full).File;
            string written = ShotFileJson.Write(file);
            ShotFile again = ShotFileJson.Parse(written).File;
            expect(ShotFileJson.Write(again) == written, "a second write is equal");
            using JsonDocument document = JsonDocument.Parse(written);
            expect(document.RootElement.GetProperty("formatVersion").GetInt32() == ShotFile.CurrentFormatVersion, "format version");
            // An older CineCam keeps an unknown field of a take, so the countdown must sit in the take object.
            JsonElement countdown = document.RootElement.GetProperty("takes")[0].GetProperty("countdown");
            expect(countdown.GetProperty("overlay").GetProperty("position").GetString() == "bottom-left", "position text");
            expect(countdown.GetProperty("overlay").GetProperty("style").GetString() == "glass", "style text");
            expect(countdown.GetProperty("holds")[0].GetProperty("note").GetString() == "kept", "extras of a hold");
        });

        check("countdown: the sound fields of a file from another CineCam stay unknown fields and are written back unchanged", () =>
        {
            ShotFile file = ShotFileJson.Parse(full).File;
            LaunchCountdown c = file.Takes[0].Countdown!;
            expect(c.Extras.ContainsKey("voice") && c.Extras.ContainsKey("chatter") && c.Extras.ContainsKey("volume"), "voice, chatter and volume are unknown fields of the countdown");
            expect(c.Overlay.Extras.ContainsKey("caption"), "caption is an unknown field of the overlay");
            using JsonDocument written = JsonDocument.Parse(ShotFileJson.Write(file));
            JsonElement countdown = written.RootElement.GetProperty("takes")[0].GetProperty("countdown");
            expect(countdown.GetProperty("voice").GetString() == "archive", "voice written back");
            expect(countdown.GetProperty("chatter").ValueKind == JsonValueKind.False, "chatter written back");
            expect(countdown.GetProperty("volume").GetDouble() == 0.5, "volume written back");
            expect(countdown.GetProperty("overlay").GetProperty("caption").ValueKind == JsonValueKind.False, "caption written back");
            LaunchCountdown copy = c.Clone();
            expect(copy.Extras["voice"].GetString() == "archive" && copy.Overlay.Extras.ContainsKey("caption"), "a copy keeps them");

            const string odd = """{ "camera": [ { "type": "tripod", "position": [1, 2, 3], "lookAt": [0, 0, 0], "duration": 5 } ], "countdown": { "voice": "no such pack!", "volume": 7 } }""";
            ShotFileReadResult parsed = ShotFileJson.Parse(odd);
            expect(parsed.File.DefaultTake.Countdown!.Extras.Count == 2, "a value that the other CineCam would refuse is kept as it is");
        });

        check("countdown: a manual start, the defaults and a single take file", () =>
        {
            const string single = """
            { "camera": [ { "type": "tripod", "position": [1, 2, 3], "lookAt": [0, 0, 0], "duration": 5 } ],
              "countdown": { "at": "manual" } }
            """;
            ShotFile file = ShotFileJson.Parse(single).File;
            LaunchCountdown c = file.DefaultTake.Countdown!;
            expect(c.At == null && c.Length == LaunchCountdown.DefaultLength && !c.Ignite && c.Extras.Count == 0 && c.Overlay.IsDefault
                && c.Overlay.Style == CountdownStyle.Minimal, "defaults");
            expect(!file.Extras.ContainsKey("countdown"), "read as a field of the take");
            string written = ShotFileJson.Write(file);
            expect(written.Contains("\"at\": \"manual\"") && !written.Contains("\"takes\""), "written in the single take form");

            const string plain = """{ "camera": [ { "type": "tripod", "position": [1, 2, 3], "lookAt": [0, 0, 0], "duration": 5 } ], "countdown": {} }""";
            LaunchCountdown d = ShotFileJson.Parse(plain).File.DefaultTake.Countdown!;
            expect(d.At is { Kind: TriggerKind.Time, Time: 0.0 }, "no trigger starts at the take start");
            expect(!ShotFileJson.Write(ShotFileJson.Parse(plain).File).Contains("\"at\""), "the default start is not written");
        });

        check("countdown: a file without a countdown reads and writes as before", () =>
        {
            const string old = """{ "camera": [ { "type": "tripod", "position": [1, 2, 3], "lookAt": [0, 0, 0], "duration": 5 } ] }""";
            ShotFile file = ShotFileJson.Parse(old).File;
            expect(file.DefaultTake.Countdown == null && !ShotFileJson.Write(file).Contains("countdown"), "no countdown");
        });

        check("countdown: the reader rejects bad fields with their path", () =>
        {
            string Bad(string countdown) =>
                "{ \"camera\": [ { \"type\": \"tripod\", \"position\": [1, 2, 3], \"lookAt\": [0, 0, 0], \"duration\": 5 } ], \"countdown\": " + countdown + " }";
            void Rejects(string countdown, string path)
            {
                try
                {
                    ShotFileJson.Parse(Bad(countdown));
                }
                catch (ShotFileException ex)
                {
                    expect(ex.FieldPath.StartsWith(path, StringComparison.Ordinal), $"path {ex.FieldPath} for {countdown}");
                    return;
                }

                expect(false, "accepted: " + countdown);
            }

            Rejects("{ \"length\": 0 }", "countdown.length");
            Rejects("{ \"at\": \"later\" }", "countdown.at");
            Rejects("{ \"holds\": [ { \"at\": 0, \"seconds\": 2 } ] }", "countdown.holds[0].at");
            Rejects("{ \"length\": 10, \"holds\": [ { \"at\": -11, \"seconds\": 2 } ] }", "countdown.holds[0].at");
            Rejects("{ \"holds\": [ { \"at\": -5, \"seconds\": 2 }, { \"at\": -5, \"seconds\": 1 } ] }", "countdown.holds[1].at");
            Rejects("{ \"holds\": [ { \"at\": -5, \"seconds\": 0 } ] }", "countdown.holds[0].seconds");
            Rejects("{ \"sequence\": 1.5 }", "countdown.sequence");
            Rejects("{ \"igniteLead\": 1.5 }", "countdown.igniteLead");
            Rejects("{ \"igniteLead\": 11 }", "countdown.igniteLead");
            Rejects("{ \"overlay\": { \"position\": \"middle\" } }", "countdown.overlay.position");
        });

        check("countdown: a negative delay of the start event is set to 0 with a warning", () =>
        {
            const string text = """
            { "camera": [ { "type": "tripod", "position": [1, 2, 3], "lookAt": [0, 0, 0], "duration": 5 } ],
              "countdown": { "at": { "event": "altitude:100", "delay": -3 } } }
            """;
            ShotFileReadResult result = ShotFileJson.Parse(text);
            expect(result.File.DefaultTake.Countdown!.At!.Delay == 0.0 && result.Warnings.Count == 1, "delay");
        });

        check("countdown: the event of the start is watched and a clone is deep", () =>
        {
            Take take = ShotFileJson.Parse(full).File.Takes[0];
            expect(EventDetector.Watched(take, new Dictionary<string, string>()).Any(e => e.Canonical == "mark"), "watched");
            LaunchCountdown copy = take.Countdown!.Clone();
            copy.Holds[0].At = -3;
            copy.At!.Delay = 9;
            copy.Overlay.Scale = 3;
            expect(take.Countdown.Holds[0].At == -10 && take.Countdown.At!.Delay == 2 && take.Countdown.Overlay.Scale == 1.5, "deep copy");
        });

        check("countdown: a duplicated take and the copy of a run keep the countdown", () =>
        {
            ShotFile file = ShotFileJson.Parse(full).File;
            Take copy = CineCam.Editing.ShotEdit.Clone(file.Takes[0], "copy");
            expect(copy.Countdown is { Length: 30, Holds.Count: 1 } && !ReferenceEquals(copy.Countdown, file.Takes[0].Countdown), "clone");
            ShotFile run = CineCam.Editing.ShotFileValidator.Copy(file);
            expect(run.Takes[0].Countdown is { Overlay.Position: CountdownPosition.BottomLeft } c && c.Extras.ContainsKey("voice"), "run copy");
            expect(CineCam.Editing.ShotFileValidator.Validate(file).IsValid, "valid");
        });

        #endregion

        #region Machine

        check("countdown machine: a count lands T-0 on its exact time and follows the ignition and the lift-off", () =>
        {
            var machine = new CountdownMachine(Spec(), mayIgnite: true);
            List<CountdownStep> steps = Drive(machine, 1.0 / 60.0, 30.0, t => new CountdownInput(t, StartDue: true, Ignition: Near(t, 11.0, 1e-9), Liftoff: Near(t, 12.5, 1e-9)));
            expect(Names(steps) == "start,t0,ignition,liftoff", Names(steps));
            expect(steps[0].Value == -10 && Near(steps[1].Time, 10.0, 1e-9) && steps[1].Value == 0, "t0 at 10 s");
            expect(Near(steps[2].Time, 11.0, 1e-9) && machine.T0Time is double t0 && Near(t0, 11.0, 1e-9), "T+ counts from the ignition");
            expect(machine.Status == CountdownStatus.Done, "the clock ends after the time it shows after the ignition");
            CountdownView view = machine.Track.At(10.5);
            expect(view.Status == CountdownStatus.Waiting && view.Value == 0.0, "waiting at T-0 without the option to ignite");
            expect(machine.Track.At(13.0) is { Status: CountdownStatus.Liftoff } lift && Near(lift.Value, 2.0, 1e-6), "T+2 at 13 s");
            expect(machine.Track.At(21.0 + CountdownTrack.FadeOutSeconds + 0.1).Visible == false, "faded out");
            expect(machine.Track.At(21.2) is { Status: CountdownStatus.Done, Face: CountdownStatus.Liftoff, Visible: true }, "fading with the last face");
        });

        check("countdown machine: the step times do not depend on the frame rate", () =>
        {
            LaunchCountdown spec = Spec(10.0, (-4.0, 2.5));
            Func<double, CountdownInput> input = t => new CountdownInput(t, StartDue: t >= 0.5, Ignition: t >= 15.0, Liftoff: t >= 16.0);
            List<CountdownStep> fine = Drive(new CountdownMachine(spec, false), 1.0 / 240.0, 40.0, input);
            List<CountdownStep> coarse = Drive(new CountdownMachine(spec, false), 0.37, 40.0, input);
            expect(Names(fine) == "start,hold,resume,t0,ignition,liftoff" && Names(fine) == Names(coarse), Names(fine) + " / " + Names(coarse));
            // The steps that the clock makes are exact; the ignition and the lift-off come in the frame that sees them.
            for (int i = 0; i < 4; i++)
                expect(Near(fine[i].Time - fine[0].Time, coarse[i].Time - coarse[0].Time, 1e-9) || i == 0, $"step {fine[i].Name}");
            expect(Near(fine[1].Time - fine[0].Time, 6.0, 1e-9) && Near(fine[3].Time - fine[0].Time, 12.5, 1e-9), "hold at T-4 for 2.5 s");
        });

        check("countdown machine: a start found after its trigger counts from the trigger time", () =>
        {
            var machine = new CountdownMachine(Spec(), false);
            // The first frame of a take comes 0.104 s after its start, and a start event 0.03 s before a frame.
            List<CountdownStep> steps = Drive(machine, 0.104, 20.0, t => new CountdownInput(t + 0.104, StartDue: true, StartAt: 0.0));
            expect(Names(steps) == "start,t0" && steps[0].Time == 0.0 && Near(steps[1].Time, 10.0, 1e-9), Names(steps) + " " + steps[1].Time);
            expect(Near(machine.Track.At(0.104).Value, -9.896, 1e-9) && machine.Track.At(0.05).Value == -9.95, "the clock runs from the trigger");
            var late = new CountdownMachine(Spec(), false);
            List<CountdownStep> manual = Drive(late, 0.25, 12.0, t => new CountdownInput(t, StartDue: t >= 1.0, StartAt: 0.97));
            expect(Near(manual[0].Time, 0.97, 1e-9) && Near(manual[1].Time, 10.97, 1e-9), "t0 10 s after the event");
            var still = new CountdownMachine(Spec(), false);
            List<CountdownStep> held = Drive(still, 0.25, 12.0, t => new CountdownInput(t, Running: false, StartDue: true, StartAt: -5.0));
            expect(held.Count == 1 && held[0].Time == 0.0 && still.Value == -10.0, "a still sim does not count the gap, and a start is never before the first frame");
        });

        check("countdown machine: a frame that lands on T-0 takes it in that frame", () =>
        {
            LaunchCountdown spec = Spec(15.0);
            spec.Ignite = true;
            var machine = new CountdownMachine(spec, mayIgnite: true);
            int frameOfT0 = -1;
            double t = 0.0;
            for (int k = 0; k <= 460 && frameOfT0 < 0; k++)
            {
                if (k > 0)
                    t += 1.0 / 30.0;
                IReadOnlyList<CountdownStep> steps = machine.Update(new CountdownInput(t, StartDue: true, StartAt: 0.0));
                if (steps.Any(s => s.Name == CountdownSteps.T0))
                    frameOfT0 = k;
            }

            expect(frameOfT0 == 450 && machine.WantsIgnite, $"T-0 in frame {frameOfT0}, the frame of the picture at 15 s");
        });

        check("countdown machine: a still sim holds the count without a step", () =>
        {
            var machine = new CountdownMachine(Spec(), false);
            List<CountdownStep> steps = Drive(machine, 0.1, 20.0, t => new CountdownInput(t, Running: t < 3.0 - 1e-9 || t >= 6.0 - 1e-9, StartDue: true));
            CountdownStep t0 = steps.Single(s => s.Name == CountdownSteps.T0);
            expect(Near(t0.Time, 13.0, 1e-6), "T-0 moved by the 3 s pause: " + t0.Time);
            expect(Near(machine.Track.At(4.5).Value, -7.0, 1e-6), "the value stands during the pause");
        });

        check("countdown machine: an early ignition ends the count and the clock shows T+", () =>
        {
            var machine = new CountdownMachine(Spec(), false);
            List<CountdownStep> steps = Drive(machine, 0.25, 6.0, t => new CountdownInput(t, StartDue: true, Ignition: t == 4.0));
            expect(Names(steps) == "start,early" && steps[1].Value == -6.0, Names(steps));
            expect(machine.Track.At(4.5) is { Status: CountdownStatus.Flight, Value: 0.5 }, "T+0.5");
        });

        check("countdown machine: no ignition after T-0 aborts after the wait", () =>
        {
            var machine = new CountdownMachine(Spec(), true);
            List<CountdownStep> steps = Drive(machine, 0.5, 40.0);
            expect(Names(steps) == "start,t0,abort" && Near(steps[2].Time, 30.0, 1e-9) && machine.AbortReason == "no ignition", Names(steps));
            expect(machine.Status == CountdownStatus.Done && machine.Track.At(33.0).Face == CountdownStatus.Aborted, "the abort shows, then fades");
        });

        check("countdown machine: the engine start is asked once, and a restart never asks again", () =>
        {
            LaunchCountdown spec = Spec(2.0);
            spec.Ignite = true;
            var machine = new CountdownMachine(spec, mayIgnite: true);
            machine.Update(new CountdownInput(0.0, StartDue: true));
            machine.Update(new CountdownInput(1.0));
            expect(!machine.WantsIgnite, "not before T-0");
            machine.Update(new CountdownInput(2.5));
            expect(machine.WantsIgnite && machine.Status == CountdownStatus.Igniting, "at T-0");
            expect(Names(machine.IgniteSent(2.5, "sequence 1")) == "ignite" && machine.HasIgnited, "sent");
            List<CountdownStep> late = machine.Update(new CountdownInput(8.0)).ToList();
            expect(Names(late) == "abort" && Near(late[0].Time, 7.5, 1e-9), "no ignition within 5 s of the send: " + Names(late));
            machine.Update(new CountdownInput(9.0, Request: CountdownRequest.Start));
            expect(machine.Status == CountdownStatus.Counting, "a restart after an abort");
            machine.Update(new CountdownInput(12.0));
            expect(!machine.WantsIgnite && machine.Status == CountdownStatus.Waiting, "the restart waits for the player");

            var guarded = new CountdownMachine(spec, mayIgnite: true);
            guarded.Update(new CountdownInput(0.0, StartDue: true));
            guarded.Update(new CountdownInput(3.0));
            expect(Names(guarded.Abort(3.0, "the throttle is 0")) == "abort" && guarded.AbortReason == "the throttle is 0", "a failed guard aborts");

            var stalled = new CountdownMachine(spec, mayIgnite: true);
            stalled.Update(new CountdownInput(0.0, StartDue: true));
            stalled.Update(new CountdownInput(9.0));
            expect(!stalled.WantsIgnite && stalled.Status != CountdownStatus.Igniting, "a frame that passes T-0 and the timeout of the start asks for no start");

            var dry = new CountdownMachine(spec, mayIgnite: false);
            dry.Update(new CountdownInput(0.0, StartDue: true));
            dry.Update(new CountdownInput(3.0));
            expect(!dry.WantsIgnite && dry.Status == CountdownStatus.Waiting, "a dry run never starts the engines");
        });

        check("countdown machine: manual start, hold, resume and abort", () =>
        {
            LaunchCountdown spec = Spec();
            spec.At = null;
            var machine = new CountdownMachine(spec, false);
            machine.Update(new CountdownInput(0.0));
            machine.Update(new CountdownInput(5.0));
            expect(machine.Status == CountdownStatus.Armed && machine.Track.At(5.0).Visible == false, "waits for the player");
            expect(Names(machine.Update(new CountdownInput(5.0, Request: CountdownRequest.Start))) == "start", "start");
            expect(Names(machine.Update(new CountdownInput(7.0, Request: CountdownRequest.Hold))) == "hold" && machine.Value == -8.0, "hold at T-8");
            machine.Update(new CountdownInput(20.0));
            expect(machine.Status == CountdownStatus.Hold && machine.Value == -8.0, "a hold by the player lasts");
            expect(Names(machine.Update(new CountdownInput(21.0, Request: CountdownRequest.Resume))) == "resume", "resume");
            List<CountdownStep> abort = machine.Update(new CountdownInput(22.0, Request: CountdownRequest.Abort)).ToList();
            expect(Names(abort) == "abort" && abort[0].Value == -7.0, "abort at T-7");
            expect(machine.Update(new CountdownInput(23.0, Request: CountdownRequest.Hold)).Count == 0, "no hold after the abort");
        });

        check("countdown machine: engines that run before the start end the countdown silently", () =>
        {
            var machine = new CountdownMachine(Spec(), false);
            List<CountdownStep> steps = machine.Update(new CountdownInput(0.0, StartDue: true, Ignition: true)).ToList();
            expect(steps.Count == 0 && machine.Status == CountdownStatus.Done && !machine.CanStart, "no count");
        });

        check("countdown machine: a lift-off without an ignition event counts as the ignition", () =>
        {
            var machine = new CountdownMachine(Spec(), false);
            List<CountdownStep> steps = Drive(machine, 0.5, 12.0, t => new CountdownInput(t, StartDue: true, Liftoff: t == 11.0));
            expect(Names(steps) == "start,t0,ignition,liftoff", Names(steps));
        });

        #endregion

        #region Track and text

        check("countdown track: the view fades in, shows the progress and is off before the start", () =>
        {
            var machine = new CountdownMachine(Spec(), false);
            Drive(machine, 0.1, 5.0, t => new CountdownInput(t, StartDue: t >= 1.0 - 1e-9));
            CountdownTrack track = machine.Track;
            expect(!track.At(0.5).Visible && track.At(0.5).Status == CountdownStatus.Off, "off before the start");
            expect(Near(track.At(1.2).Alpha, 0.5, 1e-6), "half faded in");
            expect(Near(track.At(6.0).Progress, 0.5, 1e-6) && track.At(6.0).Visible, "half of the count");
            expect(track.TimeOfValue(-3.0, 0.0) is double t && Near(t, 8.0, 1e-6), "the time of T-3");
        });

        check("countdown text: the clock rounds the time left up and the time after T-0 down", () =>
        {
            expect(CountdownText.Clock(-10.0, false) == "T-00:10" && CountdownText.Clock(-9.5, false) == "T-00:10", "rounded up");
            expect(CountdownText.Clock(-9.0, false) == "T-00:09" && CountdownText.Clock(-0.0001, false) == "T-00:01", "whole seconds");
            expect(CountdownText.Clock(0.0, false) == "T-00:00" && CountdownText.Clock(0.0, true) == "T+00:00", "T-0");
            expect(CountdownText.Clock(5.9, true) == "T+00:05" && CountdownText.Clock(75.0, true) == "T+01:15", "after T-0");
            expect(CountdownText.Clock(-3725.0, false) == "T-1:02:05", "hours");
            expect(CountdownText.StatusName(CountdownStatus.Waiting) == "waiting" && CountdownText.StatusName(CountdownStatus.Done) == "", "API names");
            expect(CountdownText.Status(CountdownStatus.Hold) == "HOLD" && CountdownText.Status(CountdownStatus.Armed) == "", "status line");
        });

        check("countdown text: the engine start names a loss of signal and a loss of control", () =>
        {
            expect(CountdownText.NoFullControl("Full", "Occluded") == null, "full authority starts the engines");
            expect(CountdownText.NoFullControl("None", "Connected") == "the vehicle has no control", "no control");
            expect(CountdownText.NoFullControl("AttitudeOnly", "Occluded") == "the vehicle has no signal (occluded), so the game takes no engine start or staging from it", "the cause of the loss");
            expect(CountdownText.NoFullControl("UploadedBurnsOnly", "OutOfRange")!.Contains("(out of range)"), "uploaded burns only");
            expect(CountdownText.NoFullControl("AttitudeOnly", "Connected") == "the vehicle has no signal, so the game takes no engine start or staging from it"
                && CountdownText.NoFullControl("AttitudeOnly", null)!.StartsWith("the vehicle has no signal,"), "a status that does not explain the loss");
        });

        #endregion

        check("countdown: the glass and console clock keep the line for the reason of an abort", () =>
        {
            expect(CountdownText.ReservesNoteRow(CountdownStyle.Glass) && CountdownText.ReservesNoteRow(CountdownStyle.Console), "glass and console reserve it");
            expect(!CountdownText.ReservesNoteRow(CountdownStyle.Webcast) && !CountdownText.ReservesNoteRow(CountdownStyle.Minimal), "webcast and minimal do not");
        });

        // Runs an igniting count of 15 s at 30 pictures per second with the given lead. The engines push
        // thrustFrames pictures after the frame of the send. Gives the steps and the frame of the send.
        static (List<CountdownStep> Steps, int SendFrame, CountdownMachine Machine) Offline(int leadFrames, int thrustFrames,
            Func<int, CountdownRequest>? request = null, params (double At, double Seconds)[] holds)
        {
            LaunchCountdown spec = Spec(15.0, holds);
            spec.Ignite = true;
            var machine = new CountdownMachine(spec, mayIgnite: true);
            var timing = new IgnitionTiming(leadFrames);
            var steps = new List<CountdownStep>();
            int sendFrame = -1;
            double end = 15.0 + spec.HoldSeconds + 2.0;
            for (int k = 0; k * (1.0 / 30.0) <= end; k++)
            {
                double t = k / 30.0;
                timing.Frame(t);
                bool thrust = sendFrame >= 0 && k == sendFrame + thrustFrames;
                var input = new CountdownInput(t, StartDue: true, StartAt: 0.0, Ignition: thrust, Request: request?.Invoke(k) ?? CountdownRequest.None,
                    IgniteLead: timing.LeadSeconds, FrameSeconds: timing.FrameSeconds);
                steps.AddRange(machine.Update(input));
                if (machine.WantsIgnite)
                {
                    sendFrame = k;
                    steps.AddRange(machine.IgniteSent(t, "fires sequence 1"));
                }
            }

            return (steps, sendFrame, machine);
        }

        check("countdown ignition: the engine start goes out by the lead before T-0, and T-0 stays on T-0", () =>
        {
            var (steps, send, machine) = Offline(leadFrames: 2, thrustFrames: 2);
            expect(Names(steps) == "start,ignite,t0,ignition", Names(steps));
            CountdownStep ignite = steps.Single(s => s.Name == CountdownSteps.Ignite);
            expect(send == 448 && Near(ignite.Time, 448 / 30.0, 1e-9) && Near(ignite.Value, -2 / 30.0, 1e-9), $"sent in frame {send} at {ignite.Value:F4}");
            expect(Near(steps.Single(s => s.Name == CountdownSteps.T0).Time, 15.0, 1e-9), "t0 at 15 s");
            expect(Near(steps.Single(s => s.Name == CountdownSteps.Ignition).Time, 15.0, 1e-9) && Near(machine.T0Time ?? -1, 15.0, 1e-9), "the thrust lands on T-0");
            expect(machine.Track.At(448.5 / 30.0) is { Status: CountdownStatus.Counting } view && view.Value < 0.0, "the clock counts on between the send and T-0");
        });

        check("countdown ignition: a thrust one frame sooner or later than the lead stays within one frame of T-0", () =>
        {
            var (soon, _, soonMachine) = Offline(leadFrames: 2, thrustFrames: 1);
            expect(Names(soon) == "start,ignite,t0,ignition", "no early step for the own engine start: " + Names(soon));
            expect(soon.Where(s => s.Name is CountdownSteps.T0 or CountdownSteps.Ignition).All(s => Near(s.Time, 15.0, 1e-9)), "t0 and the ignition at T-0");
            expect(soonMachine.Status == CountdownStatus.Flight && soonMachine.Track.At(15.5).Status == CountdownStatus.Flight, "flight after T-0");

            var (late, _, lateMachine) = Offline(leadFrames: 2, thrustFrames: 3);
            expect(Names(late) == "start,ignite,t0,ignition", Names(late));
            expect(Near(late.Single(s => s.Name == CountdownSteps.Ignition).Time, 451 / 30.0, 1e-9) && lateMachine.Track.At(15.02).Face == CountdownStatus.Igniting,
                "one frame after T-0, which waits for it");

            var (stock, _, _) = Offline(leadFrames: 4, thrustFrames: 4);
            expect(Near(stock.Single(s => s.Name == CountdownSteps.Ignite).Value, -4 / 30.0, 1e-9) && Near(stock.Single(s => s.Name == CountdownSteps.Ignition).Time, 15.0, 1e-9),
                "a vehicle that needs four frames gets a lead of four");
        });

        check("countdown ignition: a lead of 0 sends at T-0, and no thrust after the send aborts", () =>
        {
            var (steps, send, _) = Offline(leadFrames: 0, thrustFrames: 2);
            expect(Names(steps) == "start,t0,ignite,ignition" && send == 450, Names(steps) + " sent in frame " + send);
            var (silent, _, machine) = Offline(leadFrames: 2, thrustFrames: 10_000);
            expect(Names(silent) == "start,ignite,t0" && machine.Status == CountdownStatus.Igniting, "waits after T-0: " + Names(silent));
            machine.Update(new CountdownInput(15.0 + CountdownMachine.IgniteTimeout + 0.1));
            expect(machine.Status == CountdownStatus.Aborted, "aborts the ignite timeout after T-0");
        });

        check("countdown ignition: after the send a hold is refused, an abort is not, and a scripted hold comes first", () =>
        {
            var (held, _, heldMachine) = Offline(2, 2, k => k == 449 ? CountdownRequest.Hold : CountdownRequest.None);
            expect(Names(held) == "start,ignite,t0,ignition" && heldMachine.Status == CountdownStatus.Flight, "no hold after the send: " + Names(held));
            var (aborted, _, abortedMachine) = Offline(2, 2, k => k == 449 ? CountdownRequest.Abort : CountdownRequest.None);
            expect(Names(aborted) == "start,ignite,abort" && abortedMachine.Status == CountdownStatus.Aborted, "the player can abort: " + Names(aborted));
            var (scripted, send, _) = Offline(4, 4, null, (-0.05, 1.0));
            CountdownStep resume = scripted.Single(s => s.Name == CountdownSteps.Resume);
            CountdownStep ignite = scripted.Single(s => s.Name == CountdownSteps.Ignite);
            expect(Names(scripted) == "start,hold,resume,ignite,t0,ignition" && ignite.Time >= resume.Time, "the send waits for the last hold: " + Names(scripted));
            expect(Near(scripted.Single(s => s.Name == CountdownSteps.T0).Time, 16.0, 1e-6), "T-0 after the hold of 1 s");
            var (before, _, _) = Offline(2, 2, k => k == 300 ? CountdownRequest.Hold : k == 330 ? CountdownRequest.Resume : CountdownRequest.None);
            expect(Names(before) == "start,hold,resume,ignite,t0,ignition", "a hold of the player before the send still works: " + Names(before));
        });

        check("countdown ignition: a lift-off before T-0 after the send ends the count as early", () =>
        {
            LaunchCountdown spec = Spec(5.0);
            spec.Ignite = true;
            var machine = new CountdownMachine(spec, mayIgnite: true);
            machine.Update(new CountdownInput(0.0, StartDue: true));
            machine.Update(new CountdownInput(4.8, IgniteLead: 0.3, FrameSeconds: 0.1));
            expect(machine.WantsIgnite && machine.Status == CountdownStatus.Counting, "due at T-0.2 with a lead of 0.3 s and frames of 0.1 s");
            machine.IgniteSent(4.8);
            expect(Names(machine.Update(new CountdownInput(4.9, Ignition: true, Liftoff: true))) == "early,liftoff", "early, then the lift-off");
        });

        check("countdown ignition: the manual launch of the player keeps its early and T+0 handling", () =>
        {
            // The player presses the keys in an observing count; the thrust comes one frame before or after T-0.
            List<CountdownStep> Manual(int thrustFrame)
            {
                var machine = new CountdownMachine(Spec(15.0), mayIgnite: false);
                var steps = new List<CountdownStep>();
                for (int k = 0; k <= 480; k++)
                    steps.AddRange(machine.Update(new CountdownInput(k / 30.0, StartDue: true, StartAt: 0.0, Ignition: k == thrustFrame, IgniteLead: 2 / 30.0, FrameSeconds: 1 / 30.0)));
                return steps;
            }

            List<CountdownStep> early = Manual(449);
            expect(Names(early) == "start,early" && Near(early[1].Value, -1 / 30.0, 1e-9), "one frame before T-0 is early: " + Names(early));
            List<CountdownStep> atZero = Manual(450);
            expect(Names(atZero) == "start,t0,ignition" && atZero.Skip(1).All(s => Near(s.Time, 15.0, 1e-9)), "in the frame of T-0: " + Names(atZero));
            List<CountdownStep> after = Manual(451);
            expect(Names(after) == "start,t0,ignition" && Near(after[2].Time, 451 / 30.0, 1e-9), "after T-0 the wait ends with the ignition");

            var hand = new CountdownMachine(Spec(15.0), mayIgnite: false);
            hand.Update(new CountdownInput(0.0, StartDue: true));
            expect(Names(hand.Update(new CountdownInput(3.0, Request: CountdownRequest.Hold))) == "hold" && Names(hand.Update(new CountdownInput(5.0, Request: CountdownRequest.Resume))) == "resume"
                && Names(hand.Update(new CountdownInput(6.0, Request: CountdownRequest.Abort))) == "abort", "hold, resume and abort by key");
        });

        check("countdown ignition: the timing measures the frames to the first thrust and keeps them per vehicle", () =>
        {
            IgnitionTiming.Forget();
            expect(IgnitionTiming.FramesFor("Lander", null) == IgnitionTiming.DefaultFrames && IgnitionTiming.FramesFor("Lander", 5) == 5
                && IgnitionTiming.FramesFor("Lander", 99) == LaunchCountdown.MaxIgniteLead, "default, the take value, the limit");
            var timing = new IgnitionTiming(IgnitionTiming.FramesFor("Lander", null));
            for (int k = 0; k < 10; k++)
                timing.Frame(k / 30.0);
            expect(Near(timing.FrameSeconds, 1 / 30.0, 1e-9) && Near(timing.LeadSeconds, 2 / 30.0, 1e-9), "lead in seconds at 30 frames per second");
            expect(timing.Thrust("Lander") == null, "no thrust before a send");
            timing.Sent();
            for (int k = 10; k < 14; k++)
                timing.Frame(k / 30.0);
            expect(timing.Thrust("Lander") == 4 && IgnitionTiming.FramesFor("Lander", null) == 4 && IgnitionTiming.FramesFor("Rocket", null) == 2, "four frames kept for the lander only");
            var slow = new IgnitionTiming(2);
            slow.Frame(0.0);
            slow.Sent();
            for (int k = 1; k <= 40; k++)
                slow.Frame(k / 30.0);
            expect(slow.Thrust("Slow") == 40 && IgnitionTiming.FramesFor("Slow", null) == 2, "a wait longer than the limit is not kept");
            var still = new IgnitionTiming(2);
            still.Frame(1.0);
            still.Frame(1.0);
            still.Frame(1.05);
            expect(Near(still.FrameSeconds, 0.05, 1e-9), "a frame without take time keeps the frame time");
            IgnitionTiming.Forget();
            expect(IgnitionTiming.FramesFor("Lander", null) == IgnitionTiming.DefaultFrames, "forgotten");
        });

        check("countdown ignition: the shot file keeps the lead, and the replay counts on after an early ignite step", () =>
        {
            const string withLead = """{ "camera": [ { "type": "tripod", "position": [1, 2, 3], "lookAt": [0, 0, 0], "duration": 5 } ], "countdown": { "ignite": true, "igniteLead": 3 } }""";
            ShotFile file = ShotFileJson.Parse(withLead).File;
            expect(file.DefaultTake.Countdown!.IgniteLead == 3 && ShotFileJson.Write(file).Contains("\"igniteLead\": 3"), "read and written");
            expect(file.DefaultTake.Countdown!.Clone().IgniteLead == 3, "cloned");
            expect(!ShotFileJson.Write(ShotFileJson.Parse(withLead.Replace(", \"igniteLead\": 3", "", StringComparison.Ordinal)).File).Contains("igniteLead"), "no lead is not written");

            ReplayCountdownStep[] recorded =
            [
                new(0.0, "start", -15.0), new(448 / 30.0, "ignite", -2 / 30.0), new(15.0, "t0", 0.0), new(15.0, "ignition", 0.0), new(15.9, "liftoff", 0.9),
            ];
            CountdownPlan plan = CountdownReplay.Build(Spec(15.0), recorded, new Dictionary<string, double> { ["ignition"] = 15.0 }, new Dictionary<string, string>(), t => t, 40.0)!;
            CountdownView between = plan.Track.At(449 / 30.0);
            expect(between.Status == CountdownStatus.Counting && Near(between.Value, -1 / 30.0, 1e-9), $"counting between the send and T-0: {between.Status} {between.Value:F4}");
            expect(plan.Track.At(15.5) is { Status: CountdownStatus.Flight } flight && Near(flight.Value, 0.5, 1e-9), "T+0.5");
        });

        // Runs a count with T-0 from the launch provider at 10 frames per second. planned gives the published launch
        // time in take seconds at a take time, or null while none is published.
        static (List<CountdownStep> Steps, CountdownMachine Machine) Provider(Func<double, double?> planned, double end,
            Func<double, bool>? ignition = null, Func<double, CountdownRequest>? request = null, Action<LaunchCountdown>? setup = null)
        {
            LaunchCountdown spec = Spec(10.0, (-5.0, 3.0));
            spec.T0 = CountdownT0Source.LaunchProvider;
            setup?.Invoke(spec);
            var machine = new CountdownMachine(spec, mayIgnite: true);
            var steps = new List<CountdownStep>();
            for (int k = 0; k * 0.1 <= end + 1e-9; k++)
            {
                double t = k * 0.1;
                double? launch = planned(t);
                steps.AddRange(machine.Update(new CountdownInput(t, StartDue: true, StartAt: 0.0, Ignition: ignition?.Invoke(t) ?? false,
                    Request: request?.Invoke(t) ?? CountdownRequest.None, IgniteLead: 0.1, FrameSeconds: 0.1, Planned: launch is double at ? t - at : null)));
                if (machine.WantsIgnite)
                    steps.AddRange(machine.IgniteSent(t));
            }

            return (steps, machine);
        }

        check("countdown provider: T-0 lands on the launch time and follows it when it moves", () =>
        {
            var (steps, machine) = Provider(t => 12.0, 14.0);
            expect(Names(steps) == "start,retime,t0" && Near(steps[1].Value, -12.0, 1e-9), "starts at the value of the launch time, no scripted hold: " + Names(steps));
            expect(Near(steps[2].Time, 12.0, 1e-6) && machine.Status == CountdownStatus.Waiting, "T-0 at the launch time, then it waits for the ignition");
            var (moved, _) = Provider(t => t < 4.0 ? 12.0 : 17.0, 20.0);
            CountdownStep retime = moved.Where(s => s.Name == CountdownSteps.Retime).Last();
            expect(Names(moved) == "start,retime,retime,t0" && Near(retime.Time, 4.0, 1e-9) && Near(retime.Value, -13.0, 1e-9), "a new launch time is a retime step: " + Names(moved));
            expect(Near(moved.Single(s => s.Name == CountdownSteps.T0).Time, 17.0, 1e-6), "T-0 on the new time");
            var (jitter, _) = Provider(t => 12.0 + 0.01 * Math.Sin(t * 7.0), 14.0);
            expect(Names(jitter) == "start,retime,t0" && Near(jitter.Single(s => s.Name == CountdownSteps.T0).Time, 12.0, 0.011), "a small move only corrects the clock: " + Names(jitter));
            var (back, backMachine) = Provider(t => t < 12.5 ? 12.0 : 20.0, 22.0);
            expect(Names(back) == "start,retime,t0,retime,t0" && backMachine.Status == CountdownStatus.Waiting, "a later time after T-0 counts again: " + Names(back));
        });

        check("countdown provider: a cleared time waits for the flight computer and aborts after the wait", () =>
        {
            var (steps, machine) = Provider(t => t < 3.0 ? 12.0 : t < 6.0 ? null : 14.0, 16.0);
            expect(Names(steps) == "start,retime,standby,retime,t0", Names(steps));
            expect(machine.Track.At(4.5) is { Status: CountdownStatus.Standby } view && Near(view.Value, -9.0, 1e-6), "the clock holds at the value of the clear");
            expect(Near(steps.Single(s => s.Name == CountdownSteps.T0).Time, 14.0, 1e-6), "T-0 on the published time again");
            var (gone, goneMachine) = Provider(t => t < 3.0 ? 12.0 : null, 30.0);
            CountdownStep abort = gone.Single(s => s.Name == CountdownSteps.Abort);
            expect(Names(gone) == "start,retime,standby,abort" && Near(abort.Time, 3.0 + LaunchCountdown.DefaultWaitTimeout, 1e-6)
                && goneMachine.AbortReason == "no launch time from the flight computer", Names(gone) + " " + goneMachine.AbortReason);
            expect(CountdownText.StatusName(CountdownStatus.Standby) == "standby" && CountdownText.Status(CountdownStatus.Standby) == "WAITING FOR THE FLIGHT COMPUTER", "status names");
        });

        check("countdown provider: a time published late, an early launch, no own engine start and no hold", () =>
        {
            var (late, _) = Provider(t => t < 2.0 ? null : 9.0, 10.0);
            expect(Names(late) == "start,standby,retime,t0" && Near(late[2].Time, 2.0, 1e-9) && Near(late[2].Value, -7.0, 1e-9), "published after the start: " + Names(late));
            var (early, earlyMachine) = Provider(t => 12.0, 14.0, ignition: t => Near(t, 10.0, 1e-9));
            expect(Names(early) == "start,retime,early" && Near(early[2].Value, -2.0, 1e-6) && earlyMachine.Status == CountdownStatus.Flight, "the flight computer launches early: " + Names(early));
            var (owned, ownedMachine) = Provider(t => 3.0, 6.0, ignition: t => Near(t, 3.1, 1e-9), setup: s => s.Ignite = true);
            expect(!ownedMachine.HasIgnited && !owned.Any(s => s.Name == CountdownSteps.Ignite) && Names(owned) == "start,retime,t0,ignition", "CineCam never starts the engines: " + Names(owned));
            bool refused = false;
            var machine = new CountdownMachine(new LaunchCountdown { Length = 10.0, T0 = CountdownT0Source.LaunchProvider }, true);
            machine.Update(new CountdownInput(0.0, StartDue: true, Planned: -10.0));
            refused = machine.Update(new CountdownInput(1.0, Request: CountdownRequest.Hold, Planned: -9.0)).Count == 0 && machine.RefusedRequest && machine.Status == CountdownStatus.Counting;
            expect(refused, "a hold is refused with a note");
            expect(Names(machine.Update(new CountdownInput(2.0, Request: CountdownRequest.Abort, Planned: -8.0))) == "abort", "an abort still works");
            var past = new CountdownMachine(new LaunchCountdown { Length = 10.0, T0 = CountdownT0Source.LaunchProvider }, true);
            List<CountdownStep> passed = past.Update(new CountdownInput(0.0, StartDue: true, Planned: 3.0)).ToList();
            passed.AddRange(past.Update(new CountdownInput(0.1, Planned: 3.1)));
            expect(Names(passed) == "start,retime,t0" && past.Status == CountdownStatus.Waiting, "a launch time in the past gives T-0 at once: " + Names(passed));
        });

        check("countdown provider: the shot file, and the replay of the recorded steps", () =>
        {
            const string json = """{ "camera": [ { "type": "tripod", "position": [1, 2, 3], "lookAt": [0, 0, 0], "duration": 5 } ], "countdown": { "t0": "launchProvider", "ignite": true, "holds": [ { "at": -5, "seconds": 2 } ] } }""";
            var parsed = ShotFileJson.Parse(json);
            LaunchCountdown c = parsed.File.DefaultTake.Countdown!;
            expect(c.T0 == CountdownT0Source.LaunchProvider && !c.OwnsIgnition && c.Clone().T0 == CountdownT0Source.LaunchProvider, "read and cloned");
            expect(parsed.Warnings.Count(w => w.Contains("flight computer", StringComparison.Ordinal)) == 2, "warnings for ignite and holds: " + string.Join(" | ", parsed.Warnings));
            expect(ShotFileJson.Write(parsed.File).Contains("\"t0\": \"launchProvider\""), "written");
            expect(!ShotFileJson.Write(ShotFileJson.Parse(json.Replace("\"t0\": \"launchProvider\", ", "", StringComparison.Ordinal)).File).Contains("\"t0\""), "the default is not written");

            ReplayCountdownStep[] recorded =
            [
                new(0.0, "start", -10.0), new(0.0, "retime", -12.0), new(3.0, "standby", -9.0), new(6.0, "retime", -8.0), new(14.0, "t0", 0.0),
                new(14.1, "ignition", 0.0),
            ];
            CountdownPlan plan = CountdownReplay.Build(Spec(10.0), recorded, new Dictionary<string, double>(), new Dictionary<string, string>(), t => t, 40.0)!;
            expect(Near(plan.Track.At(1.0).Value, -11.0, 1e-9) && plan.Track.At(4.0) is { Status: CountdownStatus.Standby, Value: -9.0 }, "counts, then holds in standby");
            expect(Near(plan.Track.At(10.0).Value, -4.0, 1e-9) && plan.Track.At(14.05).Status == CountdownStatus.Waiting, "counts from the new time to T-0");
        });

        check("countdown provider: a time cleared after T-0 keeps the wait for the ignition", () =>
        {
            var (steps, machine) = Provider(t => t < 12.2 ? 12.0 : null, 14.0, ignition: t => Near(t, 12.5, 1e-9));
            expect(Names(steps) == "start,retime,t0,ignition" && machine.Status == CountdownStatus.Flight, "one t0 and the ignition: " + Names(steps));
            var (silent, quiet) = Provider(t => t < 12.2 ? 12.0 : null, 40.0);
            expect(Names(silent) == "start,retime,t0,abort" && quiet.AbortReason == "no ignition", "no ignition: " + Names(silent) + " " + quiet.AbortReason);
            expect(!machine.CanHold && !new CountdownMachine(new LaunchCountdown { T0 = CountdownT0Source.LaunchProvider }, true).CanHold, "no hold for the provider");
        });

        check("countdown ignition: the replay shows the ignition at T-0 after an early send, and a pause does not grow the lead", () =>
        {
            ReplayCountdownStep[] recorded =
            [
                new(0.0, "start", -15.0), new(448 / 30.0, "ignite", -2 / 30.0), new(15.0, "t0", 0.0), new(451 / 30.0, "ignition", 0.0),
            ];
            CountdownPlan plan = CountdownReplay.Build(Spec(15.0), recorded, new Dictionary<string, double>(), new Dictionary<string, string>(), t => t, 40.0)!;
            expect(plan.Track.At(450.5 / 30.0).Status == CountdownStatus.Igniting, "IGNITION between T-0 and the thrust: " + plan.Track.At(450.5 / 30.0).Status);
            var timing = new IgnitionTiming(2);
            timing.Frame(0.0);
            timing.Frame(1 / 30.0);
            timing.Sent();
            for (int k = 0; k < 20; k++)
                timing.Frame(1 / 30.0);
            timing.Frame(2 / 30.0);
            timing.Frame(3 / 30.0);
            expect(timing.Thrust("") == 2, "the frames of a pause do not count: " + timing.MeasuredFrames);
        });

        check("countdown provider: a clear at the launch keeps T-0, an earlier clear stops the count", () =>
        {
            // The flight computer clears its time 0.3 s before it, as it launches: T-0 stays at 12 s, then the ignition.
            var (atLaunch, launched) = Provider(t => t < 11.7 - 1e-9 ? 12.0 : null, 14.0, ignition: t => Near(t, 12.3, 1e-9));
            expect(Names(atLaunch) == "start,retime,t0,ignition" && Near(atLaunch[2].Time, 12.0, 1e-6) && launched.Status == CountdownStatus.Flight,
                "a clear 0.3 s before the time is the launch: " + Names(atLaunch));
            var (after, afterMachine) = Provider(t => t < 12.05 ? 12.0 : null, 14.0, ignition: t => Near(t, 12.4, 1e-9));
            expect(Names(after) == "start,retime,t0,ignition" && afterMachine.Status == CountdownStatus.Flight, "a clear after the time: " + Names(after));
            var (early, earlyMachine) = Provider(t => t < 11.0 ? 12.0 : null, 40.0);
            expect(Names(early) == "start,retime,standby,abort" && earlyMachine.AbortReason == "no launch time from the flight computer",
                "a clear 1 s before the time is a stop: " + Names(early));
            var (late, lateMachine) = Provider(t => t < 11.7 - 1e-9 ? 12.0 : null, 40.0);
            expect(Names(late) == "start,retime,t0,abort" && lateMachine.AbortReason == "no ignition", "a launch without an ignition: " + Names(late));
        });

        check("countdown provider: a time warp of the flight computer moves the count without steps", () =>
        {
            // The game time jumps from 300 s before the launch to 10 s before it while the sim runs fast, from 2 s to 3 s.
            var spec = new LaunchCountdown { Length = 10.0, T0 = CountdownT0Source.LaunchProvider };
            var machine = new CountdownMachine(spec, true);
            var steps = new List<CountdownStep>();
            double launch = 400.0;
            for (int k = 0; k <= 200; k++)
            {
                double t = k * 0.1;
                double game = t < 2.0 ? 100.0 + t : t < 3.0 ? 102.0 + (t - 2.0) * 288.0 : 390.0 + (t - 3.0);
                bool fast = t >= 2.0 - 1e-9 && t < 3.0 - 1e-9;
                steps.AddRange(machine.Update(new CountdownInput(t, StartDue: true, Planned: game - launch, FollowFreely: fast)));
            }

            expect(Names(steps) == "start,retime,retime,t0", "one retime when the warp ends: " + Names(steps));
            CountdownStep back = steps[2];
            expect(Near(back.Time, 3.0, 1e-6) && Near(back.Value, -10.0, 1e-6), $"re-anchored at -10: {back.Time} {back.Value}");
            expect(Near(steps[3].Time, 13.0, 1e-6), "T-0 on the launch time after the warp");
            expect(machine.Track.At(2.5).Value < -150.0 && machine.Track.At(2.5).Value > -250.0, "the clock follows the warp: " + machine.Track.At(2.5).Value);
        });

        #region Replay

        static ReplayTakePlan Plan(Take take, ShotFile file, double duration, params ReplayEvent[] events) =>
            ReplayTakePlan.Resolve(take, file, events, duration);

        static (Take Take, ShotFile File) TakeWith(LaunchCountdown? countdown)
        {
            var file = new ShotFile();
            var take = new Take { Name = "launch", Countdown = countdown };
            take.Shots.Add(new Shot { Type = ShotType.Tripod, Duration = 60, Position = new V3(10, 0, 0), LookAt = new V3(0, 0, 0) });
            take.Actions.Add(new TakeAction { Kind = ActionKind.Cue, Name = "cue", At = Trigger.AtTime(20.0) });
            file.Takes.Add(take);
            return (take, file);
        }

        check("countdown replay: T-0 lands on the recorded ignition and the holds come before it", () =>
        {
            LaunchCountdown spec = Spec(10.0, (-5.0, 3.0));
            var (take, file) = TakeWith(spec);
            ReplayTakePlan plan = Plan(take, file, 60.0, new ReplayEvent(20.0, "ignition"), new ReplayEvent(21.0, "liftoff"));
            CountdownPlan built = CountdownReplay.Build(spec, null, plan.EventTimes, file.Events, plan.TakeTime, plan.Duration)!;
            expect(built.Source == CountdownSource.Ignition, "from the ignition");
            CountdownStep t0 = built.Track.Steps.Single(s => s.Name == CountdownSteps.T0);
            CountdownStep ignition = built.Track.Steps.Single(s => s.Name == CountdownSteps.Ignition);
            expect(Near(t0.Time, 20.0, 1e-9) && Near(ignition.Time, 20.0, 1e-9), $"T-0 {t0.Time}");
            expect(Near(built.Track.Steps[0].Time, 7.0, 1e-9), "the count starts 13 s before");
            expect(built.Track.Steps.Any(s => s.Name == CountdownSteps.Liftoff && Near(s.Time, 21.0, 1e-9)), "lift-off");
            expect(built.Track.At(25.0) is { Status: CountdownStatus.Liftoff } view && Near(view.Value, 5.0, 1e-6), "T+5");
        });

        check("countdown replay: the recorded steps win and run at the pace of the speed track", () =>
        {
            LaunchCountdown spec = Spec(10.0);
            ReplayCountdownStep[] recorded =
            [
                new(2.0, "start", -10.0), new(5.0, "hold", -7.0), new(9.0, "resume", -7.0),
                new(16.0, "t0", 0.0), new(17.0, "ignition", 0.0), new(18.0, "liftoff", 1.0),
            ];
            var events = new Dictionary<string, double> { ["ignition"] = 17.0 };
            CountdownPlan same = CountdownReplay.Build(spec, recorded, events, new Dictionary<string, string>(), t => t, 60.0)!;
            expect(same.Source == CountdownSource.Recorded, "recorded");
            expect(same.Track.At(5.5) is { Status: CountdownStatus.Hold, Value: -7.0 }, "hold");
            expect(Near(same.Track.At(12.0).Value, -4.0, 1e-9) && same.Track.At(16.5).Status == CountdownStatus.Waiting, "count and wait");
            expect(same.Track.At(20.0) is { Status: CountdownStatus.Liftoff } l && Near(l.Value, 3.0, 1e-9), "T+3 from the ignition");
            expect(same.Track.At(17.0 + spec.ShowAfter + 0.1).Status == CountdownStatus.Done, "fades after the time it shows");

            CountdownPlan slow = CountdownReplay.Build(spec, recorded, events, new Dictionary<string, string>(), t => 2.0 * t, 120.0)!;
            expect(Near(slow.Track.At(25.0).Value, -3.5, 1e-9) && slow.Track.At(32.5).Status == CountdownStatus.Waiting, "half the pace in a take at half the speed");
        });

        check("countdown replay: without an ignition the count runs from its trigger to the timeout", () =>
        {
            LaunchCountdown spec = Spec(10.0);
            spec.At = Trigger.OnEvent("mark", 1.0);
            var (take, file) = TakeWith(spec);
            ReplayTakePlan plan = Plan(take, file, 60.0, new ReplayEvent(4.0, "mark"));
            CountdownPlan built = CountdownReplay.Build(spec, [], plan.EventTimes, file.Events, plan.TakeTime, plan.Duration)!;
            expect(built.Source == CountdownSource.Trigger && Names(built.Track.Steps) == "start,t0,abort", Names(built.Track.Steps));
            expect(Near(built.Track.Steps[0].Time, 5.0, 1e-9) && Near(built.Track.Steps[2].Time, 35.0, 1e-9), "start at the event plus 1 s");

            expect(CountdownReplay.Build(spec, null, new Dictionary<string, double> { ["ignition"] = 0.0 }, file.Events, plan.TakeTime, plan.Duration) == null,
                "engines that run at the take start give no clock, as in a live take");
            spec.At = null;
            expect(CountdownReplay.Build(spec, null, plan.EventTimes, file.Events, plan.TakeTime, plan.Duration) == null, "a manual count has no replay without its steps");
            expect(CountdownReplay.Build(null, null, plan.EventTimes, file.Events, plan.TakeTime, plan.Duration) == null, "no countdown");
        });

        check("countdown replay: the feed gives events, then countdown steps, then cues, and the render rows carry the value", () =>
        {
            LaunchCountdown spec = Spec(10.0);
            var (take, file) = TakeWith(spec);
            ReplayTakePlan plan = Plan(take, file, 60.0, new ReplayEvent(20.0, "ignition"));
            plan.Countdown = CountdownReplay.Build(spec, null, plan.EventTimes, file.Events, plan.TakeTime, plan.Duration);
            List<FeedItem> due = ReplayFeed.Due(plan, 19.0, 20.5, includeFrom: false);
            string order = string.Join(",", due.Select(item => $"{item.Kind}:{item.Name}"));
            expect(order == "Event:ignition,Countdown:t0,Countdown:ignition,Cue:cue", order);
            var job = new ReplayRenderJob(0.0, 60.0, 30.0);
            List<ReplayRenderRow> rows = ReplayRenderLog.TimedRows(plan, job);
            ReplayRenderRow start = rows.First(r => r.Kind == "countdown");
            expect(start.Name == "start" && start.Value == -10.0 && start.Detail.StartsWith("value=-10.000", StringComparison.Ordinal), start.Detail);
        });

        check("countdown recording: the steps survive a save and a load, and a bad list is left out", () =>
        {
            ReplayFlight Flight(List<ReplayCountdownStep>? steps) => new("game", "system", "body", 100,
                [new ReplayActor(0, "vehicle", [new ReplaySegment(0, "<vehicle/>",
                    [new ReplaySample(0, new V3(1, 0, 0), new ReplayRotation(0, 0, 0, 1), []), new ReplaySample(10, new V3(1, 0, 0), new ReplayRotation(0, 0, 0, 1), [])])])], [])
                { Countdown = steps };
            string path = Path.Combine(Path.GetTempPath(), "cinecam-countdown-" + Guid.NewGuid().ToString("N") + ".ccreplay");
            try
            {
                ReplayFile.Save(path, Flight([new(2.0, "start", -10.0), new(1.0, "hold", -9.0), new(12.0, "abort", -1.0)]));
                List<ReplayCountdownStep> loaded = ReplayFile.Load(path).Countdown ?? throw new InvalidOperationException("lost");
                expect(loaded.Count == 3 && loaded[0].Step == "hold" && loaded[2].Time == 10.0, "sorted, and a step after the last sample on the end");
                ReplayFile.Save(path, Flight([new(2.0, "start", -10.0), new(3.0, "later", -9.0)]));
                ReplayFlight unknown = ReplayFile.Load(path);
                expect(unknown.Countdown == null && unknown.Actors.Count == 1, "an unknown step drops the list, not the flight");
                ReplayFile.Save(path, Flight([]));
                expect(ReplayFile.Load(path).Countdown == null, "an empty list is not written");
                ReplayFile.Save(path, Flight(null));
                using var gzip = new System.IO.Compression.GZipStream(File.OpenRead(path), System.IO.Compression.CompressionMode.Decompress);
                using var reader = new StreamReader(gzip);
                expect(!reader.ReadToEnd().Contains("Countdown"), "a flight without a countdown writes no member");
            }
            finally
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
        });

        #endregion
    }
}
