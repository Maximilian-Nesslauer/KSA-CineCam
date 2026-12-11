using System.Diagnostics;
using Brutal.Logging;
using Brutal.Numerics;
using CineCam.Core;
using CineCam.Director;
using CineCam.Director.Assembly;
using CineCam.Features.Replay;
using CineCam.Features.Takes;
using KSA;

namespace CineCam.Features.Assembly;

/// <summary>Who plays the live assembly.</summary>
internal enum AssemblyOwner { None, Take, Quick }

/// <summary>
/// The assembly of a live vehicle: a split copy of the vehicle drawn from the part model hook in place of the
/// vehicle, which keeps standing where it is. A take or the quick camera owns it and moves its plan time.
/// </summary>
internal static class AssemblyLive
{
    private static AssemblyBuild? _build;
    private static AssemblyShow? _show;
    private static Vehicle? _vehicle;
    private static bool _hide;
    private static bool _crane;
    private static bool _drawFailed;

    public static AssemblyOwner Owner { get; private set; }

    /// <summary>The finished copy, or null while it is built.</summary>
    public static AssemblyShow? Show => _show;

    public static Vehicle? Vehicle => _vehicle;

    /// <summary>
    /// The plan time that the next frame draws. A negative time is before the start of the assembly, when nothing of
    /// the copy is drawn and the real vehicle shows.
    /// </summary>
    public static double PlanTime { get; set; } = -1.0;

    /// <summary>True from the start of a build to the end of the assembly.</summary>
    public static bool IsActive => _build != null;

    /// <summary>
    /// Starts to build the copy of a vehicle, or returns the reason why it cannot start. The copy is done some frames
    /// later, see <see cref="Advance"/>; until then the real vehicle shows.
    /// </summary>
    public static string? Begin(AssemblyOwner owner, Vehicle vehicle, AssemblyOptions options, bool hideVehicle, bool crane, List<string> warnings)
    {
        End();
        // The copy is drawn and the vehicle hidden from the hooks of the replay, so without them nothing would show.
        if (!ReplaySession.Available)
            return "the drawing hooks of the replay are off on this game build, see the log at the start of the game";
        if (vehicle.IsDisposed)
            return "the vehicle is gone";
        AssemblyBuild build;
        try
        {
            long started = Stopwatch.GetTimestamp();
            string definition = ReplayParts.Encode(vehicle.Parts);
            double encodeMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            build = AssemblyBuild.Begin(definition, vehicle.Id, "game", options, warnings);
            DefaultCategory.Log.Info(FormattableString.Invariant(
                $"[CineCam] The assembly copy of {vehicle.Id} starts: encode {encodeMs:F1} ms, decode and input {Stopwatch.GetElapsedTime(started).TotalMilliseconds - encodeMs:F1} ms."));
        }
        catch (Exception ex)
        {
            // The copy is only a part of the picture, so no error of the game code that builds it may end a take.
            DefaultCategory.Log.Warning($"[CineCam] The assembly copy of {vehicle.Id} could not be built: {ex}");
            return ex.Message;
        }

        _build = build;
        _vehicle = vehicle;
        _hide = hideVehicle;
        _crane = crane;
        _drawFailed = false;
        PlanTime = -1.0;
        Owner = owner;
        return null;
    }

    /// <summary>
    /// Builds the next parts of the copy and returns it once it is done, else null. A build that failed returns null
    /// with the reason in <paramref name="error"/>. With <paramref name="finish"/> the copy is done in this frame.
    /// </summary>
    public static AssemblyShow? Advance(out string? error, bool finish = false)
    {
        error = null;
        if (_show != null || _build is not { } build)
            return _show;
        _show = build.Advance(finish);
        error = build.Error;
        return _show;
    }

    /// <summary>Gives the real vehicle back and frees the copy. Safe to call at any time.</summary>
    public static void End()
    {
        AssemblyBuild? build = _build;
        AssemblyShow? show = _show;
        _build = null;
        _show = null;
        _vehicle = null;
        _hide = false;
        Owner = AssemblyOwner.None;
        PlanTime = -1.0;
        try
        {
            if (show != null)
                show.Dispose();
            else
                build?.Dispose();
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Error($"[CineCam] The parts of the assembly could not be freed: {ex.Message}");
        }
    }

    /// <summary>True while the copy replaces this vehicle in the main viewport.</summary>
    public static bool Hides(Vehicle vehicle) => _hide && _show != null && PlanTime >= 0.0 && ReferenceEquals(vehicle, _vehicle);

    /// <summary>Called from the part model hook of the main viewport.</summary>
    public static void Draw(IViewport viewport, int frameIndex)
    {
        if (_show is not { } show || _vehicle is not { } vehicle || _drawFailed || PlanTime < 0.0)
            return;
        if (vehicle.IsDisposed)
        {
            End();
            return;
        }

        try
        {
            double4x4 asmb2Ego = vehicle.GetMatrixAsmb2Ego(viewport.GetCamera());
            show.Draw(viewport, frameIndex, in asmb2Ego, PlanTime, _crane);
        }
        catch (Exception ex)
        {
            // The copy is a part of the picture, so an error gives the real vehicle back and the take goes on.
            _drawFailed = true;
            _hide = false;
            LogHelper.ErrorOnce("assembly-draw", $"[CineCam] The assembly stops drawing after an error, and the vehicle shows again: {ex}");
        }
    }

    /// <summary>
    /// The vehicle assembly frame in another frame, from an ECL point and direction map: the origin is the assembly
    /// origin and the axes are the body axes. Vehicle.GetMatrixAsmb2Ego puts the assembly origin at the centre of
    /// mass minus Vehicle.CenterOfMassAsmb, turned by Vehicle.Asmb2Ego, which is Body2Cce in the ECL axes.
    /// </summary>
    public static Basis3 AssemblyFrame(Vehicle vehicle, Func<double3, V3> point, Func<double3, V3> direction)
    {
        doubleQuat body2Cce = vehicle.Body2Cce;
        double3 origin = vehicle.GetPositionEcl() - vehicle.CenterOfMassAsmb.Transform(body2Cce);
        return new Basis3(point(origin), direction(double3.UnitX.Transform(body2Cce)),
            direction(double3.UnitY.Transform(body2Cce)), direction(double3.UnitZ.Transform(body2Cce)));
    }

    /// <summary>The automatic assembly camera of a focus at a plan time, in the site frame of a take.</summary>
    public static CameraPose? CameraInSite(AssemblyFocus focus, Vehicle vehicle, double planTime, SiteFrame site, AssemblyCameraOptions options)
    {
        if (vehicle.IsDisposed)
            return null;
        Basis3 frame = AssemblyFrame(vehicle, site.FromEcl, site.DirectionFromEcl);
        return PoseMath.ToSiteFrame(focus.Pose(planTime, options), frame);
    }
}
