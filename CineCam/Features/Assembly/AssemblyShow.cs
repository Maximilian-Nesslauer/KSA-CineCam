using Brutal.Numerics;
using CineCam.Core;
using CineCam.Director.Assembly;
using KSA;

namespace CineCam.Features.Assembly;

/// <summary>
/// A decoded copy of a vehicle, split into one part tree per full part, that draws each part at the offset of the
/// assembly plan. The trees belong to no vehicle, so nothing of the flight moves; the real vehicle stays where it is.
/// </summary>
internal sealed class AssemblyShow : IDisposable
{
    private readonly PartTree?[] _trees;
    private bool _craneFailed;

    /// <summary>Takes the trees of a finished <see cref="AssemblyBuild"/>, one per full part in the order of the input keys.</summary>
    public AssemblyShow(AssemblyInput input, AssemblyPlan plan, AssemblyFocus focus, AssemblyCrane crane, PartTree?[] trees)
    {
        Input = input;
        Plan = plan;
        Focus = focus;
        Crane = crane;
        _trees = trees;
    }

    public AssemblyInput Input { get; }

    public AssemblyPlan Plan { get; }

    public AssemblyFocus Focus { get; }

    public AssemblyCrane Crane { get; }

    public double Duration => Plan.Duration;

    /// <summary>
    /// Draws the parts that show at a plan time, with the assembly frame of the vehicle in the camera frame, and with
    /// <paramref name="crane"/> the cable and the hook of the crane.
    /// </summary>
    public void Draw(IViewport viewport, int frameIndex, in double4x4 asmb2Ego, double planTime, bool crane)
    {
        if (crane && !_craneFailed && Crane.At(planTime) is { } rig)
        {
            try
            {
                CraneDraw.Draw(rig, in asmb2Ego, viewport, frameIndex);
            }
            catch (Exception ex)
            {
                // The cable is the smallest part of the picture, so an error of the game renderer leaves it out and the parts still show.
                _craneFailed = true;
                LogHelper.ErrorOnce("assembly-crane", $"[CineCam] The crane of the assembly is left out after an error: {ex}");
            }
        }

        for (int key = 0; key < _trees.Length; key++)
        {
            PartPose pose = Plan.Evaluate(key, planTime);
            if (!pose.Visible || _trees[key] is not { } tree)
                continue;
            double4x4 matrix = double4x4.CreateFromQuaternion(AssemblyInputBuilder.ToQuat(pose.Q))
                * double4x4.CreateTranslation(AssemblyInputBuilder.ToDouble3(pose.T)) * asmb2Ego;
            tree.UpdateRenderData(in matrix, false, viewport, frameIndex);
        }
    }

    /// <summary>How many parts show at a plan time.</summary>
    public int VisibleCount(double planTime)
    {
        int count = 0;
        for (int key = 0; key < _trees.Length; key++)
        {
            if (Plan.Evaluate(key, planTime).Visible)
                count++;
        }

        return count;
    }

    public void Dispose()
    {
        for (int i = 0; i < _trees.Length; i++)
        {
            _trees[i]?.Dispose();
            _trees[i] = null;
        }
    }
}
