using System.Globalization;
using CineCam.Core;
using CineCam.Director;
using CineCam.Director.Countdown;
using CineCam.Director.Replay;
using CineCam.Features.Countdown;
using CineCam.Features.Replay;
using CineCam.Features.Sound;
using CineCam.Features.Takes;
using CineCam.Features.TimeOfDay;
using CineCam.Features.Ui;
using KSA;

namespace CineCam.Features.Autotest;

// The countdown scenario, active when CINECAM_AUTOTEST_SCENARIO is "countdown". It plays takes with a launch
// countdown in real time and as offline captures, loads a checkpoint before each take that launches the vehicle
// again, and plays and renders the replay of the main take. CINECAM_AUTOTEST_STAGES limits the stages.
internal static partial class AutotestRunner
{
    public const string StagesVariable = "CINECAM_AUTOTEST_STAGES";

    private const double TakeStartSeconds = 15.0;
    private const double ResetStartSeconds = 90.0;
    private const double TakeLimitSeconds = 120.0;
    private const double NoLiftoffSeconds = 12.0;
    private const double RenderLimitSeconds = 1500.0;
    private const double ReplayPlaySeconds = 20.0;
    private const double ReplaySeekTo = 8.0;
    private const double ReplayAfterSeekSeconds = 4.0;

    private enum CdPhase
    {
        Next,
        Throttle,
        Checkpoint,
        Run,
        End,
        ReplayWait,
        ReplayOpen,
        ReplayPlay,
        ReplaySeek,
        ReplayRender,
        ReplayClose,
        Quick,
        Night,
        Styles,
    }

    private static bool _countdown;
    private static List<string> _cdStages = new();
    private static int _cdIndex = -1;
    private static CdPhase _cdPhase;
    private static long _cdPhaseFrame;
    private static double _cdPhaseSeconds;
    private static string _cdStage = "";
    private static CountdownTestTake? _cdTake;
    private static TakeReport _cdReport = new();
    private static bool _checkpointSaved;
    private static bool _flown;
    private static double? _firstThrust;
    private static double _lastNoThrust;
    private static bool _cdLaunched;
    private static bool _cdReset;
    private static readonly Queue<double> _cdGrabTimes = new();
    private static int _cdGrabNumber;
    private static ReplayResult? _replayResult;
    private static bool _replayAsked;
    private static string _renderFolder = "";

    private static void SetupCountdown()
    {
        _countdown = string.Equals(Environment.GetEnvironmentVariable(ScenarioVariable)?.Trim(), AutotestCountdownPlan.Scenario, StringComparison.OrdinalIgnoreCase);
        if (!_countdown)
            return;
        _cdStages = AutotestCountdownPlan.ParseStages(Environment.GetEnvironmentVariable(StagesVariable));
        Log($"Scenario countdown with the stages {string.Join(", ", _cdStages)}.");
    }

    private static void SetCdPhase(CdPhase phase)
    {
        _cdPhase = phase;
        _cdPhaseFrame = _frame;
        _cdPhaseSeconds = Now;
        Log($"Countdown stage {_cdStage}: {phase}");
    }

    private static int CdFrames => (int)(_frame - _cdPhaseFrame);

    private static double CdSeconds => Now - _cdPhaseSeconds;

    private static void StepCountdown()
    {
        switch (_cdPhase)
        {
            case CdPhase.Next:
                NextStage();
                break;
            case CdPhase.Throttle:
                StepThrottle();
                break;
            case CdPhase.Checkpoint:
                StepCheckpoint();
                break;
            case CdPhase.Run:
                RunStage();
                break;
            case CdPhase.End:
                if (CdFrames >= EndFrames && GrabIdle())
                {
                    FinishStage();
                    SetCdPhase(CdPhase.Next);
                }

                break;
            case CdPhase.ReplayWait:
            case CdPhase.ReplayOpen:
            case CdPhase.ReplayPlay:
            case CdPhase.ReplaySeek:
            case CdPhase.ReplayRender:
            case CdPhase.ReplayClose:
                StepReplay();
                break;
            case CdPhase.Quick:
                StepQuick();
                break;
            case CdPhase.Night:
                StepNight();
                break;
            case CdPhase.Styles:
                StepStyles();
                break;
        }
    }

    private static void NextStage()
    {
        // The regression scenario plays one countdown stage at a time and goes on with its own stages.
        if (_regression)
        {
            ResumeRegression();
            return;
        }

        if (CdFrames < GapFrames && _cdIndex >= 0)
            return;
        _cdIndex++;
        if (_cdIndex >= _cdStages.Count)
        {
            FinishRun();
            return;
        }

        _cdStage = _cdStages[_cdIndex];
        _cdReport = new TakeReport { Name = _cdStage };
        _report.Countdown.Add(_cdReport);
        Vehicle? vehicle = Controlled();
        switch (_cdStage)
        {
            case "zero":
            case "throttle":
                if (vehicle != null)
                    StartThrottle(vehicle);
                SetCdPhase(CdPhase.Throttle);
                return;
            case "checkpoint":
                PrepareCheckpoint(vehicle);
                return;
            case "replay":
            case "styles":
                SetCdPhase(CdPhase.ReplayWait);
                return;
            case "night":
                StartNight();
                return;
            case "quick":
                StartQuick();
                return;
        }

        if (AutotestCountdownPlan.NeedsCheckpoint(_cdStage) && _flown && !_checkpointSaved)
        {
            _cdReport.Checks.Add(new AutotestCheck("checkpoint", false, "the stage needs the checkpoint, which was not saved"));
            SetCdPhase(CdPhase.Next);
            return;
        }

        if (vehicle == null)
        {
            Fail("the controlled vehicle is gone before a countdown take");
            return;
        }

        // The throttle take must not launch, so a throttle above 0 (a vehicle whose least throttle is above 0) would
        // make it start the engines. The sim speed take aborts on its speed before the check of the throttle.
        if (_cdStage == "guard" && vehicle.GetManualThrottle() > 0f)
        {
            _cdReport.Notes.Add(Inv($"Left out: the manual throttle is {vehicle.GetManualThrottle():F2} (least {vehicle.GetMinThrottle():F2}), so the take would launch."));
            Log(_cdReport.Notes[^1]);
            SetCdPhase(CdPhase.Next);
            return;
        }

        StartStage(vehicle);
    }

    #region Throttle and checkpoint

    // The stage "zero" moves the throttle down to its least value for the guard takes, "throttle" moves it to full.
    private static InputAction ThrottleKey => _cdStage == "zero" ? InputAction.MainEngineThrottleDown : InputAction.MainEngineThrottleUp;

    private static void StartThrottle(Vehicle vehicle)
    {
        Log(Inv($"Throttle key {ThrottleKey} from {vehicle.GetManualThrottle():F2}, least throttle {vehicle.GetMinThrottle():F2}."));
        SendInput(vehicle, ThrottleKey, Brutal.GlfwApi.GlfwKeyAction.Press);
    }

    private static void StepThrottle()
    {
        Vehicle? vehicle = Controlled();
        if (vehicle == null)
        {
            Fail("the controlled vehicle is gone while the throttle moves");
            return;
        }

        float throttle = vehicle.GetManualThrottle();
        bool done = _cdStage == "zero" ? throttle <= vehicle.GetMinThrottle() + 1e-4f : throttle >= 0.99f;
        if (!done && CdSeconds < 10.0)
            return;
        SendInput(vehicle, ThrottleKey, Brutal.GlfwApi.GlfwKeyAction.Release);
        _cdReport.Checks.Add(new AutotestCheck(_cdStage == "zero" ? "throttle down" : "throttle up", done, Inv($"manual throttle {throttle:F2}, least {vehicle.GetMinThrottle():F2}")));
        LogChecks(_cdReport);
        SetCdPhase(CdPhase.Next);
    }

    // The checkpoint take only names the save, so every take that loads it can use the same name.
    private static void PrepareCheckpoint(Vehicle? vehicle)
    {
        if (vehicle == null)
        {
            Fail("the controlled vehicle is gone before the checkpoint");
            return;
        }

        CountdownTestTake take = AutotestCountdownPlan.Take("bottom", _root);
        WriteStageFile(take, vehicle, "checkpoint");
        TakeRunner.RequestCheckpoint(take.Name);
        SetCdPhase(CdPhase.Checkpoint);
    }

    private static void StepCheckpoint()
    {
        string file = Path.Combine(GameSaves.SaveFolderPath, AutotestCountdownPlan.Checkpoint, "universe.xml");
        bool saved = File.Exists(file) && File.GetLastWriteTimeUtc(file) > DateTime.UtcNow.AddMinutes(-2);
        if (!saved && CdSeconds < 20.0 || CdFrames < 30)
            return;
        _checkpointSaved = saved;
        _cdReport.Checks.Add(new AutotestCheck("checkpoint saved", saved, file));
        LogChecks(_cdReport);
        SetCdPhase(CdPhase.Next);
    }

    #endregion

    #region Takes

    private static void WriteStageFile(CountdownTestTake take, Vehicle vehicle, string sub)
    {
        var reader = new VehicleReader(vehicle);
        reader.RefreshExtent(0.0);
        _height = reader.Height;
        string folder = Path.Combine(_root, sub);
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "shots.json");
        File.WriteAllText(path, AutotestCountdownPlan.ShotFile(take, _height));
        ShotFileStore.PathOverride = path;
    }

    private static void StartStage(Vehicle vehicle)
    {
        CountdownTestTake take = _regression ? ResetTake() : AutotestCountdownPlan.Take(_cdStage, _root);
        _cdTake = take;
        WriteStageFile(take, vehicle, _cdStage);
        if (string.IsNullOrEmpty(_report.Vehicle))
            DescribeVehicle(vehicle);
        _cdReport.Name = take.Name;
        _samples.Clear();
        _lastLogged = null;
        _sawTake = false;
        _takeFolder = "";
        _firstThrust = null;
        _lastNoThrust = 0.0;
        _cdLaunched = false;
        _cdGrabTimes.Clear();
        foreach (double at in GrabTimes(_cdStage))
            _cdGrabTimes.Enqueue(at);
        _collector = new ScreenshotCollector(CineCamPaths.ScreenshotsFolder, Path.Combine(_root, _cdStage, "raw"));
        _grabDest = Path.Combine(_root, _cdStage);
        _grabReport = _cdReport;
        // A take that launches loads the checkpoint only when the vehicle flew already in this game.
        _cdReset = take.FromCheckpoint && _flown;
        _cdReport.Notes.Add(_cdReset ? "the take starts after a reset to the checkpoint" : "the take starts without a reset");
        if (_cdReset)
            TakeRunner.RequestReset(take.Name);
        else
            TakeRunner.RequestStart(take.Name);
        SetCdPhase(CdPhase.Run);
    }

    // Screen grabs of the real-time takes: the clock while it counts, waits, aborts and after the ignition.
    private static double[] GrabTimes(string stage) => stage switch
    {
        _ when stage.StartsWith("night-", StringComparison.Ordinal) => new[] { 2.3, 4.8 },
        "abort" => new[] { 1.5, 4.5, 7.0 },
        "guard" => new[] { 1.0, 4.0 },
        "speed" => new[] { 2.0, 5.0 },
        "main" => new[] { 3.0, 12.0, 15.4, 20.0 },
        "early" => new[] { 4.0, 7.0 },
        _ => Array.Empty<double>(),
    };

    private static void RunStage()
    {
        ActiveTake? take = Observe();
        double limit = _cdReset ? ResetStartSeconds : TakeStartSeconds;
        if (take == null)
        {
            if (_sawTake)
            {
                Log($"Countdown take {_cdTake?.Name} ended.");
                SetCdPhase(CdPhase.End);
            }
            else if (CdSeconds > limit && !TakeRunner.Reset.IsActive)
            {
                _cdReport.Checks.Add(new AutotestCheck("take started", false, $"the take {_cdTake?.Name} did not start in {limit:F0} s, see the game log"));
                LogChecks(_cdReport);
                SetCdPhase(CdPhase.Next);
            }

            return;
        }

        Vehicle vehicle = take.Vehicle.Vehicle;
        if (vehicle.IsDisposed)
            return;
        double t = take.Seconds;
        if (take.Director.Events.Seen.ContainsKey("liftoff"))
            _flown = true;
        if (vehicle.ComputeLiveThrust() > 0f)
            _firstThrust ??= t;
        else if (_firstThrust == null)
            _lastNoThrust = t;
        ReleaseThrottle(vehicle);
        if (_cdStage == "early" && !_cdLaunched && t >= AutotestCountdownPlan.EarlyLaunchAt)
        {
            _cdLaunched = true;
            Stage(vehicle, "launch by hand before T-0");
            StartEngines(vehicle);
        }

        CdGrab(take);
        // A launch take without a lift-off waits for its last shot for ever, so it ends some seconds after T-0.
        if (_cdTake is { Camera: "launch" } spec && t > spec.Length + NoLiftoffSeconds && !take.Director.Events.Seen.ContainsKey("liftoff"))
        {
            Log("The launch take has no lift-off, so it is stopped.");
            TakeRunner.RequestStop();
        }

        if (t > TakeLimitSeconds)
        {
            Log("The countdown take reached the time limit of the test, so it is stopped.");
            TakeRunner.RequestStop();
        }
    }

    private static void CdGrab(ActiveTake take)
    {
        if (_grabName != null)
        {
            PollGrab();
            return;
        }

        if (_collector == null || _cdGrabTimes.Count == 0 || take.Seconds < _cdGrabTimes.Peek() || take.Offline != null)
            return;
        double at = _cdGrabTimes.Peek();
        if (ScreenGrab(string.Create(CultureInfo.InvariantCulture, $"{_cdStage}-{at:00.0}s")))
        {
            _cdGrabTimes.Dequeue();
            Log(Inv($"Screenshot {_grabName} requested at take time {take.Seconds:F2} s."));
        }
    }

    // A grab of the finished screen, with the clock on it, which PollGrab collects.
    private static bool ScreenGrab(string name)
    {
        if (_collector == null || _grabName != null || !OfflineHooks.Available || !OfflineHooks.TryAcquire(PictureOwner.SelfTest))
            return false;
        if (!OfflineHooks.RequestPicture(PictureOwner.SelfTest, CaptureGrab.Swapchain, _collector))
        {
            EndGrab();
            return false;
        }

        _cdGrabNumber++;
        _grabName = name;
        _grabNumber = _cdGrabNumber;
        _grabFrame = _frame;
        _grabWatch.Restart();
        return true;
    }

    #region Clock styles

    private const double NightElevation = -25.0;
    private static int _styleIndex;
    private static long _styleFrame;

    // Moves the game time to a night before sunrise at the pad, so the clock styles can be judged on a dark picture.
    private static void StartNight()
    {
        SunWarp.Start(NightElevation, setting: false, azimuthDeg: null, searchDays: 2.0);
        SetCdPhase(CdPhase.Night);
    }

    private static void StepNight()
    {
        if ((SunWarp.IsRunning || CdFrames < 30) && CdSeconds < 180.0)
            return;
        _cdReport.Checks.Add(new AutotestCheck("night", !SunWarp.IsRunning, Inv($"the time of day moved to a sun elevation of {NightElevation:F0} degrees")));
        LogChecks(_cdReport);
        SetCdPhase(CdPhase.Next);
    }

    // Renders the replay of cdStyles once in each style. A render steps the replay by whole pictures, so the
    // pictures of the same number differ only in the clock.
    private static void StartStyles()
    {
        _cdReport.Checks.Add(new AutotestCheck("replay opened", true, _replayResult?.Message ?? ""));
        _styleIndex = 0;
        _replayAsked = false;
        _replayResult = null;
        _styleFrame = _frame;
        SetCdPhase(CdPhase.Styles);
    }

    private static void StepStyles()
    {
        string[] styles = AutotestCountdownPlan.Styles;
        if (!_replayAsked)
        {
            if (_frame - _styleFrame < 30 || ReplaySession.IsRendering || OfflineHooks.IsBusy)
                return;
            if (_styleIndex >= styles.Length)
            {
                _cdReport.Checks.Add(new AutotestCheck("style renders", _cdReport.Notes.Count(n => n.StartsWith("style ", StringComparison.Ordinal)) == styles.Length,
                    string.Join("; ", _cdReport.Notes.Where(n => n.StartsWith("style ", StringComparison.Ordinal)))));
                SetCdPhase(CdPhase.ReplayClose);
                return;
            }

            string style = styles[_styleIndex];
            string folder = Path.Combine(_root, "styles", style);
            Directory.CreateDirectory(folder);
            CountdownTestTake take = AutotestCountdownPlan.Take("stylesrec", _root) with { Offline = true, Folder = folder, Style = style };
            string path = Path.Combine(folder, "shots.json");
            File.WriteAllText(path, AutotestCountdownPlan.ShotFile(take, _height));
            ShotFileStore.PathOverride = path;
            if (!CineCamWindow.EditorSession.Load(path) || !CineCamWindow.EditorSession.SelectTakeByName(take.Name))
            {
                _cdReport.Notes.Add($"style {style}: the editor could not load the file: {CineCamWindow.EditorSession.Message}");
                _styleIndex++;
                _styleFrame = _frame;
                return;
            }

            _replayAsked = true;
            _replayResult = null;
            _renderFolder = "";
            Log($"Rendering the replay in the style {style}.");
            ReplaySession.Submit(new ReplayCommand(ReplayOperation.Render, Name: "whole"), result => _replayResult = result);
            return;
        }

        if (_replayResult == null)
            return;
        if (_replayResult.Ok && (ReplaySession.IsRendering || OfflineHooks.IsBusy))
        {
            if (_renderFolder.Length == 0 && ReplaySession.IsRendering)
                _renderFolder = NewestRenderFolder();
            return;
        }

        string done = styles[_styleIndex];
        int pictures = Directory.Exists(Path.Combine(_root, "styles", done, OfflineOutput.FramesFolderName))
            ? Directory.EnumerateFiles(Path.Combine(_root, "styles", done, OfflineOutput.FramesFolderName), "*.png").Count() : 0;
        _cdReport.Notes.Add(_replayResult.Ok
            ? $"style {done}: {pictures} pictures, {ReplaySession.RenderStatus?.Result}"
            : $"style {done} failed: {_replayResult.Code} {_replayResult.Message}");
        if (_renderFolder.Length > 0 && File.Exists(Path.Combine(_renderFolder, "events.csv")))
            File.Copy(Path.Combine(_renderFolder, "events.csv"), Path.Combine(_root, "styles", done, "events.csv"), overwrite: true);
        _styleIndex++;
        _replayAsked = false;
        _styleFrame = _frame;
    }

    #endregion

    #region Quick page

    // The countdown of the Quick page through the same calls as the console command and the countdown key: a start,
    // the key holds, a resume and an abort.
    private static int _quickStep;

    private static void StartQuick()
    {
        _quickStep = 0;
        _collector = new ScreenshotCollector(CineCamPaths.ScreenshotsFolder, Path.Combine(_root, "quick", "raw"));
        _grabDest = Path.Combine(_root, "quick");
        _grabReport = _cdReport;
        Directory.CreateDirectory(_grabDest);
        TakeRunner.RequestCountdown(CountdownRequest.Start);
        SetCdPhase(CdPhase.Quick);
    }

    private static void StepQuick()
    {
        PollGrab();
        CountdownStatus status = QuickCountdown.Current?.Machine.Status ?? CountdownStatus.Off;
        (double At, CountdownStatus Want, Action Next)[] plan =
        {
            (2.0, CountdownStatus.Counting, () => { ScreenGrab("quick-counting"); TakeRunner.ToggleCountdown(); }),
            (3.5, CountdownStatus.Hold, () => { ScreenGrab("quick-hold"); TakeRunner.RequestCountdown(CountdownRequest.Resume); }),
            (5.0, CountdownStatus.Counting, () => TakeRunner.RequestCountdown(CountdownRequest.Abort)),
            (6.0, CountdownStatus.Aborted, () => ScreenGrab("quick-abort")),
        };
        if (_quickStep < plan.Length)
        {
            var (at, want, next) = plan[_quickStep];
            if (CdSeconds < at || _grabName != null)
                return;
            _cdReport.Checks.Add(new AutotestCheck(Inv($"quick countdown at {at:F1} s"), status == want, $"status {status}, expected {want}; {QuickCountdown.Status}"));
            next();
            _quickStep++;
            return;
        }

        if (CdSeconds < 8.0 || _grabName != null)
            return;
        QuickCountdown.Stop("the self test is done with it");
        LogChecks(_cdReport);
        SetCdPhase(CdPhase.Next);
    }

    #endregion

    private static void FinishStage()
    {
        TakeReport report = _cdReport;
        IReadOnlyList<CsvRow> rows = CollectCsv(report, _cdStage);
        string wav = Path.Combine(_takeFolder, GameSoundRecorder.FileName);
        if (_takeFolder.Length > 0 && File.Exists(wav))
            File.Copy(wav, Path.Combine(_root, _cdStage, GameSoundRecorder.FileName), overwrite: true);
        string[] launch = { "start", "ignite", "t0", "ignition", "liftoff" };
        switch (_cdStage)
        {
            case "abort":
                report.Checks.Add(AutotestCountdownPlan.StepsInOrder(rows, "start", "t0", "abort"));
                report.Checks.Add(AutotestCountdownPlan.StepAt(rows, "t0", 3.0, 0.1));
                report.Checks.Add(AutotestCountdownPlan.StepAt(rows, "abort", 6.0, 0.1));
                report.Checks.Add(AutotestCountdownPlan.AbortedWith(rows, "no ignition"));
                report.Checks.Add(AutotestCountdownPlan.NoThrust(_firstThrust));
                break;
            case "guard":
                report.Checks.Add(AutotestCountdownPlan.StepsInOrder(rows, "start", "abort"));
                report.Checks.Add(AutotestCountdownPlan.AbortedWith(rows, "throttle is 0"));
                report.Checks.Add(new AutotestCheck("throttle warning", rows.Any(r => r.Kind == "warning" && r.Name == "countdown"),
                    rows.FirstOrDefault(r => r.Kind == "warning" && r.Name == "countdown")?.Detail ?? "no warning row"));
                report.Checks.Add(AutotestCountdownPlan.NoThrust(_firstThrust));
                break;
            case "speed":
                report.Checks.Add(AutotestCountdownPlan.StepsInOrder(rows, "start", "abort"));
                report.Checks.Add(AutotestCountdownPlan.AbortedWith(rows, "sim speed"));
                report.Checks.Add(AutotestCountdownPlan.NoThrust(_firstThrust));
                report.Checks.Add(SoundCheck(rows));
                break;
            case "clean":
                report.Checks.Add(AutotestCountdownPlan.StepsInOrder(rows, "start"));
                report.Checks.Add(FrameFiles(report, "clean", 40));
                break;
            case "main":
                report.Checks.Add(AutotestCountdownPlan.StepsInOrder(rows, launch));
                report.Checks.Add(AutotestCountdownPlan.StepAt(rows, "t0", AutotestCountdownPlan.MainLength, 0.05));
                report.Checks.Add(AutotestCountdownPlan.ThrustAtT0(AutotestCountdownPlan.StepTime(rows, "t0"), _firstThrust, _lastNoThrust, 0.05));
                report.Checks.Add(LeadRow(rows));
                report.Checks.Add(SoundCheck(rows));
                break;
            case "bottom":
            case "top":
                report.Checks.Add(AutotestCountdownPlan.StepsInOrder(rows, launch));
                report.Checks.Add(AutotestCountdownPlan.StepAt(rows, "t0", AutotestCountdownPlan.MainLength, 1.0 / AutotestCountdownPlan.Fps + 1e-3));
                report.Checks.Add(AutotestCountdownPlan.ThrustAtT0(AutotestCountdownPlan.StepTime(rows, "t0"), _firstThrust, _lastNoThrust, 1.0 / AutotestCountdownPlan.Fps));
                report.Checks.Add(LeadRow(rows));
                report.Checks.Add(AutotestAnalysis.NoOfflineSound(rows, File.Exists(wav)));
                report.Checks.Add(FrameFiles(report, _cdStage, (int)(AutotestCountdownPlan.MainLength * AutotestCountdownPlan.Fps)));
                break;
            case "stylesrec":
                report.Checks.Add(AutotestCountdownPlan.StepsInOrder(rows, "start", "hold", "resume", "ignite", "t0", "ignition", "liftoff"));
                break;
            case var night when night.StartsWith("night-", StringComparison.Ordinal):
                report.Checks.Add(AutotestCountdownPlan.StepsInOrder(rows, "start", "hold", "resume"));
                break;
            case "early":
                report.Checks.Add(AutotestCountdownPlan.StepsInOrder(rows, "start", "early", "liftoff"));
                report.Checks.Add(EarlyValue(rows));
                report.Checks.Add(SoundCheck(rows));
                break;
        }

        report.Samples = _samples.Count;
        LogChecks(report);
    }

    // The ignite row comes before T-0 by the lead, and the take logs the frames from the send to the first thrust.
    private static AutotestCheck LeadRow(IReadOnlyList<CsvRow> rows)
    {
        CsvRow? ignite = AutotestCountdownPlan.Steps(rows).FirstOrDefault(r => r.Name == "ignite");
        CsvRow? lead = rows.FirstOrDefault(r => r.Kind == "info" && r.Name == "ignitionLead");
        double? value = ignite == null ? null : AutotestAnalysis.DetailNumber(ignite.Detail, "value");
        bool pass = value is < 0.0 && lead != null;
        return new AutotestCheck("ignite before T-0", pass,
            Inv($"ignite {(ignite == null ? "missing" : Inv($"at {ignite.RealSeconds:F3} s with value {value:F3}"))}; {(lead == null ? "no ignitionLead row" : "ignitionLead " + lead.Detail)}"));
    }

    private static AutotestCheck EarlyValue(IReadOnlyList<CsvRow> rows)
    {
        CsvRow? early = AutotestCountdownPlan.Steps(rows).FirstOrDefault(r => r.Name == "early");
        double? value = early == null ? null : AutotestAnalysis.DetailNumber(early.Detail, "value");
        double expected = AutotestCountdownPlan.EarlyLaunchAt - AutotestCountdownPlan.EarlyLength;
        bool pass = value is double v && Math.Abs(v - expected) < 0.3;
        return new AutotestCheck("early at the launch", pass, early == null ? "no early step" : Inv($"early with value {value}, the test launched at T{expected:+0.0;-0.0}"));
    }

    private static AutotestCheck FrameFiles(TakeReport report, string sub, int minimum)
    {
        string frames = Path.Combine(_root, sub, OfflineOutput.FramesFolderName);
        int files = Directory.Exists(frames) ? Directory.EnumerateFiles(frames, "*.png").Count() : 0;
        report.FrameFiles = files;
        return new AutotestCheck("pictures", files >= minimum, $"{files} pictures in {frames} (at least {minimum})");
    }

    #endregion

    #region Replay

    private static void StepReplay()
    {
        switch (_cdPhase)
        {
            case CdPhase.ReplayWait:
                ReplayWait();
                break;
            case CdPhase.ReplayOpen:
                if (_replayResult == null)
                {
                    if (CdSeconds > 60.0)
                        ReplayFailed("the open of the replay gave no answer in 60 s");
                    return;
                }

                if (!_replayResult.Ok)
                {
                    ReplayFailed($"the replay did not open: {_replayResult.Code} {_replayResult.Message}");
                    return;
                }

                if (CdFrames < 90)
                    return;
                if (_cdStage == "styles")
                    StartStyles();
                else
                    StartReplayPlay();
                break;
            case CdPhase.ReplayPlay:
                if (ReplaySession.Time < ReplayPlaySeconds && CdSeconds < ReplayPlaySeconds * 2.0)
                    return;
                ReplaySession.Seek(ReplaySeekTo);
                Log(Inv($"Replay seek to {ReplaySeekTo:F1} s."));
                SetCdPhase(CdPhase.ReplaySeek);
                break;
            case CdPhase.ReplaySeek:
                if (CdSeconds < ReplayAfterSeekSeconds)
                    return;
                EndReplayPlay();
                break;
            case CdPhase.ReplayRender:
                StepRender();
                break;
            case CdPhase.ReplayClose:
                if (!_replayAsked)
                {
                    _replayAsked = true;
                    ReplaySession.Close();
                }

                if (ReplaySession.Scene != null && CdSeconds < 30.0)
                    return;
                LogChecks(_cdReport);
                SetCdPhase(CdPhase.Next);
                break;
        }
    }

    private static void ReplayFailed(string reason)
    {
        _cdReport.Checks.Add(new AutotestCheck("replay", false, reason));
        _replayAsked = false;
        SetCdPhase(ReplaySession.Scene != null ? CdPhase.ReplayClose : CdPhase.Next);
        if (_cdPhase == CdPhase.Next)
            LogChecks(_cdReport);
    }

    // The recording of the main take is saved after the take ends, so the test waits for it.
    private static void ReplayWait()
    {
        if (CdFrames == 1)
            ReplaySession.Submit(new ReplayCommand(ReplayOperation.List));
        bool busy = ReplaySession.IsRecording || ReplaySession.HasUnsavedFlight || TakeRunner.Current != null || TakeRunner.Reset.IsActive || OfflineHooks.IsBusy;
        if (busy && CdSeconds < 60.0 || CdFrames < 30)
            return;
        string? recording = ReplaySession.ListFiles()
            .Where(p => Path.GetFileNameWithoutExtension(p).Contains(_cdStage == "styles" ? " cdStyles " : " cdMain ", StringComparison.Ordinal))
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        if (recording == null)
        {
            ReplayFailed("no recording of the take cdMain in the replay library");
            return;
        }

        string id = Path.GetFileNameWithoutExtension(recording);
        _cdReport.Notes.Add("recording " + recording);
        CountdownTestTake take = AutotestCountdownPlan.Take(_cdStage == "styles" ? "stylesrec" : "main", _root) with { Offline = true, Folder = Path.Combine(_root, _cdStage) };
        string folder = Path.Combine(_root, _cdStage);
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "shots.json");
        // The height of the vehicle at the main take, so the replay frames it as the take did.
        File.WriteAllText(path, AutotestCountdownPlan.ShotFile(take, _height));
        ShotFileStore.PathOverride = path;
        if (!CineCamWindow.EditorSession.Load(path) || !CineCamWindow.EditorSession.SelectTakeByName(take.Name))
        {
            ReplayFailed("the editor could not load the shot file of the replay: " + CineCamWindow.EditorSession.Message);
            return;
        }

        _replayResult = null;
        Log($"Opening the replay {id}.");
        ReplaySession.Submit(new ReplayCommand(ReplayOperation.Open, Id: id, Enabled: true), result => _replayResult = result);
        SetCdPhase(CdPhase.ReplayOpen);
    }

    // The replay plays the countdown at 1x and then seeks into it before the render, so the render starts after a seek.
    private static void StartReplayPlay()
    {
        _cdReport.Checks.Add(new AutotestCheck("replay opened", true, _replayResult?.Message ?? ""));
        ReplaySession.SetCamera(ReplayCameraMode.Take);
        ReplaySession.Seek(0.0);
        ReplaySession.SetSpeed(1.0);
        ReplaySession.SetPlaying(true);
        SetCdPhase(CdPhase.ReplayPlay);
    }

    private static void EndReplayPlay()
    {
        ReplaySession.SetPlaying(false);
        _replayResult = null;
        _replayAsked = false;
        SetCdPhase(CdPhase.ReplayRender);
    }

    private static void StepRender()
    {
        if (!_replayAsked)
        {
            if (CdFrames < 30)
                return;
            _replayAsked = true;
            Log("Rendering the replay.");
            ReplaySession.Submit(new ReplayCommand(ReplayOperation.Render, Name: "whole"), result => _replayResult = result);
            return;
        }

        if (_replayResult == null)
            return;
        if (!_replayResult.Ok)
        {
            ReplayFailed($"the render did not start: {_replayResult.Code} {_replayResult.Message}");
            return;
        }

        if (_renderFolder.Length == 0 && ReplaySession.IsRendering)
            _renderFolder = NewestRenderFolder();
        if (ReplaySession.IsRendering && CdSeconds < RenderLimitSeconds)
            return;
        if (ReplaySession.IsRendering)
            ReplaySession.StopRender();
        if (ReplaySession.IsRendering || OfflineHooks.IsBusy)
            return;
        FinishRender();
        _replayAsked = false;
        SetCdPhase(CdPhase.ReplayClose);
    }

    private static string NewestRenderFolder()
    {
        try
        {
            return new DirectoryInfo(CineCamPaths.RendersFolder).EnumerateDirectories().OrderByDescending(d => d.CreationTimeUtc).FirstOrDefault()?.FullName ?? "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private static void FinishRender()
    {
        TakeReport report = _cdReport;
        string? result = ReplaySession.RenderStatus?.Result;
        report.Notes.Add("render: " + (result ?? "no result") + "; folder " + _renderFolder);
        string csv = Path.Combine(_renderFolder, "events.csv");
        if (_renderFolder.Length == 0 || !File.Exists(csv))
        {
            report.Checks.Add(new AutotestCheck("render event log", false, $"no events.csv in \"{_renderFolder}\""));
            return;
        }

        File.Copy(csv, Path.Combine(_root, "replay", "events.csv"), overwrite: true);
        List<CsvRow> rows = AutotestAnalysis.ParseCsv(File.ReadAllText(csv));
        List<string> names = AutotestCountdownPlan.Steps(rows).Select(r => r.Name).ToList();
        bool steps = names.Contains("start") && names.Contains("t0") && names.Contains("liftoff");
        report.Checks.Add(new AutotestCheck("render countdown rows", steps, string.Join(", ", AutotestCountdownPlan.Steps(rows).Select(r => Inv($"{r.Name}@{r.RealSeconds:F3}")))));
        report.Checks.Add(FrameFiles(report, "replay", (int)(AutotestCountdownPlan.MainLength * AutotestCountdownPlan.Fps)));
    }

    #endregion
}
