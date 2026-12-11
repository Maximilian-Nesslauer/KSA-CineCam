using System.Diagnostics;
using Brutal.Logging;
using CineCam.Director.Assembly;
using CineCam.Features.Replay;
using KSA;

namespace CineCam.Features.Assembly;

/// <summary>
/// Builds the copy of an assembly over several frames, so its start does not stop the game for a moment. The decode
/// and the input are made at once on the main thread, the plan, the camera focus and the crane on a worker thread (they
/// use no game type), and the copy is split into one part tree per full part a few parts per frame on the main thread.
/// </summary>
internal sealed class AssemblyBuild : IDisposable
{
    /// <summary>The splits of one frame stop after this many milliseconds. At least one part is split per frame.</summary>
    public const double SplitBudgetMs = 2.0;

    private readonly PartTree _tree;
    private readonly List<Part> _order;
    private readonly PartTree?[] _trees;
    private readonly Task<(AssemblyPlan Plan, AssemblyFocus Focus, AssemblyCrane Crane)> _planning;
    private int _next;
    private AssemblyShow? _show;
    private bool _closed;

    private AssemblyBuild(PartTree tree, List<Part> order, AssemblyInput input, AssemblyOptions options)
    {
        _tree = tree;
        _order = order;
        _trees = new PartTree?[order.Count];
        _next = order.Count - 1;
        Input = input;
        _planning = Task.Run(() =>
        {
            AssemblyPlan plan = AssemblyPlanner.Plan(input, options);
            return (plan, new AssemblyFocus(input, plan), new AssemblyCrane(input, plan));
        });
    }

    public AssemblyInput Input { get; }

    /// <summary>The finished copy, or null while it is built or after an error.</summary>
    public AssemblyShow? Show => _show;

    /// <summary>Why the copy could not be built, or null.</summary>
    public string? Error { get; private set; }

    /// <summary>
    /// Decodes a vehicle definition of <see cref="ReplayParts.Encode"/>, reads its input and starts the plan. Runs on
    /// the main thread. An error of the decode is thrown.
    /// </summary>
    public static AssemblyBuild Begin(string definition, string vehicle, string source, AssemblyOptions options, List<string> warnings)
    {
        PartTree tree = ReplayParts.Decode(definition, out int dropped);
        if (dropped > 0)
            warnings.Add($"{dropped} saved connections name connectors that the parts of this build do not have");
        try
        {
            // AttachedInternal.ResyncTransforms places an interior through the tree children of its host, which the
            // split takes away, so the interiors go to their places first.
            tree.EnsureDerived(DerivedData.AttachedInternals);
            // PartTree.Deserialize marks every derived data dirty, and PartTree.FlushDirtyDerived would build all of it,
            // the aerodynamics too, on the half split tree at the next frame. The last split marks it again.
            tree.TryClearDerivedDirty(DerivedData.All);
            List<Part> order = AssemblyInputBuilder.Order(tree);
            AssemblyInput input = AssemblyInputBuilder.Build(order, vehicle, source, warnings);
            return new AssemblyBuild(tree, order, input, options);
        }
        catch
        {
            tree.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Splits the next parts and returns the copy once every part is split and the plan is done, else null. With
    /// <paramref name="finish"/> it splits every part and waits for the plan, for a capture where the frames do not
    /// run in real time. An error sets <see cref="Error"/> and frees the parts. Runs on the main thread.
    /// </summary>
    public AssemblyShow? Advance(bool finish = false)
    {
        if (_show != null || Error != null || _closed)
            return _show;
        try
        {
            // Leaves first: in the reverse depth-first order every part still sits in the first tree when it is split
            // off, and its children already left, so each new tree holds one full part. PartTree.Split keeps the part
            // poses, which stay in the frame of the whole vehicle.
            long start = Stopwatch.GetTimestamp();
            bool first = true;
            while (_next >= 1 && (finish || first || Stopwatch.GetElapsedTime(start).TotalMilliseconds < SplitBudgetMs))
            {
                Part part = _order[_next];
                if (!_tree.Split(part, recomputeDerivedData: false) || part.Tree is not { } own)
                    throw new InvalidOperationException($"the part {part.Id} could not be split off");
                _trees[_next] = own;
                Prepare(own);
                _next--;
                first = false;
            }

            if (_next >= 1)
                return null;
            if (_next == 0)
            {
                _trees[0] = _tree;
                Prepare(_tree);
                _next = -1;
            }

            if (finish)
                _planning.Wait();
            if (!_planning.IsCompleted)
                return null;
            (AssemblyPlan plan, AssemblyFocus focus, AssemblyCrane crane) = _planning.GetAwaiter().GetResult();
            _show = new AssemblyShow(Input, plan, focus, crane, _trees);
            return _show;
        }
        catch (Exception ex)
        {
            Exception cause = ex is AggregateException { InnerException: { } inner } ? inner : ex;
            DefaultCategory.Log.Warning($"[CineCam] The assembly copy of {Input.Vehicle} could not be built: {cause}");
            Error = cause.Message;
            FreeParts();
            return null;
        }
    }

    // The trees are only drawn, so they build no aerodynamics on the worker pool. PartTree.RecomputeAllDerivedData only
    // marks the data, and PartTree.FlushDirtyDerived builds it in the next frame, so the cost spreads with the splits.
    private static void Prepare(PartTree tree)
    {
        tree.RecomputeAllDerivedData();
        tree.TryClearDerivedDirty(DerivedData.AeroMesh);
    }

    private void FreeParts()
    {
        _closed = true;
        foreach (PartTree? one in _trees)
        {
            if (one != null && !ReferenceEquals(one, _tree))
                one.Dispose();
        }

        Array.Clear(_trees);
        _tree.Dispose();
    }

    /// <summary>
    /// Frees the parts of a copy that was not finished. A finished copy belongs to its <see cref="AssemblyShow"/>. The
    /// worker thread only reads the game-free input, so a plan that still runs is left to end on its own.
    /// </summary>
    public void Dispose()
    {
        if (_show == null && !_closed)
            FreeParts();
        _closed = true;
    }
}
