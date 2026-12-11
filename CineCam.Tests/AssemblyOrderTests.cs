using CineCam.Director;
using CineCam.Director.Assembly;

namespace CineCam.Tests;

/// <summary>
/// Tests of the piece settings of an assembly: the shot file field, the planner rules that apply a setting or clamp
/// it, the edits of the order list, and plans with settings on every fixture.
/// </summary>
internal static class AssemblyOrderTests
{
    public static void Run(Action<string, Action> check, Action<bool, string> expect)
    {
        RunFile(check, expect);
        RunPlanner(check, expect);
        RunEdits(check, expect);
        RunFixtures(check, expect);
    }

    private static AssemblyInput Fixture(string name) =>
        AssemblyJson.ReadInput(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Assembly", name)));

    private static AssemblyOptions With(params AssemblyPieceSetting[] settings) => new() { Pieces = settings.ToList() };

    private static string Lines(AssemblyPlan plan) => string.Join(" | ", plan.Order.Select(e => string.Join(",", e.Pieces)));

    private static AssemblyOrderEntry LineOf(AssemblyPlan plan, int piece) => plan.Order.Single(e => e.Pieces.Contains(piece));

    #region Shot file

    private const string TakeWithPieces = """
    {
      "takes": [
        {
          "name": "build",
          "assembly": {
            "pieces": [
              { "key": "12:Tank", "order": 3, "motion": "crane", "skip": true, "pace": 1.5, "futureField": 1 },
              { "key": "4:Probe", "motion": "inPlace" },
              { "key": "7:Nothing" }
            ]
          },
          "camera": [ { "type": "tripod", "position": [1, 2, 3], "lookAt": [0, 0, 0], "duration": 5 } ]
        }
      ]
    }
    """;

    private static void RunFile(Action<string, Action> check, Action<bool, string> expect)
    {
        check("assembly order: the reader fills the piece settings and keeps unknown fields", () =>
        {
            TakeAssembly a = ShotFileJson.Parse(TakeWithPieces).File.DefaultTake.Assembly!;
            expect(a.Pieces.Count == 3, "count " + a.Pieces.Count);
            AssemblyPieceSetting first = a.Pieces[0];
            expect(first.Key == "12:Tank" && first.Order == 3 && first.Motion == PieceMotion.Crane && first.Skip && first.Pace == 1.5, "fields");
            expect(first.Extras.ContainsKey("futureField"), "extra kept");
            expect(a.Pieces[1].Motion == PieceMotion.InPlace && a.Pieces[2].IsDefault, "second and third");
            AssemblyOptions options = a.Options();
            expect(options.Pieces.Count == 2 && options.Pieces[0].Key == "12:Tank", "the options leave out a setting that changes nothing");
        });

        check("assembly order: the writer keeps the settings on one line each and leaves out empty ones", () =>
        {
            string text = ShotFileJson.Write(ShotFileJson.Parse(TakeWithPieces).File);
            expect(text.Contains("{ \"key\": \"12:Tank\", \"order\": 3, \"motion\": \"crane\", \"skip\": true, \"pace\": 1.5, \"futureField\": 1 }", StringComparison.Ordinal), text);
            expect(text.Contains("{ \"key\": \"4:Probe\", \"motion\": \"inPlace\" }", StringComparison.Ordinal) && !text.Contains("7:Nothing", StringComparison.Ordinal), text);
            expect(ShotFileJson.Write(ShotFileJson.Parse(text).File) == text, "stable text");
            string plain = ShotFileJson.Write(ShotFileJson.Parse("""{ "assembly": { "pieces": [] }, "camera": [ { "type": "tripod", "position": [1, 2, 3], "lookAt": [0, 0, 0], "duration": 5 } ] }""").File);
            expect(!plain.Contains("pieces", StringComparison.Ordinal), "no settings, no field: " + plain);
        });

        check("assembly order: a setting without a key, a broken place, an unknown motion and a pace out of range are refused", () =>
        {
            foreach (string bad in new[] { """{ "order": 1 }""", """{ "key": "1:A", "order": 1.5 }""", """{ "key": "1:A", "motion": "fly" }""", """{ "key": "1:A", "pace": 9 }""", "\"1:A\"" })
            {
                string json = "{ \"assembly\": { \"pieces\": [" + bad + "] }, \"camera\": [ { \"type\": \"tripod\", \"position\": [1, 2, 3], \"lookAt\": [0, 0, 0], \"duration\": 5 } ] }";
                bool refused = false;
                try
                {
                    ShotFileJson.Parse(json);
                }
                catch (ShotFileException)
                {
                    refused = true;
                }

                expect(refused, "accepted: " + bad);
            }
        });

        check("assembly order: the plan key, the copy and the plan file carry the settings", () =>
        {
            TakeAssembly a = ShotFileJson.Parse(TakeWithPieces).File.DefaultTake.Assembly!;
            string key = a.PlanKey();
            TakeAssembly copy = a.Clone();
            copy.Pieces[0].Pace = 2.0;
            expect(copy.PlanKey() != key && a.Pieces[0].Pace == 1.5, "the clone is deep and the key follows a change");

            AssemblyInput input = Fixture("triple-core.json");
            AssemblyPlan auto = AssemblyPlanner.Plan(input);
            var setting = new AssemblyPieceSetting { Key = LineOf(auto, 1).Key, Order = 1, Motion = PieceMotion.Slide, Pace = 1.25 };
            AssemblyPlan plan = AssemblyPlanner.Plan(input, With(setting));
            AssemblyPlan back = AssemblyJson.ReadPlan(AssemblyJson.WritePlan(plan));
            expect(back.Options.Pieces.Count == 1 && back.Options.Pieces[0].Key == setting.Key && back.Options.Pieces[0].Motion == PieceMotion.Slide
                && back.Options.Pieces[0].Order == 1 && back.Options.Pieces[0].Pace == 1.25, "options");
            expect(Lines(back) == Lines(plan) && back.Order[1].Requested == 1 && back.Order[1].Move == PieceMove.Slide, "order: " + Lines(back));
            expect(AssemblyJson.WritePlan(back) == AssemblyJson.WritePlan(plan), "round trip");
        });
    }

    #endregion

    #region Planner

    private static void RunPlanner(Action<string, Action> check, Action<bool, string> expect)
    {
        check("assembly order: without settings the order lists every piece once, ground gear and base first, with stable keys", () =>
        {
            foreach (string name in new[] { "triple-core.json", "rocket.json", "luna-1.json" })
            {
                AssemblyInput input = Fixture(name);
                AssemblyPlan plan = AssemblyPlanner.Plan(input);
                List<int> pieces = plan.Order.SelectMany(e => e.Pieces).Order().ToList();
                expect(pieces.SequenceEqual(Enumerable.Range(0, plan.Pieces.Count)), name + ": pieces " + Lines(plan));
                expect(plan.Order[0].Fixed && plan.Order.SkipWhile(e => e.Fixed).All(e => !e.Fixed), name + ": fixed lines first");
                foreach (AssemblyOrderEntry e in plan.Order)
                {
                    int lowest = plan.Pieces[e.Pieces[0]].Parts.Min();
                    expect(e.Key == $"{lowest}:{input.Parts[lowest].TemplateId}" && e.Keys[0] == e.Key && e.Keys.Count == e.Pieces.Count, name + ": key " + e.Key);
                    expect(e.Motion == PieceMotion.Auto && !e.Skip && e.Pace == 1.0 && e.Requested == null && e.Note.Length == 0, name + ": no setting");
                }

                expect(AssemblyPlanner.Plan(input).Order.Select(e => e.Key).SequenceEqual(plan.Order.Select(e => e.Key)), name + ": same keys twice");
            }
        });

        check("assembly order: a setting of an unknown piece changes nothing but one warning", () =>
        {
            AssemblyInput input = Fixture("triple-core.json");
            AssemblyPlan auto = AssemblyPlanner.Plan(input);
            AssemblyPlan plan = AssemblyPlanner.Plan(input, With(
                new AssemblyPieceSetting { Key = "999:Gone", Order = 1 }, new AssemblyPieceSetting { Key = "998:Gone", Skip = true }));
            expect(plan.Warnings.Count == auto.Warnings.Count + 1 && plan.Warnings.Any(w => w.StartsWith("2 piece setting(s) name pieces", StringComparison.Ordinal)), string.Join("; ", plan.Warnings));
            expect(Lines(plan) == Lines(auto) && plan.Duration == auto.Duration && plan.Steps.Count == auto.Steps.Count, "same plan");
        });

        check("assembly order: a piece moved earlier is built earlier when the piece it joins stands", () =>
        {
            AssemblyInput input = Fixture("triple-core.json");
            AssemblyPlan auto = AssemblyPlanner.Plan(input);
            expect(Lines(auto) == "2 | 3,4 | 1 | 0", "automatic order " + Lines(auto));
            AssemblyPlan plan = AssemblyPlanner.Plan(input, With(new AssemblyPieceSetting { Key = LineOf(auto, 1).Key, Order = 1 }));
            expect(Lines(plan) == "2 | 1 | 3,4 | 0", "order " + Lines(plan));
            expect(CheckPlan(input, plan).Count == 0, string.Join("; ", CheckPlan(input, plan)));
            AssemblyStep lift = plan.Steps.Single(s => s.Kind == StepKind.Piece && s.Parts.Count == 0 && s.Pieces.SequenceEqual([1]));
            AssemblyStep slide = plan.Steps.Single(s => s.Kind == StepKind.Piece && s.Pieces.SequenceEqual([3, 4]));
            expect(lift.End <= slide.Start, "the upper stage is lifted before the boosters slide in");
            expect(plan.Order[1].Requested == 1 && plan.Order[1].Note.Length == 0, "no note");
        });

        check("assembly order: a piece moved before the piece it joins is clamped after it, with a note and a warning", () =>
        {
            AssemblyInput input = Fixture("triple-core.json");
            AssemblyPlan auto = AssemblyPlanner.Plan(input);
            AssemblyPlan plan = AssemblyPlanner.Plan(input, With(new AssemblyPieceSetting { Key = LineOf(auto, 0).Key, Order = 1 }));
            expect(Lines(plan) == Lines(auto), "order " + Lines(plan));
            AssemblyOrderEntry capsule = LineOf(plan, 0);
            expect(capsule.Requested == 1 && capsule.Note.Contains("joins", StringComparison.Ordinal) && capsule.Note.Contains(LineOf(plan, 1).Label, StringComparison.Ordinal), capsule.Note);
            expect(plan.Warnings.Contains(capsule.Note), "the note is a plan warning");
            expect(CheckPlan(input, plan).Count == 0, string.Join("; ", CheckPlan(input, plan)));
        });

        check("assembly order: a setting of one copy of a symmetry set moves the whole set", () =>
        {
            AssemblyInput input = Fixture("triple-core.json");
            AssemblyPlan auto = AssemblyPlanner.Plan(input);
            AssemblyOrderEntry sides = LineOf(auto, 3);
            expect(sides.Keys.Count == 2, "two keys");
            AssemblyPlan plan = AssemblyPlanner.Plan(input, With(new AssemblyPieceSetting { Key = sides.Keys[1], Order = 2, Motion = PieceMotion.Crane }));
            expect(Lines(plan) == "2 | 1 | 3,4 | 0", "order " + Lines(plan));
            AssemblyOrderEntry line = LineOf(plan, 4);
            expect(line.Pieces.SequenceEqual([3, 4]) && line.Motion == PieceMotion.Crane && line.Move == PieceMove.Crane, "both copies");
            AssemblyStep lift = plan.Steps.Single(s => s.Kind == StepKind.Piece && s.Pieces.SequenceEqual([3, 4]));
            expect(lift.Label.StartsWith("lift ", StringComparison.Ordinal), lift.Label);
            foreach (int piece in new[] { 3, 4 })
            {
                AssemblySegment last = plan.PieceTracks[piece][^1];
                expect(last.From.T.X > 0.0 && Math.Abs(last.From.T.Y) < 1e-9 && Math.Abs(last.From.T.Z) < 1e-9, "the crane lowers each copy from above");
            }

            expect(CheckPlan(input, plan).Count == 0, string.Join("; ", CheckPlan(input, plan)));
        });

        check("assembly order: the motions slide and in place take their own paths", () =>
        {
            AssemblyInput input = Fixture("triple-core.json");
            AssemblyPlan auto = AssemblyPlanner.Plan(input);
            AssemblyPlan plan = AssemblyPlanner.Plan(input, With(
                new AssemblyPieceSetting { Key = LineOf(auto, 1).Key, Motion = PieceMotion.Slide },
                new AssemblyPieceSetting { Key = LineOf(auto, 0).Key, Motion = PieceMotion.InPlace }));
            AssemblySegment slide = plan.PieceTracks[1][^1];
            expect(Math.Abs(slide.From.T.X) < 1e-9 && new V3(0.0, slide.From.T.Y, slide.From.T.Z).Length > 1.0, "the upper stage slides in across the axis");
            expect(plan.Steps.Single(s => s.Kind == StepKind.Piece && s.Pieces.SequenceEqual([1])).Label.StartsWith("slide in ", StringComparison.Ordinal), "label");
            expect(!plan.PieceTracks.ContainsKey(0) && !plan.Steps.Any(s => s.Kind == StepKind.Piece && s.Pieces.Contains(0)), "the capsule has no piece move");
            expect(LineOf(plan, 0).Move == PieceMove.InPlace && LineOf(plan, 1).Move == PieceMove.Slide, "moves");
            double placed = plan.Steps.Where(s => s.Pieces.Contains(1)).Max(s => s.End);
            expect(plan.Steps.Where(s => s.Parts.Any(plan.Pieces[0].Parts.Contains)).All(s => s.Start >= placed - 1e-9), "the capsule is built on the placed upper stage");
            expect(CheckPlan(input, plan).Count == 0, string.Join("; ", CheckPlan(input, plan)));
        });

        check("assembly order: a piece in place from the start shows at its place from time 0 and others join it", () =>
        {
            AssemblyInput input = Fixture("triple-core.json");
            AssemblyPlan auto = AssemblyPlanner.Plan(input);
            AssemblyPlan plan = AssemblyPlanner.Plan(input, With(new AssemblyPieceSetting { Key = LineOf(auto, 3).Key, Skip = true }));
            foreach (int k in plan.Pieces[3].Parts.Concat(plan.Pieces[4].Parts))
            {
                PartPose pose = plan.Evaluate(k, 0.0);
                expect(pose.Visible && pose.T.Length < 1e-9 && pose.Q.Angle < 1e-9, $"part {k} at its place at 0");
            }

            AssemblyStep present = plan.Steps[0];
            expect(present.Start == 0.0 && present.End == 0.0 && present.Pieces.SequenceEqual([3, 4]) && present.Label.StartsWith("in place from the start", StringComparison.Ordinal), present.Label);
            expect(LineOf(plan, 3).Move == PieceMove.Present && plan.Duration < auto.Duration, "shorter");
            expect(PlanProblems(input, plan).Count == 0, string.Join("; ", PlanProblems(input, plan)));

            AssemblyPlan bare = AssemblyPlanner.Plan(input, With(new AssemblyPieceSetting { Key = LineOf(auto, 2).Key, Skip = true }));
            expect(!bare.Steps.Any(s => s.Kind == StepKind.Erect) && bare.Pieces[2].Parts.All(k => bare.Appear[k] == 0.0), "a base in place from the start is not raised");
            expect(PlanProblems(input, bare).Count == 0, string.Join("; ", PlanProblems(input, bare)));
        });

        check("assembly order: the time of a piece stretches its steps, and the fixed length still holds", () =>
        {
            AssemblyInput input = Fixture("triple-core.json");
            AssemblyPlan auto = AssemblyPlanner.Plan(input);
            AssemblyPlan plan = AssemblyPlanner.Plan(input, With(new AssemblyPieceSetting { Key = LineOf(auto, 1).Key, Pace = 2.0 }));
            static double Lift(AssemblyPlan p) => p.Steps.Single(s => s.Kind == StepKind.Piece && s.Pieces.SequenceEqual([1])) is var s ? s.End - s.Start : 0.0;
            expect(Math.Abs(Lift(plan) - 2.0 * Lift(auto)) < 1e-6, $"lift {Lift(plan):0.000} and {Lift(auto):0.000}");
            AssemblyStep firstPart = plan.Steps.First(s => s.Kind == StepKind.Part && s.Pieces.SequenceEqual([1]));
            AssemblyStep autoPart = auto.Steps.First(s => s.Kind == StepKind.Part && s.Pieces.SequenceEqual([1]));
            expect(Math.Abs((firstPart.End - firstPart.Start) - 2.0 * (autoPart.End - autoPart.Start)) < 1e-6, "part step");
            expect(plan.Duration > auto.Duration, "longer");
            var options = With(new AssemblyPieceSetting { Key = LineOf(auto, 1).Key, Pace = 2.0 });
            options.TargetDuration = 60.0;
            AssemblyPlan fixedLength = AssemblyPlanner.Plan(input, options);
            expect(Math.Abs(fixedLength.Duration - 60.0) < 1e-9 && CheckPlan(input, fixedLength).Count == 0, "length " + fixedLength.Duration);
        });

        check("assembly order: ground gear and the base keep their places and the base keeps its motion", () =>
        {
            AssemblyInput input = Fixture("triple-core.json");
            AssemblyPlan auto = AssemblyPlanner.Plan(input);
            AssemblyPlan plan = AssemblyPlanner.Plan(input, With(new AssemblyPieceSetting { Key = LineOf(auto, 2).Key, Order = 3, Motion = PieceMotion.Crane }));
            expect(Lines(plan) == Lines(auto) && plan.Steps.Any(s => s.Kind == StepKind.Erect), "base kept");
            expect(plan.Warnings.Any(w => w.Contains("keep their places", StringComparison.Ordinal)) && plan.Warnings.Any(w => w.Contains("built in place", StringComparison.Ordinal)), string.Join("; ", plan.Warnings));
            expect(LineOf(plan, 2).Requested == null, "no wanted place shown for a fixed line");
        });

        check("assembly order: a fairing moved before its payload closes after it", () =>
        {
            AssemblyInput input = Fairing();
            AssemblyPlan auto = AssemblyPlanner.Plan(input);
            int shell = auto.PieceOf(4), payload = auto.PieceOf(3);
            AssemblyPlan plan = AssemblyPlanner.Plan(input, With(new AssemblyPieceSetting { Key = LineOf(auto, shell).Key, Order = 1 }));
            expect(plan.Order.FindIndex(e => e.Pieces.Contains(shell)) > plan.Order.FindIndex(e => e.Pieces.Contains(payload)), Lines(plan));
            expect(LineOf(plan, shell).Note.Contains("closes around", StringComparison.Ordinal), LineOf(plan, shell).Note);
            expect(CheckPlan(input, plan).Count == 0, string.Join("; ", CheckPlan(input, plan)));
        });
    }

    private static AssemblyInput Fairing() => new()
    {
        Vehicle = "fairing",
        Parts =
        [
            AssemblyTests.Part(0, -1, "tank", new V3(0, -1, -1), new V3(6, 1, 1), PartTags.Tank),
            AssemblyTests.Part(1, 0, "engine", new V3(-1.5, -0.6, -0.6), new V3(0, 0.6, 0.6), PartTags.Engine),
            AssemblyTests.Part(2, 0, "adapter", new V3(6, -0.8, -0.8), new V3(6.3, 0.8, 0.8)),
            AssemblyTests.Part(3, 2, "satellite", new V3(6.4, -0.6, -0.6), new V3(8, 0.6, 0.6), PartTags.Command),
            AssemblyTests.Part(4, 0, "fairing half", new V3(6, -1, -1), new V3(9.5, 1, 0), PartTags.Decoupler),
            AssemblyTests.Part(5, 0, "fairing half", new V3(6, -1, 0), new V3(9.5, 1, 1), PartTags.Decoupler),
        ],
        Cuts = [new AssemblyCut(3, 2, 2), new AssemblyCut(4, 0, 3), new AssemblyCut(5, 0, 3)],
    };

    private static List<string> CheckPlan(AssemblyInput input, AssemblyPlan plan) => AssemblyTests.CheckPlan(input, plan);

    /// <summary>
    /// The checks of a plan with settings. A piece in place from the start has its step first, so the rules of the
    /// automatic order about the first steps do not apply, and a build spot that the user chose may touch a part,
    /// which the plan only warns about.
    /// </summary>
    private static List<string> PlanProblems(AssemblyInput input, AssemblyPlan plan)
    {
        bool present = plan.Order.Any(e => e.Skip);
        return CheckPlan(input, plan)
            .Where(p => !p.StartsWith("the build spot", StringComparison.Ordinal))
            .Where(p => !present || !(p.StartsWith("a ground part comes", StringComparison.Ordinal) || p.StartsWith("the base piece", StringComparison.Ordinal)
                || p.StartsWith("a shell starts", StringComparison.Ordinal)))
            .ToList();
    }

    #endregion

    #region Edits

    private static void RunEdits(Action<string, Action> check, Action<bool, string> expect)
    {
        check("assembly order edit: up and down swap two lines and a second swap gives the automatic order back", () =>
        {
            AssemblyInput input = Fixture("triple-core.json");
            var assembly = new TakeAssembly();
            AssemblyPlan auto = AssemblyPlanner.Plan(input, assembly.Options());
            expect(!AssemblyOrderEdit.CanMove(auto, 1, -1) && !AssemblyOrderEdit.CanMove(auto, 0, 1) && !AssemblyOrderEdit.CanMove(auto, 3, 1), "fixed and edge lines");
            expect(AssemblyOrderEdit.Move(assembly, auto, 2, -1), "moved");
            AssemblyPlan swapped = AssemblyPlanner.Plan(input, assembly.Options());
            expect(Lines(swapped) == "2 | 1 | 3,4 | 0" && assembly.Pieces.Count == 2, Lines(swapped) + " with " + assembly.Pieces.Count);
            expect(AssemblyOrderEdit.Move(assembly, swapped, 1, 1), "moved back");
            AssemblyPlan back = AssemblyPlanner.Plan(input, assembly.Options());
            expect(Lines(back) == Lines(auto), Lines(back));
            var again = new TakeAssembly();
            AssemblyOrderEdit.Move(again, auto, 2, -1, auto.Order.Select(e => e.Key).ToList());
            AssemblyOrderEdit.Move(again, AssemblyPlanner.Plan(input, again.Options()), 1, 1, auto.Order.Select(e => e.Key).ToList());
            expect(again.Pieces.Count == 0, "a swap back to the automatic order leaves no setting: " + again.Pieces.Count);
            AssemblyOrderEdit.Reset(assembly);
            expect(!AssemblyOrderEdit.HasSettings(assembly) && assembly.Pieces.Count == 0, "reset");
            expect(AssemblyJson.WritePlan(AssemblyPlanner.Plan(input, assembly.Options())) == AssemblyJson.WritePlan(auto), "the automatic plan after a reset");
        });

        check("assembly order edit: a swap that the rules undo keeps the list possible and shows the note", () =>
        {
            AssemblyInput input = Fixture("triple-core.json");
            var assembly = new TakeAssembly();
            AssemblyPlan auto = AssemblyPlanner.Plan(input, assembly.Options());
            expect(AssemblyOrderEdit.Move(assembly, auto, 3, -1), "moved");
            AssemblyPlan plan = AssemblyPlanner.Plan(input, assembly.Options());
            expect(Lines(plan) == Lines(auto) && LineOf(plan, 0).Note.Length > 0, Lines(plan));
        });

        check("assembly order edit: a setting back at its default is removed", () =>
        {
            AssemblyInput input = Fixture("triple-core.json");
            var assembly = new TakeAssembly();
            AssemblyPlan plan = AssemblyPlanner.Plan(input, assembly.Options());
            AssemblyOrderEntry line = LineOf(plan, 1);
            AssemblyOrderEdit.SetMotion(assembly, line, PieceMotion.Slide);
            AssemblyOrderEdit.SetPace(assembly, line, 9.0);
            AssemblyOrderEdit.SetSkip(assembly, line, true);
            expect(assembly.Pieces.Count == 1 && assembly.Pieces[0].Pace == AssemblyPieceSetting.MaxPace && assembly.Pieces[0].Skip, "one setting");
            AssemblyOrderEdit.SetMotion(assembly, line, PieceMotion.Auto);
            AssemblyOrderEdit.SetPace(assembly, line, 1.0);
            AssemblyOrderEdit.SetSkip(assembly, line, false);
            expect(assembly.Pieces.Count == 0, "removed");
        });
    }

    #endregion

    #region Fixtures

    private static void RunFixtures(Action<string, Action> check, Action<bool, string> expect)
    {
        foreach (string file in AssemblyTests.FixtureFiles())
        {
            string name = Path.GetFileNameWithoutExtension(file);
            check($"assembly order fixture {name}: every move, motion and piece in place gives a valid plan", () =>
            {
                AssemblyInput input = AssemblyJson.ReadInput(File.ReadAllText(file));
                AssemblyPlan auto = AssemblyPlanner.Plan(input);
                var problems = auto.Order.Where(e => e.Note.Length > 0).Select(e => "a note without settings: " + e.Note).ToList();
                for (int i = 0; i < auto.Order.Count; i++)
                {
                    AssemblyOrderEntry line = auto.Order[i];
                    var settings = new List<(string What, AssemblyPieceSetting Setting)> { ("skip", new AssemblyPieceSetting { Key = line.Key, Skip = true }) };
                    if (!line.Fixed)
                    {
                        settings.Add(("first", new AssemblyPieceSetting { Key = line.Key, Order = 0 }));
                        foreach (PieceMotion motion in new[] { PieceMotion.Crane, PieceMotion.InPlace, PieceMotion.Slide })
                            settings.Add((motion.ToString(), new AssemblyPieceSetting { Key = line.Key, Motion = motion, Pace = 0.5 }));
                    }

                    foreach ((string what, AssemblyPieceSetting setting) in settings)
                    {
                        AssemblyPlan plan = AssemblyPlanner.Plan(input, With(setting));
                        problems.AddRange(PlanProblems(input, plan).Take(2).Select(p => $"{line.Key} {what}: {p}"));
                        if (what is "Crane" or "Slide" && plan.Warnings.FirstOrDefault(w => w.StartsWith("the build spot", StringComparison.Ordinal)) is string spot
                            && !auto.Warnings.Contains(spot))
                            problems.Add($"{line.Key} {what}: {spot}");
                        if (plan.Order.SelectMany(e => e.Pieces).Count() != auto.Pieces.Count)
                            problems.Add($"{line.Key} {what}: the order lost a piece");
                        if (AssemblyJson.WritePlan(AssemblyPlanner.Plan(input, With(setting))) != AssemblyJson.WritePlan(plan))
                            problems.Add($"{line.Key} {what}: not the same plan twice");
                    }
                }

                expect(problems.Count == 0, string.Join("; ", problems.Take(6)));
            });
        }
    }

    #endregion
}
