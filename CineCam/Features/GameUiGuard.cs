using System.Runtime.CompilerServices;
using Brutal.Logging;
using CineCam.Core;
using CineCam.Director;
using KSA;

namespace CineCam.Features;

// The part picker of the life support transfer window colours the parts of the vehicle
// (Part.HighlightedForPicking) and refreshes the colours only in PartPicking.OnDrawUi, which the
// game skips while Program.DrawUI is false. The hover colours of LifeSupportWindow
// (Part.HighlightedForHabitatZone) are refreshed only in Program.OnDrawUiFrame. So when a take hides
// the interface, both would stay on the vehicle for the whole take. The same holds for the engine
// colours of VehicleMissionPlannerWindow (Part.HighlightedForMission, refreshed in Program.OnDrawUiFrame)
// and the tank colours of ResourceTransferSection (Part.HighlightedForTransfer, applied by
// ResourceTransferSection.ApplyTints in the interface frame).
internal static class GameUiGuard
{
    private static bool _broken;

    // A clean picture hides the interface only for its own frames, so the colours come back after it.
    private static readonly HighlightHold<Part, HighlightTint> TransferHold =
        new(part => part.HighlightedForTransfer, (part, tint) => part.HighlightedForTransfer = tint, HighlightTint.None);

    private static readonly HighlightHold<Part, bool> MissionHold =
        new(part => part.HighlightedForMission, (part, on) => part.HighlightedForMission = on, false);

    public static void ClearPartHighlights()
    {
        if (_broken)
            return;
        try
        {
            ClearCore();
        }
        catch (Exception ex)
        {
            _broken = true;
            LogHelper.WarnOnce("ui-guard", $"[CineCam] The part highlights of the game could not be cleared: {ex.Message}");
        }
    }

    // True when the part picker is active. A game build without the picker reads as false.
    public static bool PickActive()
    {
        if (_broken)
            return false;
        try
        {
            return PickActiveCore();
        }
        catch (Exception ex)
        {
            _broken = true;
            LogHelper.WarnOnce("ui-guard", $"[CineCam] The part picker of the game could not be read: {ex.Message}");
            return false;
        }
    }

    // The game members are in their own methods, so a missing member throws at the call in the
    // try block above and not when the caller is compiled.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ClearCore()
    {
        // The calls below clear the lists of the windows, so a held colour must not come back after them.
        TransferHold.Discard();
        MissionHold.Discard();
        if (PartPicking.IsActive)
            PartPicking.Cancel();
        // LifeSupportWindow.UpdateHighlights colours the parts that the window marked as hovered in
        // the frame before and then forgets that mark. The second call has no mark left and clears
        // every colour.
        LifeSupportWindow.UpdateHighlights();
        LifeSupportWindow.UpdateHighlights();
        // The same rule as for LifeSupportWindow: the second call has no hover mark left and clears the colours.
        VehicleMissionPlannerWindow.UpdateHighlights();
        VehicleMissionPlannerWindow.UpdateHighlights();
        // The picker is cancelled above and the interface collected no tints since the last frame, so this clears
        // every tank colour of the transfer section.
        ResourceTransferSection.ApplyTints();
    }

    /// <summary>Clears the mission and transfer colours of the vehicles in the frame for a clean picture.</summary>
    public static void HoldTints()
    {
        if (_broken)
            return;
        try
        {
            HoldCore();
        }
        catch (Exception ex)
        {
            _broken = true;
            LogHelper.WarnOnce("ui-guard", $"[CineCam] The part highlights of the game could not be cleared: {ex.Message}");
        }
    }

    /// <summary>
    /// Gives the colours of <see cref="HoldTints"/> back, or forgets them when the interface was drawn during the grab,
    /// because the windows then managed their colours themselves.
    /// </summary>
    public static void RestoreTints(bool restore)
    {
        try
        {
            if (!restore)
            {
                TransferHold.Discard();
                MissionHold.Discard();
                return;
            }
            TransferHold.Restore();
            MissionHold.Restore();
        }
        catch (Exception ex)
        {
            _broken = true;
            LogHelper.WarnOnce("ui-guard", $"[CineCam] The part highlights of the game could not be given back: {ex.Message}");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void HoldCore()
    {
        TransferHold.Restore();
        MissionHold.Restore();
        foreach (Vehicle vehicle in Program.VehiclesInFrame)
        {
            if (vehicle.IsDisposed)
                continue;
            foreach (Part part in vehicle.Parts.Parts)
            {
                TransferHold.Clear(part);
                MissionHold.Clear(part);
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool PickActiveCore() => PartPicking.IsActive;

    public static void Reset() => _broken = false;
}
