using Brutal.ImGuiApi.Abstractions;
using Brutal.Logging;
using CineCam.Features.Look;
using CineCam.Features.Takes;
using CineCam.Features.TimeOfDay;
using KSA;

namespace CineCam.Features;

// The terminal uses the default values of the parameters when the player leaves an argument out.
internal sealed class CineCamCommands
{
    private static CineCamCommands? _registered;

    // The terminal may not exist yet when the mod loads, so the caller tries again until this succeeds.
    public static bool TryRegister()
    {
        if (_registered != null)
            return true;
        TerminalInterface? terminal = Program.ConsoleWindow?.Terminal;
        if (terminal == null)
            return false;

        var commands = new CineCamCommands();
        terminal.RegisterObject(commands);
        _registered = commands;
        DefaultCategory.Log.Info("[CineCam] Console commands registered: cinecam_start, cinecam_stop, cinecam_reload, cinecam_sun, cinecam_checkpoint, cinecam_reset, cinecam_pause, cinecam_mark, cinecam_still, cinecam_countdown, cinecam_assembly, cinecam_camera.");
        return true;
    }

    public static void Unregister()
    {
        if (_registered == null)
            return;
        try
        {
            Program.ConsoleWindow?.Terminal?.UnregisterObject(_registered);
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[CineCam] The console commands could not be removed: {ex.Message}");
        }

        _registered = null;
    }

    [TerminalAction("cinecam_start", "starts a CineCam take; optional argument: the name of the take", ArgParseMode.Default)]
    public void Start(string take = "") => TakeRunner.RequestStart(take);

    [TerminalAction("cinecam_stop", "stops the running CineCam take and gives the camera back", ArgParseMode.Default)]
    public void Stop() => TakeRunner.RequestStop();

    [TerminalAction("cinecam_reload", "reads the CineCam shot file and logs its takes and errors", ArgParseMode.Default)]
    public void Reload() => TakeRunner.RequestReload();

    [TerminalAction("cinecam_pause", "pauses the running CineCam take for an edit, or resumes a paused take", ArgParseMode.Default)]
    public void Pause() => TakeRunner.RequestPauseToggle();

    [TerminalAction("cinecam_mark", "gives a mark in the running CineCam take or flight recording: the events mark, mark:2 and so on", ArgParseMode.Default)]
    public void Mark() => TakeRunner.RequestMark();

    [TerminalAction("cinecam_countdown", "starts, holds, resumes or aborts the launch countdown of the running CineCam take, or the countdown of the Quick page without a take; argument: start, hold, resume or abort", ArgParseMode.Default)]
    public void Countdown(string command = "start")
    {
        Director.Countdown.CountdownRequest? request = command.Trim().ToLowerInvariant() switch
        {
            "start" => Director.Countdown.CountdownRequest.Start,
            "hold" => Director.Countdown.CountdownRequest.Hold,
            "resume" => Director.Countdown.CountdownRequest.Resume,
            "abort" => Director.Countdown.CountdownRequest.Abort,
            _ => null,
        };
        if (request is { } known)
            TakeRunner.RequestCountdown(known);
        else
            DefaultCategory.Log.Warning("[CineCam] cinecam_countdown takes start, hold, resume or abort.");
    }

    [TerminalAction("cinecam_camera", "gives the camera of the running CineCam take to the player while the take goes on, or back to its shots; argument: free, take or toggle", ArgParseMode.Default)]
    public void Camera(string mode = "toggle")
    {
        switch (mode.Trim().ToLowerInvariant())
        {
            case "free":
                TakeRunner.RequestFreeCamera(true);
                break;
            case "take":
                TakeRunner.RequestFreeCamera(false);
                break;
            case "toggle":
                TakeRunner.RequestFreeCamera(null);
                break;
            default:
                DefaultCategory.Log.Warning("[CineCam] cinecam_camera takes free, take or toggle.");
                break;
        }
    }

    [TerminalAction("cinecam_checkpoint", "saves the game as the checkpoint of a CineCam take and stores the save name in the shot file; optional argument: the name of the take", ArgParseMode.Default)]
    public void Checkpoint(string take = "") => TakeRunner.RequestCheckpoint(take);

    [TerminalAction("cinecam_reset", "ends a running CineCam take, loads the checkpoint save of a take and makes the take ready; optional argument: the name of the take", ArgParseMode.Default)]
    public void Reset(string take = "") => TakeRunner.RequestReset(take);

    [TerminalAction("cinecam_still", "saves one picture of the current view at 2 to 8 times the window size into the CineCam stills folder; optional argument: the scale (0 uses the setting)", ArgParseMode.Default)]
    public void Still(double scale = 0.0)
    {
        if (scale != 0.0 && (scale != Math.Floor(scale) || scale < Core.CineCamSettings.MinStillScale || scale > Core.CineCamSettings.MaxStillScale))
        {
            DefaultCategory.Log.Warning($"[CineCam] The scale of a still is a whole number from {Core.CineCamSettings.MinStillScale} to {Core.CineCamSettings.MaxStillScale}.");
            return;
        }

        DefaultCategory.Log.Info("[CineCam] " + StillCapture.Request(scale == 0.0 ? null : (int)scale));
    }

    [TerminalAction("cinecam_assembly", "cinecam_assembly export [vehicle id]: writes input.json, plan.json and parts.json of the assembly of the controlled or named vehicle into the CineCam assembly folder", ArgParseMode.Unparsed)]
    public void Assembly(string text = "") => Features.Assembly.AssemblyExport.Command(text);

    [TerminalAction("cinecam_sun", "moves the game time to the next time the sun at the launch site has this elevation in degrees; optional: set instead of rise (use \"set\")", ArgParseMode.Default)]
    public void Sun(double elevation = 5.0, string phase = "rise")
    {
        bool setting = string.Equals(phase, "set", StringComparison.OrdinalIgnoreCase);
        SunWarp.Start(elevation, setting, azimuthDeg: null, searchDays: 400.0);
    }
}
