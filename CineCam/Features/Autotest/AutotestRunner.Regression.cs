using System.Reflection;
using Brutal.Numerics;
using CineCam.Api;
using CineCam.Core;
using CineCam.Director;
using CineCam.Director.Countdown;
using CineCam.Director.Replay;
using CineCam.Editing;
using CineCam.Features.Assembly;
using CineCam.Features.Quick;
using CineCam.Features.Replay;
using CineCam.Features.Takes;
using CineCam.Features.Ui;
using KSA;

namespace CineCam.Features.Autotest;

// The regression scenario of the self test (CINECAM_AUTOTEST_SCENARIO=regression): the stages of AutotestRegressionPlan
// in one game start. It plays the takes A and B, counts to launch times that it publishes itself, resets to a checkpoint
// and checks where the vehicle stands, plays the assembly of a saved vehicle (CINECAM_AUTOTEST_VEHICLE) with the piece
// settings of CINECAM_AUTOTEST_ASSEMBLY as a live take, runs the launch sequence of the Quick page with the camera of the
// player, and renders the replay of that sequence. CINECAM_AUTOTEST_PROBE names a static flag of another mod as
// "Namespace.Type:Member", which must be true.
internal static partial class AutotestRunner
{
    public const string ProbeVariable = "CINECAM_AUTOTEST_PROBE";

    // "off" turns the game rule Require Signal off for the whole run, so an uncrewed test vehicle without an antenna
    // keeps full control (Vehicle.ComputeAuthority) and the countdown can start its engines.
    public const string SignalRuleVariable = "CINECAM_AUTOTEST_REQUIRE_SIGNAL";

    private const double RegTakeStartSeconds = 15.0;
    private const double RegWaitSeconds = 60.0;

    private static bool _regression;
    private static bool _regSignalOff;
    private static List<string> _regStages = new();
    private static int _regIndex = -1;
    private static string _regStage = "";
    private static int _regStep;
    private static long _regFrame;
    private static double _regSeconds;
    private static TakeReport _regReport = new();
    private static readonly Queue<string> _regGrabs = new();

    private static int RegFrames => (int)(_frame - _regFrame);

    private static double RegSeconds => Now - _regSeconds;

    private static void ReadRegressionScenario()
    {
        _regression = string.Equals(Environment.GetEnvironmentVariable(ScenarioVariable)?.Trim(), AutotestRegressionPlan.Scenario, StringComparison.OrdinalIgnoreCase);
        if (!_regression)
            return;
        _regStages = AutotestRegressionPlan.ParseStages(Environment.GetEnvironmentVariable(StagesVariable));
        _regSignalOff = string.Equals(Environment.GetEnvironmentVariable(SignalRuleVariable)?.Trim(), "off", StringComparison.OrdinalIgnoreCase);
        Log($"Scenario regression with the stages {string.Join(", ", _regStages)}{(_savedVehicle.Length > 0 ? $" and the saved vehicle \"{_savedVehicle}\"" : "")}.");
    }

    // A stage that handed the game to the phases of another scenario gets it back here and goes on at its step.
    private static void ResumeRegression()
    {
        SetPhase(Phase.Regression);
        _regFrame = _frame;
        _regSeconds = Now;
    }

    private static void SetRegStep(int step)
    {
        _regStep = step;
        _regFrame = _frame;
        _regSeconds = Now;
    }

    private static void StepRegression()
    {
        WatchMemory("the stage " + _regStage);
        PollRegGrabs();
        // A loaded save brings its own rules, so the rule is set again after each load.
        if (_regSignalOff && Universe.Rules.RequireSignal)
        {
            Universe.Rules.RequireSignal = false;
            Log("The game rule Require Signal is off for this run.");
        }
        if (_regIndex < 0)
        {
            NextRegStage();
            return;
        }

        if (_regStep == 0 && !RegReady())
            return;
        switch (_regStage)
        {
            case "probe":
                RegProbe();
                break;
            case "checkpoint":
                RegCheckpoint();
                break;
            case "provider":
            case "standby":
                RegProvider();
                break;
            case "base":
                RegBase();
                break;
            case "reset":
                RegReset();
                break;
            case "spawn":
                RegSpawn();
                break;
            case "assembly":
                RegAssembly();
                break;
            case "seqabort":
                RegSeqAbort();
                break;
            case "sequence":
                RegSequence();
                break;
            case "replay":
                RegReplay();
                break;
        }
    }

    // A stage starts after a gap, when no take, reset, capture or saved recording is in the way.
    private static bool RegReady()
    {
        bool busy = TakeRunner.Current != null || TakeRunner.Reset.IsActive || OfflineHooks.IsBusy || _grabName != null
            || ReplaySession.IsRecording || ReplaySession.HasUnsavedFlight;
        return RegFrames >= GapFrames && (!busy || RegSeconds > RegWaitSeconds && TakeRunner.Current == null && !TakeRunner.Reset.IsActive);
    }

    private static void NextRegStage()
    {
        if (_regIndex >= 0)
            LogChecks(_regReport);
        _regIndex++;
        if (_regIndex >= _regStages.Count)
        {
            FinishRun();
            return;
        }

        _regStage = _regStages[_regIndex];
        _regReport = new TakeReport { Name = _regStage };
        _report.Regression.Add(_regReport);
        _regGrabs.Clear();
        Log($"Regression stage {_regStage}.");
        SetRegStep(0);
    }

    private static void RegCheck(string name, bool pass, string reason) => _regReport.Checks.Add(new AutotestCheck(name, pass, reason));

    #region Screen grabs

    private static void StartRegGrabs(string sub)
    {
        string folder = Path.Combine(_root, sub);
        Directory.CreateDirectory(folder);
        _collector = new ScreenshotCollector(CineCamPaths.ScreenshotsFolder, Path.Combine(folder, "raw"));
        _grabDest = folder;
        _grabReport = _regReport;
        _regGrabs.Clear();
    }

    private static void PollRegGrabs()
    {
        PollGrab();
        if (_grabName == null && _regGrabs.Count > 0 && ScreenGrab(_regGrabs.Peek()))
            Log($"Screenshot {_regGrabs.Dequeue()} requested.");
    }

    private static void RegGrab(string name) => _regGrabs.Enqueue(name);

    #endregion

    #region Probe of another mod

    private static void RegProbe()
    {
        if (_regStep == 0)
        {
            string probe = Environment.GetEnvironmentVariable(ProbeVariable)?.Trim() ?? "";
            int colon = probe.LastIndexOf(':');
            if (colon <= 0 || colon == probe.Length - 1)
            {
                _regReport.Notes.Add($"Left out: {ProbeVariable} names no \"Namespace.Type:Member\".");
                NextRegStage();
                return;
            }

            string typeName = probe[..colon], member = probe[(colon + 1)..];
            Type? type = AppDomain.CurrentDomain.GetAssemblies().Select(a => SafeType(a, typeName)).FirstOrDefault(t => t != null);
            object? value = null;
            string where = type == null ? "no loaded assembly has the type" : "the type has no static property or field of that name";
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                if (type?.GetProperty(member, flags) is { } property)
                {
                    value = property.GetValue(null);
                    where = $"property of {type.Assembly.GetName().Name}";
                }
                else if (type?.GetField(member, flags) is { } field)
                {
                    value = field.GetValue(null);
                    where = $"field of {type.Assembly.GetName().Name}";
                }
            }
            catch (Exception ex) when (ex is TargetInvocationException or MemberAccessException or InvalidOperationException)
            {
                where = "the read threw: " + (ex.InnerException ?? ex).Message;
            }

            RegCheck("probe is true", value is true, $"{probe}: {where}, value {value ?? "none"}");
            SetRegStep(1);
            return;
        }

        // A mod that only looked for the API must not publish a launch time while nothing is armed.
        if (RegFrames < 120)
            return;
        RegCheck("no launch time without an armed launch", CineCamEvents.PlannedLaunchSource.Length == 0,
            $"published by \"{CineCamEvents.PlannedLaunchSource}\" at {CineCamEvents.PlannedLaunchGameSeconds}");
        NextRegStage();
    }

    private static Type? SafeType(System.Reflection.Assembly assembly, string name)
    {
        try
        {
            return assembly.GetType(name, throwOnError: false);
        }
        catch (Exception ex) when (ex is TypeLoadException or FileLoadException or BadImageFormatException or FileNotFoundException)
        {
            return null;
        }
    }

    #endregion

    #region Checkpoint and reset

    private static double3? _ckpCcf;
    private static double _ckpGame;
    private static double3? _resetCcf;
    private static string _resetWhere = "";

    // The take that the reset loads the checkpoint for: the main countdown take with the engine start, in the minimal style.
    private static CountdownTestTake ResetTake() =>
        AutotestCountdownPlan.Take("main", _root) with { FromCheckpoint = true, Style = "minimal" };

    private static double3? PositionCcf(Vehicle vehicle) =>
        vehicle.Parent is Celestial body ? vehicle.GetPositionCci().Transform(body.GetCci2Ccf()) : null;

    private static string LatLonText(double3 ccf)
    {
        WorldPoint.LatLon(new V3(ccf.X, ccf.Y, ccf.Z), out double lat, out double lon);
        return Inv($"latitude {lat:F5}, longitude {lon:F5}");
    }

    private static void RegCheckpoint()
    {
        Vehicle? vehicle = Controlled();
        if (_regStep == 0)
        {
            if (vehicle == null)
            {
                Fail("the controlled vehicle is gone before the checkpoint");
                return;
            }

            WriteStageFile(ResetTake(), vehicle, "checkpoint");
            _ckpCcf = PositionCcf(vehicle);
            _ckpGame = Universe.GetElapsedSeconds();
            TakeRunner.RequestCheckpoint(ResetTake().Name);
            Log(Inv($"Checkpoint asked for at game time {_ckpGame:F2} s, {(_ckpCcf is { } at ? LatLonText(at) : "no position")}."));
            SetRegStep(1);
            return;
        }

        string file = Path.Combine(GameSaves.SaveFolderPath, AutotestCountdownPlan.Checkpoint, "universe.xml");
        bool saved = File.Exists(file) && File.GetLastWriteTimeUtc(file) > DateTime.UtcNow.AddMinutes(-2);
        if (!saved && RegSeconds < 20.0 || RegFrames < 30)
            return;
        _checkpointSaved = saved;
        RegCheck("checkpoint saved", saved, file);
        NextRegStage();
    }

    private static void RegReset()
    {
        if (_regStep == 0)
        {
            if (!_checkpointSaved || _ckpCcf == null)
            {
                RegCheck("checkpoint", false, "the stage needs the checkpoint of the stage checkpoint");
                NextRegStage();
                return;
            }

            double since = Universe.GetElapsedSeconds() - _ckpGame;
            if (since < AutotestRegressionPlan.ResetMinGameSeconds)
            {
                if (RegFrames % 300 == 1)
                    Log(Inv($"The reset waits for {AutotestRegressionPlan.ResetMinGameSeconds:F0} s of game time after the save ({since:F1} s so far)."));
                return;
            }

            Vehicle? vehicle = Controlled();
            if (vehicle == null)
            {
                Fail("the controlled vehicle is gone before the reset");
                return;
            }

            RegCheck("game time between save and load", true, Inv($"{since:F1} s (at least {AutotestRegressionPlan.ResetMinGameSeconds:F0})"));
            _resetCcf = null;
            _cdStage = "main";
            _cdReport = _regReport;
            _flown = true;
            SetRegStep(1);
            SetPhase(Phase.Countdown);
            StartStage(vehicle);
            return;
        }

        // Back from the countdown stage, which added the checks of the main take.
        if (_resetCcf is { } after && _ckpCcf is { } before)
        {
            double shift = (after - before).Length();
            RegCheck("vehicle at the place of the save", shift <= AutotestRegressionPlan.ResetMaxShiftMeters,
                Inv($"{shift:F1} m from the place of the save (at most {AutotestRegressionPlan.ResetMaxShiftMeters:F0}); saved at {LatLonText(before)}, after the reset {_resetWhere}"));
        }
        else
        {
            RegCheck("vehicle at the place of the save", false, "the test did not see the vehicle 2 s into the take after the reset");
        }

        NextRegStage();
    }

    // Two seconds into the take after the reset, the vehicle still stands on the pad, and the planet turned on with the game time.
    private static void WatchReset()
    {
        if (_regStage != "reset" || _resetCcf != null || TakeRunner.Current is not { } take || take.Seconds < 2.0 || take.Seconds > 10.0)
            return;
        Vehicle vehicle = take.Vehicle.Vehicle;
        if (vehicle.IsDisposed || PositionCcf(vehicle) is not { } ccf)
            return;
        _resetCcf = ccf;
        _resetWhere = Inv($"{LatLonText(ccf)}, contact {vehicle.Situation.HasAnyContact()}, take time {take.Seconds:F2} s");
        Log("After the reset: " + _resetWhere);
    }

    #endregion

    #region Launch time of a flight computer

    private static double _published;
    private static bool _moved;
    private static double? _waitingSince;
    private static string _statusSeen = "";

    private static void RegProvider()
    {
        bool standby = _regStage == "standby";
        switch (_regStep)
        {
            case 0:
            {
                Vehicle? vehicle = Controlled();
                if (vehicle == null)
                {
                    Fail("the controlled vehicle is gone before the provider take");
                    return;
                }

                CountdownTestTake take = AutotestRegressionPlan.ProviderTake(standby ? "regStandby" : "regProvider");
                WriteStageFile(take, vehicle, _regStage);
                StartRegGrabs(_regStage);
                _samples.Clear();
                _lastLogged = null;
                _sawTake = false;
                _takeFolder = "";
                _firstThrust = null;
                _moved = false;
                _waitingSince = null;
                _statusSeen = "";
                _published = Universe.GetElapsedSeconds() + (standby ? AutotestRegressionPlan.StandbyLead : AutotestRegressionPlan.ProviderLead);
                CineCamEvents.PublishPlannedLaunch(AutotestRegressionPlan.ProviderSource, _published);
                Log(Inv($"Published the launch time {_published:F3} s."));
                TakeRunner.RequestStart(take.Name);
                SetRegStep(1);
                return;
            }
            case 1:
            {
                ActiveTake? take = Observe();
                if (take == null)
                {
                    if (_sawTake)
                    {
                        SetRegStep(2);
                    }
                    else if (RegSeconds > RegTakeStartSeconds)
                    {
                        RegCheck("take started", false, "the provider take did not start, see the game log");
                        CineCamEvents.ClearPlannedLaunch(AutotestRegressionPlan.ProviderSource);
                        NextRegStage();
                    }

                    return;
                }

                double t = take.Seconds;
                if (!take.Vehicle.Vehicle.IsDisposed && take.Vehicle.Vehicle.ComputeLiveThrust() > 0f)
                    _firstThrust ??= t;
                if (standby)
                    StepStandby(t);
                else
                    StepPublished(t);
                if (t > 40.0)
                    TakeRunner.RequestStop();
                return;
            }
            default:
            {
                if (RegFrames < EndFrames || !GrabIdle())
                    return;
                CineCamEvents.ClearPlannedLaunch(AutotestRegressionPlan.ProviderSource);
                IReadOnlyList<CsvRow> rows = CollectCsv(_regReport, _regStage);
                if (standby)
                {
                    _regReport.Checks.Add(AutotestRegressionPlan.HasSteps(rows, "start", "retime", "standby"));
                    _regReport.Checks.Add(AutotestRegressionPlan.LacksSteps(rows, "t0", "ignite"));
                    RegCheck("status standby", _statusSeen == "standby", $"status 1.5 s after the clear: \"{_statusSeen}\"");
                }
                else
                {
                    _regReport.Checks.Add(AutotestRegressionPlan.HasSteps(rows, "start", "retime", "t0"));
                    int retimes = AutotestRegressionPlan.StepCount(rows, "retime");
                    RegCheck("retime on the move", retimes >= 2, $"{retimes} retime steps (one at the start, one for the move)");
                    _regReport.Checks.Add(AutotestRegressionPlan.StepAtGameTime(rows, "t0", _published, 0.1));
                    _regReport.Checks.Add(AutotestRegressionPlan.LacksSteps(rows, "ignite"));
                    RegCheck("status waiting after T-0", _statusSeen == "waiting", $"status after T-0: \"{_statusSeen}\"");
                }

                _regReport.Checks.Add(AutotestCountdownPlan.NoThrust(_firstThrust));
                NextRegStage();
                return;
            }
        }
    }

    // The test moves the launch time once, as a flight computer does when its window moves, and stops the take soon after
    // T-0, because no flight computer launches the vehicle.
    private static void StepPublished(double t)
    {
        if (!_moved && t >= AutotestRegressionPlan.ProviderMoveAt)
        {
            _moved = true;
            _published += AutotestRegressionPlan.ProviderMove;
            CineCamEvents.PublishPlannedLaunch(AutotestRegressionPlan.ProviderSource, _published);
            Log(Inv($"Moved the launch time to {_published:F3} s."));
            RegGrab("provider-count");
        }

        if (CineCamEvents.CountdownStatus == "waiting")
        {
            _waitingSince ??= t;
            _statusSeen = "waiting";
            if (t - _waitingSince > 1.5)
                TakeRunner.RequestStop();
        }
    }

    private static void StepStandby(double t)
    {
        if (!_moved && t >= AutotestRegressionPlan.StandbyClearAt)
        {
            _moved = true;
            _waitingSince = t;
            CineCamEvents.ClearPlannedLaunch(AutotestRegressionPlan.ProviderSource);
            Log("Cleared the launch time long before T-0.");
        }

        if (_waitingSince is double cleared && _statusSeen.Length == 0 && t >= cleared + 1.5)
        {
            _statusSeen = CineCamEvents.CountdownStatus;
            RegGrab("standby");
        }

        if (_waitingSince is double at && t >= at + 3.0)
            TakeRunner.RequestStop();
    }

    #endregion

    #region Base takes and the saved vehicle

    private static void RegBase()
    {
        if (_regStep == 0)
        {
            _regReport.Notes.Add("The checks are in takeA and takeB.");
            SetRegStep(1);
            SetPhase(Phase.StartA);
            return;
        }

        NextRegStage();
    }

    private static void RegSpawn()
    {
        if (_regStep == 0)
        {
            if (_savedVehicle.Length == 0)
            {
                _regReport.Notes.Add($"Left out: {VehicleVariable} names no saved vehicle, so the next stages use the vehicle of the game.");
                NextRegStage();
                return;
            }

            _destroySent = false;
            _spawnSent = false;
            SetRegStep(1);
            SetPhase(Phase.AsmDestroy);
            return;
        }

        Vehicle? vehicle = Controlled();
        RegCheck("saved vehicle on the pad", vehicle != null && string.Equals(vehicle.Id, _savedVehicle, StringComparison.OrdinalIgnoreCase) && vehicle.Situation.HasAnyContact(),
            vehicle == null ? "no controlled vehicle" : $"{vehicle.Id}, contact {vehicle.Situation.HasAnyContact()}");
        NextRegStage();
    }

    #endregion

    #region Live assembly

    private static int _buildFrames;
    private static double _buildMaxMs;
    private static int _postBuild;
    private static bool _wasActive;
    private static int _postEnd;
    private static double _endMaxMs;
    private static readonly List<double> _stageMs = new();
    private static int _craneFrames;
    private static int _nextPlanGrab;
    private static bool _craneGrabbed;
    private static double _craneAt = -1.0;
    private static int _afterGrabFrames;
    private static readonly double[] PlanGrabShares = { 0.03, 0.15, 0.3, 0.45, 0.6, 0.75, 0.9 };

    private static void ResetAssemblyWatch()
    {
        _buildFrames = 0;
        _buildMaxMs = 0.0;
        _postBuild = 0;
        _wasActive = false;
        _postEnd = 0;
        _endMaxMs = 0.0;
        _stageMs.Clear();
        _craneFrames = 0;
        _nextPlanGrab = 0;
        _craneGrabbed = false;
        _craneAt = -1.0;
        _afterGrabFrames = -1;
    }

    private static void RegAssembly()
    {
        if (_regStep == 0)
        {
            _assemblyLive = true;
            _exportedPlan = null;
            _assemblyParts = _assemblyFrames = _hiddenFrames = _maxVisible = _afterFrames = _shownAfter = 0;
            _maxPlanTime = -1.0;
            _copyDifference = "";
            _settingsDifference = "";
            ResetAssemblyWatch();
            StartRegGrabs("assembly-live");
            SetRegStep(1);
            SetPhase(Phase.AsmExport);
            return;
        }

        _assemblyLive = false;
        NextRegStage();
    }

    // The frame times around the build of the copy and the end of the assembly, the frames with the crane, and the grabs at
    // shares of the plan, at the crane and after the end.
    private static void WatchAssemblyFrame(string grabPrefix)
    {
        _stageMs.Add(_frameMs);
        bool active = AssemblyLive.IsActive;
        if (active && AssemblyLive.Show == null)
        {
            _buildFrames++;
            _buildMaxMs = Math.Max(_buildMaxMs, _frameMs);
            _postBuild = 5;
            if (_frameMs > 34.0)
                Log(Inv($"Frame of {_frameMs:F1} ms while the copy is built."));
        }
        else if (_postBuild > 0)
        {
            _postBuild--;
            _buildMaxMs = Math.Max(_buildMaxMs, _frameMs);
            if (_frameMs > 34.0)
                Log(Inv($"Frame of {_frameMs:F1} ms just after the copy was built."));
        }

        if (_wasActive && !active)
        {
            _postEnd = 6;
            _afterGrabFrames = 0;
        }

        if (_postEnd > 0)
        {
            _postEnd--;
            _endMaxMs = Math.Max(_endMaxMs, _frameMs);
            if (_frameMs > 34.0)
                Log(Inv($"Frame of {_frameMs:F1} ms at the end of the assembly."));
        }

        _wasActive = active;
        if (_afterGrabFrames >= 0 && ++_afterGrabFrames == 60)
            RegGrab(grabPrefix + "-after");

        if (AssemblyLive.Show is not { } show || AssemblyLive.PlanTime < 0.0)
            return;
        double planTime = AssemblyLive.PlanTime;
        if (show.Crane.At(planTime) != null)
        {
            _craneFrames++;
            if (!_craneGrabbed)
            {
                _craneGrabbed = true;
                _craneAt = planTime;
                RegGrab(Inv($"{grabPrefix}-crane-{planTime:00.0}"));
            }
            else if (_craneAt >= 0.0 && planTime >= _craneAt + 1.5)
            {
                _craneAt = -1.0;
                RegGrab(Inv($"{grabPrefix}-crane-{planTime:00.0}"));
            }
        }

        if (_nextPlanGrab < PlanGrabShares.Length && planTime >= PlanGrabShares[_nextPlanGrab] * show.Duration)
        {
            RegGrab(Inv($"{grabPrefix}-{PlanGrabShares[_nextPlanGrab] * 100.0:00}pct"));
            _nextPlanGrab++;
        }
    }

    private static void LiveAssemblyFrame()
    {
        WatchMemory("the assembly");
        PollRegGrabs();
        WatchAssemblyFrame("assembly");
    }

    private static void AddAssemblyWatchChecks(TakeReport report)
    {
        report.Checks.Add(AutotestRegressionPlan.NoHitch(_buildFrames, _buildMaxMs, _endMaxMs, AutotestRegressionPlan.Median(_stageMs)));
        report.Checks.Add(new AutotestCheck("crane drawn", _craneFrames > 0, $"the crane hung a piece in {_craneFrames} frames (look at the crane pictures)"));
        report.Notes.Add(Inv($"frames {_stageMs.Count}, longest {(_stageMs.Count > 0 ? _stageMs.Max() : 0.0):F1} ms, median {AutotestRegressionPlan.Median(_stageMs):F1} ms"));
    }

    private static void LiveAssemblyChecks(TakeReport report)
    {
        AddAssemblyWatchChecks(report);
        int saved = report.Screenshots.Count(s => s.Saved);
        report.Checks.Add(new AutotestCheck("screen grabs", saved >= PlanGrabShares.Length, $"{saved} pictures saved"));
    }

    #endregion

    #region Launch sequence of the Quick page

    private static double _seqT0;
    private static string? _seqEngines;
    private static int _seqEnginesLit;
    private static double _seqCountAt;
    private static double? _freeAt;
    private static bool _freeOn;
    private static string _freeMode = "";
    private static double _freeTakeSeconds;
    private static double? _backAt;
    private static bool? _backOff;
    private static int _seqParts;
    private static int _seqMaxVisible;
    private static int _seqAsmFrames;
    private static int _seqHidden;
    private static double[] _seqGrabTimes = Array.Empty<double>();
    private static int _seqGrabIndex;
    private static double? _thrustGame;

    // Steps 0 and 1 of both sequence stages: the throttle goes to full, so the count can start the engines.
    private static bool RegThrottle(Vehicle? vehicle)
    {
        if (vehicle == null)
        {
            Fail("the controlled vehicle is gone before the launch sequence");
            return false;
        }

        if (_regStep == 0)
        {
            Log(Inv($"Throttle up from {vehicle.GetManualThrottle():F2}."));
            SendInput(vehicle, InputAction.MainEngineThrottleUp, Brutal.GlfwApi.GlfwKeyAction.Press);
            SetRegStep(1);
            return false;
        }

        float throttle = vehicle.GetManualThrottle();
        if (throttle < 0.99f && RegSeconds < 10.0)
            return false;
        SendInput(vehicle, InputAction.MainEngineThrottleUp, Brutal.GlfwApi.GlfwKeyAction.Release);
        RegCheck("throttle up", throttle >= 0.99f, Inv($"manual throttle {throttle:F2}"));
        return true;
    }

    private static void RegSequence()
    {
        Vehicle? vehicle = Controlled();
        switch (_regStep)
        {
            case 0:
            case 1:
                if (RegThrottle(vehicle))
                    StartSequence(vehicle!);
                return;
            case 2:
                RunSequence();
                return;
            default:
                if (RegFrames < EndFrames || !GrabIdle() || _regGrabs.Count > 0)
                    return;
                FinishSequence();
                NextRegStage();
                return;
        }
    }

    // The button of the Quick page calls QuickSequence.Start, as this does, with the parts of the sequence set short.
    private static void StartSequence(Vehicle vehicle)
    {
        LaunchSequenceOptions o = QuickSequence.Options;
        o.Assembly = true;
        o.AssemblyLength = AutotestRegressionPlan.SequenceAssembly;
        o.Hold = AutotestRegressionPlan.SequenceHold;
        o.Countdown = true;
        o.LaunchCameras = true;
        o.AfterLiftoff = AutotestRegressionPlan.SequenceAfterLiftoff;
        o.HideUi = true;
        _seqCountAt = o.AssemblyLength + o.Hold;
        _seqT0 = _seqCountAt + CineCamSettings.QuickCountdownLength;
        _seqEngines = null;
        _seqEnginesLit = 0;
        _regReport.Notes.Add(Inv($"countdown {CineCamSettings.QuickCountdownLength} s, engine start at T-0 {CineCamSettings.QuickCountdownIgnite}, style {CineCamSettings.QuickCountdownStyle}; expected T-0 at {_seqT0:F1} s of the take"));
        RegCheck("engine start at T-0 is on", CineCamSettings.QuickCountdownIgnite, "the Quick countdown setting of the run");
        var reader = new VehicleReader(vehicle);
        reader.RefreshExtent(0.0);
        _height = reader.Height;
        StartRegGrabs("sequence");
        ResetAssemblyWatch();
        _samples.Clear();
        _lastLogged = null;
        _sawTake = false;
        _takeFolder = "";
        _firstThrust = null;
        _lastNoThrust = 0.0;
        _freeAt = null;
        _backAt = null;
        _backOff = null;
        _freeOn = false;
        _freeMode = "";
        _seqParts = _seqMaxVisible = _seqAsmFrames = _seqHidden = 0;
        _seqGrabTimes = new[] { 5.0, 12.0, 18.0, _seqCountAt + 0.5, _seqT0 - 1.0, _seqT0 + 1.0, _seqT0 + 4.0, _seqT0 + 9.0 };
        _seqGrabIndex = 0;
        _before = Snapshot();
        _thrustGame = null;
        _preSite = SiteFrame.FromVehicle(vehicle, null, out _);
        _preSite?.Refresh();
        _preCamera = _preSite != null ? CameraRig.CurrentPose(_preSite).Position : null;
        _firstCamera.Clear();
        _framesAfterCopy = 0;
        QuickSequence.Start();
        Log($"Launch sequence asked for. Status: \"{QuickSequence.Status}\"");
        SetRegStep(2);
    }

    private static void RunSequence()
    {
        WatchMemory("the launch sequence");
        ActiveTake? take = Observe();
        if (take == null)
        {
            if (_sawTake)
            {
                Log("The launch sequence ended.");
                SetRegStep(3);
            }
            else if (RegSeconds > RegTakeStartSeconds)
            {
                RegCheck("sequence started", false, $"the launch sequence did not start: \"{QuickSequence.Status}\"");
                NextRegStage();
            }

            return;
        }

        Vehicle vehicle = take.Vehicle.Vehicle;
        if (vehicle.IsDisposed)
            return;
        double t = take.Seconds;
        // The camera is sampled until three frames after the assembly copy is ready, because the take holds the view from
        // before it until then, and the build can take several frames.
        if (_preSite != null && _firstCamera.Count < 120 && _framesAfterCopy < 3)
        {
            _preSite.Refresh();
            _firstCamera.Add(CameraRig.CurrentPose(_preSite).Position);
            if (AssemblyLive.Show != null)
                _framesAfterCopy++;
            Log(Inv($"Camera in frame {_firstCamera.Count} of the take at {t:F3} s: {_firstCamera[^1]}, copy built: {AssemblyLive.Show != null}"));
            if (_firstCamera.Count == 1)
                RegGrab("sequence-first-frames");
        }

        if (Math.Abs(t - _seqT0) < 1.0 && _frameMs > 50.0)
            Log(Inv($"Frame of {_frameMs:F1} ms at take time {t:F3} s, near T-0."));
        WatchAssemblyFrame("sequence-assembly");
        if (AssemblyLive.Show is { } show && AssemblyLive.PlanTime >= 0.0)
        {
            _seqAsmFrames++;
            _seqParts = show.Input.Parts.Count;
            _seqMaxVisible = Math.Max(_seqMaxVisible, show.VisibleCount(AssemblyLive.PlanTime));
            if (AssemblyLive.Hides(vehicle))
                _seqHidden++;
        }

        if (vehicle.ComputeLiveThrust() > 0f)
        {
            _firstThrust ??= t;
            _thrustGame ??= Universe.GetElapsedSeconds();
        }
        else if (_firstThrust == null)
        {
            _lastNoThrust = t;
        }

        if (_seqEngines == null && t >= _seqT0 + 2.0)
            _seqEngines = EnginesLit(vehicle, out _seqEnginesLit);

        if (_seqGrabIndex < _seqGrabTimes.Length && t >= _seqGrabTimes[_seqGrabIndex])
        {
            RegGrab(Inv($"sequence-{_seqGrabTimes[_seqGrabIndex]:00.0}s"));
            _seqGrabIndex++;
        }

        // The player takes the camera during the count and gives it back before the ground camera starts.
        if (_freeAt == null && t >= _seqCountAt + 1.5)
        {
            _freeAt = t;
            RunCommand("cinecam_camera free");
        }
        else if (_freeAt is double free && _freeMode.Length == 0 && t >= free + 1.0)
        {
            _freeOn = TakeRunner.FreeCameraOn;
            _freeMode = Program.MainViewport.Mode.ToString();
            _freeTakeSeconds = t;
            RegGrab("sequence-my-camera");
        }
        else if (_freeMode.Length > 0 && _backAt == null && t >= _freeAt + 3.0)
        {
            _backAt = t;
            RunCommand("cinecam_camera take");
        }
        else if (_backAt is double back && _backOff == null && t >= back + 0.5)
        {
            _backOff = !TakeRunner.FreeCameraOn;
        }

        if (t > _seqT0 + 60.0)
        {
            Log("The launch sequence reached the time limit of the test, so it is stopped.");
            TakeRunner.RequestStop();
        }
    }

    // The engine controllers with a rocket at a throttle above 0, by part, as "MainEngine 4 of 4, UpperEngine 0 of 1".
    private static string EnginesLit(Vehicle vehicle, out int lit)
    {
        lit = 0;
        PartTree parts = vehicle.Parts;
        if (!ModuleStateful<Rocket, RocketState, EmptyStruct, EmptyStruct>.TryGetFrom(parts.States, out var states) || states == null)
            return "no rocket";
        var byPart = new SortedDictionary<string, (int Lit, int All)>(StringComparer.Ordinal);
        Span<EngineController> engines = parts.Modules.Get<EngineController>();
        for (int i = 0; i < engines.Length; i++)
        {
            bool on = false;
            foreach (Rocket rocket in engines[i].Rockets)
                on |= states.GetState(rocket).Throttle > 0f;
            string name = engines[i].Parent.Template?.Id ?? "?";
            (int litCount, int all) = byPart.GetValueOrDefault(name);
            byPart[name] = (litCount + (on ? 1 : 0), all + 1);
            if (on)
                lit++;
        }

        return string.Join(", ", byPart.Select(p => $"{p.Key} {p.Value.Lit} of {p.Value.All}"));
    }

    private static void FinishSequence()
    {
        TakeReport report = _regReport;
        report.Checks.Add(new AutotestCheck("engines burn 2 s after T-0", _seqEnginesLit > 0, _seqEngines ?? "not read"));
        IReadOnlyList<CsvRow> rows = CollectCsv(report, "sequence");
        report.Checks.Add(new AutotestCheck("take ended normally", report.EndReason == "the last shot is done", $"end reason: {report.EndReason}"));
        CsvRow? start = rows.FirstOrDefault(r => r.Kind == "assembly" && r.Name == "start");
        CsvRow? end = rows.FirstOrDefault(r => r.Kind == "assembly" && r.Name == "end");
        int pieces = rows.Count(r => r.Kind == "assembly" && r.Name == "piece");
        bool timed = start != null && Math.Abs(start.RealSeconds) < 0.2 && end != null && Math.Abs(end.RealSeconds - AutotestRegressionPlan.SequenceAssembly) < 0.3;
        report.Checks.Add(new AutotestCheck("assembly rows", timed && pieces > 0,
            Inv($"start at {start?.RealSeconds ?? double.NaN:F2} s, {pieces} piece rows, end at {end?.RealSeconds ?? double.NaN:F2} s")));
        report.Checks.Add(new AutotestCheck("all parts drawn", _seqParts > 0 && _seqMaxVisible == _seqParts, $"at most {_seqMaxVisible} of {_seqParts} parts in {_seqAsmFrames} frames"));
        report.Checks.Add(new AutotestCheck("vehicle hidden while the copy plays", _seqAsmFrames > 0 && _seqHidden == _seqAsmFrames, $"hidden in {_seqHidden} of {_seqAsmFrames} frames"));
        AddAssemblyWatchChecks(report);
        report.Checks.Add(AutotestCountdownPlan.StepsInOrder(rows, "start", "ignite", "t0", "ignition", "liftoff"));
        report.Checks.Add(AutotestCountdownPlan.StepAt(rows, "start", _seqCountAt, 0.1));
        report.Checks.Add(AutotestCountdownPlan.StepAt(rows, "t0", _seqT0, 0.1));
        // The engines of a saved vehicle can need some frames more from the keys to the first thrust than those of the
        // stock rocket, as in the demo scenario. The first ignition of an engine type in a game can hold one frame for
        // long, so the take time of the thrust is a note and the game time is the check.
        report.Notes.Add(AutotestCountdownPlan.ThrustAtT0(AutotestCountdownPlan.StepTime(rows, "t0"), _firstThrust, _lastNoThrust, 0.1).Reason);
        CsvRow? t0Row = AutotestCountdownPlan.Steps(rows).FirstOrDefault(r => r.Name == "t0");
        double? thrustDelay = t0Row != null && _thrustGame is double g ? g - t0Row.GameSeconds : null;
        report.Checks.Add(new AutotestCheck("thrust at T-0 in game time", thrustDelay is double d && Math.Abs(d) <= 0.1,
            thrustDelay is double delay ? Inv($"first thrust {delay:F3} s of game time after T-0 (at most 0.100)") : "no T-0 or no thrust"));
        int markers = rows.Count(r => r.Kind == "marker" && r.Name == "camera");
        report.Checks.Add(new AutotestCheck("my camera", _freeOn && _freeMode == "Free" && _backOff == true && markers == 2,
            Inv($"free on {_freeOn} in mode {_freeMode} at take time {_freeTakeSeconds:F2} s, back to the shots {_backOff?.ToString() ?? "not asked"}, {markers} camera rows")));
        bool back = !AssemblyLive.IsActive && Controlled() is { } vehicle && !AssemblyLive.Hides(vehicle);
        report.Checks.Add(new AutotestCheck("copy freed", back, $"assembly active: {AssemblyLive.IsActive}"));
        report.Checks.Add(AutotestRegressionPlan.OpeningShot(_preCamera, _firstCamera));
        report.Checks.Add(AutotestAnalysis.Restored(_before, Snapshot()));
        report.Samples = _samples.Count;
    }

    #endregion

    #region Aborted launch sequence

    private static SiteFrame? _preSite;
    private static V3? _preCamera;
    private static readonly List<V3> _firstCamera = new();
    private static int _framesAfterCopy;
    private static double? _abortAskedAt;

    // A launch sequence without the assembly whose count the player aborts, as the countdown key of the Quick page does.
    private static void RegSeqAbort()
    {
        Vehicle? vehicle = Controlled();
        switch (_regStep)
        {
            case 0:
            case 1:
            {
                if (!RegThrottle(vehicle))
                    return;
                LaunchSequenceOptions o = QuickSequence.Options;
                o.Assembly = false;
                o.Hold = AutotestRegressionPlan.SequenceHold;
                o.Countdown = true;
                o.LaunchCameras = true;
                o.AfterLiftoff = AutotestRegressionPlan.SequenceAfterLiftoff;
                o.HideUi = true;
                // Without the assembly the count starts after the opening shot of at least 2 s.
                _seqCountAt = Math.Max(o.Hold, 2.0);
                StartRegGrabs("seqabort");
                _samples.Clear();
                _lastLogged = null;
                _sawTake = false;
                _takeFolder = "";
                _firstThrust = null;
                _abortAskedAt = null;
                _before = Snapshot();
                QuickSequence.Start();
                Log($"Launch sequence without the assembly asked for. Status: \"{QuickSequence.Status}\"");
                SetRegStep(2);
                return;
            }
            case 2:
            {
                ActiveTake? take = Observe();
                if (take == null)
                {
                    if (_sawTake)
                    {
                        SetRegStep(3);
                    }
                    else if (RegSeconds > RegTakeStartSeconds)
                    {
                        RegCheck("sequence started", false, $"the launch sequence did not start: \"{QuickSequence.Status}\"");
                        NextRegStage();
                    }

                    return;
                }

                double t = take.Seconds;
                if (!take.Vehicle.Vehicle.IsDisposed && take.Vehicle.Vehicle.ComputeLiveThrust() > 0f)
                    _firstThrust ??= t;
                if (_abortAskedAt == null && t >= _seqCountAt + AutotestRegressionPlan.SequenceAbortAfter)
                {
                    _abortAskedAt = t;
                    TakeRunner.RequestCountdown(CountdownRequest.Abort);
                    Log(Inv($"Countdown abort asked for at take time {t:F2} s."));
                    RegGrab("seqabort-abort");
                }

                if (t > 40.0)
                {
                    Log("The aborted launch sequence still runs at the time limit of the test, so it is stopped.");
                    TakeRunner.RequestStop();
                }

                return;
            }
            default:
            {
                if (RegFrames < EndFrames || !GrabIdle() || _regGrabs.Count > 0)
                    return;
                TakeReport report = _regReport;
                IReadOnlyList<CsvRow> rows = CollectCsv(report, "seqabort");
                report.Checks.Add(AutotestCountdownPlan.StepsInOrder(rows, "start", "abort"));
                report.Checks.Add(AutotestRegressionPlan.EndsAfterAbort(rows, report.EndReason, report.TakeSeconds, CountdownMachine.AbortShowSeconds));
                report.Checks.Add(AutotestCountdownPlan.NoThrust(_firstThrust));
                report.Checks.Add(new AutotestCheck("Quick page status", QuickSequence.Status.Contains("abort", StringComparison.OrdinalIgnoreCase), $"\"{QuickSequence.Status}\""));
                report.Checks.Add(AutotestAnalysis.Restored(_before, Snapshot()));
                NextRegStage();
                return;
            }
        }
    }

    #endregion

    #region Replay of the launch sequence

    private static ReplayResult? _regReplayResult;
    private static string _regRenderFolder = "";
    private static bool _regAsked;

    private static void RegReplay()
    {
        switch (_regStep)
        {
            case 0:
                OpenSequenceReplay();
                return;
            case 1:
                if (_regReplayResult == null)
                {
                    if (RegSeconds > 60.0)
                    {
                        RegCheck("replay opened", false, "the open gave no answer in 60 s");
                        SetRegStep(3);
                    }

                    return;
                }

                if (!_regReplayResult.Ok)
                {
                    RegCheck("replay opened", false, $"{_regReplayResult.Code} {_regReplayResult.Message}");
                    SetRegStep(3);
                    return;
                }

                if (RegFrames < 90)
                    return;
                RegCheck("replay opened", true, _regReplayResult.Message);
                _regReport.Notes.Add(Inv($"replay take {ReplaySession.TakeName}, take length {ReplaySession.Duration:F2} s, recording {ReplaySession.RecordingDuration:F2} s, problem \"{ReplaySession.TakeProblem}\""));
                _regReplayResult = null;
                _regRenderFolder = "";
                _regAsked = false;
                SetRegStep(2);
                return;
            case 2:
                RegRender();
                return;
            default:
                if (!_regAsked)
                {
                    _regAsked = true;
                    ReplaySession.Close();
                }

                if (ReplaySession.Scene != null && RegSeconds < 30.0)
                    return;
                NextRegStage();
                return;
        }
    }

    // The take of the last sequence goes to the editor, as COPY TO EDITOR does, in a file that renders few pictures.
    private static void OpenSequenceReplay()
    {
        Take? ran = QuickSequence.LastTake;
        if (ran == null)
        {
            RegCheck("sequence take", false, "no launch sequence ran in this game");
            NextRegStage();
            return;
        }

        string? recording = ReplaySession.ListFiles()
            .Where(p => Path.GetFileNameWithoutExtension(p).Contains(" " + ran.Name + " ", StringComparison.Ordinal))
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        if (recording == null)
        {
            RegCheck("recording", false, "no recording of the launch sequence in the replay library");
            NextRegStage();
            return;
        }

        string folder = Path.Combine(_root, "replay");
        Directory.CreateDirectory(folder);
        ShotFile file = LaunchSequence.File(ShotEdit.Clone(ran, ran.Name), hideUi: true);
        file.Fps = AutotestRegressionPlan.RenderFps;
        file.Capture = new CaptureOptions { Mode = CaptureMode.Offline, Fps = AutotestRegressionPlan.RenderFps, Folder = folder.Replace('\\', '/') };
        string path = Path.Combine(folder, "shots.json");
        File.WriteAllText(path, ShotFileJson.Write(file));
        ShotFileStore.PathOverride = path;
        if (!CineCamWindow.EditorSession.Load(path) || !CineCamWindow.EditorSession.SelectTakeByName(ran.Name))
        {
            RegCheck("replay take", false, "the editor could not load the shot file: " + CineCamWindow.EditorSession.Message);
            NextRegStage();
            return;
        }

        string id = Path.GetFileNameWithoutExtension(recording);
        _regReport.Notes.Add("recording " + recording);
        _regReplayResult = null;
        Log($"Opening the replay {id}.");
        ReplaySession.Submit(new ReplayCommand(ReplayOperation.Open, Id: id, Enabled: true), result => _regReplayResult = result);
        SetRegStep(1);
    }

    private static void RegRender()
    {
        if (!_regAsked)
        {
            if (RegFrames < 30)
                return;
            _regAsked = true;
            Log("Rendering the replay of the launch sequence.");
            ReplaySession.Submit(new ReplayCommand(ReplayOperation.Render, Name: "whole"), result => _regReplayResult = result);
            return;
        }

        if (_regReplayResult == null)
            return;
        if (!_regReplayResult.Ok)
        {
            RegCheck("render started", false, $"{_regReplayResult.Code} {_regReplayResult.Message}");
            _regAsked = false;
            SetRegStep(3);
            return;
        }

        WatchMemory("the render");
        if (_regRenderFolder.Length == 0 && ReplaySession.IsRendering)
            _regRenderFolder = NewestRenderFolder();
        if (ReplaySession.IsRendering && RegSeconds < RenderLimitSeconds)
            return;
        if (ReplaySession.IsRendering)
            ReplaySession.StopRender();
        if (ReplaySession.IsRendering || OfflineHooks.IsBusy)
            return;
        FinishSequenceRender();
        _regAsked = false;
        SetRegStep(3);
    }

    private static void FinishSequenceRender()
    {
        TakeReport report = _regReport;
        report.Notes.Add("render: " + (ReplaySession.RenderStatus?.Result ?? "no result") + "; folder " + _regRenderFolder);
        string csv = Path.Combine(_regRenderFolder, "events.csv");
        if (_regRenderFolder.Length == 0 || !File.Exists(csv))
        {
            report.Checks.Add(new AutotestCheck("render event log", false, $"no events.csv in \"{_regRenderFolder}\""));
            return;
        }

        File.Copy(csv, Path.Combine(_root, "replay", "events.csv"), overwrite: true);
        List<CsvRow> rows = AutotestAnalysis.ParseCsv(File.ReadAllText(csv));
        int pieces = rows.Count(r => r.Kind == "assembly" && r.Name == "piece");
        bool assembly = rows.Any(r => r.Kind == "assembly" && r.Name == "start") && rows.Any(r => r.Kind == "assembly" && r.Name == "end");
        report.Checks.Add(new AutotestCheck("render assembly rows", assembly && pieces > 0, $"{pieces} piece rows, start and end: {assembly}"));
        report.Checks.Add(AutotestCountdownPlan.StepsInOrder(rows, "start", "ignite", "t0", "ignition", "liftoff"));
        string frames = Path.Combine(_root, "replay", OfflineOutput.FramesFolderName);
        int files = Directory.Exists(frames) ? Directory.EnumerateFiles(frames, "*.png").Count() : 0;
        report.FrameFiles = files;
        int least = (int)(_seqT0 * AutotestRegressionPlan.RenderFps);
        report.Checks.Add(new AutotestCheck("pictures", files >= least, $"{files} pictures in {frames} (at least {least})"));
        report.Checks.Add(MemoryCheck());
    }

    #endregion
}
