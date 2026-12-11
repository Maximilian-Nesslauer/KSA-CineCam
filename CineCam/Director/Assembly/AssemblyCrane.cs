namespace CineCam.Director.Assembly;

/// <summary>
/// The crane of an assembly at one time, in the vehicle assembly frame (+X up): a cable that hangs from
/// <see cref="Top"/> above the vehicle down to the hook block, whose lower end is <see cref="Hook"/> on the top centre
/// of the piece that hangs on it, and a spreader beam across that top. Lengths are in metres.
/// </summary>
public readonly record struct CraneRig(V3 Top, V3 Hook, double HookSize, double BeamWidth, double CableRadius)
{
    /// <summary>The upper end of the hook block, where the cable ends.</summary>
    public V3 HookTop => Hook + V3.UnitX * (HookSize * 1.3);
}

/// <summary>
/// Where the crane of an assembly is: during each piece move that hangs on the crane (a lift over from the bay or a
/// slide in from the side) the hook holds the top centre of the moving pieces. It comes down from above the vehicle
/// before the move and goes up again after it.
/// </summary>
public sealed class AssemblyCrane
{
    /// <summary>The hook comes down this many seconds before a move and goes up this many seconds after it.</summary>
    public const double Lead = 1.2;

    /// <summary>The cable hangs from this share of the vehicle diagonal above the top of the vehicle.</summary>
    public const double CeilingDiagonal = 0.9;

    private readonly AssemblyInput _input;
    private readonly AssemblyPlan _plan;
    private readonly List<(AssemblyStep Step, int[] Keys)> _moves = [];
    private readonly double _ceiling;
    private readonly double _cableRadius;

    public AssemblyCrane(AssemblyInput input, AssemblyPlan plan)
    {
        _input = input;
        _plan = plan;
        Box3? whole = null;
        foreach (AssemblyPart part in input.Parts)
            whole = whole is Box3 b ? Box3.Union(b, part.Bounds) : part.Bounds;
        double diagonal = Math.Max(whole?.Diagonal ?? 1.0, 1.0);
        _ceiling = (whole?.Max.X ?? 0.0) + CeilingDiagonal * diagonal;
        _cableRadius = Math.Max(0.02, 0.0012 * diagonal);
        foreach (AssemblyStep step in plan.Steps)
        {
            if (!step.Crane)
                continue;
            int[] keys = step.Pieces.Where(id => id >= 0 && id < plan.Pieces.Count)
                .SelectMany(id => plan.Pieces[id].Parts).Where(k => k >= 0 && k < input.Parts.Count).Distinct().OrderBy(k => k).ToArray();
            if (keys.Length > 0)
                _moves.Add((step, keys));
        }

        // A tall piece can rise above the ceiling on its way, so the ceiling stays above the highest top of every move.
        foreach ((AssemblyStep step, int[] keys) in _moves)
        {
            for (int i = 0; i <= 24; i++)
                _ceiling = Math.Max(_ceiling, BoxAt(keys, step.Start + (step.End - step.Start) * i / 24.0).Max.X + 0.2 * diagonal);
        }
    }

    /// <summary>The number of moves that hang on the crane.</summary>
    public int Moves => _moves.Count;

    /// <summary>
    /// The crane at a plan time, or null when no move hangs on it then. Between two moves whose leads overlap, the hook
    /// goes over from the end of the first move to the start of the next, so it never jumps.
    /// </summary>
    public CraneRig? At(double time)
    {
        int best = -1, second = -1;
        for (int i = 0; i < _moves.Count; i++)
        {
            double away = Away(_moves[i].Step, time);
            if (away > Lead)
                continue;
            if (best < 0 || away < Away(_moves[best].Step, time))
            {
                second = best;
                best = i;
            }
            else if (second < 0 || away < Away(_moves[second].Step, time))
            {
                second = i;
            }
        }

        if (best < 0)
            return null;
        CraneRig first = Rig(_moves[best].Step, _moves[best].Keys, time);
        if (second < 0)
            return first;
        (AssemblyStep Step, int[] Keys) a = _moves[best], b = _moves[second];
        if (a.Step.Start > b.Step.Start)
            (a, b) = (b, a);
        if (time <= a.Step.End || time >= b.Step.Start || b.Step.Start - a.Step.End <= 1e-9)
            return first;
        CraneRig from = Rig(a.Step, a.Keys, time), to = Rig(b.Step, b.Keys, time);
        double w = Easing.Smootherstep((time - a.Step.End) / (b.Step.Start - a.Step.End));
        return new CraneRig(V3.Lerp(from.Top, to.Top, w), V3.Lerp(from.Hook, to.Hook, w), from.HookSize + (to.HookSize - from.HookSize) * w,
            from.BeamWidth + (to.BeamWidth - from.BeamWidth) * w, from.CableRadius);
    }

    private static double Away(AssemblyStep step, double time) =>
        time < step.Start ? step.Start - time : time > step.End ? time - step.End : 0.0;

    // The crane of one move: the hook on the top centre of its pieces, coming down before the move and going up after it.
    private CraneRig Rig(AssemblyStep step, int[] keys, double time)
    {
        Box3 now = BoxAt(keys, Math.Clamp(time, step.Start, step.End));
        Box3 landed = BoxAt(keys, step.End);
        double width = Math.Max(landed.Size.Y, landed.Size.Z);
        double hookSize = Math.Max(0.25, 0.12 * width);
        var hook = new V3(now.Max.X, now.Centre.Y, now.Centre.Z);
        if (time < step.Start)
            hook = hook with { X = _ceiling + (hook.X - _ceiling) * Easing.Smootherstep((time - (step.Start - Lead)) / Lead) };
        else if (time > step.End)
            hook = hook with { X = hook.X + (_ceiling - hook.X) * Easing.Smootherstep((time - step.End) / Lead) };
        var top = new V3(_ceiling + hookSize * 2.0, hook.Y, hook.Z);
        return new CraneRig(top, hook, hookSize, Math.Max(0.6, 0.85 * width), _cableRadius);
    }

    private Box3 BoxAt(int[] keys, double time)
    {
        Box3? box = null;
        foreach (int key in keys)
        {
            PartPose pose = _plan.Evaluate(key, time);
            Box3 part = _input.Parts[key].Bounds.Transformed(pose.Q, pose.T);
            box = box is Box3 b ? Box3.Union(b, part) : part;
        }

        return box!.Value;
    }
}
