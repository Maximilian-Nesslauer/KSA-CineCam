using Brutal.Logging;
using CineCam.Director;
using CineCam.Director.Assembly;
using CineCam.Features.Assembly;

namespace CineCam.Features.Takes;

internal static partial class TakeRunner
{
    #region Assembly

    private static readonly AssemblyCameraOptions AssemblyCamera = new();

    // The copy of an assembly whose start time is known is built this many seconds before it, so it is done when the
    // assembly starts.
    private const double AssemblyPrepareSeconds = 2.0;

    // Moves the assembly of the take to the take time and writes its rows. Returns the pose of the automatic assembly
    // camera while it plays with that camera, the current pose while its copy is still built, or null for the pose of
    // the shots.
    private static CameraPose? TickAssembly(ActiveTake take, double t)
    {
        if (take.Take.Assembly is not { } settings || take.Preview != null)
            return null;
        if (take.AssemblyDone)
            return GuardedHold(take, t);
        try
        {
            take.AssemblyClock ??= new AssemblyClock(settings, take.File.Events);
        }
        catch (ArgumentException ex)
        {
            take.AssemblyDone = true;
            WriteRow(take, "warning", "assembly", ex.Message, t);
            return null;
        }

        if (take.AssemblyClock.Resolve(t, take.Director.Events.Seen) is not double start || t < start - AssemblyPrepareSeconds)
            return null;

        if (AssemblyLive.Owner != AssemblyOwner.Take)
        {
            var warnings = new List<string>();
            string? why = AssemblyLive.Begin(AssemblyOwner.Take, take.Vehicle.Vehicle, settings.Options(), settings.HideVehicle, settings.Crane, warnings);
            if (why != null)
            {
                take.AssemblyDone = true;
                DefaultCategory.Log.Warning($"[CineCam] The assembly of the take does not play: {why}");
                WriteRow(take, "warning", "assembly", "the assembly does not play: " + why, t);
                return null;
            }

            foreach (string warning in warnings)
                WriteRow(take, "info", "assembly", warning, t);
            take.AssemblyReady = false;
            take.AssemblyPlanTime = -1.0;
        }

        // An offline capture does not run in real time, so it builds the whole copy in one frame.
        if (AssemblyLive.Advance(out string? error, finish: take.Offline != null) is not { } show)
        {
            if (error != null)
            {
                take.AssemblyDone = true;
                AssemblyLive.End();
                WriteRow(take, "warning", "assembly", "the assembly does not play: " + error, t);
                return null;
            }

            // The real vehicle shows until the copy is done. Past the start the camera stays where it is, so the
            // automatic camera cuts in once when the copy is ready. At the start of a take that is the view from before
            // the take, so the start of the take has one cut into the assembly.
            AssemblyLive.PlanTime = -1.0;
            return t >= start && settings.Camera == AssemblyCameraMode.Auto ? CameraRig.CurrentPose(take.Site) : null;
        }

        if (!take.AssemblyReady)
        {
            take.AssemblyReady = true;
            foreach (string warning in show.Plan.Warnings)
                WriteRow(take, "info", "assembly", warning, t);
            if (t > start)
                DefaultCategory.Log.Info(FormattableString.Invariant($"[CineCam] The copy of the assembly was done {t - start:F2} s after its start."));
        }

        if (t < start)
        {
            AssemblyLive.PlanTime = -1.0;
            return null;
        }

        try
        {
            return PlayAssembly(take, settings, start, t);
        }
        catch (Exception ex)
        {
            // The assembly is only a part of the picture, so an error in it ends the assembly and the take goes on.
            take.AssemblyDone = true;
            take.AssemblyHold = null;
            if (AssemblyLive.Owner == AssemblyOwner.Take)
                AssemblyLive.End();
            DefaultCategory.Log.Error($"[CineCam] The assembly of the take stopped after an error: {ex}");
            WriteRow(take, "warning", "assembly", "the assembly stopped after an error: " + ex.Message, t);
            return null;
        }
    }

    private static CameraPose? PlayAssembly(ActiveTake take, TakeAssembly settings, double start, double t)
    {
        AssemblyShow show = AssemblyLive.Show!;
        double planTime = Math.Min(t - start, show.Duration);
        AssemblyLive.PlanTime = planTime;
        foreach ((string name, string detail) in AssemblyTiming.Rows(show.Plan, take.AssemblyPlanTime, planTime))
        {
            WriteRow(take, "assembly", name, detail, t);
            ApiFeed.Assembly(name, detail, t);
            if (!ReferenceEquals(_take, take))
                return null;
        }

        take.AssemblyPlanTime = planTime;
        if (planTime >= show.Duration)
        {
            take.AssemblyDone = true;
            if (settings.Camera == AssemblyCameraMode.Auto && take.LastFrame is { } frame)
                take.AssemblyHold = (show.Focus, start, frame.ShotIndex);
            AssemblyLive.End();
            DefaultCategory.Log.Info($"[CineCam] The assembly of the take ended after {show.Duration:F1} s.");
            return HoldAssemblyCamera(take, t);
        }

        return settings.Camera == AssemblyCameraMode.Auto
            ? AssemblyLive.CameraInSite(show.Focus, take.Vehicle.Vehicle, planTime, take.Site, AssemblyCamera)
            : null;
    }

    private static CameraPose? GuardedHold(ActiveTake take, double t)
    {
        try
        {
            return HoldAssemblyCamera(take, t);
        }
        catch (Exception ex)
        {
            take.AssemblyHold = null;
            DefaultCategory.Log.Error($"[CineCam] The automatic assembly camera stopped after an error: {ex}");
            WriteRow(take, "warning", "assembly", "the automatic camera stopped after an error: " + ex.Message, t);
            return null;
        }
    }

    // After the assembly the automatic camera keeps turning about the whole vehicle until the next shot starts, so the end
    // of the assembly is no cut.
    private static CameraPose? HoldAssemblyCamera(ActiveTake take, double t)
    {
        if (take.AssemblyHold is not { } hold)
            return null;
        if (take.LastFrame?.ShotIndex != hold.Shot)
        {
            take.AssemblyHold = null;
            return null;
        }

        return AssemblyLive.CameraInSite(hold.Focus, take.Vehicle.Vehicle, t - hold.Start, take.Site, AssemblyCamera);
    }

    private static void EndAssembly()
    {
        if (AssemblyLive.Owner == AssemblyOwner.Take)
            AssemblyLive.End();
    }

    #endregion
}
