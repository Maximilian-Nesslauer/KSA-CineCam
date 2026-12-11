using System.Globalization;
using Brutal.Numerics;
using CineCam.Director;
using CineCam.Director.Assembly;
using CineCam.Features.Assembly;
using CineCam.Features.Takes;
using CineCam.Features.TimeOfDay;
using KSA;

namespace CineCam.Features.Autotest;

// The assembly scenario of the self test (CINECAM_AUTOTEST_SCENARIO=assembly): it can launch a saved vehicle on the pad
// (CINECAM_AUTOTEST_VEHICLE), writes the assembly files, plays a take with the assembly and its automatic camera as an
// offline capture, and checks that every part was drawn and the vehicle came back. CINECAM_AUTOTEST_ASSEMBLY replaces the
// assembly object of the take, so a run can test piece settings; the take must then follow the plan of those settings.
internal static partial class AutotestRunner
{
    public const string VehicleVariable = "CINECAM_AUTOTEST_VEHICLE";
    public const string SunVariable = "CINECAM_AUTOTEST_SUN";
    public const string AssemblyObjectVariable = "CINECAM_AUTOTEST_ASSEMBLY";
    private const string AssemblyTakeName = "assembly";
    private const double AssemblyFps = 30.0;
    private const double AssemblyTail = 4.0;

    private static bool _assemblyScenario;
    private static string _savedVehicle = "";
    private static double? _sunElevation;
    private static bool _sunStarted;
    private static bool _destroySent;
    private static bool _spawnSent;
    private static AssemblyPlan? _exportedPlan;
    private static int _assemblyParts;
    private static int _assemblyFrames;
    private static int _hiddenFrames;
    private static int _maxVisible;
    private static double _maxPlanTime = -1.0;
    private static int _afterFrames;
    private static int _shownAfter;
    private static string _copyDifference = "";
    private static string _assemblyObject = "{ \"camera\": \"auto\" }";
    private static bool _pieceSettings;
    private static string _settingsDifference = "";

    // The regression scenario plays the assembly as a live take with screen grabs, and reports it in a stage of its own.
    private static bool _assemblyLive;
    private static TakeReport AsmReport => _assemblyLive ? _regReport : _report.TakeA;

    private static void ReadScenario()
    {
        _assemblyScenario = string.Equals(Environment.GetEnvironmentVariable(ScenarioVariable)?.Trim(), "assembly", StringComparison.OrdinalIgnoreCase);
        _savedVehicle = Environment.GetEnvironmentVariable(VehicleVariable)?.Trim() ?? "";
        string? assemblyObject = Environment.GetEnvironmentVariable(AssemblyObjectVariable)?.Trim();
        if (!string.IsNullOrEmpty(assemblyObject))
            _assemblyObject = assemblyObject;
        if (double.TryParse(Environment.GetEnvironmentVariable(SunVariable), NumberStyles.Float, CultureInfo.InvariantCulture, out double sun) && sun is > -10.0 and < 90.0)
            _sunElevation = sun;
        ReadDemoScenario();
        ReadRegressionScenario();
        if (_assemblyScenario)
            Log($"Scenario: assembly{(_savedVehicle.Length > 0 ? $" of the saved vehicle \"{_savedVehicle}\"" : "")}.");
    }

    // The phase after the vehicle stands on the ground.
    private static Phase AfterSettle()
    {
        if (_regression)
            return _regStage == "spawn" && _sunElevation.HasValue && !_sunStarted ? Phase.AsmSun : Phase.Regression;
        if (!_assemblyScenario && !_demo)
            return Phase.StartA;
        if (_savedVehicle.Length > 0 && !_spawnSent)
            return Phase.AsmDestroy;
        if (_sunElevation.HasValue && !_sunStarted)
            return Phase.AsmSun;
        return _demo ? Phase.Demo : Phase.AsmExport;
    }

    private static void StepAssembly()
    {
        switch (_phase)
        {
            case Phase.AsmDestroy:
                AsmDestroy();
                break;
            case Phase.AsmSpawn:
                AsmSpawn();
                break;
            case Phase.AsmSun:
                AsmSun();
                break;
            case Phase.AsmExport:
                AsmExport();
                break;
            case Phase.AsmRun:
                AsmRun();
                break;
            case Phase.AsmEnd:
                if (FramesInPhase >= EndFrames && !OfflineHooks.IsBusy && GrabIdle())
                {
                    AsmFinish();
                    if (_regression)
                        ResumeRegression();
                    else
                        FinishRun();
                }

                break;
        }
    }

    // The start vehicle leaves the pad first, so the saved vehicle can stand on the same place.
    private static void AsmDestroy()
    {
        if (!_destroySent)
        {
            _destroySent = true;
            Vehicle? vehicle = Controlled();
            if (vehicle != null)
            {
                Log($"The start vehicle {vehicle.Id} is removed to make room for \"{_savedVehicle}\".");
                InputEvents.VehicleDestroyBuffer.Add(new InputEvents.VehicleDestroyData { Vehicle = vehicle, Recovered = true });
            }
        }

        if (FramesInPhase >= 30)
            SetPhase(Phase.AsmSpawn);
    }

    // The steps of VehicleLaunchMenu.LaunchVehicle: load the save, place it at the pad, and create it through the input
    // buffer, whose apply makes it the controlled vehicle.
    private static void AsmSpawn()
    {
        if (!_spawnSent)
        {
            _spawnSent = true;
            VehicleSave? save = null;
            foreach (VehicleSave candidate in VehicleSaves.AsSpan())
            {
                if (string.Equals(candidate.Id, _savedVehicle, StringComparison.OrdinalIgnoreCase))
                    save = candidate;
            }

            Celestial? home = Universe.CurrentSystem?.HomeBody as Celestial;
            LocationReference? pad = home?.GetLocation(PadId);
            if (save == null || home == null || pad == null)
            {
                Fail(save == null ? $"no saved vehicle \"{_savedVehicle}\"" : $"no pad {PadId}");
                return;
            }

            PartTree? tree = save.Load(Program.MainViewport);
            if (tree == null)
            {
                Fail($"the saved vehicle \"{_savedVehicle}\" could not be loaded");
                return;
            }

            // VehicleLaunchMenu.LoadPreview does this too. Without it the tanks have no propellant mix and the engines
            // give no thrust.
            tree.ApplyTankAssignments();

            OffsetMassProperties mass = tree.ComputeInertMassPropertiesAsmb() + tree.ComputePropellantMassPropertiesAsmb();
            (double3 min, double3 max) = tree.ComputeSpawnBoundingBoxAsmb();
            Vehicle.InitialKinematicState state = Vehicle.GetInitialKinematicStateForLocation(home, Universe.GetNextSimStep().NextTime,
                pad.Latitude.ToDegrees(), pad.Longitude.ToDegrees(), min, max, double3.Unpack(in mass.Offset), new byte4(255, 200, 80, 255));
            InputEvents.CreateVehicleBuffer.Add(new InputEvents.CreateVehicleData
            {
                System = Universe.CurrentSystem!,
                Parent = state.Orbit.Parent,
                Id = save.Id,
                Body2Cce = state.Body2Cce,
                BodyRates = state.BodyRates,
                Orbit = state.Orbit,
                Root = tree.Root,
            });
            Log($"Launch of the saved vehicle \"{save.Id}\" with {tree.Count} parts at {PadId} asked for.");
            return;
        }

        if (Controlled() is { } vehicle && string.Equals(vehicle.Id, _savedVehicle, StringComparison.OrdinalIgnoreCase))
        {
            Log($"The saved vehicle {vehicle.Id} is controlled.");
            SetPhase(Phase.Settle);
            return;
        }

        if (SecondsInPhase > 60)
            Fail($"the saved vehicle \"{_savedVehicle}\" did not appear");
    }

    // The game time moves to a sun elevation at the pad (CINECAM_AUTOTEST_SUN), so the pictures are lit alike on every run.
    private static void AsmSun()
    {
        if (!_sunStarted)
        {
            _sunStarted = true;
            // The sun search takes the site of the shot file, so the file of the test names the pad first.
            string folder = Path.Combine(_root, "sun");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "shots.json");
            File.WriteAllText(path, $$"""{ "site": {{System.Text.Json.JsonSerializer.Serialize(PadId)}}, "camera": [ { "type": "tripod", "position": [1, 1, 1], "lookAt": [0, 0, 0], "duration": 1 } ] }""");
            ShotFileStore.PathOverride = path;
            Log(Inv($"The game time moves to a sun elevation of {_sunElevation:F0} degrees at {PadId}."));
            SunWarp.Start(_sunElevation!.Value, setting: false, azimuthDeg: null, searchDays: 400.0);
            return;
        }

        if (SunWarp.IsRunning && SecondsInPhase < 180.0)
            return;
        if (FramesInPhase < 120)
            return;
        Log(Inv($"The sun move ended (running: {SunWarp.IsRunning})."));
        SetPhase(Phase.Settle);
    }

    private static void AsmExport()
    {
        Vehicle? vehicle = Controlled();
        if (vehicle == null)
        {
            Fail("the controlled vehicle is gone before the export");
            return;
        }

        var reader = new VehicleReader(vehicle);
        reader.RefreshExtent(0.0);
        _height = reader.Height;
        DescribeVehicle(vehicle);
        string folder = AssemblyExport.Write(vehicle, out AssemblyPlan plan, out List<string> warnings);
        _exportedPlan = plan;
        string target = Path.Combine(_root, "assembly");
        Directory.CreateDirectory(target);
        foreach (string name in new[] { "input.json", "plan.json", "parts.json" })
            File.Copy(Path.Combine(folder, name), Path.Combine(target, name), overwrite: true);
        File.WriteAllText(Path.Combine(target, "plan.txt"), plan.Describe());
        foreach (string warning in warnings)
            AsmReport.Notes.Add("export: " + warning);
        Log(Inv($"Exported the assembly of {vehicle.Id}: {plan.PartCount} parts, {plan.Pieces.Count} pieces, {plan.Steps.Count} steps, {plan.Duration:F1} s, {warnings.Count} warnings."));

        string takeFolder = Path.Combine(_root, "assemblyTake");
        Directory.CreateDirectory(takeFolder);
        string path = Path.Combine(takeFolder, "shots.json");
        File.WriteAllText(path, AssemblyTakeJson(_height, plan.Duration + AssemblyTail, takeFolder));
        if (!ExpectSettings(path, Path.Combine(target, "input.json"), takeFolder, ref plan))
            return;
        ShotFileStore.PathOverride = path;
        _before = Snapshot();
        _samples.Clear();
        _lastLogged = null;
        _sawTake = false;
        _takeName = AssemblyTakeName;
        _current = AsmReport;
        _current.Name = AssemblyTakeName;
        _current.Before = _before;
        TakeRunner.RequestStart(AssemblyTakeName);
        SetPhase(Phase.AsmRun);
    }

    // With piece settings the take follows the plan of those settings, which is planned here from the exported input, and
    // the take is written again with the length of that plan.
    private static bool ExpectSettings(string path, string inputPath, string takeFolder, ref AssemblyPlan plan)
    {
        TakeAssembly? settings;
        try
        {
            settings = ShotFileJson.Load(path).File.DefaultTake.Assembly;
        }
        catch (ShotFileException ex)
        {
            Fail($"the assembly object of {AssemblyObjectVariable} is not valid: {ex.Message}");
            return false;
        }

        _pieceSettings = settings != null && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(AssemblyObjectVariable));
        if (!_pieceSettings)
            return true;
        AssemblyInput input = AssemblyJson.ReadInput(File.ReadAllText(inputPath));
        plan = AssemblyPlanner.Plan(input, settings!.Options());
        _exportedPlan = plan;
        File.WriteAllText(path, AssemblyTakeJson(_height, plan.Duration + AssemblyTail, takeFolder));
        File.WriteAllText(Path.Combine(_root, "assembly", "plan-settings.txt"), plan.Describe());
        Log(Inv($"The take has {settings.Pieces.Count} piece settings: {plan.Steps.Count} steps, {plan.Duration:F1} s."));
        foreach (AssemblyOrderEntry entry in plan.Order)
            Log($"  order {plan.Order.IndexOf(entry)}: {entry.Key} {entry.Move} {entry.Note}");
        return true;
    }

    // The plan that the take built from its decoded copy must have the order and the moves of the expected plan.
    private static void CompareSettings(AssemblyShow show)
    {
        if (!_pieceSettings || _exportedPlan is not { } expected)
            return;
        AssemblyPlan live = show.Plan;
        File.WriteAllText(Path.Combine(_root, "assembly", "plan-take.txt"), live.Describe());
        var differences = new List<string>();
        if (live.Order.Count != expected.Order.Count)
            differences.Add($"lines {live.Order.Count} and {expected.Order.Count}");
        for (int i = 0; i < Math.Min(live.Order.Count, expected.Order.Count); i++)
        {
            AssemblyOrderEntry a = live.Order[i], b = expected.Order[i];
            if (a.Key != b.Key || a.Move != b.Move || a.Requested != b.Requested || a.Skip != b.Skip || a.Pace != b.Pace)
                differences.Add($"line {i}: {a.Key} {a.Move} and {b.Key} {b.Move}");
        }

        if (live.Warnings.Any(w => w.Contains("piece setting(s)", StringComparison.Ordinal)))
            differences.Add("the take ignored settings: " + string.Join("; ", live.Warnings.Where(w => w.Contains("piece setting(s)", StringComparison.Ordinal))));
        if (Math.Abs(live.Duration - expected.Duration) > 1e-6)
            differences.Add(Inv($"length {live.Duration:F3} and {expected.Duration:F3}"));
        _settingsDifference = string.Join("; ", differences);
    }

    private static string AssemblyTakeJson(double height, double duration, string folder)
    {
        double h = Math.Max(height, 5.0);
        double r = Math.Max(h * 1.4, 15.0);
        string capture = _assemblyLive ? "" : string.Create(CultureInfo.InvariantCulture,
            $$"""  "capture": { "mode": "offline", "fps": {{AssemblyFps}}, "folder": {{System.Text.Json.JsonSerializer.Serialize(folder.Replace('\\', '/'))}}, "grab": "swapchain" },""");
        return string.Create(CultureInfo.InvariantCulture, $$"""
        {
          "fps": {{AssemblyFps}},
          "site": {{System.Text.Json.JsonSerializer.Serialize(PadId)}},
          "hideUi": true,
        {{capture}}
          "takes": [
            {
              "name": "{{AssemblyTakeName}}",
              "default": true,
              "assembly": {{_assemblyObject}},
              "camera": [
                { "type": "orbit", "target": "site", "center": [0, 0, 0], "radius": {{r:0.###}}, "height": {{h * 0.4:0.###}}, "startDeg": 200, "degPerSec": 4, "lookAt": [{{h * 0.5:0.###}}, 0, 0], "duration": {{duration:0.###}}, "fov": 40 }
              ]
            }
          ]
        }
        """);
    }

    private static void AsmRun()
    {
        ActiveTake? take = Observe();
        Vehicle? vehicle = Controlled();
        // A copy that is built ahead of its start counts from the start on, when it replaces the vehicle.
        if (AssemblyLive.Show is { } show && AssemblyLive.PlanTime >= 0.0)
        {
            if (_assemblyFrames == 0)
            {
                CompareCopy(show);
                CompareSettings(show);
            }
            _assemblyFrames++;
            _assemblyParts = show.Input.Parts.Count;
            _maxVisible = Math.Max(_maxVisible, show.VisibleCount(AssemblyLive.PlanTime));
            _maxPlanTime = Math.Max(_maxPlanTime, AssemblyLive.PlanTime);
            if (vehicle != null && AssemblyLive.Hides(vehicle))
                _hiddenFrames++;
        }
        else if (_assemblyFrames > 0 && vehicle != null)
        {
            _afterFrames++;
            if (!AssemblyLive.Hides(vehicle))
                _shownAfter++;
        }

        if (_assemblyLive)
            LiveAssemblyFrame();
        if (take == null)
        {
            if (_sawTake)
            {
                Log("The assembly take ended.");
                SetPhase(Phase.AsmEnd);
            }
            else if (FramesInPhase > 120 && SecondsInPhase > 10)
            {
                Fail("the assembly take did not start, see the game log");
            }
        }
    }

    // The copy is decoded from the encoded vehicle, so its input must be the input of the live tree.
    private static void CompareCopy(AssemblyShow show)
    {
        string path = Path.Combine(_root, "assembly", "input.json");
        try
        {
            AssemblyInput live = AssemblyJson.ReadInput(File.ReadAllText(path));
            AssemblyInput copy = show.Input;
            File.WriteAllText(Path.Combine(_root, "assembly", "input-copy.json"), AssemblyJson.WriteInput(copy));
            var differences = new List<string>();
            if (live.Parts.Count != copy.Parts.Count)
                differences.Add($"parts {live.Parts.Count} and {copy.Parts.Count}");
            for (int i = 0; i < Math.Min(live.Parts.Count, copy.Parts.Count); i++)
            {
                AssemblyPart a = live.Parts[i], b = copy.Parts[i];
                if (a.TemplateId != b.TemplateId || a.Parent != b.Parent || (a.Position - b.Position).Length > 1e-3
                    || (a.BoundsMin - b.BoundsMin).Length > 1e-3 || (a.BoundsMax - b.BoundsMax).Length > 1e-3 || a.Tags != b.Tags || a.Joint != b.Joint)
                    differences.Add($"part {i} ({a.TemplateId})");
            }

            if (live.Cuts.Count != copy.Cuts.Count)
                differences.Add($"cuts {live.Cuts.Count} and {copy.Cuts.Count}");
            _copyDifference = string.Join("; ", differences);
        }
        catch (Exception ex) when (ex is IOException or AssemblyFileException)
        {
            _copyDifference = "the exported input could not be read: " + ex.Message;
        }
    }

    private static void AsmFinish()
    {
        TakeReport report = AsmReport;
        IReadOnlyList<CsvRow> rows = CollectCsv(report, "assemblyTake");
        string reason = AutotestAnalysis.EndReason(rows);
        report.Checks.Add(new AutotestCheck("take ended normally", reason == "the last shot is done", $"end reason: {reason}"));
        int starts = rows.Count(r => r.Kind == "assembly" && r.Name == "start");
        int ends = rows.Count(r => r.Kind == "assembly" && r.Name == "end");
        int pieces = rows.Count(r => r.Kind == "assembly" && r.Name == "piece");
        int planned = _exportedPlan?.Steps.Count(s => s.Kind is StepKind.Piece or StepKind.Erect) ?? -1;
        report.Checks.Add(new AutotestCheck("assembly rows", starts == 1 && ends == 1 && pieces == planned,
            $"{starts} start, {pieces} piece of {planned} planned, {ends} end"));
        report.Checks.Add(new AutotestCheck("all parts drawn", _assemblyParts > 0 && _maxVisible == _assemblyParts,
            Inv($"at most {_maxVisible} of {_assemblyParts} parts showed, in {_assemblyFrames} frames up to plan time {_maxPlanTime:F2} s")));
        report.Checks.Add(new AutotestCheck("vehicle hidden while the copy plays", _assemblyFrames > 0 && _hiddenFrames == _assemblyFrames,
            $"hidden in {_hiddenFrames} of {_assemblyFrames} frames"));
        bool back = !AssemblyLive.IsActive && Controlled() is { } vehicle && !AssemblyLive.Hides(vehicle);
        report.Checks.Add(new AutotestCheck("vehicle back at the end", back && _afterFrames > 0 && _shownAfter == _afterFrames,
            $"shown in {_shownAfter} of {_afterFrames} frames after the assembly, copy freed: {!AssemblyLive.IsActive}"));
        report.Checks.Add(new AutotestCheck("copy matches the live vehicle", _copyDifference.Length == 0,
            _copyDifference.Length == 0 ? "the input of the decoded copy equals the exported input" : _copyDifference));
        if (_pieceSettings)
        {
            report.Checks.Add(new AutotestCheck("take follows the piece settings", _assemblyFrames > 0 && _settingsDifference.Length == 0,
                _settingsDifference.Length == 0 ? "the plan of the take has the order, the moves and the length of the settings" : _settingsDifference));
        }

        if (_assemblyLive)
        {
            LiveAssemblyChecks(report);
        }
        else
        {
            string frames = Path.Combine(_root, "assemblyTake", OfflineOutput.FramesFolderName);
            int files = Directory.Exists(frames) ? Directory.EnumerateFiles(frames, "*.png").Count() : 0;
            long lastFrame = rows.LastOrDefault(r => r.Kind == "take" && r.Name == "end")?.Frame ?? -1;
            report.Checks.Add(AutotestAnalysis.FrameCount(files, lastFrame, report.TakeSeconds, AssemblyFps, 150));
            report.FrameFiles = files;
        }

        report.Checks.Add(AutotestAnalysis.Restored(_before, Snapshot()));
        LogChecks(report);
    }
}
