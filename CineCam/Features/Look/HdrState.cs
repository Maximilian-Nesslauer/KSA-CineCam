using System.Runtime.CompilerServices;
using CineCam.Core;
using CineCam.Director;
using KSA;
using Render;

namespace CineCam.Features.Look;

/// <summary>
/// Reads whether the screen presents in HDR. GameSettings.Hdr is the request of the player, and Render.HdrOutput.Active
/// is true only when the surface accepted an HDR format, so only Active changes what the screen shows.
/// </summary>
internal static class HdrState
{
    private static bool _broken;

    public static bool Active
    {
        get
        {
            if (_broken)
                return false;
            try
            {
                return ActiveCore();
            }
            catch (Exception ex)
            {
                _broken = true;
                LogHelper.WarnOnce("hdr-state", $"[CineCam] The HDR state of the screen could not be read: {ex.Message}");
                return false;
            }
        }
    }

    public static string LogValue()
    {
        if (_broken)
            return "unknown";
        try
        {
            return LogValueCore();
        }
        catch (Exception ex)
        {
            _broken = true;
            LogHelper.WarnOnce("hdr-state", $"[CineCam] The HDR state of the screen could not be read: {ex.Message}");
            return "unknown";
        }
    }

    // The game members are in their own methods, so a missing member throws at the call in the try block above.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool ActiveCore() => HdrOutput.Active;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string LogValueCore() =>
        PictureHdr.LogValue(GameSettings.Current.Hdr, HdrOutput.Active, HdrOutput.ActiveFormat.ToString());

    public static void Reset() => _broken = false;
}
