using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Logging;
using CineCam.Core;
using CineCam.Features;
using CineCam.Features.Autotest;
using CineCam.Features.Look;
using CineCam.Features.Quick;
using CineCam.Features.Replay;
using CineCam.Features.Sound;
using CineCam.Features.Takes;
using CineCam.Features.Ui;
using CineCam.Features.TimeOfDay;
using HarmonyLib;
using KSA;
using KSA.Kfs;

namespace CineCam.Patches;

// The patches are applied by hand, one group per feature, so a game update that breaks one
// target turns off only that feature.
internal static class CineCamPatches
{
    // The commands need the terminal, which may be created after the mods load.
    private const int CommandRetryFrames = 1800;
    private static int _commandFrames;
    internal static bool KeysAvailable { get; private set; }
    internal static bool FrameAvailable { get; private set; }
    internal static bool CameraAvailable { get; private set; }

    /// <summary>Why the requests that run in the frame hook cannot run on this game build, or null.</summary>
    internal static string? FrameBlock => FrameAvailable ? null
        : UiText.MessageText("text.2274500964fc", "This game build does not run the CineCam frame hook, see the log at the start of the game.");

    /// <summary>Why a take, a dry run, a shot preview or a quick camera cannot start on this game build, or null.</summary>
    internal static string? CameraBlock => FrameBlock ?? (CameraAvailable ? null
        : UiText.MessageText("text.bdb395621dac", "This game build does not let CineCam move the camera, see the log at the start of the game."));

    public static void Apply(Harmony harmony)
    {
        FrameAvailable = Group(GameReflection.ValidateFrame(),
            "[CineCam] Takes, dry runs, shot previews, quick cameras, checkpoints, resets, the sun move, the offline capture, the replay preview pictures, the replay render and the self test are disabled. Replays still open and play",
            () => PatchFrame(harmony));
        if (FrameAvailable)
        {
            PatchOffline(harmony);
            SunWarp.ExactArrival = Group(true,
                "[CineCam] When the game sets the sim speed by itself (an uncrewed vehicle that runs low on probe power), a take can run one frame at that speed and a reset can stop holding the sim. The sun move ends up to one step past its target, and an offline take does not land pictures on the apsides",
                () => harmony.Patch(AccessTools.DeclaredMethod(typeof(Universe), nameof(Universe.GetJobSimStep), [typeof(double)])
                        ?? throw new MissingMethodException("Universe.GetJobSimStep(double)"),
                    prefix: new HarmonyMethod(typeof(CineCamPatches), nameof(SimStepPrefix)),
                    postfix: new HarmonyMethod(typeof(CineCamPatches), nameof(SimStepPostfix))));
        }

        CameraAvailable = Group(GameReflection.ValidateCamera(),
            "[CineCam] Takes, dry runs, shot previews, quick cameras, the automatic start after a reset and the self test are disabled, because CineCam cannot move the camera. Replays, checkpoints and resets still work",
            () => harmony.Patch(GameReflection.FixedController_OnFrame,
                prefix: new HarmonyMethod(typeof(CineCamPatches), nameof(CameraPrefix))));

        Group(GameReflection.ValidateAlertSuppression(),
            "[CineCam] The yellow \"Fixed camera\" alert stays",
            () => harmony.Patch(GameReflection.FixedController_OnSwitchOn,
                prefix: new HarmonyMethod(typeof(CineCamPatches), nameof(SwitchOnPrefix))));

        SaveLoadWatch.Available = Group(GameReflection.ValidateLoadWatch(),
            "[CineCam] A reset can only detect a new vehicle during a synchronous load",
            () => harmony.Patch(GameReflection.UncompressedSave_ApplyLoaded,
                postfix: new HarmonyMethod(typeof(SaveLoadWatch), nameof(SaveLoadWatch.Postfix))));

        CheckpointLoadGuard.Available = CheckpointLoadGuard.Required && Group(GameReflection.ValidateLoadWatch(),
            "[CineCam] Checkpoint resets are disabled because the system swap guard is unavailable",
            () => harmony.Patch(AccessTools.DeclaredMethod(typeof(SaveSystemSwap), nameof(SaveSystemSwap.RequestLoad),
                    [typeof(string), typeof(string), typeof(Action)])
                    ?? throw new MissingMethodException("SaveSystemSwap.RequestLoad(string, string, Action)"),
                prefix: new HarmonyMethod(typeof(CheckpointLoadGuard), nameof(CheckpointLoadGuard.Prefix))
                    { priority = Priority.Last }));

        SequenceWatch.Available = Group(GameReflection.ValidateSequenceWatch(),
            "[CineCam] A sequence that loses all its parts at once may be missed by the events",
            () => harmony.Patch(GameReflection.SequenceList_ActivateNextSequence,
                prefix: new HarmonyMethod(typeof(SequenceWatch), nameof(SequenceWatch.Prefix)),
                postfix: new HarmonyMethod(typeof(SequenceWatch), nameof(SequenceWatch.Postfix))));

        FlightHooks.EvaAvailable = Group(GameReflection.ValidateEvaWatch(),
            "[CineCam] The event \"eva\" never comes",
            () => harmony.Patch(GameReflection.EVADoor_SpawnEva,
                prefix: new HarmonyMethod(typeof(FlightHooks), nameof(FlightHooks.EvaPrefix)),
                postfix: new HarmonyMethod(typeof(FlightHooks), nameof(FlightHooks.EvaPostfix))));

        FlightHooks.BoardAvailable = Group(GameReflection.ValidateBoardWatch(),
            "[CineCam] The event \"board\" never comes",
            () => harmony.Patch(GameReflection.KittenEva_BoardVehicle,
                postfix: new HarmonyMethod(typeof(FlightHooks), nameof(FlightHooks.BoardPostfix))));

        FlightHooks.ExplosionAvailable = Group(GameReflection.ValidateExplosionWatch(),
            "[CineCam] The event \"explosion\" never comes",
            () => harmony.Patch(GameReflection.ExplosionSystem_SpawnForDestruction,
                postfix: new HarmonyMethod(typeof(FlightHooks), nameof(FlightHooks.ExplosionPostfix))));

        VehicleReader.ControlReasonAvailable = GameReflection.ValidateControlReason();
        if (!VehicleReader.ControlReasonAvailable)
            DefaultCategory.Log.Warning("[CineCam] The event \"control-lost\" gives no reason - reflection targets not found.");

        KeysAvailable = Group(GameReflection.ValidateKeys(),
            "[CineCam] Keys disabled. Use the console commands",
            () => harmony.Patch(GameReflection.Program_OnKey,
                prefix: new HarmonyMethod(typeof(CineCamPatches), nameof(KeyPrefix)),
                postfix: new HarmonyMethod(typeof(CineCamPatches), nameof(KeyPostfix))));

        Group(GameReflection.ValidateConsoleHide(),
            "[CineCam] Console lines may show in the pictures of a take",
            () => harmony.Patch(GameReflection.ConsoleWindow_Draw,
                prefix: new HarmonyMethod(typeof(CineCamPatches), nameof(ConsoleDrawPrefix))));

        PictureGuard.ExposureAvailable = GameReflection.ValidateExposure();
        PictureGuard.SaveGuarded = Group(true,
            "[CineCam] Picture overrides and frame statistics suppression are disabled because settings saves cannot be guarded",
            () => harmony.Patch(AccessTools.DeclaredMethod(typeof(GameSettings), nameof(GameSettings.Save), Type.EmptyTypes)
                    ?? throw new MissingMethodException("GameSettings.Save()"),
                prefix: new HarmonyMethod(typeof(PictureGuard), nameof(PictureGuard.SavePrefix)),
                finalizer: new HarmonyMethod(typeof(PictureGuard), nameof(PictureGuard.SaveFinalizer))));
        FrameStats.SaveGuardAvailable = PictureGuard.SaveGuarded;
        if (!PictureGuard.ExposureAvailable)
            DefaultCategory.Log.Warning("[CineCam] The exposure of a take is disabled - reflection targets not found.");
        LookGuard.SettingsGuarded = Group(GameReflection.ValidateSettingsGuard(),
            "[CineCam] The picture settings of a take apply only while the game interface is hidden",
            () => harmony.Patch(GameReflection.GameSettings_SetShow,
                prefix: new HarmonyMethod(typeof(CineCamPatches), nameof(SettingsShowPrefix))));

        Group(GameReflection.ValidateSyncFlash(),
            "[CineCam] The sync flash and the countdown clock are disabled",
            () => harmony.Patch(GameReflection.Program_DrawFps,
                postfix: new HarmonyMethod(typeof(CineCamPatches), nameof(DrawFpsPostfix))));

        Group(true,
            "[CineCam] Quitting the game during a take with sound, a replay or a lowered game sound can touch freed sound handles",
            () => harmony.Patch(AccessTools.DeclaredMethod(typeof(GameAudio), nameof(GameAudio.Release), Type.EmptyTypes)
                    ?? throw new MissingMethodException("GameAudio.Release()"),
                prefix: new HarmonyMethod(typeof(CineCamPatches), nameof(AudioReleasePrefix))));
    }

    // Program.Dispose releases the FMOD system before StarMap unloads the mods, so every FMOD object of the mod goes
    // here, while the system still lives: the sound capture of a take, the lowered game groups and the sound of a
    // replay. Each of these marks itself done before it touches FMOD and does nothing when called again
    // from Mod.Unload, so each runs on its own: one that throws must not leave another to free its handles at the
    // unload, after the system is gone.
    private static void AudioReleasePrefix()
    {
        ReleaseStep("the sound capture of a take", () => GameSoundRecorder.Stop());
        ReleaseStep("the game sound levels", GameSound.Restore);
        ReleaseStep("the sound of the replay", () => ReplaySound.Current?.Dispose());
    }

    private static void ReleaseStep(string what, Action release)
    {
        try
        {
            release();
        }
        catch (Exception ex)
        {
            LogHelper.ErrorOnce("audio-release-" + what, $"[CineCam] CineCam could not free {what} before the game released the sound system: {ex}");
        }
    }

    // A patch that throws turns off only its own feature. Mod.Unload removes the patches that went in.
    private static bool Group(bool valid, string disabled, Action patch)
    {
        if (!valid)
        {
            DefaultCategory.Log.Warning($"{disabled} - reflection targets not found.");
            return false;
        }

        try
        {
            patch();
            return true;
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"{disabled} - the patch failed: {ex.Message}");
            return false;
        }
    }

    // The prefix that changes the frame time needs the parameter names of Program.OnFrame.
    // Without them the plain prefix runs and only the offline capture is off.
    private static void PatchFrame(Harmony harmony)
    {
        bool timed = GameReflection.ValidateFrameTime() && GameReflection.ValidateOffline();
        harmony.Patch(GameReflection.Program_OnFrame,
            prefix: new HarmonyMethod(typeof(CineCamPatches), timed ? nameof(FramePrefixTimed) : nameof(FramePrefix)),
            postfix: new HarmonyMethod(typeof(CineCamPatches), nameof(FramePostfix)));
        OfflineHooks.Available = timed;
    }

    private static void PatchOffline(Harmony harmony)
    {
        if (!OfflineHooks.Available)
        {
            DefaultCategory.Log.Warning("[CineCam] The offline capture, the replay preview pictures and the replay render are disabled - reflection targets not found.");
            return;
        }

        OfflineHooks.CleanGrabStarts = GameUiGuard.HoldTints;
        OfflineHooks.CleanGrabEnds = GameUiGuard.RestoreTints;
        OfflineHooks.Available = OfflineHooks.Detects = Group(GameReflection.ValidateOfflineDetection(),
            "[CineCam] Picture capture is disabled because screenshot ownership cannot be tracked",
            () =>
            {
                harmony.Patch(AccessTools.DeclaredMethod(typeof(ScreenshotCapture), nameof(ScreenshotCapture.Request), [typeof(int), typeof(string)])
                        ?? throw new MissingMethodException("ScreenshotCapture.Request(int, string)"),
                    prefix: new HarmonyMethod(typeof(OfflineHooks), nameof(OfflineHooks.RequestPrefix)));
                harmony.Patch(GameReflection.ScreenshotCapture_OnPostRender,
                    prefix: new HarmonyMethod(typeof(OfflineHooks), nameof(OfflineHooks.PostRenderPrefix)),
                    transpiler: new HarmonyMethod(typeof(OfflineHooks), nameof(OfflineHooks.TrackPngWrite)),
                    finalizer: new HarmonyMethod(typeof(OfflineHooks), nameof(OfflineHooks.PostRenderFinalizer)));
            });
    }

    public static void Reset()
    {
        _commandFrames = 0;
        KeysAvailable = false;
        FrameAvailable = false;
        CameraAvailable = false;
        SaveLoadWatch.Reset();
        CheckpointLoadGuard.Available = false;
        SequenceWatch.Reset();
        FlightHooks.Reset();
        VehicleReader.ResetReflection();
        OfflineHooks.Available = false;
        OfflineHooks.Detects = false;
        OfflineHooks.Shutdown();
        OfflineHooks.CleanGrabStarts = null;
        OfflineHooks.CleanGrabEnds = null;
        GameUiGuard.Reset();
        Features.Look.HdrState.Reset();
        LookGuard.Reset();
        SunWarp.ExactArrival = false;
        StillCapture.Reset();
    }

    private static void FramePrefix()
    {
        try
        {
            QuickCamera.OnFrameStart();
            TakeRunner.OnFrameStart();
            LookGuard.Update();
        }
        catch (Exception ex)
        {
            LogHelper.ErrorOnce("frame-prefix", $"[CineCam] Error at the start of the frame: {ex}");
        }
    }

    // The names of the parameters are those of Program.OnFrame. The offline capture changes
    // both times by reference, after the requests of the player ran.
    private static void FramePrefixTimed(ref double currentPlayerTime, ref double dtPlayer)
    {
        FramePrefix();
        try
        {
            TakeRunner.OnOfflineFrame(ref currentPlayerTime, ref dtPlayer);
            ReplaySession.OnRenderFrame(ref currentPlayerTime, ref dtPlayer);
            StillCapture.OnFrame();
        }
        catch (Exception ex)
        {
            LogHelper.ErrorOnce("frame-prefix-offline", $"[CineCam] Error in the offline frame: {ex}");
        }
    }

    private static void FramePostfix()
    {
        try
        {
            TakeRunner.OnFrameEnd();
            QuickCamera.OnFrameEnd();
            Features.Countdown.QuickCountdown.OnFrameEnd();
            TakeRunner.OnFrameLate();
            ReplaySession.UpdatePreview();
            ReplaySession.OnRenderFrameEnd();
            SunWarp.Tick();
            AutotestRunner.OnFrameEnd();
            ApiFeed.SyncInterface();
            if (_commandFrames < CommandRetryFrames && ++_commandFrames % 30 == 1)
            {
                if (CineCamCommands.TryRegister())
                    _commandFrames = CommandRetryFrames;
            }
        }
        catch (Exception ex)
        {
            LogHelper.ErrorOnce("frame-postfix", $"[CineCam] Error at the end of the frame: {ex}");
        }
    }

    // Only the controller of the main viewport belongs to the take, the other viewports keep the
    // stock behavior.
    private static bool CameraPrefix(FixedController __instance)
    {
        if (!TakeRunner.IsRunning && !QuickCamera.IsActive)
            return true;
        if (!ReferenceEquals(__instance, Program.MainViewport.FixedController))
            return true;
        return TakeRunner.IsRunning ? !TakeRunner.OnCameraFrame() : !QuickCamera.OnCameraFrame();
    }

    private static bool SwitchOnPrefix(FixedController __instance)
    {
        if (!TakeRunner.IsRunning && !QuickCamera.IsActive && !ReplaySession.IsPlayingBack)
            return true;
        return !ReferenceEquals(__instance, Program.MainViewport.FixedController);
    }

    // Program.OnKey gives the cancel key to the part picker first (PartPicking.OnKey), which ends the
    // pick, so a pick that was active before the key and is gone after it took the key.
    private static void KeyPrefix(out bool __state)
    {
        __state = GameUiGuard.PickActive();
    }

    // The same guard as the game uses for its own keys. The keys work while the game interface is
    // hidden, because Program.OnKey does not depend on it.
    private static void KeyPostfix(GlfwKey key, GlfwKeyAction action, bool __state)
    {
        try
        {
            if (action != GlfwKeyAction.Press || !Program.IsLoaded)
                return;
            if (__state && !GameUiGuard.PickActive())
                return;
            if (ImGui.GetIO().WantCaptureKeyboard || Program.ConsoleWindow.IsOpen || KfsTextBoxWidget.IsTyping)
                return;
            if (ReplaySession.IsRendering)
            {
                // Program.DispatchKeyEvent opens EscMenu with InputAction.OpenGameSettings (Escape
                // by default) before this postfix. A render does not start while a menu is open, so
                // a menu that is open now came from this key and closes before Program.UpdateMenuPause sees it.
                if (EscMenu.Open)
                    EscMenu.Open = false;
                if (key == GlfwKey.Escape || CineCamSettings.StartStopKey == key)
                    ReplaySession.StopRender();
                return;
            }

            if (ReplaySession.IsPlayingBack)
            {
                // An open game menu keeps the replay, because closing the replay under the menu would
                // hand the menu pause the replay speed. The window key still works then, because a
                // menu that opened while the interface was hidden is visible only after the key
                // shows the interface.
                if (CineCamSettings.StartStopKey == key)
                {
                    if (!ReplaySession.GameMenuOpen)
                        ReplaySession.Close();
                }
                else if (CineCamSettings.WindowKey == key)
                {
                    if (!Program.DrawUI)
                        ReplaySession.ToggleInterface();
                    else
                        CineCamWindow.RequestToggle();
                }
                else if (CineCamSettings.PlayPauseKey == key)
                {
                    if (!ReplaySession.GameMenuOpen)
                        ReplaySession.SetPlaying(!ReplaySession.IsPlaying);
                }

                return;
            }

            if (CineCamSettings.StartStopKey == key)
                TakeRunner.RequestToggle();
            else if (CineCamSettings.ReloadKey == key)
                TakeRunner.RequestReload();
            else if (CineCamSettings.ResetKey == key)
                TakeRunner.RequestReset(null);
            else if (CineCamSettings.EditKey == key)
                TakeRunner.RequestPauseToggle();
            else if (CineCamSettings.MarkKey == key)
                TakeRunner.RequestMark();
            else if (CineCamSettings.CountdownKey == key)
                TakeRunner.ToggleCountdown();
            else if (CineCamSettings.WindowKey == key)
                CineCamWindow.RequestToggle();
        }
        catch (Exception ex)
        {
            LogHelper.ErrorOnce("key", $"[CineCam] Error in the key handler: {ex}");
        }
    }

    // __0 is the dtPlayer parameter of Universe.GetJobSimStep.
    private static void SimStepPrefix(double __0)
    {
        try
        {
            SunWarp.BeforeSimStep();
        }
        catch (Exception ex)
        {
            LogHelper.ErrorOnce("sim-step-sun", $"[CineCam] Error in the step limit of the sun move: {ex}");
        }

        TakeRunner.BeforeSimStep(__0);
    }

    // The settings window copies GameSettings.Current when it opens (the setter of GameSettings.Show),
    // so the values of the player go back before that copy.
    private static void SettingsShowPrefix(bool value)
    {
        if (!value || GameSettings.Show)
            return;
        try
        {
            LookGuard.BeforeSettingsOpen();
        }
        catch (Exception ex)
        {
            LogHelper.ErrorOnce("settings-show", $"[CineCam] Error before the settings window opened: {ex}");
        }
    }

    // __0 is the dtPlayer parameter of Universe.GetJobSimStep.
    private static void SimStepPostfix(SimStep __result, double __0) => TakeRunner.AfterSimStep(__result.DeltaTime, __0);

    private static bool ConsoleDrawPrefix()
    {
        return !TakeRunner.HidesInterface && (!ReplaySession.IsPlayingBack || Program.DrawUI);
    }

    private static void DrawFpsPostfix()
    {
        TakeRunner.OnDrawOverlay();
        Features.Countdown.CountdownOverlay.Draw();
    }
}
