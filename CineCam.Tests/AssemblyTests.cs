using CineCam.Director;
using CineCam.Director.Assembly;

namespace CineCam.Tests;

/// <summary>
/// Tests of the assembly planner: the quaternion maths, the JSON files, the checks of a plan on the fixtures
/// of real vehicles, and small hand-made trees. Set CINECAM_ASSEMBLY_FIXTURES to a folder of more input files
/// to check them too.
/// </summary>
internal static class AssemblyTests
{
    private const double Tiny = 1e-9;

    public static void Run(Action<string, Action> check, Action<bool, string> expect)
    {
        RunQuaternion(check, expect);
        RunJson(check, expect);
        RunFixtures(check, expect);
        RunHandMade(check, expect);
    }

    private const string Usage = "usage: --assembly INPUT.JSON [--plan OUT.JSON] [--samples OUT.JSON [--fps 30]] [--camera OUT.CSV [--tail SECONDS]] [--target SECONDS]";

    /// <summary>
    /// The command line mode. It prints the order, writes the plan, and writes samples of the plan as read back
    /// from its JSON text, which is what a player in another language reads.
    /// </summary>
    public static int RunCli(string[] args)
    {
        string? input = null, output = null, samples = null, camera = null;
        double? target = null;
        double fps = 30.0, tail = 0.0;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--assembly" when i + 1 < args.Length:
                    input = args[++i];
                    break;
                case "--plan" when i + 1 < args.Length:
                    output = args[++i];
                    break;
                case "--samples" when i + 1 < args.Length:
                    samples = args[++i];
                    break;
                case "--camera" when i + 1 < args.Length:
                    camera = args[++i];
                    break;
                case "--fps" when i + 1 < args.Length && double.TryParse(args[i + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double f) && f > 0.0:
                    fps = f;
                    i++;
                    break;
                case "--tail" when i + 1 < args.Length && double.TryParse(args[i + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double after) && after >= 0.0:
                    tail = after;
                    i++;
                    break;
                case "--target" when i + 1 < args.Length && double.TryParse(args[i + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double t):
                    target = t;
                    i++;
                    break;
                default:
                    Console.Error.WriteLine(Usage);
                    return 2;
            }
        }

        if (input == null)
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        try
        {
            AssemblyInput model = AssemblyJson.ReadInput(File.ReadAllText(input));
            AssemblyPlan plan = AssemblyPlanner.Plan(model, new AssemblyOptions { TargetDuration = target });
            Console.Write(plan.Describe());
            string text = AssemblyJson.WritePlan(plan);
            if (output != null)
                File.WriteAllText(output, text);
            if (samples != null)
                File.WriteAllText(samples, AssemblyJson.WriteSamples(AssemblyJson.ReadPlan(text), fps));
            if (camera != null)
                File.WriteAllText(camera, CameraCsv(model, plan, fps, tail));
            return 0;
        }
        catch (Exception ex) when (ex is IOException or AssemblyFileException or ArgumentException)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            return 1;
        }
    }

    // The automatic camera of the plan per picture, in the vehicle frame: plan time, smoothed focus, azimuth and elevation,
    // camera position, aim and vertical field of view, and the focus box before the smoothing. The rows go on for the tail after the plan, where the camera holds.
    private static string CameraCsv(AssemblyInput input, AssemblyPlan plan, double fps, double tail)
    {
        var focus = new AssemblyFocus(input, plan);
        var options = new AssemblyCameraOptions();
        var text = new System.Text.StringBuilder();
        text.AppendLine("time,centreX,centreY,centreZ,halfX,halfY,halfZ,azimuth,elevation,cameraX,cameraY,cameraZ,lookX,lookY,lookZ,fov,rawMinX,rawMaxX,rawSizeY,rawSizeZ");
        System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
        for (int i = 0; i * (1.0 / fps) <= plan.Duration + tail + 1e-9; i++)
        {
            double t = i / fps;
            AssemblyFrame f = focus.At(t);
            CameraPose pose = focus.Pose(t, options);
            text.Append(inv, $"{t:F4},{f.Centre.X:F4},{f.Centre.Y:F4},{f.Centre.Z:F4},{f.Half.X:F4},{f.Half.Y:F4},{f.Half.Z:F4},");
            text.Append(inv, $"{focus.AzimuthDeg(t):F4},{f.ElevationDeg:F4},{pose.Position.X:F4},{pose.Position.Y:F4},{pose.Position.Z:F4},");
            text.Append(inv, $"{pose.LookAt.X:F4},{pose.LookAt.Y:F4},{pose.LookAt.Z:F4},{pose.Fov:F3},");
            Box3 raw = focus.RawAt(t);
            text.Append(inv, $"{raw.Min.X:F3},{raw.Max.X:F3},{raw.Size.Y:F3},{raw.Size.Z:F3}");
            text.AppendLine();
        }

        return text.ToString();
    }

    #region Quaternion

    private static void RunQuaternion(Action<string, Action> check, Action<bool, string> expect)
    {
        check("assembly Q4: FromXyzRadians gives the numbers of QuaternionEx.CreateFromXyzRadians", () =>
        {
            // Reference values from the formula of QuaternionEx.CreateFromXyzRadians in KSA 2026.11.25.5949.
            Q4 q = Q4.FromXyzRadians(0.3, -1.2, 2.0);
            expect(Near(q, new Q4(0.536434113891190, -0.197867756264586, 0.732287762865607, 0.369920835912059), 1e-12), q.ToString());
            Q4 flip = Q4.FromXyzRadians(3.1416, 0.0, 0.0);
            expect(Near(flip, new Q4(0.999999999993254, 0.0, 0.0, -0.000003673205103), 1e-12), flip.ToString());
        });

        check("assembly Q4: the Euler order is X first, then Y, then Z about the fixed axes", () =>
        {
            Q4 q = Q4.FromXyzRadians(0.4, 0.9, -1.3);
            Q4 composed = Q4.FromAxisAngle(V3.UnitZ, -1.3) * Q4.FromAxisAngle(V3.UnitY, 0.9) * Q4.FromAxisAngle(V3.UnitX, 0.4);
            expect(Near(q, composed, 1e-12), q + " vs " + composed);
            var v = new V3(0.3, -2.0, 1.1);
            V3 stepwise = Q4.FromAxisAngle(V3.UnitZ, -1.3).Rotate(Q4.FromAxisAngle(V3.UnitY, 0.9).Rotate(Q4.FromAxisAngle(V3.UnitX, 0.4).Rotate(v)));
            expect((q.Rotate(v) - stepwise).Length < 1e-12, "rotation of a vector");
        });

        check("assembly Q4: a quarter turn about Z takes X to Y, and the inverse undoes a turn", () =>
        {
            Q4 q = Q4.FromXyzRadians(0.0, 0.0, Math.PI / 2.0);
            expect((q.Rotate(V3.UnitX) - V3.UnitY).Length < 1e-12, "X to Y");
            Q4 r = Q4.FromXyzRadians(0.7, -0.2, 2.9);
            var v = new V3(1.0, 2.0, 3.0);
            expect((r.Inverse().Rotate(r.Rotate(v)) - v).Length < 1e-12, "inverse");
            expect(Near(r * r.Inverse(), Q4.Identity, 1e-12), "product with the inverse");
            expect(Math.Abs(Q4.FromAxisAngle(V3.UnitY, 1.1).Angle - 1.1) < 1e-12, "angle");
        });

        check("assembly Q4: Slerp runs along the shorter arc at a steady rate, and FromTo turns one direction onto another", () =>
        {
            Q4 a = Q4.FromAxisAngle(V3.UnitZ, 0.2);
            Q4 b = Q4.FromAxisAngle(V3.UnitZ, 1.4);
            expect(Near(Q4.Slerp(a, b, 0.5), Q4.FromAxisAngle(V3.UnitZ, 0.8), 1e-12), "half way");
            Q4 negated = new(-b.X, -b.Y, -b.Z, -b.W);
            expect(Near(Q4.Slerp(a, negated, 0.25), Q4.FromAxisAngle(V3.UnitZ, 0.5), 1e-12), "the same rotation with the other sign");
            expect(Near(Q4.Slerp(a, b, 0.0), a, 1e-12) && Near(Q4.Slerp(a, b, 1.0), b, 1e-12), "ends");
            foreach (V3 to in new[] { new V3(0, 0, -1), new V3(-1, 0, 0), new V3(0.3, 0.4, -0.5), V3.UnitX })
            {
                Q4 turn = Q4.FromTo(V3.UnitX, to);
                expect((turn.Rotate(V3.UnitX) - to.NormalizedOr(V3.UnitX)).Length < 1e-12, "FromTo " + to);
            }
        });

        check("assembly motion: the eases, a rigid offset about a pivot, and a track that holds between segments", () =>
        {
            expect(AssemblyMotion.Apply(AssemblyEase.Linear, 0.25) == 0.25, "linear");
            expect(Math.Abs(AssemblyMotion.Apply(AssemblyEase.EaseOutCubic, 0.5) - 0.875) < Tiny, "out cubic");
            expect(Math.Abs(AssemblyMotion.Apply(AssemblyEase.EaseInOutSine, 0.5) - 0.5) < Tiny, "in out sine");
            expect(AssemblyMotion.Apply(AssemblyEase.EaseInOutSine, 1.2) == 1.0, "clamped");
            var r = new Rigid(Q4.FromAxisAngle(V3.UnitZ, Math.PI / 2.0), new V3(0, 0, 5), new V3(1, 0, 0));
            V3 p = new(2, 0, 0);
            expect((r.Apply(p) - new V3(1, 1, 5)).Length < 1e-12, "apply");
            PartPose folded = r.Fold();
            expect((folded.Apply(p) - r.Apply(p)).Length < 1e-12, "fold");
            var track = new List<AssemblySegment>
            {
                new(1.0, 2.0, Rigid.Translation(new V3(4, 0, 0)), Rigid.Translation(new V3(2, 0, 0)), AssemblyEase.Linear),
                new(3.0, 4.0, Rigid.Translation(new V3(2, 0, 0)), Rigid.Identity, AssemblyEase.Linear),
            };
            expect(AssemblyMotion.Evaluate(track, 0.0).T.X == 4.0, "before");
            expect(Math.Abs(AssemblyMotion.Evaluate(track, 1.5).T.X - 3.0) < Tiny, "inside");
            expect(AssemblyMotion.Evaluate(track, 2.5).T.X == 2.0, "between");
            expect(AssemblyMotion.Evaluate(track, 9.0).T.X == 0.0, "after");
        });
    }

    #endregion

    #region JSON

    private static void RunJson(Action<string, Action> check, Action<bool, string> expect)
    {
        check("assembly JSON: an input and a plan round trip to the same text", () =>
        {
            AssemblyInput input = Boosters();
            string text = AssemblyJson.WriteInput(input);
            string again = AssemblyJson.WriteInput(AssemblyJson.ReadInput(text));
            expect(text == again, "the input text changed");
            expect(text.All(c => c < 128) && text.Contains("\"templateId\"") && text.Contains("\"tags\": [\n        \"engine\""), "camelCase names and tag names");
            AssemblyPlan plan = AssemblyPlanner.Plan(input);
            string planText = AssemblyJson.WritePlan(plan);
            AssemblyPlan back = AssemblyJson.ReadPlan(planText);
            expect(AssemblyJson.WritePlan(back) == planText, "the plan text changed");
            foreach (AssemblyPart part in input.Parts)
            {
                for (double t = 0.0; t <= plan.Duration; t += 0.37)
                {
                    PartPose a = plan.Evaluate(part.Key, t), b = back.Evaluate(part.Key, t);
                    expect(a.Visible == b.Visible && (a.T - b.T).Length < 1e-5 && Near(a.Q, b.Q, 1e-5), $"pose of part {part.Key} at {t}");
                }
            }
        });

        check("assembly JSON: the reader rejects a bad file and a newer version", () =>
        {
            expect(Throws(() => AssemblyJson.ReadInput("[1, 2]")), "not an object");
            expect(Throws(() => AssemblyJson.ReadInput("{\"version\": 9, \"parts\": []}")), "newer version");
            expect(Throws(() => AssemblyJson.ReadInput("{\"parts\": [{\"key\": 0, \"position\": [1, 2]}]}")), "a short vector");
            expect(Throws(() => AssemblyJson.ReadInput("{\"parts\": [{\"key\": 0, \"joint\": \"glue\"}]}")), "an unknown joint");
            expect(Throws(() => AssemblyPlanner.Plan(AssemblyJson.ReadInput("{\"parts\": [{\"key\": 0, \"parent\": 0}]}"))), "a part that is its own parent");
        });

        check("assembly JSON: the plan keeps the options, and a target duration scales every time", () =>
        {
            AssemblyInput input = Boosters();
            AssemblyPlan natural = AssemblyPlanner.Plan(input, new AssemblyOptions { ErectTime = 4.0 });
            AssemblyPlan scaled = AssemblyPlanner.Plan(input, new AssemblyOptions { TargetDuration = 30.0, ErectTime = 4.0 });
            expect(Math.Abs(scaled.Duration - 30.0) < 1e-9, "duration " + scaled.Duration);
            // The lead-in keeps its length and the times after it are scaled.
            double lead = natural.Options.LeadIn;
            double f = (30.0 - lead) / (natural.Duration - lead);
            double Map(double t) => lead + (t - lead) * f;
            expect(scaled.Steps.Count == natural.Steps.Count, "the same steps");
            expect(Math.Abs(scaled.Steps[0].Start - natural.Steps[0].Start) < 1e-9, "the first step starts after the same lead-in");
            expect(scaled.Steps.Zip(natural.Steps).All(p => Math.Abs(p.First.Start - Map(p.Second.Start)) < 1e-6 && Math.Abs(p.First.End - Map(p.Second.End)) < 1e-6), "scaled times");
            int part = natural.Steps[^1].Parts.Count > 0 ? natural.Steps[^1].Parts[0] : 0;
            expect((scaled.Evaluate(part, Map(10.0)).T - natural.Evaluate(part, 10.0).T).Length < 1e-6, "scaled tracks");
            AssemblyPlan back = AssemblyJson.ReadPlan(AssemblyJson.WritePlan(scaled));
            expect(back.Options.TargetDuration == 30.0 && back.Options.ErectTime == 4.0 && back.Options.Bay == null, "options");
            AssemblyPlan given = AssemblyJson.ReadPlan(AssemblyJson.WritePlan(AssemblyPlanner.Plan(input, new AssemblyOptions { Bay = new V3(0, 1, 0) })));
            expect(given.Options.Bay == new V3(0, 1, 0), "a given bay");
        });

        check("assembly JSON: the samples hold the evaluated offset of every part at every frame", () =>
        {
            AssemblyPlan plan = AssemblyJson.ReadPlan(AssemblyJson.WritePlan(AssemblyPlanner.Plan(Boosters())));
            using var doc = System.Text.Json.JsonDocument.Parse(AssemblyJson.WriteSamples(plan, 30.0));
            System.Text.Json.JsonElement parts = doc.RootElement.GetProperty("parts");
            expect(parts.EnumerateObject().Count() == plan.PartCount, "one array per part");
            System.Text.Json.JsonElement rows = parts.GetProperty("4");
            int frames = rows.GetArrayLength();
            expect(Math.Abs(rows[frames - 1][0].GetDouble() - plan.Duration) < 1e-6 && rows[0][0].GetDouble() == 0.0, "from 0 to the duration");
            expect(frames >= (int)(plan.Duration * 30.0), "every frame");
            foreach (int i in new[] { 0, frames / 3, frames / 2, frames - 1 })
            {
                System.Text.Json.JsonElement row = rows[i];
                PartPose pose = plan.Evaluate(4, row[0].GetDouble());
                expect((row[1].GetInt32() == 1) == pose.Visible, "visible");
                expect(Math.Abs(row[5].GetDouble() - pose.Q.W) < 1e-6 && Math.Abs(row[6].GetDouble() - pose.T.X) < 1e-6
                    && Math.Abs(row[7].GetDouble() - pose.T.Y) < 1e-6 && Math.Abs(row[8].GetDouble() - pose.T.Z) < 1e-6, "pose at row " + i);
            }
        });
    }

    #endregion

    #region Fixtures

    internal static IEnumerable<string> FixtureFiles()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Assembly");
        IEnumerable<string> files = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.json").Order(StringComparer.Ordinal) : [];
        string? extra = Environment.GetEnvironmentVariable("CINECAM_ASSEMBLY_FIXTURES");
        if (!string.IsNullOrWhiteSpace(extra) && Directory.Exists(extra))
            files = files.Concat(Directory.GetFiles(extra, "*.json").Order(StringComparer.Ordinal));
        return files;
    }

    private static void RunFixtures(Action<string, Action> check, Action<bool, string> expect)
    {
        List<string> files = FixtureFiles().ToList();
        check("assembly fixtures: the stock and test vehicles are there", () =>
            expect(files.Count(f => Path.GetDirectoryName(f)!.EndsWith(Path.Combine("Fixtures", "Assembly"), StringComparison.Ordinal)) >= 4, "fixture count " + files.Count));
        string? rideshare = files.FirstOrDefault(f => Path.GetFileName(f) == "rideshare-strongback.json");
        if (rideshare != null)
        {
            check("assembly fixture rideshare-strongback: the lying first stage and the crane spot are clear of the strongback", () =>
            {
                AssemblyInput input = AssemblyJson.ReadInput(File.ReadAllText(rideshare));
                AssemblyPlan plan = AssemblyPlanner.Plan(input);
                AssemblyPart strongback = input.Parts.Single(p => p.TemplateId.Contains("Strongback", StringComparison.Ordinal));
                AssemblyStep erect = plan.Steps.Single(s => s.Kind == StepKind.Erect);
                foreach (int k in plan.Pieces[erect.Pieces[0]].Parts)
                {
                    PartPose pose = plan.Evaluate(k, erect.Start);
                    expect(Box3.OverlapVolume(input.Parts[k].Bounds.Transformed(pose.Q, pose.T), strongback.Bounds) == 0.0, $"lying part {k}");
                }

                AssemblyStep lift = plan.Steps.First(s => s.Kind == StepKind.Piece && s.Parts.Count == 0);
                foreach (int k in plan.Pieces[lift.Pieces[0]].Parts)
                {
                    PartPose pose = plan.Evaluate(k, lift.Start);
                    expect(Box3.OverlapVolume(input.Parts[k].Bounds.Transformed(pose.Q, pose.T), strongback.Bounds) == 0.0, $"waiting part {k}");
                }

                expect(!plan.Warnings.Any(w => w.StartsWith("the build spot", StringComparison.Ordinal)), string.Join("; ", plan.Warnings));
            });
        }

        foreach (string file in files)
        {
            string name = Path.GetFileNameWithoutExtension(file);
            check($"assembly fixture {name}: the plan passes every check", () =>
            {
                AssemblyInput input = AssemblyJson.ReadInput(File.ReadAllText(file));
                expect(input.Validate().Count == 0, "input: " + string.Join("; ", input.Validate()));
                expect(AssemblyJson.WriteInput(AssemblyJson.ReadInput(AssemblyJson.WriteInput(input))) == AssemblyJson.WriteInput(input), "input round trip");
                AssemblyPlan plan = AssemblyPlanner.Plan(input);
                List<string> problems = CheckPlan(input, plan);
                problems.AddRange(CheckLyingBase(input, plan));
                expect(problems.Count == 0, string.Join("; ", problems.Take(6)));
                expect(AssemblyJson.WritePlan(AssemblyPlanner.Plan(input)) == AssemblyJson.WritePlan(plan), "the plan is not the same twice");
            });
        }
    }

    /// <summary>The base piece of a vehicle with ground gear lies clear of that gear before it is raised.</summary>
    private static List<string> CheckLyingBase(AssemblyInput input, AssemblyPlan plan)
    {
        var problems = new List<string>();
        AssemblyStep? erect = plan.Steps.FirstOrDefault(s => s.Kind == StepKind.Erect);
        if (erect == null)
            return problems;
        List<AssemblyPart> gear = input.Parts.Where(p => p.Has(PartTags.Ground)).ToList();
        foreach (int k in plan.Pieces[erect.Pieces[0]].Parts)
        {
            PartPose pose = plan.Evaluate(k, erect.Start);
            Box3 lying = input.Parts[k].Bounds.Transformed(pose.Q, pose.T);
            foreach (AssemblyPart g in gear)
            {
                if (Box3.OverlapVolume(lying, g.Bounds) > 1e-9)
                    problems.Add($"the lying part {k} overlaps the ground part {g.Key} ({g.TemplateId})");
            }
        }

        return problems;
    }

    /// <summary>The checks that every plan of a real vehicle must pass. The sweep check only warns.</summary>
    internal static List<string> CheckPlan(AssemblyInput input, AssemblyPlan plan)
    {
        var problems = new List<string>();
        int n = input.Parts.Count;
        var stepOf = new int[n];
        Array.Fill(stepOf, -1);
        foreach (AssemblyStep step in plan.Steps)
        {
            foreach (int k in step.Parts)
            {
                if (stepOf[k] >= 0)
                    problems.Add($"part {k} appears in steps {stepOf[k]} and {step.Id}");
                stepOf[k] = step.Id;
            }
        }

        for (int k = 0; k < n; k++)
        {
            if (stepOf[k] < 0)
                problems.Add($"part {k} appears in no step");
            PartPose end = plan.Evaluate(k, plan.Duration);
            if (!end.Visible || end.T.Length > 1e-6 || end.Q.Angle > 1e-6)
                problems.Add($"part {k} is not at its place at the end");
        }

        foreach (AssemblyStep step in plan.Steps)
        {
            foreach (int a in step.After)
            {
                if (plan.Steps[a].End > step.Start + 1e-9)
                    problems.Add($"step {step.Id} starts before its anchor step {a} ended");
            }

            if (step.End < step.Start)
                problems.Add($"step {step.Id} ends before it starts");
        }

        var kindOf = new PieceKind[n];
        foreach (AssemblyPiece piece in plan.Pieces)
        {
            foreach (int k in piece.Parts)
                kindOf[k] = piece.Kind;
        }

        List<AssemblyStep> withParts = plan.Steps.Where(s => s.Parts.Count > 0).ToList();
        int lastGround = withParts.FindLastIndex(s => s.Parts.Any(k => kindOf[k] == PieceKind.Ground));
        int firstOther = withParts.FindIndex(s => s.Parts.Any(k => kindOf[k] != PieceKind.Ground));
        if (lastGround >= 0 && firstOther >= 0 && lastGround > firstOther)
            problems.Add("a ground part comes after another part");

        double payloadDone = plan.Steps
            .Where(s => s.Parts.Any(k => kindOf[k] == PieceKind.Payload) || s.Pieces.Any(p => plan.Pieces[p].Kind == PieceKind.Payload && s.Kind == StepKind.Piece))
            .Select(s => s.End).DefaultIfEmpty(double.MinValue).Max();
        double shellStart = plan.Steps
            .Where(s => s.Parts.Any(k => kindOf[k] == PieceKind.Shell) || s.Pieces.Any(p => plan.Pieces[p].Kind == PieceKind.Shell))
            .Select(s => s.Start).DefaultIfEmpty(double.MaxValue).Min();
        if (payloadDone > shellStart + 1e-9)
            problems.Add("a shell starts before the payload is in place");

        List<AssemblyPiece> stages = plan.Pieces.Where(p => p.Kind == PieceKind.Stage).ToList();
        if (stages.Count > 0 && firstOther >= 0)
        {
            double Lowest(AssemblyPiece p) => p.Parts.Min(k => input.Parts[k].Bounds.Min.X);
            double lowest = stages.Min(Lowest);
            int basePiece = plan.PieceOf(withParts[firstOther].Parts[0]);
            if (plan.Pieces[basePiece].Kind != PieceKind.Stage || Lowest(plan.Pieces[basePiece]) > lowest + 0.05)
                problems.Add($"the base piece P{basePiece} is not the lowest stage");
        }

        foreach (IGrouping<int, AssemblyPart> group in input.Parts.Where(p => p.Symmetry >= 0).GroupBy(p => p.Symmetry))
        {
            if (group.Select(p => stepOf[p.Key]).Distinct().Count() > 1)
                problems.Add($"the symmetry group {group.Key} is split over steps {string.Join(",", group.Select(p => stepOf[p.Key]).Distinct())}");
        }

        foreach (string warning in plan.Warnings.Where(w => w.StartsWith("the build spot", StringComparison.Ordinal)))
            problems.Add(warning);

        Box3 all = input.Parts.Select(p => p.Bounds).Aggregate(Box3.Union);
        double limit = 0.1 * all.Diagonal;
        const double frame = 1.0 / 60.0;
        foreach (AssemblyPart part in input.Parts)
        {
            V3 a = part.Bounds.Centre, b = part.Bounds.Max;
            PartPose before = plan.Evaluate(part.Key, 0.0);
            double appear = plan.Appear.GetValueOrDefault(part.Key, 0.0);
            for (double t = frame; t <= plan.Duration + frame; t += frame)
            {
                PartPose now = plan.Evaluate(part.Key, t);
                bool appearedNow = appear > t - frame && appear <= t;
                double jump = Math.Max((now.Apply(a) - before.Apply(a)).Length, (now.Apply(b) - before.Apply(b)).Length);
                if (!appearedNow && now.Visible && jump > limit)
                {
                    problems.Add($"part {part.Key} jumps {jump:0.00} m at {t:0.00} s");
                    break;
                }

                before = now;
            }
        }

        return problems;
    }

    #endregion

    #region Hand-made trees

    internal static AssemblyPart Part(int key, int parent, string name, V3 min, V3 max, PartTags tags = PartTags.None,
        JointKind joint = JointKind.Stack, int symmetry = -1) => new()
    {
        Key = key,
        Parent = parent,
        TemplateId = name,
        Name = name,
        Position = (min + max) * 0.5,
        BoundsMin = min,
        BoundsMax = max,
        Tags = tags,
        Joint = parent < 0 ? JointKind.None : joint,
        Symmetry = symmetry,
    };

    /// <summary>A core with an engine, two side boosters on radial decouplers, and an upper stage.</summary>
    internal static AssemblyInput Boosters() => new()
    {
        Vehicle = "boosters",
        Source = "test",
        Parts =
        [
            Part(0, -1, "core tank", new V3(0, -1, -1), new V3(12, 1, 1), PartTags.Tank),
            Part(1, 0, "core engine", new V3(-2, -0.6, -0.6), new V3(0, 0.6, 0.6), PartTags.Engine),
            Part(2, 0, "radial decoupler", new V3(4, 1, -0.2), new V3(5, 1.4, 0.2), PartTags.Decoupler, JointKind.Surface, 0),
            Part(3, 0, "radial decoupler", new V3(4, -1.4, -0.2), new V3(5, -1, 0.2), PartTags.Decoupler, JointKind.Surface, 0),
            Part(4, 2, "booster tank", new V3(0, 1.4, -0.8), new V3(10, 3, 0.8), PartTags.Tank, JointKind.Surface, 1),
            Part(5, 3, "booster tank", new V3(0, -3, -0.8), new V3(10, -1.4, 0.8), PartTags.Tank, JointKind.Surface, 1),
            Part(6, 4, "booster engine", new V3(-1.5, 1.8, -0.4), new V3(0, 2.6, 0.4), PartTags.Engine, JointKind.Stack, 2),
            Part(7, 5, "booster engine", new V3(-1.5, -2.6, -0.4), new V3(0, -1.8, 0.4), PartTags.Engine, JointKind.Stack, 2),
            Part(8, 0, "interstage", new V3(12, -1, -1), new V3(13, 1, 1), PartTags.Decoupler),
            Part(9, 8, "upper tank", new V3(13, -1, -1), new V3(17, 1, 1), PartTags.Tank),
            Part(10, 9, "probe", new V3(17, -0.5, -0.5), new V3(18, 0.5, 0.5), PartTags.Command),
        ],
        Cuts = [new AssemblyCut(2, 4, 2), new AssemblyCut(3, 5, 2), new AssemblyCut(9, 8, 3)],
    };

    private static void RunHandMade(Action<string, Action> check, Action<bool, string> expect)
    {
        check("assembly planner: side boosters are built beside the core and slide in together, the upper stage is lifted after", () =>
        {
            AssemblyInput input = Boosters();
            AssemblyPlan plan = AssemblyPlanner.Plan(input);
            expect(CheckPlan(input, plan).Count == 0, string.Join("; ", CheckPlan(input, plan)));
            expect(plan.Pieces.Count == 4, "pieces " + plan.Pieces.Count);
            List<AssemblyPiece> sides = plan.Pieces.Where(p => p.Kind == PieceKind.Side).ToList();
            expect(sides.Count == 2 && sides.All(s => s.Neighbor == plan.PieceOf(0)), "two side pieces on the core: " + plan.Describe());
            AssemblyStep slide = plan.Steps.Single(s => s.Kind == StepKind.Piece && s.Pieces.Count == 2);
            expect(slide.Pieces.SequenceEqual(sides.Select(s => s.Id)), "both boosters move in one step");
            AssemblyStep lift = plan.Steps.Single(s => s.Kind == StepKind.Piece && s.Pieces.Contains(plan.PieceOf(9)));
            expect(lift.Start > slide.End, "the upper stage comes after the boosters");
            expect(plan.Steps.Single(s => s.Parts.Contains(6)).Parts.Contains(7), "mirrored engines in one step");
            expect(plan.Steps.First().Parts.SequenceEqual([1]), "the core engine comes first");
            expect(plan.Steps.Any(s => s.Kind == StepKind.Erect), "the long core is raised");

            // The boosters wait out from the core while they are built, then stand at their places at the end.
            int booster = sides[0].Id;
            AssemblyStep built = plan.Steps.First(s => s.Parts.Contains(sides[0].Parts[0]));
            PartPose waiting = plan.Evaluate(sides[0].Parts[0], built.End);
            expect(waiting.T.Length > 1.0, "the booster waits away from the core");
            expect(plan.PieceTracks[booster].Count == 2 && plan.PieceTracks[booster][^1].Ease == AssemblyEase.EaseOutCubic, "a rise or sink and a slide");
            List<AssemblySegment> crane = plan.PieceTracks[plan.PieceOf(9)];
            expect(crane.Count == 3 && crane[^1].From.T.X > 0.0 && crane[^1].From.T.Y == 0.0 && crane[^1].From.T.Z == 0.0, "the crane lowers the upper stage from above its place");
        });

        check("assembly planner: the payload goes on before the fairing halves, which close together", () =>
        {
            var input = new AssemblyInput
            {
                Vehicle = "fairing",
                Parts =
                [
                    Part(0, -1, "tank", new V3(0, -1, -1), new V3(6, 1, 1), PartTags.Tank),
                    Part(1, 0, "engine", new V3(-1.5, -0.6, -0.6), new V3(0, 0.6, 0.6), PartTags.Engine),
                    Part(2, 0, "adapter", new V3(6, -0.8, -0.8), new V3(6.3, 0.8, 0.8)),
                    Part(3, 2, "satellite", new V3(6.4, -0.6, -0.6), new V3(8, 0.6, 0.6), PartTags.Command),
                    Part(4, 0, "fairing half", new V3(6, -1, -1), new V3(9.5, 1, 0), PartTags.Decoupler),
                    Part(5, 0, "fairing half", new V3(6, -1, 0), new V3(9.5, 1, 1), PartTags.Decoupler),
                ],
                Cuts = [new AssemblyCut(3, 2, 2), new AssemblyCut(4, 0, 3), new AssemblyCut(5, 0, 3)],
            };
            AssemblyPlan plan = AssemblyPlanner.Plan(input);
            expect(CheckPlan(input, plan).Count == 0, string.Join("; ", CheckPlan(input, plan)));
            expect(plan.Pieces[plan.PieceOf(3)].Kind == PieceKind.Payload, "payload");
            expect(plan.Pieces[plan.PieceOf(4)].Kind == PieceKind.Shell && plan.Pieces[plan.PieceOf(5)].Kind == PieceKind.Shell, "shell");
            AssemblyStep close = plan.Steps.Single(s => s.Parts.Contains(4));
            expect(close.Parts.Contains(5) && close == plan.Steps[^1], "both halves in the last step");
            PartPose open = plan.Evaluate(4, close.Start);
            expect(open.T.Z < -0.5 && Math.Abs(open.T.X) < Tiny, "a half starts out across the axis");
        });

        check("assembly planner: a single stage lander is built from its deck up, with the engine from below and the legs last", () =>
        {
            var input = new AssemblyInput
            {
                Vehicle = "lander",
                Parts =
                [
                    Part(0, -1, "deck", new V3(0, -1, -1), new V3(0.1, 1, 1)),
                    Part(1, 0, "engine", new V3(-0.6, -0.3, -0.3), new V3(0, 0.3, 0.3), PartTags.Engine),
                    Part(2, 0, "tank", new V3(0.1, -0.6, -0.6), new V3(1.2, 0.6, 0.6), PartTags.Tank),
                    Part(3, 2, "probe", new V3(1.2, -0.3, -0.3), new V3(1.6, 0.3, 0.3), PartTags.Command),
                    Part(4, 0, "leg", new V3(-1.0, 0.8, -0.2), new V3(0.1, 1.5, 0.2), PartTags.Leg, JointKind.Surface, 0),
                    Part(5, 0, "leg", new V3(-1.0, -1.5, -0.2), new V3(0.1, -0.8, 0.2), PartTags.Leg, JointKind.Surface, 0),
                    Part(6, 0, "leg", new V3(-1.0, -0.2, 0.8), new V3(0.1, 0.2, 1.5), PartTags.Leg, JointKind.Surface, 0),
                    Part(7, 0, "leg", new V3(-1.0, -0.2, -1.5), new V3(0.1, 0.2, -0.8), PartTags.Leg, JointKind.Surface, 0),
                ],
            };
            AssemblyPlan plan = AssemblyPlanner.Plan(input);
            expect(CheckPlan(input, plan).Count == 0, string.Join("; ", CheckPlan(input, plan)));
            expect(plan.Pieces.Count == 1 && !plan.Steps.Any(s => s.Kind == StepKind.Erect), "one piece built in place");
            expect(plan.Steps[0].Parts.SequenceEqual([0]), "the deck first");
            AssemblyStep engine = plan.Steps.Single(s => s.Parts.Contains(1));
            expect(plan.PartTracks[1][0].From.T.X < 0.0, "the engine comes from below");
            expect(plan.Steps[^1].Parts.SequenceEqual([4, 5, 6, 7]) && engine.Id < plan.Steps[^1].Id, "the legs last, together");
            expect(Math.Abs(plan.PartTracks[4][0].From.T.X) < Tiny && plan.PartTracks[4][0].From.T.Y > 0.0, "a leg comes in across the axis");
        });

        check("assembly planner: a tree rooted at the top is still built from the bottom up", () =>
        {
            var input = new AssemblyInput
            {
                Vehicle = "top root",
                Parts =
                [
                    Part(0, -1, "nose", new V3(10, -0.5, -0.5), new V3(11, 0.5, 0.5)),
                    Part(1, 0, "upper tank", new V3(7, -1, -1), new V3(10, 1, 1), PartTags.Tank),
                    Part(2, 1, "upper engine", new V3(6, -0.4, -0.4), new V3(7, 0.4, 0.4), PartTags.Engine),
                    Part(3, 2, "interstage", new V3(5.5, -1, -1), new V3(7, 1, 1), PartTags.Decoupler),
                    Part(4, 3, "lower tank", new V3(0, -1, -1), new V3(5.5, 1, 1), PartTags.Tank),
                    Part(5, 4, "lower engine", new V3(-1.5, -0.6, -0.6), new V3(0, 0.6, 0.6), PartTags.Engine),
                ],
                Cuts = [new AssemblyCut(3, 2, 2)],
            };
            AssemblyPlan plan = AssemblyPlanner.Plan(input, new AssemblyOptions { Erect = ErectMode.Off });
            expect(CheckPlan(input, plan).Count == 0, string.Join("; ", CheckPlan(input, plan)));
            List<int> order = plan.Steps.SelectMany(s => s.Parts).ToList();
            expect(order.SequenceEqual([5, 4, 3, 2, 1, 0]), "order " + string.Join(",", order));
            expect(plan.Steps.Count(s => s.Kind == StepKind.Piece) == 1, "one crane lift");
            expect(plan.Warnings.Count == 0, string.Join("; ", plan.Warnings));
        });
    }

    #endregion

    private static bool Near(Q4 a, Q4 b, double tolerance) =>
        Math.Abs(a.X - b.X) <= tolerance && Math.Abs(a.Y - b.Y) <= tolerance && Math.Abs(a.Z - b.Z) <= tolerance && Math.Abs(a.W - b.W) <= tolerance;

    private static bool Throws(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (Exception ex) when (ex is AssemblyFileException or ArgumentException)
        {
            return true;
        }
    }
}
