using System.Globalization;
using Brutal.ImGuiApi;
using Brutal.Logging;
using Brutal.Numerics;
using CineCam.Core;
using CineCam.Director;
using CineCam.Features.Look;
using CineCam.Features.Replay;
using CineCam.Features.Sound;
using CineCam.Features.TimeOfDay;
using CineCam.Patches;
using KSA;

namespace CineCam.Features.Takes;

// The keys and the console only queue requests, which run at the start of the next frame before
// the game steps, so a take always begins and ends between two frames. When the camera hook stops
// running, for example because the player left the fixed camera mode, the guard after the frame
// ends the take.
internal static partial class TakeRunner
{
    // A take ends when the camera hook missed this many frames in a row.
    private const int MissedFramesLimit = 5;

    private static ActiveTake? _take;
    private static long _frame;
    private static bool _startRequested;
    private static string? _requestedTake;
    private static bool _stopRequested;
    private static bool _reloadRequested;
    private static bool _requestedDry;
    private static ShotFile? _requestedFile;
    private static bool _requestedEndWhenAborted;
    private static string? _startProblem;
    private static bool _freeCameraRequested;
    private static bool? _freeCameraWanted;
    private static PreviewState? _previewRequest;
    private static double? _pendingSpeed;
    private static EditRequest _editRequest;
    private static int _pendingMarks;

    public static bool IsRunning => _take != null;

    /// <summary>The running take, a dry run or a preview.</summary>
    public static ActiveTake? Current => _take;

    #region Requests

    // A request that the game build cannot serve is refused at once, because no frame hook would
    // ever take it from the queue.
    internal static bool Refused(string what, string? block)
    {
        if (block == null)
            return false;
        LogHelper.WarnOnce("refused:" + what, $"[CineCam] No {what}: {block}");
        return true;
    }

    public static void RequestStart(string? takeName, bool dryRun = false) => TryRequestStart(takeName, dryRun);

    // False when the request is refused at once.
    private static bool TryRequestStart(string? takeName, bool dryRun)
    {
        if (ReplaySession.IsPlayingBack || Refused(dryRun ? "dry run" : "take", CineCamPatches.CameraBlock))
            return false;
        _startRequested = true;
        _requestedDry = dryRun;
        _requestedTake = string.IsNullOrWhiteSpace(takeName) ? null : takeName.Trim();
        _requestedFile = null;
        _requestedEndWhenAborted = false;
        return true;
    }

    /// <summary>
    /// Starts the default take of a file that the mod made, such as a launch sequence, without the file of the editor.
    /// The take folder keeps a copy of it, as for any take.
    /// </summary>
    /// <param name="endWhenAborted">True ends the take when its launch countdown was aborted, see <see cref="Editing.LaunchSequence.AbortEnd"/>.</param>
    /// <returns>False when the request is refused at once.</returns>
    public static bool RequestStart(ShotFile file, bool endWhenAborted)
    {
        if (!TryRequestStart(file.DefaultTake.Name, dryRun: false))
            return false;
        _requestedFile = file;
        _requestedEndWhenAborted = endWhenAborted;
        return true;
    }

    /// <summary>
    /// Gives the camera to the player while the take goes on (true), or back to the shots of the take (false), or
    /// toggles it (null). The countdown, the assembly and the event log go on. An offline capture keeps its camera.
    /// </summary>
    public static void RequestFreeCamera(bool? free)
    {
        _freeCameraRequested = true;
        _freeCameraWanted = free;
    }

    /// <summary>The file that the mod made of the last take that started from one, see <see cref="RequestStart(ShotFile, bool)"/>.</summary>
    public static ShotFile? LastMadeFile { get; private set; }

    /// <summary>
    /// A file that the mod made, with the reason why its take did not start or ended before its last shot, for the
    /// page that made the file, or null.
    /// </summary>
    public static (ShotFile File, string Text)? MadeFileNote { get; private set; }

    /// <summary>True while the player moves the camera of a running take.</summary>
    public static bool FreeCameraOn => _take is { FreeCamera: true };

    // The caller keeps the state object and moves the progress while the preview runs.
    public static void RequestPreview(PreviewState preview)
    {
        if (!ReplaySession.IsPlayingBack && !Refused("shot preview", CineCamPatches.CameraBlock))
            _previewRequest = preview;
    }

    public static void RequestStop() => _stopRequested = true;

    public static void RequestReload()
    {
        if (!Refused("reload of the shot file", CineCamPatches.FrameBlock))
            _reloadRequested = true;
    }

    public static void RequestMark()
    {
        bool recorded = ReplaySession.RequestMark();
        if (_take == null || _take.Preview != null)
        {
            if (!recorded)
                DefaultCategory.Log.Warning("[CineCam] A mark needs a running take or a flight recording.");
            return;
        }

        _pendingMarks++;
    }

    public static void RequestToggle()
    {
        if (IsRunning)
            RequestStop();
        else
            RequestStart(takeName: null);
    }

    #endregion

    #region Frame hooks

    // Runs first in Program.OnFrame.
    public static void OnFrameStart()
    {
        _frame++;
        try
        {
            ApplyPendingSpeed();
            OfflineHooks.AfterGrab();
            PauseAtRehearsalTime();
            ProcessRequests();
            if (_take is { HideUiNextFrame: true, IsPaused: false } hiding)
            {
                hiding.HideUiNextFrame = false;
                HideInterface(hiding);
                WriteRow(hiding, "marker", "hideUi", "the game interface is hidden");
            }
        }
        catch (Exception ex)
        {
            Fail(UiText.MessageText("text.af0bf2a562da", "a request"), ex);
        }
    }

    // Runs last in Program.OnFrame.
    public static void OnFrameEnd()
    {
        ActiveTake? take = _take;
        if (take?.Offline is { Pending: true } pending && (!OfflineHooks.Detects || OfflineHooks.PostRenderCount != pending.PostRenderMark))
            pending.Rendered = true;
        if (take == null)
            return;
        try
        {
            TickSound(take);
        }
        catch (Exception ex)
        {
            Fail("the sound recording", ex);
            return;
        }

        if (take.FreeCamera && !take.IsPaused)
        {
            // The camera hook of the fixed camera does not run while the player moves the camera, so the take runs here.
            take.LastTickFrame = _frame;
            try
            {
                Tick(take, applyCamera: false);
            }
            catch (Exception ex)
            {
                Fail("the take tick", ex);
            }

            return;
        }

        if (take.IsPaused)
        {
            // The free camera does not call the camera hook, so the pause keeps the take alive itself.
            take.LastTickFrame = _frame;
            try
            {
                TickPaused(take);
            }
            catch (Exception ex)
            {
                Fail("the paused take", ex);
            }

            return;
        }

        if (_frame - take.LastTickFrame <= MissedFramesLimit)
            return;

        try
        {
            End("the camera is no longer in the take mode, so the player probably changed it");
        }
        catch (Exception ex)
        {
            Fail(UiText.MessageText("text.6890c388dc69", "the guard"), ex);
        }
    }

    // Prefix of FixedController.OnFrame of the main viewport, which returns true to skip the stock
    // controller. A take that ends in this hook also skips it, because the offset and rotation that
    // CameraRig.Restore wrote back are zero when the fixed mode was not used before, and a zero
    // rotation gives a NaN view direction.
    public static bool OnCameraFrame()
    {
        ActiveTake? take = _take;
        if (take == null || take.FreeCamera)
            return false;

        take.LastTickFrame = _frame;
        bool set;
        try
        {
            set = Tick(take);
        }
        catch (Exception ex)
        {
            Fail("the take tick", ex);
            set = false;
        }

        return set || !ReferenceEquals(_take, take);
    }

    /// <summary>True while a take hides the interface, when the console is not drawn because its lines would be in the pictures.</summary>
    public static bool HidesInterface => _take is { HidUi: true, IsPaused: false };

    // Runs after the game draws its frame statistics, which it does even with the interface hidden.
    public static void OnDrawOverlay()
    {
        ActiveTake? take = _take;
        if (take == null || !take.FlashPending)
            return;

        take.FlashPending = false;
        try
        {
            ImDrawListPtr list = ImGuiHelper.GetMainOverlayDrawList();
            var viewport = ImGui.GetMainViewport();
            float2 min = viewport.Pos;
            float2 max = viewport.Pos + viewport.Size;
            list.AddRectFilled(in min, in max, new byte4(255, 255, 255, 255), 0f);
            WriteRow(take, "marker", "syncFlash", "white frame drawn");
        }
        catch (Exception ex)
        {
            Fail("the sync flash", ex);
        }
    }

    #endregion

    #region Start and end

    private static void ProcessRequests()
    {
        if (_stopRequested)
        {
            _stopRequested = false;
            if (Flow.IsActive)
                CancelReset(UiText.MessageText("text.09d5f0796eec", "stopped by the player"));
            if (_take != null)
                End(UiText.MessageText("text.09d5f0796eec", "stopped by the player"));
        }

        if (_editRequest != EditRequest.None)
        {
            EditRequest request = _editRequest;
            _editRequest = EditRequest.None;
            ProcessEditRequest(request);
        }

        if (_reloadRequested)
        {
            _reloadRequested = false;
            Reload();
        }

        if (_startRequested)
        {
            _startRequested = false;
            string? name = _requestedTake;
            _requestedTake = null;
            ShotFile? generated = _requestedFile;
            _requestedFile = null;
            bool endWhenAborted = _requestedEndWhenAborted;
            _requestedEndWhenAborted = false;
            bool dry = _requestedDry;
            _requestedDry = false;
            if (Flow.IsCountingDown)
                CancelReset("the player started the take");
            _startProblem = null;
            if (_take != null)
            {
                DefaultCategory.Log.Warning("[CineCam] A take is running already. Stop it first.");
                _startProblem = UiText.MessageText("text.1fcc30f7d576", "A take runs. Stop it first.");
            }
            else if (Flow.IsActive)
            {
                DefaultCategory.Log.Warning("[CineCam] A reset runs. Start the take when it is done.");
                _startProblem = UiText.MessageText("text.61c27e958661", "A reset runs. Wait until it is done.");
            }
            else
            {
                Start(name, dry, generated, endWhenAborted);
            }

            // The page that made the file asked in an earlier frame, so it learns here why the take did not start.
            if (generated != null && !ReferenceEquals(LastMadeFile, generated))
                MadeFileNote = (generated, _startProblem ?? UiText.MessageText("sequence.not_started", "The sequence did not start, see the log."));
            _startProblem = null;
        }

        if (_freeCameraRequested)
        {
            _freeCameraRequested = false;
            if (_take != null)
                SetFreeCamera(_take, _freeCameraWanted ?? !_take.FreeCamera);
        }

        if (_previewRequest != null)
        {
            PreviewState preview = _previewRequest;
            _previewRequest = null;
            if (_take != null)
                DefaultCategory.Log.Warning("[CineCam] A take is running already. Stop it first.");
            else if (Flow.IsActive)
                DefaultCategory.Log.Warning("[CineCam] A reset runs. Start the preview when it is done.");
            else
                StartPreview(preview);
        }
    }

    private static void Reload()
    {
        if (_take != null)
        {
            DefaultCategory.Log.Warning("[CineCam] The shot file is read again at the next take start, not during a take.");
            return;
        }

        ShotFile? file = ShotFileStore.Load(out string path);
        if (file == null)
            return;
        bool ok = ShotFileStore.Check(file);
        DefaultCategory.Log.Info($"[CineCam] Shot file {path}: {file.Takes.Count} take(s) ({string.Join(", ", file.Takes.Select(t => t.Name))}), {(ok ? "no errors" : "errors in the log above")}.");
    }

    // The editor copy wins when the window has unsaved changes, so a run shows what the player
    // sees in the window.
    private static ShotFile? ResolveFile(out string path, out bool fromEditor)
    {
        fromEditor = false;
        EditorCopy? edited = ShotFileStore.EditorCopyProvider?.Invoke();
        if (edited != null)
        {
            fromEditor = true;
            path = edited.Path;
            return edited.File;
        }

        return ShotFileStore.Load(out path);
    }

    private static void Start(string? takeName, bool dryRun, ShotFile? generated = null, bool endWhenAborted = false)
    {
        long startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_take != null)
        {
            DefaultCategory.Log.Warning("[CineCam] A take is running already. Stop it first.");
            return;
        }

        if (Refused(dryRun ? "dry run" : "take", CineCamPatches.CameraBlock))
            return;

        if (SunWarp.IsRunning)
        {
            DefaultCategory.Log.Warning("[CineCam] The game time is moving to the sun elevation. Start the take when that is done.");
            _startProblem = UiText.MessageText("text.1f91b0c1e717", "The game time moves to a sun elevation. Wait until it is done.");
            return;
        }

        Vehicle? vehicle = Program.ControlledVehicle;
        if (vehicle == null || vehicle.IsDisposed)
        {
            DefaultCategory.Log.Warning("[CineCam] A take needs a controlled vehicle in flight.");
            _startProblem = UiText.MessageText("text.d2d6a7832312", "Select a vehicle in flight.");
            return;
        }

        if (Program.Editor != null)
        {
            DefaultCategory.Log.Warning("[CineCam] A take does not run in the vehicle editor.");
            _startProblem = UiText.MessageText("text.d2d6a7832312", "Select a vehicle in flight.");
            return;
        }

        ShotFile? file;
        string path;
        bool fromEditor;
        try
        {
            if (generated != null)
            {
                file = generated;
                path = "(made by CineCam)";
                fromEditor = true;
            }
            else
            {
                file = ResolveFile(out path, out fromEditor);
            }
        }
        catch (ShotFileException ex)
        {
            DefaultCategory.Log.Error($"[CineCam] The unsaved changes of the window have errors, so no take starts: {ex.Message}");
            return;
        }

        if (file == null)
            return;

        bool capturePictures = !dryRun && file.Capture.Mode == CaptureMode.Offline;
        if (capturePictures && OfflineHooks.IsBusy)
        {
            DefaultCategory.Log.Warning($"[CineCam] {OfflineHooks.BusyText}");
            return;
        }

        Take? take = takeName == null ? file.DefaultTake : file.FindTake(takeName);
        if (take == null)
        {
            DefaultCategory.Log.Error($"[CineCam] The shot file has no take \"{takeName}\". Takes: {string.Join(", ", file.Takes.Select(t => t.Name))}.");
            return;
        }

        TakeDirector director;
        try
        {
            director = new TakeDirector(take, file);
        }
        catch (ArgumentException ex)
        {
            DefaultCategory.Log.Error($"[CineCam] Take \"{take.Name}\": {ex.Message}");
            return;
        }

        SiteFrame? site = SiteFrame.FromVehicle(vehicle, take.Site ?? file.Site, take.Anchor, out string siteNote);
        if (site == null)
        {
            DefaultCategory.Log.Error($"[CineCam] No site frame for the take: {siteNote}.");
            _startProblem = UiText.Format("text.c9d1345a9863", $"No world point frame here: {siteNote}.");
            return;
        }

        string folder = "";
        int run = 0;
        EventLogCsv log;
        if (dryRun)
        {
            log = new EventLogCsv(TextWriter.Null);
        }
        else
        {
            try
            {
                string root = CineCamPaths.TakesFolder;
                IEnumerable<string> earlier = Directory.Exists(root)
                    ? Directory.GetDirectories(root).Select(d => Path.GetFileName(d))
                    : Enumerable.Empty<string>();
                run = TakeFolders.NextRun(earlier, take.Name);
                folder = Path.Combine(root, TakeFolders.Unique(TakeFolders.FolderName(DateTime.Now, take.Name),
                    n => Directory.Exists(Path.Combine(root, n))));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                DefaultCategory.Log.Error($"[CineCam] The take folders could not be listed: {ex.Message}");
                return;
            }

            try
            {
                Directory.CreateDirectory(folder);
                string copy = Path.Combine(folder, "shots.json");
                if (fromEditor)
                    ShotFileJson.Save(file, copy);
                else
                    File.Copy(path, copy, overwrite: true);
                log = EventLogCsv.Create(Path.Combine(folder, "events.csv"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                DefaultCategory.Log.Error($"[CineCam] The take folder {folder} could not be made: {ex.Message}");
                return;
            }
        }

        OfflineCapture? offline = null;
        if (capturePictures)
        {
            offline = BeginOffline(file, take, folder);
            if (offline == null)
            {
                log.Dispose();
                return;
            }
        }

        Quick.QuickCamera.Stop("a take starts");
        var reader = new VehicleReader(vehicle);
        reader.RefreshExtent(0.0);
        var rig = new CameraRig();
        var active = new ActiveTake(take, file, director, reader, site, rig, log, folder, _frame)
        {
            LastTickFrame = _frame,
            FlashPending = file.SyncFlash && !dryRun && offline == null,
            DryRun = dryRun,
            Offline = offline,
            EndWhenAborted = endWhenAborted,
        };

        if (offline != null && !OfflineHooks.TryAcquire(PictureOwner.OfflineTake))
        {
            log.Dispose();
            DefaultCategory.Log.Warning($"[CineCam] {OfflineHooks.BusyText}");
            return;
        }

        _take = active;
        _pendingMarks = 0;
        if (generated != null)
        {
            LastMadeFile = generated;
            MadeFileNote = null;
        }
        try
        {
            if (file.HideUi && !dryRun)
            {
                string? hideText = file.HideUiAtFor(take);
                if (!ShotFile.IsHideUiAtStart(hideText) && EventName.TryResolve(hideText!, file.Events, out EventName hideAt, out _))
                    active.HideUiEvent = hideAt.Canonical;
                else
                    HideInterface(active);
            }

            rig.Enter();
        }
        catch (Exception ex)
        {
            Fail("the take start", ex);
            return;
        }

        ApiFeed.LiveStarted(active);
        if (!ReferenceEquals(_take, active)) return;
        StartLaunchCountdown(active);

        V3 vehicleInSite = site.FromEcl(vehicle.GetPositionEcl());
        string siteText = string.Create(CultureInfo.InvariantCulture,
            $"{site.Id} on {site.Body.Id}, vehicle at up {vehicleInSite.X:F2} east {vehicleInSite.Y:F2} north {vehicleInSite.Z:F2} m");
        DefaultCategory.Log.Info($"[CineCam] {(dryRun ? "Dry run of take" : "Take")} \"{take.Name}\" started. Site: {siteNote}. {siteText}. Log folder: {(folder.Length == 0 ? "none" : folder)}");
        WriteRow(active, "take", UiText.MessageText("text.cced28c6dc3f", "start"), $"take={take.Name}; dryRun={dryRun}; site={siteText}; rule={siteNote}; file={path}{(fromEditor ? " (unsaved copy)" : "")}; hideUi={file.HideUi}; syncFlash={file.SyncFlash}; hdr={HdrState.LogValue()}{(dryRun ? "" : $"; run={run}")}{ResetNoteFor(take)}");
        if (offline != null && HdrState.Active)
            WriteRow(active, "warning", "hdr", PictureHdr.Warning);
        if (offline != null)
            WriteRow(active, "take", "offline", string.Create(CultureInfo.InvariantCulture, $"fps={offline.Fps}; frames={offline.FramesFolder}; grab={OfflineHooks.GrabName(offline.Grab)}; exactApsides={take.ExactApsides}"));
        if (take.PauseAt is double pauseAt)
            WriteRow(active, "info", "pauseAt", offline != null
                ? "an offline capture does not pause, so the pause time of the take has no effect"
                : string.Create(CultureInfo.InvariantCulture, $"the run pauses for an edit at {pauseAt:F1} s"));

        long recordStart = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!dryRun && CineCamSettings.ExperimentalReplay && CineCamSettings.RecordWithTake && !ReplaySession.IsRecording)
        {
            string? why = ReplaySession.BeginTakeRecording(take.Name);
            WriteRow(active, "info", "recording", why == null ? "the flight records with the take" : "the flight does not record: " + why);
            if (why != null)
                DefaultCategory.Log.Warning($"[CineCam] The flight does not record with the take: {why}");
        }

        double recordMs = System.Diagnostics.Stopwatch.GetElapsedTime(recordStart).TotalMilliseconds;
        StartSound(active);
        DefaultCategory.Log.Info(FormattableString.Invariant(
            $"[CineCam] The start of take \"{take.Name}\" took {System.Diagnostics.Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds:F1} ms, the start of the recording {recordMs:F1} ms of it."));

        // With the sim stopped no event can come, so the take would wait for ever. A menu pause
        // sets the speed to 0 again in the same frame.
        if (!dryRun && Universe.GetSimulationSpeed() == 0.0 && !Universe.IsAutoWarpActive)
        {
            Universe.SetSimulationSpeed(1.0, alert: false);
            DefaultCategory.Log.Info("[CineCam] The sim was stopped at the take start, so the take set it to 1x.");
            WriteRow(active, "info", "simSpeed", "the sim was stopped at the take start; set to 1x");
        }
    }

    private static void StartPreview(PreviewState preview)
    {
        if (_take != null || Refused("shot preview", CineCamPatches.CameraBlock))
            return;

        Vehicle? vehicle = Program.ControlledVehicle;
        if (vehicle == null || vehicle.IsDisposed)
        {
            DefaultCategory.Log.Warning("[CineCam] A preview needs a controlled vehicle.");
            return;
        }

        if (Program.Editor != null || SunWarp.IsRunning)
        {
            DefaultCategory.Log.Warning("[CineCam] A preview does not run in the vehicle editor or while the game time moves.");
            return;
        }

        SiteFrame? site = SiteFrame.FromVehicle(vehicle, ShotFileStore.PreviewSiteId, ShotFileStore.PreviewAnchor, out string siteNote);
        if (site == null)
        {
            DefaultCategory.Log.Error($"[CineCam] No site frame for the preview: {siteNote}.");
            return;
        }

        Quick.QuickCamera.Stop("a shot preview starts");
        var reader = new VehicleReader(vehicle);
        reader.RefreshExtent(0.0);
        var file = new ShotFile();
        var take = new Take { Name = "preview" };
        var active = new ActiveTake(take, file, new TakeDirector(take, file), reader, site, new CameraRig(),
            new EventLogCsv(TextWriter.Null), "", _frame)
        {
            LastTickFrame = _frame,
            Preview = preview,
        };

        _take = active;
        try
        {
            active.Camera.Enter();
        }
        catch (Exception ex)
        {
            Fail("the preview start", ex);
        }
    }

    public static void End(string reason)
    {
        ActiveTake? take = _take;
        if (take == null)
            return;
        _take = null;
        EndLaunchCountdown(take);
        ReplaySession.EndTakeRecording();
        EndAssembly();

        try
        {
            EndSound(take);
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Error($"[CineCam] The game sound recording could not be closed: {ex.Message}");
        }

        try
        {
            FinishOffline(take, reason);
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Error($"[CineCam] The offline capture could not be closed: {ex.Message}");
        }

        double seconds = take.Seconds;
        bool wasPaused = take.IsPaused;
        try
        {
            if (wasPaused)
            {
                // A game menu that opened during the pause gives its saved speed back when it
                // closes, so the speed goes to the menu instead.
                double real = take.Clock.Resume(ClockSeconds);
                double back = take.LastWrittenSpeed.HasValue ? SpeedOrOne(take.SpeedBefore) : SpeedOrOne(take.PausedSpeed);
                if (MenuPause.Active)
                    MenuPause.Hand(back);
                else
                    Universe.SetSimulationSpeed(back, alert: false);
                take.Log.Write(seconds, GameSeconds(), MissionSeconds(take), Universe.GetSimulationSpeed(), take.Offline?.FrameNumber ?? -1,
                    "pause", "end", string.Create(CultureInfo.InvariantCulture, $"the take ended during the pause; length={real:F3} s real"));
            }
            else if (take.LastWrittenSpeed.HasValue)
            {
                RestoreSpeed(take.SpeedBefore ?? 1.0);
            }
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Error($"[CineCam] The sim speed could not be reset: {ex.Message}");
        }

        // Restore switches the saved mode back only from the fixed mode, and a pause or the camera of
        // the player left the camera in the free mode.
        if (wasPaused || take.FreeCamera && Program.MainViewport.Mode == CameraMode.Free)
        {
            try
            {
                take.Camera.EndFree();
            }
            catch (Exception ex)
            {
                DefaultCategory.Log.Error($"[CineCam] The camera could not leave the free mode: {ex.Message}");
            }
        }

        try
        {
            take.Camera.Restore();
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Error($"[CineCam] The camera could not be given back: {ex.Message}");
        }

        try
        {
            if (take.HidUi)
            {
                OfflineHooks.SetDrawUi(take.SavedDrawUi);
                Program.ConsoleWindow?.EnableMessageFading();
                TimedAlert.ClearAll();
            }
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Error($"[CineCam] The game interface could not be shown again: {ex.Message}");
        }

        if (take.Preview == null)
            ApiFeed.LiveEnded(reason);

        try
        {
            ReportUnfiredActions(take, seconds);
            take.Log.Write(seconds, GameSeconds(), MissionSeconds(take), Universe.GetSimulationSpeed(), take.Offline?.Count ?? -1, "take", "end", reason);
            take.Log.Dispose();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            DefaultCategory.Log.Error($"[CineCam] The event log could not be closed: {ex.Message}");
        }

        DefaultCategory.Log.Info(FormattableString.Invariant($"[CineCam] Take \"{take.Take.Name}\" ended after {seconds:F1} s: {reason}."));
    }

    public static void Shutdown()
    {
        _startRequested = false;
        _stopRequested = false;
        _reloadRequested = false;
        _previewRequest = null;
        _requestedTake = null;
        _requestedDry = false;
        _requestedFile = null;
        _requestedEndWhenAborted = false;
        LastMadeFile = null;
        MadeFileNote = null;
        _freeCameraRequested = false;
        _freeCameraWanted = null;
        _pendingSpeed = null;
        _editRequest = EditRequest.None;
        ShutdownReset();
        try
        {
            End(UiText.MessageText("text.980de862a114", "the mod unloaded"));
            // At an unload in a menu pause no later frame gives the old speed back, so the menu
            // gets it instead.
            if (_pendingSpeed is double speed && MenuPause.Active)
                MenuPause.Hand(speed);
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Error($"[CineCam] Shutdown of the take failed: {ex.Message}");
        }

        _pendingSpeed = null;
        SoundOverride = false;
        try
        {
            GameSoundRecorder.Stop();
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Error($"[CineCam] The game sound recording could not be closed: {ex.Message}");
        }
    }

    // A menu pause holds the speed at 0 and gives back the speed of the take when it closes, so
    // the speed from before the take waits until the game runs again.
    private static void RestoreSpeed(double speed)
    {
        if (speed <= 0.0)
            speed = 1.0;
        if (Universe.GetSimulationSpeed() == 0.0)
            _pendingSpeed = speed;
        else
            Universe.SetSimulationSpeed(speed, alert: false);
    }

    private static void ApplyPendingSpeed()
    {
        if (_pendingSpeed is not double speed || _take != null)
            return;
        if (Universe.IsAutoWarpActive)
        {
            _pendingSpeed = null;
            return;
        }

        if (Universe.GetSimulationSpeed() == 0.0)
            return;
        _pendingSpeed = null;
        Universe.SetSimulationSpeed(speed, alert: false);
    }

    private static void Fail(string where, Exception ex)
    {
        LogHelper.ErrorOnce("fail:" + where, $"[CineCam] Error in {where}: {ex}");
        try
        {
            End(UiText.Format("text.e8173d3ce3c5", $"error in {where}: {ex.Message}"));
        }
        catch (Exception inner)
        {
            LogHelper.ErrorOnce("fail-end", $"[CineCam] The take could not end cleanly: {inner}");
            _take = null;
            try
            {
                GameSoundRecorder.Stop();
            }
            catch (Exception sound)
            {
                LogHelper.ErrorOnce("fail-sound", $"[CineCam] The game sound recording could not be closed: {sound.Message}");
            }
        }
    }

    #endregion

    #region Tick

    // A preview has no events, so it drops the marks.
    private static int TakeMarks(ActiveTake take)
    {
        int marks = _pendingMarks;
        _pendingMarks = 0;
        return take.Preview == null ? marks : 0;
    }

    private static void SetFreeCamera(ActiveTake take, bool free)
    {
        if (take.FreeCamera == free)
            return;
        if (free && (take.Preview != null || take.Offline != null || take.IsPaused))
        {
            DefaultCategory.Log.Warning("[CineCam] The camera stays with the take: a shot preview, an offline capture and a paused take keep their camera.");
            return;
        }

        try
        {
            if (free)
                take.Camera.BeginFree();
            else
                take.Camera.EndFree();
        }
        catch (Exception ex)
        {
            Fail("the camera switch", ex);
            return;
        }

        take.FreeCamera = free;
        take.LastTickFrame = _frame;
        WriteRow(take, "marker", "camera", free ? "the player moves the camera" : "the shots of the take move the camera again");
        DefaultCategory.Log.Info(free ? "[CineCam] The player moves the camera, and the take goes on." : "[CineCam] The shots of the take move the camera again.");
    }

    // Returns true when the camera was set.
    private static bool Tick(ActiveTake take, bool applyCamera = true)
    {
        if (take.IsPaused)
            return false;

        double t = take.Seconds;
        WorldSample? world = BuildWorld(take, t);
        if (world == null)
            return false;

        if (take.Preview != null)
        {
            TickPreview(take, take.Preview, world, t);
            return true;
        }

        DirectorFrame frame = take.Director.Update(t, world);
        take.LastFrame = frame;
        LogFrame(take, t, frame);
        if (!ReferenceEquals(_take, take)) return false;
        ApiFeed.LiveTick(take.Take, frame, t);
        ApplySpeed(take, frame, t);
        RunActions(take, t);
        if (!ReferenceEquals(_take, take)) return false;

        CameraPose pose = frame.Pose ?? take.HoldPose;
        CameraPose? assemblyPose = TickAssembly(take, t);
        if (!ReferenceEquals(_take, take)) return false;
        if (applyCamera)
            take.Camera.Apply(take.Site, assemblyPose ?? pose);

        string? end = frame.Finished ? "the last shot is done" : AbortEnd(take);
        if (end != null)
        {
            // The picture of this frame is made after the camera hook, so an offline take ends
            // only after it is saved.
            if (take.Offline != null)
                take.Offline.EndAfterPicture = end;
            else
                End(end);
        }

        return true;
    }

    // Ends the take and returns null when the vehicle cannot be followed or the editor opened.
    private static WorldSample? BuildWorld(ActiveTake take, double t)
    {
        Vehicle? current = Program.ControlledVehicle;
        if (current == null || current.IsDisposed)
        {
            EndGone(take, t);
            return null;
        }

        // EVADoor.SpawnEva gives the control to the new kitten, which has no part of the vehicle, so the take stays
        // on its vehicle while a kitten of it is out. KittenEva.BoardVehicle gives the control back to the vehicle.
        bool kittenOut = current is KittenEva kitten && !take.Vehicle.Vehicle.IsDisposed
            && ReferenceEquals(FlightHooks.SourceOf(kitten), take.Vehicle.Vehicle);
        if (!kittenOut && !ReferenceEquals(current, take.Vehicle.Vehicle))
        {
            if (!take.Vehicle.TryFollow(current))
            {
                End(UiText.MessageText("text.193b5f8ff630", "the controlled vehicle changed"));
                return null;
            }

            // The separated vehicles were found relative to the vehicle before.
            take.Separation = null;
            DefaultCategory.Log.Info($"[CineCam] The take follows the controlled vehicle {current.Id}, which has parts of the vehicle before (a docking, an undocking or a breakup).");
            WriteRow(take, "info", "vehicle", $"the take follows {current.Id}, which has parts of the vehicle before (a docking, an undocking or a breakup)", t);
        }
        else if (take.Vehicle.Vehicle.IsDisposed)
        {
            EndGone(take, t);
            return null;
        }

        if (Program.Editor != null)
        {
            End(UiText.MessageText("text.9222210e1e74", "the vehicle editor opened"));
            return null;
        }

        take.Site.Refresh();
        take.Vehicle.RefreshExtent(t);
        take.Vehicle.ReadHorizon(take.Site, out V3 bodyCentre, out V3 pole);
        V3? sun = take.Vehicle.ReadSun(take.Site, out double bodyRadius);
        SubjectSample? newest = null, nearest = null;
        bool wantsSeparated = take.Preview != null
            ? take.Preview.Shot.Subject == ShotSubject.Separated
            : take.Take.Shots.Any(s => s.Subject == ShotSubject.Separated && Shot.SupportsAim(s.Type));
        if (wantsSeparated)
        {
            take.Separation ??= new SeparationTracker(take.Vehicle.Vehicle);
            take.Separation.Update(t);
            take.Separation.Sample(take.Site, out newest, out nearest);
        }

        return new WorldSample
        {
            BodyRadius = bodyRadius,
            SunDirection = sun,
            SeparatedNewest = newest,
            SeparatedNearest = nearest,
            BodyCentre = bodyCentre,
            Pole = pole,
            Vehicle = take.Vehicle.Sample(TakeMarks(take)) with
            {
                Stamp = new EventStamp(GameSeconds(), take.Offline?.FrameNumber ?? -1, Universe.GetSimulationSpeed()),
            },
            VehicleFrame = take.Vehicle.Frame(take.Site),
            VehicleHeight = take.Vehicle.Height,
            VehicleWidth = take.Vehicle.Width,
            SurfaceVelocity = take.Vehicle.SurfaceVelocity(take.Site),
            PartLookup = take.Vehicle.FindPart,
        };
    }

    private static void EndGone(ActiveTake take, double t)
    {
        if (take.Preview == null)
        {
            DirectorFrame terminal = take.Director.Destroyed(t, take.Vehicle.TakeExplosions());
            LogFrame(take, t, terminal);
            if (!ReferenceEquals(_take, take)) return;
            FireCues(take, t);
            if (!ReferenceEquals(_take, take)) return;
        }

        End(UiText.MessageText("text.70737feb0431", "the vehicle is gone"));
    }

    private static void TickPreview(ActiveTake take, PreviewState preview, WorldSample world, double t)
    {
        double dt = double.IsNaN(preview.LastSeconds) ? 0.0 : Math.Max(t - preview.LastSeconds, 0.0);
        preview.LastSeconds = t;
        Shot shot = preview.Shot;
        if (preview.Playing)
        {
            preview.Raw += dt / Math.Max(shot.Duration, 1e-3);
            if (preview.Raw >= 1.0)
            {
                if (preview.Loop)
                {
                    preview.Raw -= 1.0;
                }
                else
                {
                    preview.Raw = 1.0;
                    preview.Playing = false;
                }
            }
        }

        var warnings = new List<string>();
        take.Director.TrackHeading(world, dt);
        Basis3 smoothed = take.Director.SmoothVehicle(TakeDirector.SubjectOf(shot, world).Frame, shot.Type is ShotType.Chase or ShotType.Part ? shot.Smoothing : 0.0, dt);
        CameraPose pose = take.Director.ShotPoseInSite(shot, 0, Easing.Apply(shot.Ease, preview.Raw), world, smoothed, warnings);
        bool partMissing = shot.Type == ShotType.Part && shot.Part.Length > 0 && world.PartLookup?.Invoke(shot.Part) == null;
        preview.Warning = partMissing ? UiText.Format("text.d9d4259837a7", $"The vehicle has no part \"{shot.Part}\", so the shot uses the base of the vehicle.") : null;
        take.Camera.Apply(take.Site, pose);
    }

    private static void HideInterface(ActiveTake take)
    {
        take.SavedDrawUi = OfflineHooks.DrawUi;
        take.HidUi = true;
        OfflineHooks.SetDrawUi(false);
        // The console draws over the picture, so new lines get no display time while the interface is hidden.
        Program.ConsoleWindow?.DisableMessageFading();
        GameUiGuard.ClearPartHighlights();
        ApiFeed.SyncInterface();
    }

    private static void LogFrame(ActiveTake take, double t, DirectorFrame frame)
    {
        ApiFeed.LiveTime(t);
        foreach (DetectedEvent seen in frame.NewEvents)
        {
            if (seen.Name == "ignition")
                take.IgnitionGameSeconds = GameSeconds();
            if (seen.Stamp is { } stamp)
                take.Log.Write(seen.TakeTime, stamp.GameSeconds,
                    take.IgnitionGameSeconds.HasValue ? stamp.GameSeconds - take.IgnitionGameSeconds.Value : 0,
                    stamp.Speed, stamp.Frame, "event", seen.Name, seen.Detail);
            else
                WriteRow(take, "event", seen.Name, seen.Detail, seen.TakeTime);
            ApiFeed.LiveEvent(seen.Name, seen.TakeTime, seen.Stamp?.GameSeconds);
            if (!ReferenceEquals(_take, take)) return;
            if (take.HideUiEvent != null && seen.Name == take.HideUiEvent && !take.HidUi)
            {
                if (take.IsPaused)
                {
                    take.HideUiDeferred = true;
                    continue;
                }

                // A clean grab hides the interface from ScreenshotCapture.OnPrepareFrame to its
                // OnPostRender and then sets the value from before back, which would undo a hide in
                // this frame and make the end of the take restore a hidden interface.
                if (take.Offline is { Grab: CaptureGrab.Clean })
                {
                    take.HideUiNextFrame = true;
                    continue;
                }

                HideInterface(take);
                WriteRow(take, "marker", "hideUi", "the game interface is hidden", t);
            }
        }

        TickLaunchCountdown(take, t, frame);
        if (!ReferenceEquals(_take, take)) return;

        foreach (int index in frame.StartedShots)
        {
            Shot shot = take.Take.Shots[index];
            string name = shot.Name.Length > 0 ? "; name=" + shot.Name : "";
            WriteRow(take, "shot", $"camera[{index}]",
                string.Create(CultureInfo.InvariantCulture, $"type={shot.Type}; duration={shot.Duration}; fov={shot.Fov}{name}"), t);
            ApiFeed.LiveShot(take.Take, index);
            if (!ReferenceEquals(_take, take)) return;
        }

        foreach (int index in frame.StartedSpeedKeys)
        {
            SpeedKey key = take.Take.Speed[index];
            WriteRow(take, "speed", $"speed[{index}]",
                string.Create(CultureInfo.InvariantCulture, $"to={key.To}; ramp={key.Ramp}"), t);
        }

        QueueActions(take, frame);

        foreach (string note in frame.Notes)
        {
            DefaultCategory.Log.Info($"[CineCam] {note}");
            WriteRow(take, "info", "keepOut", note, t);
        }

        foreach (DirectorReport report in frame.Reports)
        {
            DefaultCategory.Log.Info($"[CineCam] {report.Text}");
            WriteRow(take, "info", report.Name, report.Text, t);
        }

        foreach (string warning in frame.Warnings)
        {
            DefaultCategory.Log.Warning($"[CineCam] {warning}");
            WriteRow(take, "warning", "shot", warning, t);
        }
    }

    // Writes the speed track in every frame from the first key on, but does not fight an automatic
    // warp or a menu pause.
    private static void ApplySpeed(ActiveTake take, DirectorFrame frame, double t)
    {
        if (!frame.SpeedActive || take.DryRun)
            return;

        double now = Universe.GetSimulationSpeed();
        SpeedDecision decision = SpeedPolicy.Decide(Universe.IsAutoWarpActive, now, take.LastWrittenSpeed, frame.TargetSpeed);
        if (decision.ReportAutoWarp && !take.ReportedAutoWarp)
        {
            take.ReportedAutoWarp = true;
            WriteRow(take, "info", "autoWarp", "an automatic warp is active, so the speed track waits", t);
        }

        if (decision.Action == SpeedAction.Wait)
            return;

        if (decision.ReportOverride && !take.ReportedSpeedOverride)
        {
            take.ReportedSpeedOverride = true;
            WriteRow(take, "info", "speedOverride", string.Create(CultureInfo.InvariantCulture, $"the sim speed was {now} and not {take.LastWrittenSpeed}; the take sets it again"), t);
        }

        take.SpeedBefore ??= now;
        if (decision.Action == SpeedAction.Write)
            Universe.SetSimulationSpeed(frame.TargetSpeed, alert: false);
        take.LastWrittenSpeed = frame.TargetSpeed;
    }

    #endregion

    #region Log

    private static void WriteRow(ActiveTake take, string kind, string name, string detail, double? realSeconds = null)
    {
        take.Log.Write(realSeconds ?? take.Seconds, GameSeconds(), MissionSeconds(take),
            Universe.GetSimulationSpeed(), take.Offline?.FrameNumber ?? -1, kind, name, detail);
    }

    private static double GameSeconds() => Universe.GetElapsedSeconds();

    // Seconds since the ignition, or 0 before it.
    private static double MissionSeconds(ActiveTake take) =>
        take.IgnitionGameSeconds.HasValue ? GameSeconds() - take.IgnitionGameSeconds.Value : 0.0;

    #endregion
}
