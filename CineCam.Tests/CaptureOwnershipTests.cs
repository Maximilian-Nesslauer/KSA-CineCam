using System.Runtime.CompilerServices;
using CineCam.Core;
using CineCam.Director;
using CineCam.Director.Replay;
using CineCam.Features.Look;
using CineCam.Features.Takes;
using HarmonyLib;
using KSA;
using GameProgram = KSA.Program;

namespace CineCam.Tests;

internal static class CaptureOwnershipTests
{
    public static void Run(Action<string, Action> check, Action<bool, string> expect)
    {
        check("frame statistics: a save sees the player setting on the first hidden frame", () =>
        {
            Reset();
            GameSettings settings = GameSettings.Current;
            try
            {
                OfflineHooks.SetDrawUi(false);
                expect(!settings.Interface.FrameStatistics, "the first hidden frame suppresses statistics");
                foreach (bool fail in new[] { false, true })
                {
                    settings.FailSave = fail;
                    Exception? error = null;
                    PictureGuard.SavePrefix(settings, out Action? resume);
                    try
                    {
                        expect(settings.Interface.FrameStatistics, "serialization sees the FPS setting of the player");
                        settings.Save();
                    }
                    catch (IOException ex) when (fail) { error = ex; }
                    finally
                    {
                        expect(PictureGuard.SaveFinalizer(error, resume) == error, "save errors propagate");
                    }
                    expect((error != null) == fail, "the save took the expected exit path");
                    expect(!settings.Interface.FrameStatistics, "suppression continues after the save");
                }

                // Program.DispatchKeyEvent toggles the field, including while the UI is hidden.
                settings.Interface.FrameStatistics = !settings.Interface.FrameStatistics;
                OfflineHooks.SetDrawUi(false);
                OfflineHooks.SetDrawUi(false);
                expect(settings.Interface.FrameStatistics, "the player's override survives later hidden frames");
                OfflineHooks.SetDrawUi(true);
                expect(settings.Interface.FrameStatistics, "the statistics remain as the player left them");
            }
            finally { Reset(); }
        });

        check("capture: a clean grab holds the part colours from the request to the end of the grab", () =>
        {
            Reset();
            int starts = 0, ends = 0;
            var restores = new List<bool>();
            OfflineHooks.CleanGrabStarts = () => starts++;
            OfflineHooks.CleanGrabEnds = restore => { ends++; restores.Add(restore); };
            try
            {
                OfflineHooks.RequestStill(2, 0);
                expect(starts == 1 && ends == 0, "the hold starts with the request");
                ScreenshotCapture native = GameProgram.Instance.Capture;
                native.Prepare();
                OfflineHooks.AfterGrab();
                expect(ends == 0, "the hold stays while the grab is active");
                native.Abort();
                OfflineHooks.AfterGrab();
                OfflineHooks.AfterGrab();
                expect(starts == 1 && ends == 1 && restores[0], $"the hold ends once after the grab, starts {starts}, ends {ends}");

                OfflineHooks.RequestStill(2, 0);
                GameProgram.DrawUI = true;
                OfflineHooks.PostRenderPrefix(native);
                native.Abort();
                OfflineHooks.AfterGrab();
                expect(starts == 2 && ends == 2 && !restores[1], "an interface frame during the hold forgets the colours instead of giving them back");
            }
            finally
            {
                OfflineHooks.CleanGrabStarts = null;
                OfflineHooks.CleanGrabEnds = null;
                Reset();
            }
        });

        check("capture: the highlight hold gives back only the colours that nobody changed", () =>
        {
            var parts = new Dictionary<string, int> { ["a"] = 2, ["b"] = 0, ["c"] = 3 };
            var hold = new HighlightHold<string, int>(key => parts[key], (key, value) => parts[key] = value, 0);
            foreach (string key in parts.Keys.ToArray())
                hold.Clear(key);
            expect(hold.Count == 2 && parts.Values.All(v => v == 0), "the set colours are cleared and kept");
            parts["c"] = 5;
            hold.Restore();
            expect(parts["a"] == 2 && parts["b"] == 0 && parts["c"] == 5 && hold.Count == 0, "a colour that the game set in the meantime stays");
            hold.Restore();
            expect(parts["a"] == 2, "a second restore changes nothing");
            hold.Clear("a");
            hold.Discard();
            hold.Restore();
            expect(parts["a"] == 0 && hold.Count == 0, "a discarded hold gives nothing back");
        });

        check("capture: the take log names the HDR state of the screen", () =>
        {
            expect(PictureHdr.LogValue(false, false, "None") == "off", "off");
            expect(PictureHdr.LogValue(true, false, "None") == "requested, not active", "requested on a screen without HDR");
            expect(PictureHdr.LogValue(true, true, "Hdr10") == "on (Hdr10)", "on");
            expect(PictureHdr.Warning.Contains("8-bit SDR"), "the warning names the picture format");
        });

        check("capture: an idle GPU and an unfinished native PNG keep the still's slot", () =>
        {
            Reset();
            CineCamPaths.Root = Path.Combine(Path.GetTempPath(), "cinecam-ownership-" + Guid.NewGuid().ToString("N"));
            string screenshot = Path.Combine(CineCamPaths.ScreenshotsFolder, "ksa_000.png");
            var harmony = new Harmony("cinecam.tests.png-task");
            using var fileWritten = new ManualResetEventSlim();
            using var finishWriter = new ManualResetEventSlim();
            Task? writer = null;
            try
            {
                harmony.Patch(AccessTools.DeclaredMethod(typeof(CaptureOwnershipTests), nameof(ScheduleNativeSave)),
                    transpiler: new HarmonyMethod(typeof(OfflineHooks), nameof(OfflineHooks.TrackPngWrite)));
                Directory.CreateDirectory(CineCamPaths.ScreenshotsFolder);
                StillCapture.Request(2);
                ExpectExclusive("queued");
                StillCapture.OnFrame();
                ScreenshotCapture native = GameProgram.Instance.Capture;
                native.Prepare();
                ExpectExclusive("GPU warm-up");
                byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x42];
                writer = ScheduleNativeSave(native.Abort, () =>
                {
                    File.WriteAllBytes(screenshot, png);
                    fileWritten.Set();
                    if (!finishWriter.Wait(TimeSpan.FromSeconds(5)))
                        throw new TimeoutException("The test never released the PNG writer.");
                });
                expect(fileWritten.Wait(TimeSpan.FromSeconds(5)), "the PNG file is present before the native task ends");
                expect(!GameProgram.Instance.IsScreenshotCaptureActive, "KSA reports idle while its PNG task runs");
                ExpectExclusive("PNG save");
                StillCapture.OnFrame();
                expect(File.Exists(screenshot), "collection waits for the whole PNG task");
                finishWriter.Set();
                expect(writer.Wait(TimeSpan.FromSeconds(5)), "the PNG task ends");
                ExpectExclusive("collection pending");
                StillCapture.OnFrame();
                string still = Directory.GetFiles(CineCamPaths.StillsFolder, "*.png").Single();
                expect(File.ReadAllBytes(still).SequenceEqual(png) && !File.Exists(screenshot), "only the still collects its picture");
                expect(OfflineHooks.TryAcquire(PictureOwner.ReplayRender), "a render can start after collection");
            }
            finally
            {
                finishWriter.Set();
                try { writer?.Wait(TimeSpan.FromSeconds(5)); }
                finally
                {
                    harmony.UnpatchAll(harmony.Id);
                    Reset();
                    if (Directory.Exists(CineCamPaths.Root))
                        Directory.Delete(CineCamPaths.Root, recursive: true);
                }
            }

            void ExpectExclusive(string phase)
            {
                expect(StillCapture.IsBusy && OfflineHooks.IsBusy, $"the still holds the slot during {phase}");
                expect(!OfflineHooks.RequestPrefix(), $"stock screenshots are refused during {phase}");
                foreach (PictureOwner owner in Enum.GetValues<PictureOwner>())
                    expect(!OfflineHooks.TryAcquire(owner), $"{owner} cannot start during {phase}");
            }
        });

        check("capture: cancellation retains exclusion while a late PNG is written", () =>
        {
            var slot = new PictureCaptureOwnership();
            var writer = new TaskCompletionSource();
            expect(!slot.TryAcquire(PictureOwner.Preview, nativeActive: true), "an armed stock screenshot blocks the preview");
            expect(slot.TryAcquire(PictureOwner.Preview, nativeActive: false), "the preview starts when the GPU is free");
            slot.TrackWrite(writer.Task);
            slot.Release(PictureOwner.Preview);
            bool busy = slot.IsBusy(nativeActive: false);
            expect(ControlRules.QuitBlock(new QuitState(false, busy, false, false, false, false))?.Code == "capture_busy",
                "local quit is refused after cancellation");
            foreach (PictureOwner owner in Enum.GetValues<PictureOwner>())
                expect(!slot.TryAcquire(owner, nativeActive: false), $"{owner} cannot collect the canceled preview");
            writer.SetResult();
            expect(slot.TryAcquire(PictureOwner.OfflineTake, nativeActive: false), "a new capture starts after the late write");
            expect(!slot.CanRequest(PictureOwner.ReplayRender, nativeActive: false), "only the owner can request a picture");
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task ScheduleNativeSave(Action setIdle, Action save)
    {
        setIdle();
        return Task.Run(save);
    }

    private static void Reset()
    {
        StillCapture.Reset();
        OfflineHooks.Shutdown();
        FrameStats.Reset();
        PictureGuard.Reset();
        GameSettings.Current = new();
        GameProgram.Instance = new();
        GameProgram.DrawUI = true;
        OfflineHooks.Available = true;
    }
}
