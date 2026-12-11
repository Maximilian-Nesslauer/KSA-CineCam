using CineCam.Director;
using CineCam.Director.Assembly;

namespace CineCam.Tests;

/// <summary>Tests of the assembly of a take: the shot file object, its start and timing, the log rows and the automatic camera.</summary>
internal static class AssemblyTakeTests
{
    public static void Run(Action<string, Action> check, Action<bool, string> expect)
    {
        RunJson(check, expect);
        RunClock(check, expect);
        RunRows(check, expect);
        RunFocus(check, expect);
        RunThreads(check, expect);
        RunCrane(check, expect);
    }

    private const string TakeWithAssembly = """
    {
      "events": { "go": "sequence:2" },
      "takes": [
        {
          "name": "build",
          "assembly": { "at": 3, "targetDuration": 40, "erect": "on", "bay": "-z", "hideVehicle": false, "camera": "auto", "crane": false, "futureField": [1, 2] },
          "camera": [ { "type": "tripod", "position": [1, 2, 3], "lookAt": [0, 0, 0], "duration": 5 } ]
        }
      ]
    }
    """;

    private static void RunJson(Action<string, Action> check, Action<bool, string> expect)
    {
        check("assembly take: the reader fills every field and keeps unknown ones", () =>
        {
            Take take = ShotFileJson.Parse(TakeWithAssembly).File.DefaultTake;
            TakeAssembly a = take.Assembly ?? throw new InvalidOperationException("no assembly");
            expect(a.At.Kind == TriggerKind.Time && a.At.Time == 3.0, "at");
            expect(a.TargetDuration == 40.0 && a.Erect == ErectMode.On && a.Bay == "-z", "fields");
            expect(!a.HideVehicle && a.Camera == AssemblyCameraMode.Auto && !a.Crane, "flags");
            expect(a.Extras.ContainsKey("futureField") && !a.Extras.ContainsKey("crane"), "extra kept");
            AssemblyOptions options = a.Options();
            expect(options.Bay == -V3.UnitZ && options.Erect == ErectMode.On && options.TargetDuration == 40.0, "options");
        });

        check("assembly take: the writer gives back the same object and an older reader keeps it as an extra", () =>
        {
            ShotFile file = ShotFileJson.Parse(TakeWithAssembly).File;
            string text = ShotFileJson.Write(file);
            Take again = ShotFileJson.Parse(text).File.DefaultTake;
            TakeAssembly a = again.Assembly!;
            expect(a.At.Time == 3.0 && a.TargetDuration == 40.0 && a.Erect == ErectMode.On && a.Bay == "-z" && !a.HideVehicle
                && a.Camera == AssemblyCameraMode.Auto && !a.Crane && a.Clone().Crane == false && a.Extras.ContainsKey("futureField"), "round trip: " + text);
            expect(ShotFileJson.Write(ShotFileJson.Parse(text).File) == text, "stable text");
        });

        check("assembly take: the defaults are left out of the file", () =>
        {
            Take take = ShotFileJson.Parse("""{ "assembly": {}, "camera": [ { "type": "tripod", "position": [1, 2, 3], "lookAt": [0, 0, 0], "duration": 5 } ] }""").File.DefaultTake;
            TakeAssembly a = take.Assembly!;
            expect(a.At.Kind == TriggerKind.After && a.TargetDuration == null && a.Erect == ErectMode.Auto && a.Bay == null
                && a.HideVehicle && a.Camera == AssemblyCameraMode.Shots && a.Crane, "defaults");
            string text = ShotFileJson.Write(ShotFileJson.Parse("""{ "assembly": {}, "camera": [ { "type": "tripod", "position": [1, 2, 3], "lookAt": [0, 0, 0], "duration": 5 } ] }""").File);
            expect(text.Contains("\"assembly\": {", StringComparison.Ordinal) && !text.Contains("erect", StringComparison.Ordinal)
                && !text.Contains("hideVehicle", StringComparison.Ordinal) && !text.Contains("crane", StringComparison.Ordinal), text);
        });

        check("assembly take: a bay that is not across the axis, a short length and an unknown event are refused", () =>
        {
            foreach (string bad in new[]
                     {
                         """{ "assembly": { "bay": "+x" }, "camera": [ { "type": "tripod", "position": [1, 2, 3], "lookAt": [0, 0, 0], "duration": 5 } ] }""",
                         """{ "assembly": { "targetDuration": 1 }, "camera": [ { "type": "tripod", "position": [1, 2, 3], "lookAt": [0, 0, 0], "duration": 5 } ] }""",
                         """{ "assembly": { "erect": "maybe" }, "camera": [ { "type": "tripod", "position": [1, 2, 3], "lookAt": [0, 0, 0], "duration": 5 } ] }""",
                         """{ "assembly": { "at": { "event": "nothing" } }, "camera": [ { "type": "tripod", "position": [1, 2, 3], "lookAt": [0, 0, 0], "duration": 5 } ] }""",
                     })
            {
                bool refused = false;
                try
                {
                    ShotFileJson.Parse(bad);
                }
                catch (ShotFileException ex)
                {
                    refused = ex.FieldPath.StartsWith("assembly", StringComparison.Ordinal);
                }

                expect(refused, bad);
            }

            Take auto = ShotFileJson.Parse("""{ "assembly": { "bay": "auto" }, "camera": [ { "type": "tripod", "position": [1, 2, 3], "lookAt": [0, 0, 0], "duration": 5 } ] }""").File.DefaultTake;
            expect(auto.Assembly!.Bay == null, "auto bay");
        });

        check("assembly take: a negative delay of a predictable event is set to 0 with a warning", () =>
        {
            ShotFileReadResult result = ShotFileJson.Parse("""{ "assembly": { "at": { "event": "altitude:100", "delay": -3 } }, "camera": [ { "type": "tripod", "position": [1, 2, 3], "lookAt": [0, 0, 0], "duration": 5 } ] }""");
            TakeAssembly a = result.File.DefaultTake.Assembly!;
            expect(a.At.Kind == TriggerKind.Event && a.At.Delay == 0.0, "delay");
            expect(result.Warnings.Count == 1 && result.Warnings[0].StartsWith("assembly.at", StringComparison.Ordinal), string.Join("; ", result.Warnings));
            // The replay resolves the start once with all event times, the live take frame by frame, and both agree.
            var live = new AssemblyClock(new TakeAssembly { At = Trigger.OnEvent("liftoff", 2.0) }, new Dictionary<string, string>());
            var replay = new AssemblyClock(new TakeAssembly { At = Trigger.OnEvent("liftoff", 2.0) }, new Dictionary<string, string>());
            var times = new Dictionary<string, double> { ["liftoff"] = 6.5 };
            expect(live.Resolve(6.5, times) == replay.Resolve(double.PositiveInfinity, times), "live and replay");
        });

        check("demo self test: the take file reads without a warning and has the assembly, the count and the launch shots", () =>
        {
            ShotFileReadResult result = ShotFileJson.Parse(AutotestDemoPlan.ShotFile(28.0, "CCSFS LC-39A", "C:/frames"));
            Take take = result.File.DefaultTake;
            expect(result.Warnings.Count == 0, string.Join("; ", result.Warnings));
            expect(take.Name == AutotestDemoPlan.TakeName && take.Assembly is { Camera: AssemblyCameraMode.Auto } a
                && a.At.Time == AutotestDemoPlan.AssemblyAt && a.TargetDuration == AutotestDemoPlan.AssemblyLength, "assembly");
            expect(take.Countdown is { Ignite: true } c && c.At!.Time == AutotestDemoPlan.CountdownAt
                && c.Length == AutotestDemoPlan.CountdownLength && c.Overlay.Style == CineCam.Director.Countdown.CountdownStyle.Webcast, "countdown");
            expect(AutotestDemoPlan.CountdownAt >= AutotestDemoPlan.AssemblyAt + AutotestDemoPlan.AssemblyLength, "the count starts after the assembly");
            expect(take.Shots.Count(s => s.At.Kind == TriggerKind.Event && s.At.Event == "liftoff") >= 2, "launch shots");
            expect(result.File.Capture.Mode == CaptureMode.Offline, "offline");
        });

        check("assembly take: the event of the trigger is watched and a clone copies the object", () =>
        {
            ShotFile file = ShotFileJson.Parse("""{ "events": { "go": "sequence:2" }, "assembly": { "at": { "event": "go", "delay": 1 } }, "camera": [ { "type": "tripod", "position": [1, 2, 3], "lookAt": [0, 0, 0], "duration": 5 } ] }""").File;
            Take take = file.DefaultTake;
            expect(EventDetector.Watched(take, file.Events).Any(e => e.Canonical == "sequence:2"), "watched");
            Take copy = CineCam.Editing.ShotEdit.Clone(take, "copy");
            expect(copy.Assembly != null && !ReferenceEquals(copy.Assembly, take.Assembly) && copy.Assembly.At.Delay == 1.0, "clone");
        });
    }

    private static void RunClock(Action<string, Action> check, Action<bool, string> expect)
    {
        var noAliases = new Dictionary<string, string>();
        check("assembly clock: after is the take start and a time is fixed", () =>
        {
            var after = new AssemblyClock(new TakeAssembly(), noAliases);
            expect(after.Resolve(0.0, new Dictionary<string, double>()) == 0.0, "after");
            var timed = new AssemblyClock(new TakeAssembly { At = Trigger.AtTime(4.0) }, noAliases);
            expect(timed.Resolve(0.0, new Dictionary<string, double>()) == 4.0, "time");
        });

        check("assembly clock: an event starts it at its time plus the delay and the start stays", () =>
        {
            var clock = new AssemblyClock(new TakeAssembly { At = Trigger.OnEvent("liftoff", 2.0) }, noAliases);
            expect(clock.Resolve(5.0, new Dictionary<string, double>()) == null, "not yet");
            expect(clock.Resolve(7.0, new Dictionary<string, double> { ["liftoff"] = 6.5 }) == 8.5, "seen");
            expect(clock.Resolve(9.0, new Dictionary<string, double>()) == 8.5, "kept");
        });

        check("assembly timing: the phases before, during and after the plan", () =>
        {
            expect(AssemblyTiming.Phase(null, 10.0, 3.0, out _) == AssemblyPhase.Waiting, "no start");
            expect(AssemblyTiming.Phase(2.0, 10.0, 1.0, out _) == AssemblyPhase.Waiting, "before");
            expect(AssemblyTiming.Phase(2.0, 10.0, 5.0, out double plan) == AssemblyPhase.Playing && plan == 3.0, "during");
            expect(AssemblyTiming.Phase(2.0, 10.0, 13.0, out double end) == AssemblyPhase.Done && end == 10.0, "after");
        });
    }

    private static void RunRows(Action<string, Action> check, Action<bool, string> expect)
    {
        check("assembly rows: start, one row per piece move and end, each once over many frames", () =>
        {
            AssemblyPlan plan = AssemblyPlanner.Plan(Fixture("triple-core.json"));
            var rows = new List<(string Name, string Detail)>();
            double last = -1.0;
            for (double t = 0.0; t <= plan.Duration + 1.0; t += 1.0 / 30.0)
            {
                double now = Math.Min(t, plan.Duration);
                rows.AddRange(AssemblyTiming.Rows(plan, last, now));
                last = now;
            }

            int pieces = plan.Steps.Count(s => s.Kind is StepKind.Piece or StepKind.Erect);
            expect(rows.Count(r => r.Name == "start") == 1 && rows[0].Name == "start", "start");
            expect(rows.Count(r => r.Name == "end") == 1 && rows[^1].Name == "end", "end");
            expect(rows.Count(r => r.Name == "piece") == pieces && pieces > 0, $"pieces {rows.Count(r => r.Name == "piece")} of {pieces}");
        });
    }

    private static void RunFocus(Action<string, Action> check, Action<bool, string> expect)
    {
        check("assembly camera: a plan whose pieces wait at a bay has that bay", () =>
        {
            AssemblyInput input = Fixture("triple-core.json");
            AssemblyPlan plan = AssemblyPlanner.Plan(input, new AssemblyOptions { Bay = V3.UnitY });
            expect(new AssemblyFocus(input, plan).Bay == V3.UnitY, "given bay");
            AssemblyPlan auto = AssemblyPlanner.Plan(input);
            expect(new AssemblyFocus(input, auto).Bay is V3 found && Math.Abs(found.Length - 1.0) < 1e-9 && Math.Abs(found.X) < 1e-12, "auto bay");
        });

        check("assembly camera: the first view looks across the lying core, and the side boosters stand apart in the last view", () =>
        {
            AssemblyInput input = Fixture("triple-core.json");
            AssemblyPlan plan = AssemblyPlanner.Plan(input);
            var focus = new AssemblyFocus(input, plan);
            var options = new AssemblyCameraOptions();
            V3 bay = focus.Bay!.Value;
            V3 Across(double degrees) => new(0.0, Math.Sin(degrees * Math.PI / 180.0), Math.Cos(degrees * Math.PI / 180.0));
            double along = Math.Abs(V3.Dot(Across(focus.StartAzimuthDeg), bay));
            expect(along < Math.Cos(35.0 * Math.PI / 180.0), $"the first view looks along the lying core ({focus.StartAzimuthDeg:F0} deg)");
            // The boosters sit on the line across the bay, so the last view is near the bay side.
            double face = V3.Dot(Across(focus.EndAzimuthDeg), bay);
            expect(face > Math.Cos(40.0 * Math.PI / 180.0), $"the boosters hide behind the core in the last view ({focus.EndAzimuthDeg:F0} deg)");
            expect(Math.Abs(focus.EndAzimuthDeg - focus.StartAzimuthDeg) >= options.DriftDeg - 1e-9, "the camera turns");
            expect(focus.Pose(plan.Duration + 10.0, options) == focus.Pose(plan.Duration + 20.0, options), "the camera rests after the plan");
        });

        foreach (string file in AssemblyTests.FixtureFiles())
        {
            string name = Path.GetFileName(file);
            check($"assembly camera {name}: smooth, above the ground, the action in the picture and the whole vehicle at the end", () =>
            {
                AssemblyInput input = AssemblyJson.ReadInput(File.ReadAllText(file));
                AssemblyPlan plan = AssemblyPlanner.Plan(input);
                var focus = new AssemblyFocus(input, plan);
                var options = new AssemblyCameraOptions();
                Box3 whole = input.Parts.Select(p => p.Bounds).Aggregate(Box3.Union);
                double d = whole.Diagonal;
                CameraPose? before = null;
                double step = 1.0 / 30.0;
                double worstTurn = 0.0;
                for (double t = 0.0; t <= plan.Duration + 3.0; t += step)
                {
                    CameraPose pose = focus.Pose(t, options);
                    expect(pose.Frame == PoseFrame.Vehicle, "frame");
                    expect(pose.Position.X >= focus.Ground + options.GroundClearance - 1e-9, $"below ground at {t:F2}");
                    if (before is CameraPose b)
                    {
                        // The camera and its aim move by a small share of the distance between them per second, which
                        // is what the eye sees as speed: a wide view may move faster than a close-up.
                        double distance = (b.LookAt - b.Position).Length;
                        expect((pose.Position - b.Position).Length <= 0.8 * distance * step, $"camera jump at {t:F2}");
                        expect((pose.LookAt - b.LookAt).Length <= 0.3 * distance * step, $"aim jump at {t:F2}");
                        V3 f0 = (b.LookAt - b.Position).NormalizedOr(V3.UnitX);
                        V3 f1 = (pose.LookAt - pose.Position).NormalizedOr(V3.UnitX);
                        worstTurn = Math.Max(worstTurn, Math.Acos(Math.Clamp(V3.Dot(f0, f1), -1.0, 1.0)) * 180.0 / Math.PI / step);
                    }

                    before = pose;
                }

                expect(worstTurn <= 15.0, $"the view turns at {worstTurn:F1} deg/s");

                // A piece that moves or is raised stays in the picture all through its move, and the parts of a part step
                // are in the picture over the second half of their way, when they come in to land.
                foreach (AssemblyStep s in plan.Steps)
                {
                    bool move = s.Kind is StepKind.Piece or StepKind.Erect;
                    List<int> keys = move ? s.Pieces.SelectMany(id => plan.Pieces[id].Parts).ToList() : s.Parts;
                    for (double t = move ? s.Start : s.Start + 0.5 * (s.End - s.Start); t <= s.End; t += 0.1)
                    {
                        CameraPose pose = focus.Pose(t, options);
                        foreach (int key in keys)
                        {
                            PartPose p = plan.Evaluate(key, t);
                            Box3 box = input.Parts[key].Bounds.Transformed(p.Q, p.T);
                            // A part longer than a third of the vehicle, such as a tower, is framed at the end where it
                            // joins, so its nearest point to the aim must be in the picture instead of its centre.
                            V3 seen = Math.Max(box.Size.X, Math.Max(box.Size.Y, box.Size.Z)) > 0.35 * d ? Nearest(box, pose.LookAt) : box.Centre;
                            expect(InView(pose, seen, options, 1.0), $"part {key} of step {s.Id} ({s.Label}) out of the picture at {t:F2}");
                        }
                    }
                }

                // The last view holds the whole vehicle with a margin, and the vehicle fills a good share of it.
                CameraPose end = focus.Pose(plan.Duration, options);
                double largest = 0.0;
                for (int i = 0; i < 8; i++)
                {
                    var corner = new V3((i & 1) == 0 ? whole.Min.X : whole.Max.X, (i & 2) == 0 ? whole.Min.Y : whole.Max.Y, (i & 4) == 0 ? whole.Min.Z : whole.Max.Z);
                    expect(InView(end, corner, options, 0.97), $"corner {i} of the vehicle out of the last picture");
                    largest = Math.Max(largest, Spread(end, corner, options));
                }

                expect(largest >= 0.6, $"the vehicle fills only {largest:F2} of the last picture");

                if (focus.Bay is V3 bay)
                {
                    // At the start the camera is on the side of the bay, so the stack does not hide the pieces that wait there.
                    CameraPose first = focus.Pose(0.0, options);
                    V3 offset = first.Position - first.LookAt;
                    expect(V3.Dot(new V3(0.0, offset.Y, offset.Z).NormalizedOr(V3.Zero), bay) > 0.0, "camera behind the stack at the start");
                }

                expect(new AssemblyFocus(input, plan).Pose(plan.Duration * 0.5, options) == focus.Pose(plan.Duration * 0.5, options), "deterministic");
            });

            check($"assembly camera {name}: a part is in the picture soon after the start, and the last pull back does not go past its end", () =>
            {
                AssemblyInput input = AssemblyJson.ReadInput(File.ReadAllText(file));
                var options = new AssemblyCameraOptions();
                foreach (double? target in new double?[] { null, 40.0, 120.0 })
                {
                    AssemblyPlan plan = AssemblyPlanner.Plan(input, new AssemblyOptions { TargetDuration = target });
                    var focus = new AssemblyFocus(input, plan);
                    double? first = null;
                    for (double t = 0.0; t <= plan.Duration && first == null; t += 1.0 / 60.0)
                    {
                        CameraPose pose = focus.Pose(t, options);
                        foreach (AssemblyPart part in input.Parts)
                        {
                            PartPose p = plan.Evaluate(part.Key, t);
                            if (p.Visible && InView(pose, part.Bounds.Transformed(p.Q, p.T).Centre, options, 1.0))
                            {
                                first = t;
                                break;
                            }
                        }
                    }

                    expect(first is double seen && seen <= 0.6, $"target {target}: the first part shows at {first:F2} s");

                    // From the start of the pull back the camera only moves away from the vehicle up to its last view.
                    double reveal = focus.RevealStart;
                    double rest = Distance(focus.Pose(plan.Duration + AssemblyFocus.SettleSeconds, options));
                    double atReveal = Distance(focus.Pose(reveal, options));
                    double most = 0.0;
                    for (double t = reveal; t <= plan.Duration + AssemblyFocus.SettleSeconds; t += 1.0 / 30.0)
                        most = Math.Max(most, Distance(focus.Pose(t, options)));
                    expect(most <= Math.Max(rest, atReveal) * 1.01, $"target {target}: the camera pulls back to {most:F2} m and rests at {rest:F2} m");
                }
            });
        }
    }

    private static void RunThreads(Action<string, Action> check, Action<bool, string> expect)
    {
        check("assembly worker: the plan and the camera made on worker threads at once equal the ones of the main thread", () =>
        {
            AssemblyInput input = Fixture("rocket.json");
            var options = new AssemblyCameraOptions();
            AssemblyPlan plan = AssemblyPlanner.Plan(input, new AssemblyOptions { TargetDuration = 40.0 });
            string text = AssemblyJson.WritePlan(plan);
            CameraPose pose = new AssemblyFocus(input, plan).Pose(12.3, options);
            Task<(string Text, CameraPose Pose)>[] runs = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
            {
                AssemblyPlan made = AssemblyPlanner.Plan(input, new AssemblyOptions { TargetDuration = 40.0 });
                return (AssemblyJson.WritePlan(made), new AssemblyFocus(input, made).Pose(12.3, options));
            })).ToArray();
            Task.WaitAll(runs);
            foreach (Task<(string Text, CameraPose Pose)> run in runs)
                expect(run.Result.Text == text && run.Result.Pose == pose, "a worker made another plan or camera");
        });
    }

    private static void RunCrane(Action<string, Action> check, Action<bool, string> expect)
    {
        int moves = 0;
        foreach (string file in AssemblyTests.FixtureFiles())
        {
            string name = Path.GetFileName(file);
            check($"assembly crane {name}: the hook holds the top of every lifted or slid piece and moves without a jump", () =>
            {
                AssemblyInput input = AssemblyJson.ReadInput(File.ReadAllText(file));
                AssemblyPlan plan = AssemblyPlanner.Plan(input);
                var crane = new AssemblyCrane(input, plan);
                List<AssemblyStep> lifts = plan.Steps.Where(s => s.Kind == StepKind.Piece && (s.Label.StartsWith("lift ", StringComparison.Ordinal) || s.Label.StartsWith("slide in ", StringComparison.Ordinal))).ToList();
                expect(plan.Steps.Where(s => s.Crane).SequenceEqual(lifts) && crane.Moves == lifts.Count, $"crane moves {crane.Moves} of {lifts.Count}");
                moves += lifts.Count;
                expect(AssemblyJson.ReadPlan(AssemblyJson.WritePlan(plan)).Steps.Select(s => s.Crane).SequenceEqual(plan.Steps.Select(s => s.Crane)), "the crane flag of the plan file");
                Box3 whole = input.Parts.Select(p => p.Bounds).Aggregate(Box3.Union);
                foreach (AssemblyStep step in lifts)
                {
                    List<int> keys = step.Pieces.SelectMany(id => plan.Pieces[id].Parts).ToList();
                    for (double t = step.Start; t <= step.End; t += 0.1)
                    {
                        CraneRig rig = crane.At(t) ?? throw new InvalidOperationException($"no crane at {t:F2} in step {step.Id}");
                        Box3 box = keys.Select(k => input.Parts[k].Bounds.Transformed(plan.Evaluate(k, t).Q, plan.Evaluate(k, t).T)).Aggregate(Box3.Union);
                        expect((rig.Hook - new V3(box.Max.X, box.Centre.Y, box.Centre.Z)).Length < 1e-6, $"hook off the top of step {step.Id} at {t:F2}");
                        expect(rig.Top.X > whole.Max.X && rig.HookTop.X < rig.Top.X && Math.Abs(rig.Top.Y - rig.Hook.Y) < 1e-9, $"cable of step {step.Id} at {t:F2}");
                    }
                }

                double first = lifts.Count > 0 ? lifts.Min(s => s.Start) - AssemblyCrane.Lead : plan.Duration;
                expect(crane.At(Math.Max(first - 0.05, 0.0)) == null || first <= 0.05, "no crane before the first lift");
                expect(crane.At(plan.Duration + AssemblyCrane.Lead + 0.1) == null, "no crane after the plan");
                double d = whole.Diagonal;
                CraneRig? before = null;
                for (double t = 0.0; t <= plan.Duration + 2.0; t += 1.0 / 60.0)
                {
                    CraneRig? now = crane.At(t);
                    if (before is CraneRig b && now is CraneRig n)
                        expect((n.Hook - b.Hook).Length <= 0.05 * d && (n.Top - b.Top).Length <= 0.05 * d, $"the hook jumps at {t:F2}");
                    before = now;
                }
            });
        }

        check("assembly crane: some fixtures lift a piece by the crane", () => expect(moves > 0, "no crane move in the fixtures"));
    }

    private static V3 Nearest(Box3 box, V3 point) => new(Math.Clamp(point.X, box.Min.X, box.Max.X),
        Math.Clamp(point.Y, box.Min.Y, box.Max.Y), Math.Clamp(point.Z, box.Min.Z, box.Max.Z));

    private static double Distance(CameraPose pose) => (pose.LookAt - pose.Position).Length;

    // True when a point lies inside the share of the picture of a camera pose.
    private static bool InView(CameraPose pose, V3 point, AssemblyCameraOptions options, double share) => Spread(pose, point, options) <= share;

    // How far from the picture centre a point lies, as a share of the half width or of the half height, whichever is more.
    private static double Spread(CameraPose pose, V3 point, AssemblyCameraOptions options)
    {
        V3 forward = (pose.LookAt - pose.Position).NormalizedOr(V3.UnitX);
        V3 right = V3.Cross(forward, pose.Up).NormalizedOr(V3.UnitY);
        V3 up = V3.Cross(right, forward);
        V3 rel = point - pose.Position;
        double depth = V3.Dot(rel, forward);
        if (depth <= 1e-6)
            return double.PositiveInfinity;
        double tanV = Math.Tan(options.Fov * Math.PI / 360.0);
        double tanH = tanV * options.Aspect;
        return Math.Max(Math.Abs(V3.Dot(rel, right)) / depth / tanH, Math.Abs(V3.Dot(rel, up)) / depth / tanV);
    }

    private static AssemblyInput Fixture(string name) =>
        AssemblyJson.ReadInput(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Assembly", name)));
}
