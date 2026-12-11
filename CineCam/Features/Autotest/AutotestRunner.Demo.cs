using Brutal.ImGuiApi.Abstractions;
using CineCam.Core;
using CineCam.Director;
using CineCam.Director.Countdown;
using CineCam.Director.Quick;
using CineCam.Director.Replay;
using CineCam.Features.Assembly;
using CineCam.Features.Countdown;
using CineCam.Features.Quick;
using CineCam.Features.Replay;
using CineCam.Features.Takes;
using CineCam.Features.Ui;
using KSA;

namespace CineCam.Features.Autotest;

// The demo scenario of the self test (CINECAM_AUTOTEST_SCENARIO=demo). With a saved vehicle on the pad it runs the
// console commands of the assembly and the countdown, the assembly and the countdown of the Quick page, and then the
// demo take of AutotestDemoPlan as an offline capture while the flight records. At the end it opens the recording and
// renders the same take from the replay.
internal static partial class AutotestRunner
{
    private const double QuickCountdownSeconds = 9.0;
    private const double DemoRenderLimitSeconds = 4800.0;

    private enum DemoPhase
    {
        Export,
        QuickAssembly,
        QuickCountdown,
        Throttle,
        Take,
        TakeEnd,
        ReplayWait,
        ReplayOpen,
        ReplayRender,
        ReplayClose,
    }

    private static bool _demo;
    private static bool _demoStarted;
    private static DemoPhase _demoPhase;
    private static long _demoFrame;
    private static double _demoSeconds;
    private static TakeReport _demoReport = new();
    private static int _demoStep;
    private static bool _demoAsked;
    private static int _quickParts;
    private static int _quickMaxVisible;
    private static int _quickFrames;
    private static double _quickDuration;
    private static int _takeAsmFrames;
    private static int _takeAsmHidden;
    private static int _takeAsmMaxVisible;
    private static int _takeAsmParts;
    private static double? _demoThrust;
    private static double _demoLastNoThrust;
    private static ReplayResult? _demoReplayResult;
    private static string _demoRenderFolder = "";

    private static int DemoFrames => (int)(_frame - _demoFrame);

    // A capture of thousands of pictures must not fill the memory of the PC, so the test watches the private bytes of
    // the game and ends the run above this limit. A game with many mods holds more at its start, so the limit is also
    // some gigabytes above the first sample.
    private const long MemoryFloorBytes = 16L << 30;
    private const long MemoryGrowthBytes = 6L << 30;

    private static long MemoryLimitBytes => Math.Max(MemoryFloorBytes, _memoryStart + MemoryGrowthBytes);
    private static long _memoryPeak;
    private static long _memoryStart;

    private static void WatchMemory(string where)
    {
        if (_frame % 300 != 0)
            return;
        long bytes;
        using (var process = System.Diagnostics.Process.GetCurrentProcess())
            bytes = process.PrivateMemorySize64;
        if (_memoryStart == 0)
            _memoryStart = bytes;
        _memoryPeak = Math.Max(_memoryPeak, bytes);
        Log(Inv($"Memory in {where}: {bytes / 1048576.0:F0} MB private."));
        if (bytes <= MemoryLimitBytes)
            return;
        if (ReplaySession.IsRendering)
            ReplaySession.StopRender();
        Fail(Inv($"the game holds {bytes / 1073741824.0:F1} GB of private memory, above the limit of the test ({MemoryLimitBytes / 1073741824.0:F1} GB)"));
    }

    private static AutotestCheck MemoryCheck() => new("memory", _memoryPeak < MemoryLimitBytes,
        Inv($"private bytes {_memoryStart / 1048576.0:F0} MB at the first sample, peak {_memoryPeak / 1048576.0:F0} MB, limit {MemoryLimitBytes / 1048576.0:F0} MB"));

    private static double DemoSeconds => Now - _demoSeconds;

    private static void ReadDemoScenario()
    {
        _demo = string.Equals(Environment.GetEnvironmentVariable(ScenarioVariable)?.Trim(), AutotestDemoPlan.Scenario, StringComparison.OrdinalIgnoreCase);
        if (_demo)
            Log($"Scenario: demo{(_savedVehicle.Length > 0 ? $" of the saved vehicle \"{_savedVehicle}\"" : "")}.");
    }

    private static void SetDemoPhase(DemoPhase phase, string report)
    {
        _demoPhase = phase;
        _demoFrame = _frame;
        _demoSeconds = Now;
        _demoStep = 0;
        _demoAsked = false;
        if (report.Length > 0)
        {
            _demoReport = new TakeReport { Name = report };
            _report.Countdown.Add(_demoReport);
        }

        Log($"Demo phase {phase}");
    }

    private static void StepDemo()
    {
        if (!_demoStarted)
        {
            _demoStarted = true;
            SetDemoPhase(DemoPhase.Export, "console-export");
            return;
        }

        switch (_demoPhase)
        {
            case DemoPhase.Export:
                DemoExport();
                break;
            case DemoPhase.QuickAssembly:
                DemoQuickAssembly();
                break;
            case DemoPhase.QuickCountdown:
                DemoQuickCountdown();
                break;
            case DemoPhase.Throttle:
                DemoThrottle();
                break;
            case DemoPhase.Take:
                DemoTake();
                break;
            case DemoPhase.TakeEnd:
                if (DemoFrames >= EndFrames && !OfflineHooks.IsBusy)
                {
                    DemoFinishTake();
                    SetDemoPhase(DemoPhase.ReplayWait, "replay");
                }

                break;
            case DemoPhase.ReplayWait:
                DemoReplayWait();
                break;
            case DemoPhase.ReplayOpen:
                DemoReplayOpen();
                break;
            case DemoPhase.ReplayRender:
                DemoReplayRender();
                break;
            case DemoPhase.ReplayClose:
                if (!_demoAsked)
                {
                    _demoAsked = true;
                    ReplaySession.Close();
                }

                if (ReplaySession.Scene != null && DemoSeconds < 30.0)
                    return;
                LogChecks(_demoReport);
                FinishRun();
                break;
        }
    }

    private static bool RunCommand(string command)
    {
        TerminalInterface? terminal = Program.ConsoleWindow?.Terminal;
        bool ran = terminal != null && terminal.Execute(command);
        Log($"Console command \"{command}\": {(terminal == null ? "no terminal" : ran ? "ran" : "not run")}.");
        return ran;
    }

    #region Console export and the Quick page

    private static void DemoExport()
    {
        Vehicle? vehicle = Controlled();
        if (vehicle == null)
        {
            Fail("the controlled vehicle is gone before the demo");
            return;
        }

        string plan = Path.Combine(AssemblyExport.FolderOf(vehicle.Id), "plan.json");
        if (!_demoAsked)
        {
            _demoAsked = true;
            var reader = new VehicleReader(vehicle);
            reader.RefreshExtent(0.0);
            _height = reader.Height;
            DescribeVehicle(vehicle);
            _demoReport.Checks.Add(new AutotestCheck("console command ran", RunCommand("cinecam_assembly export"), "cinecam_assembly export"));
            return;
        }

        bool written = File.Exists(plan) && File.GetLastWriteTimeUtc(plan) > DateTime.UtcNow.AddSeconds(-DemoSeconds - 5.0);
        if (!written && DemoSeconds < 10.0 || DemoFrames < 30)
            return;
        _demoReport.Checks.Add(new AutotestCheck("export files", written, plan));
        if (written)
        {
            string target = Path.Combine(_root, "console-export");
            Directory.CreateDirectory(target);
            foreach (string file in Directory.EnumerateFiles(Path.GetDirectoryName(plan)!))
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        }

        LogChecks(_demoReport);
        StartQuickAssembly();
    }

    private static void StartQuickAssembly()
    {
        SetDemoPhase(DemoPhase.QuickAssembly, "quick-assembly");
        _quickParts = 0;
        _quickMaxVisible = 0;
        _quickFrames = 0;
        _quickDuration = 0.0;
        _collector = new ScreenshotCollector(CineCamPaths.ScreenshotsFolder, Path.Combine(_root, "quick", "raw"));
        _grabDest = Path.Combine(_root, "quick");
        _grabReport = _demoReport;
        Directory.CreateDirectory(_grabDest);
        string? block = QuickCamera.StartBlock(QuickMode.Assembly);
        _demoReport.Notes.Add("start block: " + (block ?? "none"));
        QuickCamera.RequestStart(QuickMode.Assembly);
    }

    // The button of the Quick page calls QuickCamera.RequestStart with the assembly mode, as this does.
    private static void DemoQuickAssembly()
    {
        PollGrab();
        if (AssemblyLive.Owner == AssemblyOwner.Quick && AssemblyLive.Show is { } show)
        {
            _quickFrames++;
            _quickParts = show.Input.Parts.Count;
            _quickDuration = show.Duration;
            _quickMaxVisible = Math.Max(_quickMaxVisible, show.VisibleCount(AssemblyLive.PlanTime));
        }

        double[] grabs = { 3.0, 12.0, 24.0, Math.Max(_quickDuration, 30.0) + 2.0 };
        if (_demoStep < grabs.Length && DemoSeconds >= grabs[_demoStep] && _grabName == null)
        {
            if (ScreenGrab(Inv($"quick-assembly-{grabs[_demoStep]:00}s")))
                _demoStep++;
            return;
        }

        double end = Math.Max(_quickDuration, 30.0) + 4.0;
        if (DemoSeconds < end && DemoSeconds < 150.0)
            return;
        if (!_demoAsked)
        {
            _demoAsked = true;
            _demoReport.Checks.Add(new AutotestCheck("quick camera on", QuickCamera.IsActive, QuickCamera.Status));
            QuickCamera.RequestStop();
            return;
        }

        if (DemoSeconds < end + 1.0 || _grabName != null)
            return;
        Vehicle? vehicle = Controlled();
        _demoReport.Checks.Add(new AutotestCheck("quick assembly played", _quickFrames > 0 && _quickParts > 0 && _quickMaxVisible == _quickParts,
            Inv($"{_quickFrames} frames, at most {_quickMaxVisible} of {_quickParts} parts, {_quickDuration:F1} s")));
        _demoReport.Checks.Add(new AutotestCheck("quick assembly ended", !AssemblyLive.IsActive && !QuickCamera.IsActive && vehicle != null && !AssemblyLive.Hides(vehicle),
            $"copy freed: {!AssemblyLive.IsActive}, quick camera off: {!QuickCamera.IsActive}"));
        LogChecks(_demoReport);
        SetDemoPhase(DemoPhase.QuickCountdown, "quick-countdown");
        _grabReport = _demoReport;
    }

    // The countdown of the Quick page through the console command, which the countdown key and the button share.
    private static void DemoQuickCountdown()
    {
        PollGrab();
        CountdownStatus status = QuickCountdown.Current?.Machine.Status ?? CountdownStatus.Off;
        (double At, CountdownStatus? Want, string? Command, string? Grab)[] plan =
        {
            (0.0, null, "cinecam_countdown start", null),
            (2.5, CountdownStatus.Counting, null, "quick-countdown-counting"),
            (4.0, null, "cinecam_countdown hold", null),
            (5.0, CountdownStatus.Hold, null, "quick-countdown-hold"),
            (6.0, null, "cinecam_countdown abort", null),
            (7.0, CountdownStatus.Aborted, null, "quick-countdown-abort"),
        };
        if (_demoStep < plan.Length)
        {
            var (at, want, command, grab) = plan[_demoStep];
            if (DemoSeconds < at || _grabName != null)
                return;
            if (command != null)
                _demoReport.Checks.Add(new AutotestCheck(command, RunCommand(command), QuickCountdown.Status));
            if (want is { } expected)
                _demoReport.Checks.Add(new AutotestCheck(Inv($"quick countdown at {at:F1} s"), status == expected, $"status {status}, expected {expected}; {QuickCountdown.Status}"));
            if (grab != null)
                ScreenGrab(grab);
            _demoStep++;
            return;
        }

        if (DemoSeconds < QuickCountdownSeconds || _grabName != null)
            return;
        QuickCountdown.Stop("the self test is done with it");
        LogChecks(_demoReport);
        SetDemoPhase(DemoPhase.Throttle, "throttle");
    }

    #endregion

    #region The demo take

    private static void DemoThrottle()
    {
        Vehicle? vehicle = Controlled();
        if (vehicle == null)
        {
            Fail("the controlled vehicle is gone while the throttle moves");
            return;
        }

        if (!_demoAsked)
        {
            _demoAsked = true;
            Log(Inv($"Throttle up from {vehicle.GetManualThrottle():F2}."));
            SendInput(vehicle, InputAction.MainEngineThrottleUp, Brutal.GlfwApi.GlfwKeyAction.Press);
            return;
        }

        float throttle = vehicle.GetManualThrottle();
        if (throttle < 0.99f && DemoSeconds < 10.0)
            return;
        SendInput(vehicle, InputAction.MainEngineThrottleUp, Brutal.GlfwApi.GlfwKeyAction.Release);
        _demoReport.Checks.Add(new AutotestCheck("throttle up", throttle >= 0.99f, Inv($"manual throttle {throttle:F2}")));
        LogChecks(_demoReport);
        StartDemoTake(vehicle);
    }

    private static string DemoFile(string sub)
    {
        string folder = Path.Combine(_root, sub);
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "shots.json");
        File.WriteAllText(path, AutotestDemoPlan.ShotFile(_height, PadId, folder));
        return path;
    }

    private static void StartDemoTake(Vehicle vehicle)
    {
        SetDemoPhase(DemoPhase.Take, "demo");
        ShotFileStore.PathOverride = DemoFile("demo");
        _demoReport.Name = AutotestDemoPlan.TakeName;
        _before = Snapshot();
        _demoReport.Before = _before;
        _samples.Clear();
        _lastLogged = null;
        _sawTake = false;
        _takeFolder = "";
        _demoThrust = null;
        _demoLastNoThrust = 0.0;
        _takeAsmFrames = _takeAsmHidden = _takeAsmMaxVisible = _takeAsmParts = 0;
        Log(Inv($"The demo take starts on {vehicle.Id} (height {_height:F1} m)."));
        TakeRunner.RequestStart(AutotestDemoPlan.TakeName);
    }

    private static void DemoTake()
    {
        WatchMemory("the take");
        ActiveTake? take = Observe();
        if (take == null)
        {
            if (_sawTake)
            {
                Log("The demo take ended.");
                SetDemoPhase(DemoPhase.TakeEnd, "");
            }
            else if (DemoFrames > 120 && DemoSeconds > 15.0)
            {
                Fail("the demo take did not start, see the game log");
            }

            return;
        }

        Vehicle vehicle = take.Vehicle.Vehicle;
        if (vehicle.IsDisposed)
            return;
        if (AssemblyLive.Owner == AssemblyOwner.Take && AssemblyLive.Show is { } show && AssemblyLive.PlanTime >= 0.0)
        {
            _takeAsmFrames++;
            _takeAsmParts = show.Input.Parts.Count;
            _takeAsmMaxVisible = Math.Max(_takeAsmMaxVisible, show.VisibleCount(AssemblyLive.PlanTime));
            if (AssemblyLive.Hides(vehicle))
                _takeAsmHidden++;
        }

        if (vehicle.ComputeLiveThrust() > 0f)
            _demoThrust ??= take.Seconds;
        else if (_demoThrust == null)
            _demoLastNoThrust = take.Seconds;
        if (take.Seconds > AutotestDemoPlan.T0 + 60.0)
        {
            Log("The demo take reached the time limit of the test, so it is stopped.");
            TakeRunner.RequestStop();
        }
    }

    private static void DemoFinishTake()
    {
        TakeReport report = _demoReport;
        IReadOnlyList<CsvRow> rows = CollectCsv(report, "demo");
        report.Checks.Add(new AutotestCheck("take ended normally", report.EndReason == "the last shot is done", $"end reason: {report.EndReason}"));
        report.Checks.Add(AssemblyRows(rows));
        report.Checks.Add(new AutotestCheck("all parts drawn", _takeAsmParts > 0 && _takeAsmMaxVisible == _takeAsmParts,
            $"at most {_takeAsmMaxVisible} of {_takeAsmParts} parts in {_takeAsmFrames} frames"));
        report.Checks.Add(new AutotestCheck("vehicle hidden while the copy plays", _takeAsmFrames > 0 && _takeAsmHidden == _takeAsmFrames,
            $"hidden in {_takeAsmHidden} of {_takeAsmFrames} frames"));
        report.Checks.Add(AutotestCountdownPlan.StepsInOrder(rows, "start", "ignite", "t0", "ignition", "liftoff"));
        report.Checks.Add(AutotestCountdownPlan.StepAt(rows, "start", AutotestDemoPlan.CountdownAt, 1.0 / AutotestDemoPlan.Fps + 1e-3));
        report.Checks.Add(AutotestCountdownPlan.StepAt(rows, "t0", AutotestDemoPlan.T0, 1.0 / AutotestDemoPlan.Fps + 1e-3));
        // An engine of a saved vehicle can need more pictures from the keys to its first thrust than the engine of
        // the stock rocket, and the first take of a vehicle sends with the lead of the stock rocket, so this allows
        // three pictures either way.
        report.Checks.Add(AutotestCountdownPlan.ThrustAtT0(AutotestCountdownPlan.StepTime(rows, "t0"), _demoThrust, _demoLastNoThrust, 3.0 / AutotestDemoPlan.Fps));
        string frames = Path.Combine(_root, "demo", OfflineOutput.FramesFolderName);
        int files = Directory.Exists(frames) ? Directory.EnumerateFiles(frames, "*.png").Count() : 0;
        long lastFrame = rows.LastOrDefault(r => r.Kind == "take" && r.Name == "end")?.Frame ?? -1;
        report.FrameFiles = files;
        report.Checks.Add(AutotestAnalysis.FrameCount(files, lastFrame, report.TakeSeconds, AutotestDemoPlan.Fps, (int)(AutotestDemoPlan.T0 * AutotestDemoPlan.Fps)));
        report.Checks.Add(AutotestAnalysis.Restored(_before, Snapshot()));
        report.Samples = _samples.Count;
        LogChecks(report);
    }

    private static AutotestCheck AssemblyRows(IReadOnlyList<CsvRow> rows)
    {
        CsvRow? start = rows.FirstOrDefault(r => r.Kind == "assembly" && r.Name == "start");
        CsvRow? end = rows.FirstOrDefault(r => r.Kind == "assembly" && r.Name == "end");
        int pieces = rows.Count(r => r.Kind == "assembly" && r.Name == "piece");
        bool timed = start != null && Math.Abs(start.RealSeconds - AutotestDemoPlan.AssemblyAt) < 0.1
            && end != null && Math.Abs(end.RealSeconds - AutotestDemoPlan.AssemblyAt - AutotestDemoPlan.AssemblyLength) < 0.2;
        return new AutotestCheck("assembly rows", timed && pieces > 0,
            Inv($"start at {start?.RealSeconds ?? double.NaN:F2} s, {pieces} piece rows, end at {end?.RealSeconds ?? double.NaN:F2} s"));
    }

    #endregion

    #region Replay of the demo take

    // The recording of the take is saved after the take ends, so the test waits for it.
    private static void DemoReplayWait()
    {
        if (DemoFrames == 1)
            ReplaySession.Submit(new ReplayCommand(ReplayOperation.List));
        bool busy = ReplaySession.IsRecording || ReplaySession.HasUnsavedFlight || TakeRunner.Current != null || OfflineHooks.IsBusy;
        if (busy && DemoSeconds < 90.0 || DemoFrames < 30)
            return;
        string? recording = ReplaySession.ListFiles()
            .Where(p => Path.GetFileNameWithoutExtension(p).Contains(" " + AutotestDemoPlan.TakeName + " ", StringComparison.Ordinal))
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        if (recording == null)
        {
            _demoReport.Checks.Add(new AutotestCheck("recording", false, "no recording of the demo take in the replay library"));
            LogChecks(_demoReport);
            FinishRun();
            return;
        }

        _demoReport.Notes.Add("recording " + recording);
        string path = DemoFile("replay");
        ShotFileStore.PathOverride = path;
        if (!CineCamWindow.EditorSession.Load(path) || !CineCamWindow.EditorSession.SelectTakeByName(AutotestDemoPlan.TakeName))
        {
            _demoReport.Checks.Add(new AutotestCheck("replay take", false, "the editor could not load the shot file: " + CineCamWindow.EditorSession.Message));
            LogChecks(_demoReport);
            FinishRun();
            return;
        }

        string id = Path.GetFileNameWithoutExtension(recording);
        _demoReplayResult = null;
        Log($"Opening the replay {id}.");
        ReplaySession.Submit(new ReplayCommand(ReplayOperation.Open, Id: id, Enabled: true), result => _demoReplayResult = result);
        SetDemoPhase(DemoPhase.ReplayOpen, "");
    }

    private static void DemoReplayOpen()
    {
        if (_demoReplayResult == null)
        {
            if (DemoSeconds > 60.0)
            {
                _demoReport.Checks.Add(new AutotestCheck("replay opened", false, "the open gave no answer in 60 s"));
                SetDemoPhase(DemoPhase.ReplayClose, "");
            }

            return;
        }

        if (!_demoReplayResult.Ok)
        {
            _demoReport.Checks.Add(new AutotestCheck("replay opened", false, $"{_demoReplayResult.Code} {_demoReplayResult.Message}"));
            SetDemoPhase(DemoPhase.ReplayClose, "");
            return;
        }

        if (DemoFrames < 90)
            return;
        _demoReport.Checks.Add(new AutotestCheck("replay opened", true, _demoReplayResult.Message));
        _demoReport.Notes.Add(Inv($"replay take {ReplaySession.TakeName}, take length {ReplaySession.Duration:F2} s, recording {ReplaySession.RecordingDuration:F2} s, problem \"{ReplaySession.TakeProblem}\""));
        _demoReplayResult = null;
        _demoRenderFolder = "";
        SetDemoPhase(DemoPhase.ReplayRender, "");
    }

    private static void DemoReplayRender()
    {
        if (!_demoAsked)
        {
            if (DemoFrames < 30)
                return;
            _demoAsked = true;
            Log("Rendering the replay of the demo take.");
            ReplaySession.Submit(new ReplayCommand(ReplayOperation.Render, Name: "whole"), result => _demoReplayResult = result);
            return;
        }

        if (_demoReplayResult == null)
            return;
        if (!_demoReplayResult.Ok)
        {
            _demoReport.Checks.Add(new AutotestCheck("render started", false, $"{_demoReplayResult.Code} {_demoReplayResult.Message}"));
            SetDemoPhase(DemoPhase.ReplayClose, "");
            return;
        }

        WatchMemory("the render");
        if (_demoRenderFolder.Length == 0 && ReplaySession.IsRendering)
            _demoRenderFolder = NewestRenderFolder();
        if (ReplaySession.IsRendering && DemoSeconds < DemoRenderLimitSeconds)
            return;
        if (ReplaySession.IsRendering)
            ReplaySession.StopRender();
        if (ReplaySession.IsRendering || OfflineHooks.IsBusy)
            return;
        DemoFinishRender();
        SetDemoPhase(DemoPhase.ReplayClose, "");
    }

    private static void DemoFinishRender()
    {
        TakeReport report = _demoReport;
        report.Notes.Add("render: " + (ReplaySession.RenderStatus?.Result ?? "no result") + "; folder " + _demoRenderFolder);
        string csv = Path.Combine(_demoRenderFolder, "events.csv");
        if (_demoRenderFolder.Length == 0 || !File.Exists(csv))
        {
            report.Checks.Add(new AutotestCheck("render event log", false, $"no events.csv in \"{_demoRenderFolder}\""));
            return;
        }

        File.Copy(csv, Path.Combine(_root, "replay", "events.csv"), overwrite: true);
        List<CsvRow> rows = AutotestAnalysis.ParseCsv(File.ReadAllText(csv));
        report.Checks.Add(AssemblyRows(rows));
        report.Checks.Add(AutotestCountdownPlan.StepsInOrder(rows, "start", "ignite", "t0", "ignition", "liftoff"));
        string frames = Path.Combine(_root, "replay", OfflineOutput.FramesFolderName);
        int files = Directory.Exists(frames) ? Directory.EnumerateFiles(frames, "*.png").Count() : 0;
        report.FrameFiles = files;
        report.Checks.Add(new AutotestCheck("pictures", files >= (int)(AutotestDemoPlan.T0 * AutotestDemoPlan.Fps), $"{files} pictures in {frames}"));
        report.Checks.Add(MemoryCheck());
    }

    #endregion
}
