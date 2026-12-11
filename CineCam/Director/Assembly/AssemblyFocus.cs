namespace CineCam.Director.Assembly;

/// <summary>The look of the automatic assembly camera. Angles are in degrees.</summary>
public sealed class AssemblyCameraOptions
{
    /// <summary>The azimuth of a plan without a bay, side pieces or ground gear, 0 is +Z and 90 is +Y as for an orbit shot.</summary>
    public double StartDeg { get; set; } = 210.0;

    /// <summary>The camera turns at least this many degrees about the vehicle from the first step to the last.</summary>
    public double DriftDeg { get; set; } = 30.0;

    /// <summary>The angle of the camera above the plane across the vehicle axis when the focus is tall, such as a standing stack.</summary>
    public double ElevationTallDeg { get; set; } = 4.0;

    /// <summary>The angle of the camera above that plane when the focus is flat, such as a stage that lies on the ground.</summary>
    public double ElevationFlatDeg { get; set; } = 16.0;

    /// <summary>Vertical field of view.</summary>
    public double Fov { get; set; } = 36.0;

    /// <summary>The width of the picture over its height, used to fit the focus across the picture.</summary>
    public double Aspect { get; set; } = 16.0 / 9.0;

    /// <summary>The share of the picture height or width that the focus box fills.</summary>
    public double Fill { get; set; } = 0.85;

    /// <summary>The camera stays this many metres above the lowest part of the vehicle.</summary>
    public double GroundClearance { get; set; } = 2.0;

    public double MinDistance { get; set; } = 6.0;
}

/// <summary>The smoothed focus of the assembly camera at one time: a box about a centre and the elevation of the view.</summary>
public readonly record struct AssemblyFrame(V3 Centre, V3 Half, double ElevationDeg);

/// <summary>
/// The automatic assembly camera, a function of the plan time, so a live take, a replay and a render give the same
/// pictures. Each step has a focus box: a part step looks at the place where its parts land with the parts around
/// that place, so a part flies in from outside the picture; a piece move or the raise of the first stage keeps the
/// whole of its remaining way, the place where it lands and, for a crane lift or a slide, the whole stack in the
/// picture, with room above the piece for the hook. The boxes are sampled over the plan and smoothed: the centre
/// with a Gaussian window, the size with the largest need of a window that looks ahead before the same smoothing, so
/// the camera widens before a large move starts and never cuts it off. The camera turns slowly about the vehicle
/// from a view across the bay, where pieces lie and wait, to a three-quarter view of the finished vehicle, and its
/// elevation follows the shape of the focus. Everything is in the vehicle assembly frame, +X up.
/// </summary>
public sealed class AssemblyFocus
{
    public const double SampleStep = 0.1;

    /// <summary>The standard deviation in seconds of the Gaussian window of the centre.</summary>
    public const double CentreSmoothSeconds = 0.9;

    /// <summary>The standard deviation in seconds of the Gaussian window of the size.</summary>
    public const double SizeSmoothSeconds = 0.5;

    /// <summary>The size of a time covers the focus boxes of this many seconds before it.</summary>
    public const double SizeBackSeconds = 0.3;

    /// <summary>The size of a time covers the focus boxes of this many seconds after it.</summary>
    public const double SizeAheadSeconds = 0.6;

    /// <summary>The logarithm of the size changes by at most this much per second, so the camera moves in and out at a calm pace.</summary>
    public const double SizeRate = 0.7;

    /// <summary>The camera keeps a wide view over a close-up of less than twice this many seconds between two wide views.</summary>
    public const double CloseSeconds = 1.0;

    /// <summary>The standard deviation in seconds of the Gaussian window of the elevation.</summary>
    public const double ElevationSmoothSeconds = 1.5;

    /// <summary>The focus of a step starts this many seconds before the step.</summary>
    public const double StepLead = 0.6;

    /// <summary>The focus of a step stays this many seconds after the step.</summary>
    public const double StepTail = 0.4;

    /// <summary>
    /// The focus holds the last step this many seconds after it ends and then grows to the whole vehicle in
    /// <see cref="RevealSeconds"/>, so the camera pulls back from the last part to the finished vehicle.
    /// </summary>
    public const double RevealDelay = 1.0;

    /// <summary>
    /// The seconds in which the focus grows from the last step to the whole vehicle. The centre moves with the size,
    /// so the camera does not pull back past the vehicle while its aim still follows.
    /// </summary>
    public const double RevealSeconds = 2.0;

    /// <summary>The samples go on this many seconds after the plan, so the camera has settled when the plan ends.</summary>
    public const double SettleSeconds = 4.0;

    // The share of the height of a lifted piece that stays free above it for the hook of the crane.
    private const double HookRoom = 0.1;

    // A part step frames at most this share of the vehicle diagonal of a long part, at the end where it joins.
    private const double TallShare = 0.35;

    // The way of a moving piece is sampled at this step in seconds.
    private const double PathStep = 0.25;

    private readonly V3[] _centre;
    private readonly V3[] _half;
    private readonly double[] _elevation;
    private readonly Box3[] _raw;
    private readonly double _driftEnd;

    public AssemblyFocus(AssemblyInput input, AssemblyPlan plan, AssemblyCameraOptions? options = null)
    {
        options ??= new AssemblyCameraOptions();
        Ground = input.Parts.Count > 0 ? input.Parts.Min(p => p.BoundsMin.X) : 0.0;
        Bay = BayOf(plan);
        Box3 whole = WholeBox(input);
        double diagonal = Math.Max(whole.Diagonal, 1.0);
        LastStepEnd = plan.Steps.Count > 0 ? plan.Steps.Max(s => s.End) : 0.0;
        _driftEnd = Math.Max(LastStepEnd, 1.0);
        (StartAzimuthDeg, EndAzimuthDeg) = Azimuths(input, plan, options);

        int count = Math.Max(2, (int)Math.Ceiling((Math.Max(plan.Duration, 0.0) + SettleSeconds) / SampleStep) + 1);
        var shots = new StepShot[plan.Steps.Count];
        for (int i = 0; i < shots.Length; i++)
            shots[i] = new StepShot(input, plan, plan.Steps[i], diagonal);
        // The first part comes in while the rest of the picture is still empty, so the camera frames its whole way.
        if (shots.Length > 0)
            shots.MinBy(s => s.Step.Start)!.ShowsWay = true;

        var raw = new Box3[count];
        _raw = raw;
        var rawElevation = new double[count];
        double minSize = Math.Max(1.0, 0.08 * diagonal);
        for (int i = 0; i < count; i++)
        {
            Box3 box = Intent(input, plan, shots, i * SampleStep, whole, diagonal);
            raw[i] = AtLeast(box, minSize);
            rawElevation[i] = ElevationOf(raw[i], options);
        }

        _centre = new V3[count];
        _half = new V3[count];
        _elevation = new double[count];
        double[] cx = Smooth(raw.Select(b => b.Centre.X).ToArray(), CentreSmoothSeconds);
        double[] cy = Smooth(raw.Select(b => b.Centre.Y).ToArray(), CentreSmoothSeconds);
        double[] cz = Smooth(raw.Select(b => b.Centre.Z).ToArray(), CentreSmoothSeconds);
        // From the start of the pull back to the whole vehicle the centre goes over to the centre of the raw box, which
        // already moves on a smooth curve. The smoothed centre would lag behind it and come to rest only seconds after
        // the size, so the box about it would have to grow past the vehicle on the far side and shrink again.
        RevealStart = plan.Steps.Count > 0 ? StartOfReveal(LastStepEnd, plan.Duration) : double.PositiveInfinity;
        double reveal = RevealStart;
        for (int i = 0; i < count; i++)
        {
            var smooth = new V3(cx[i], cy[i], cz[i]);
            double toRaw = Easing.Smootherstep((i * SampleStep - reveal) / RevealSeconds);
            _centre[i] = V3.Lerp(smooth, raw[i].Centre, toRaw);
        }

        // The size of a sample is the largest reach from its smoothed centre to the boxes of a window around it. The
        // size then grows early enough and shrinks late enough that its logarithm changes at most at SizeRate, so the
        // camera has widened when a piece starts a long move, and the smoothing that follows only rounds the corners.
        int back = (int)Math.Ceiling(SizeBackSeconds / SampleStep);
        int ahead = (int)Math.Ceiling(SizeAheadSeconds / SampleStep);
        var hx = new double[count];
        var hy = new double[count];
        var hz = new double[count];
        for (int i = 0; i < count; i++)
        {
            V3 c = _centre[i];
            double x = 0.0, y = 0.0, z = 0.0;
            for (int j = Math.Max(0, i - back); j <= Math.Min(count - 1, i + ahead); j++)
            {
                x = Math.Max(x, Math.Max(raw[j].Max.X - c.X, c.X - raw[j].Min.X));
                y = Math.Max(y, Math.Max(raw[j].Max.Y - c.Y, c.Y - raw[j].Min.Y));
                z = Math.Max(z, Math.Max(raw[j].Max.Z - c.Z, c.Z - raw[j].Min.Z));
            }

            hx[i] = Math.Log(Math.Max(x, 0.1));
            hy[i] = Math.Log(Math.Max(y, 0.1));
            hz[i] = Math.Log(Math.Max(z, 0.1));
        }

        // The size never grows past its value at rest after the start of the pull back, so the camera moves back to its
        // last view and stops there instead of moving past it and in again.
        int tail = double.IsPositiveInfinity(reveal) ? count : Math.Clamp((int)Math.Floor(reveal / SampleStep), 0, count);
        NoOvershoot(hx, tail);
        NoOvershoot(hy, tail);
        NoOvershoot(hz, tail);
        hx = Smooth(Calm(Close(hx)), SizeSmoothSeconds);
        hy = Smooth(Calm(Close(hy)), SizeSmoothSeconds);
        hz = Smooth(Calm(Close(hz)), SizeSmoothSeconds);
        double[] elevation = Smooth(rawElevation, ElevationSmoothSeconds);
        for (int i = 0; i < count; i++)
        {
            _half[i] = new V3(Math.Exp(hx[i]), Math.Exp(hy[i]), Math.Exp(hz[i]));
            _elevation[i] = elevation[i];
        }
    }

    /// <summary>
    /// The side across the vehicle axis where pieces wait or the first stage lies, or null when the plan moves no piece
    /// there: the given bay of the options, else the mean direction of the build spots of the stage, payload and
    /// other pieces and of the lying base piece.
    /// </summary>
    public V3? Bay { get; }

    /// <summary>The lowest point of the vehicle along +X, the ground of the pad.</summary>
    public double Ground { get; }

    /// <summary>
    /// The plan time at which the focus starts to grow to the whole vehicle: <see cref="RevealDelay"/> after the last
    /// step, but early enough that the pull back is done when the plan ends, and never before the last step ends.
    /// </summary>
    public double RevealStart { get; }

    private static double StartOfReveal(double lastEnd, double duration) =>
        Math.Max(lastEnd, Math.Min(lastEnd + RevealDelay, duration - RevealSeconds));

    /// <summary>The end of the last step, when the camera has turned to its view of the finished vehicle.</summary>
    public double LastStepEnd { get; }

    /// <summary>The azimuth of the camera at the start, in degrees, 0 is +Z and 90 is +Y.</summary>
    public double StartAzimuthDeg { get; }

    /// <summary>The azimuth of the camera from the end of the last step on.</summary>
    public double EndAzimuthDeg { get; }

    /// <summary>The smoothed focus at a plan time, held at both ends.</summary>
    /// <summary>The focus box of the sample at or before a plan time, before the smoothing.</summary>
    public Box3 RawAt(double time) => _raw[Math.Clamp((int)Math.Floor(time / SampleStep), 0, _raw.Length - 1)];

    public AssemblyFrame At(double time)
    {
        double f = Math.Clamp(time / SampleStep, 0.0, _centre.Length - 1);
        int i = Math.Min((int)Math.Floor(f), _centre.Length - 2);
        double share = f - i;
        return new AssemblyFrame(V3.Lerp(_centre[i], _centre[i + 1], share), V3.Lerp(_half[i], _half[i + 1], share),
            _elevation[i] + (_elevation[i + 1] - _elevation[i]) * share);
    }

    /// <summary>The azimuth of the camera at a plan time in degrees: a slow turn with a smooth start and stop.</summary>
    public double AzimuthDeg(double time) =>
        StartAzimuthDeg + (EndAzimuthDeg - StartAzimuthDeg) * Easing.Smootherstep(time / _driftEnd);

    /// <summary>
    /// The camera at a plan time, in the vehicle assembly frame with <see cref="PoseFrame.Vehicle"/>: it looks at the
    /// focus centre from the azimuth and elevation of the time, at the distance at which the focus box fills the
    /// share of the picture. After the plan the camera holds its last view.
    /// </summary>
    public CameraPose Pose(double time, AssemblyCameraOptions options)
    {
        AssemblyFrame frame = At(time);
        double azimuth = AzimuthDeg(time) * Math.PI / 180.0;
        double elevation = frame.ElevationDeg * Math.PI / 180.0;
        var across = new V3(0.0, Math.Sin(azimuth), Math.Cos(azimuth));
        V3 back = across * Math.Cos(elevation) + V3.UnitX * Math.Sin(elevation);
        double distance = Math.Max(FitDistance(frame.Half, back, options), options.MinDistance);
        V3 position = frame.Centre + back * distance;
        double floor = Ground + options.GroundClearance;
        if (position.X < floor)
            position = position with { X = floor };
        return new CameraPose(PoseFrame.Vehicle, position, frame.Centre, V3.UnitX, options.Fov);
    }

    // The distance from the centre along the back direction at which every corner of the box about the centre lies
    // inside the share of the picture.
    private static double FitDistance(V3 half, V3 back, AssemblyCameraOptions options)
    {
        double tanV = Math.Tan(Math.Clamp(options.Fov, 5.0, 120.0) * Math.PI / 360.0) * Math.Clamp(options.Fill, 0.1, 1.0);
        double tanH = tanV * Math.Clamp(options.Aspect, 0.3, 4.0);
        V3 right = V3.Cross(back, V3.UnitX).NormalizedOr(V3.UnitY);
        V3 up = V3.Cross(right, back).NormalizedOr(V3.UnitX);
        double distance = 0.0;
        for (int i = 0; i < 8; i++)
        {
            var corner = new V3((i & 1) == 0 ? -half.X : half.X, (i & 2) == 0 ? -half.Y : half.Y, (i & 4) == 0 ? -half.Z : half.Z);
            double toward = V3.Dot(corner, back);
            distance = Math.Max(distance, toward + Math.Abs(V3.Dot(corner, right)) / tanH);
            distance = Math.Max(distance, toward + Math.Abs(V3.Dot(corner, up)) / tanV);
        }

        return distance;
    }

    #region Focus boxes

    // The parts that a step moves, the box where they land and, for a piece move or a raise, the boxes of their way.
    private sealed class StepShot
    {
        public StepShot(AssemblyInput input, AssemblyPlan plan, AssemblyStep step, double diagonal)
        {
            Step = step;
            var moving = new HashSet<int>(step.Parts);
            bool pieceMove = step.Kind is StepKind.Piece or StepKind.Erect;
            if (pieceMove)
            {
                foreach (int id in step.Pieces)
                {
                    if (id >= 0 && id < plan.Pieces.Count)
                        moving.UnionWith(plan.Pieces[id].Parts);
                }
            }

            Moving = moving.Where(k => k >= 0 && k < input.Parts.Count).OrderBy(k => k).ToArray();
            Landing = BoxAt(input, plan, Moving, step.End) ?? new Box3(V3.Zero, V3.Zero);
            if (!pieceMove && BoxAt(input, plan, Moving, step.Start) is Box3 from)
                Landing = JointEnd(Landing, from.Centre - Landing.Centre, TallShare * diagonal);

            // A crane lift or a slide of a built piece shows the stack that it joins; pieces of one part each that
            // move, such as cubes or fairing halves, and the raise of the first stage show the place around them.
            ShowsStack = step.Kind == StepKind.Piece && step.Pieces.Any(id => id >= 0 && id < plan.Pieces.Count && plan.Pieces[id].Parts.Count > 1);
            Room = ShowsStack ? HookRoom * Landing.Size.X : 0.0;
            if (!pieceMove)
                return;
            var times = new List<double>();
            for (double t = step.Start; t < step.End; t += PathStep)
                times.Add(t);
            times.Add(step.End);
            PathTimes = times.ToArray();
            Suffix = new Box3[PathTimes.Length];
            Box3? union = null;
            for (int k = PathTimes.Length - 1; k >= 0; k--)
            {
                Box3 box = BoxAt(input, plan, Moving, PathTimes[k]) ?? Landing;
                union = union is Box3 u ? Box3.Union(u, box) : box;
                Suffix[k] = union.Value;
            }
        }

        // A part longer than the cap, such as a tower that comes down from above, is framed at the end where it joins
        // its neighbour, the end away from where it comes from, so the shot stays close and the part slides into it.
        private static Box3 JointEnd(Box3 box, V3 from, double cap)
        {
            V3 min = box.Min, max = box.Max;
            if (max.X - min.X > cap)
                (min, max) = from.X > 0.0 ? (min, max with { X = min.X + cap }) : (min with { X = max.X - cap }, max);
            if (max.Y - min.Y > cap)
                (min, max) = from.Y > 0.0 ? (min, max with { Y = min.Y + cap }) : (min with { Y = max.Y - cap }, max);
            if (max.Z - min.Z > cap)
                (min, max) = from.Z > 0.0 ? (min, max with { Z = min.Z + cap }) : (min with { Z = max.Z - cap }, max);
            return new Box3(min, max);
        }

        public AssemblyStep Step { get; }

        public int[] Moving { get; }

        public Box3 Landing { get; }

        public bool ShowsStack { get; }

        public double Room { get; }

        public double[]? PathTimes { get; }

        /// <summary>True when a part step frames the parts where they are now as well as where they land.</summary>
        public bool ShowsWay { get; set; }

        public Box3[]? Suffix { get; }

        // The box of the step at a time: the landing place, and for a move the rest of its way from now.
        public Box3 Core(AssemblyInput input, AssemblyPlan plan, double time)
        {
            if (PathTimes == null || Suffix == null)
            {
                return ShowsWay && BoxAt(input, plan, Moving, Math.Clamp(time, Step.Start, Step.End)) is Box3 here
                    ? Box3.Union(Landing, here)
                    : Landing;
            }

            double now = Math.Clamp(time, Step.Start, Step.End);
            Box3 box = Landing;
            if (BoxAt(input, plan, Moving, now) is Box3 current)
                box = Box3.Union(box, current);
            int k = Array.FindIndex(PathTimes, t => t > now);
            if (k >= 0)
                box = Box3.Union(box, Suffix[k]);
            return Room > 0.0 ? box with { Max = box.Max with { X = box.Max.X + Room } } : box;
        }
    }

    // The focus box of a plan time before smoothing.
    private static Box3 Intent(AssemblyInput input, AssemblyPlan plan, StepShot[] shots, double time, Box3 whole, double diagonal)
    {
        if (shots.Length == 0)
            return whole;
        double reveal = StartOfReveal(shots.Max(s => s.Step.End), plan.Duration);
        if (time > reveal)
        {
            Box3 last = Intent(input, plan, shots, reveal, whole, diagonal);
            double f = Easing.Smootherstep((time - reveal) / RevealSeconds);
            return new Box3(V3.Lerp(last.Min, whole.Min, f), V3.Lerp(last.Max, whole.Max, f));
        }

        var active = shots.Where(s => time >= s.Step.Start - StepLead && time <= s.Step.End + StepTail).ToList();
        double at = time;
        if (active.Count == 0)
        {
            // Before the first step the camera already looks at it, and between steps it holds the step that ended last.
            StepShot? before = shots.Where(s => s.Step.End < time).OrderBy(s => s.Step.End).LastOrDefault();
            StepShot first = shots.OrderBy(s => s.Step.Start).First();
            active.Add(before ?? first);
            at = before?.Step.End ?? first.Step.Start;
        }

        Box3? core = null;
        bool stack = false;
        var moving = new HashSet<int>();
        foreach (StepShot shot in active)
        {
            Box3 box = shot.Core(input, plan, at);
            core = core is Box3 c ? Box3.Union(c, box) : box;
            stack |= shot.ShowsStack;
            moving.UnionWith(shot.Moving);
        }

        Box3 focus = core!.Value;
        double reach = Math.Max(0.5 * Math.Max(focus.Size.X, Math.Max(focus.Size.Y, focus.Size.Z)), 0.06 * diagonal);
        var near = new Box3(focus.Min - new V3(reach, reach, reach), focus.Max + new V3(reach, reach, reach));
        Box3 result = focus;
        foreach (AssemblyPart part in input.Parts)
        {
            if (moving.Contains(part.Key))
                continue;
            PartPose pose = plan.Evaluate(part.Key, at);
            if (!pose.Visible)
                continue;
            Box3 box = part.Bounds.Transformed(pose.Q, pose.T);
            if (stack)
                result = Box3.Union(result, box);
            else if (Intersect(box, near) is Box3 inside)
                result = Box3.Union(result, inside);
        }

        return result;
    }

    private static Box3? BoxAt(AssemblyInput input, AssemblyPlan plan, int[] keys, double time)
    {
        Box3? box = null;
        foreach (int key in keys)
        {
            PartPose pose = plan.Evaluate(key, time);
            Box3 now = input.Parts[key].Bounds.Transformed(pose.Q, pose.T);
            box = box is Box3 b ? Box3.Union(b, now) : now;
        }

        return box;
    }

    private static Box3? Intersect(Box3 a, Box3 b)
    {
        var min = new V3(Math.Max(a.Min.X, b.Min.X), Math.Max(a.Min.Y, b.Min.Y), Math.Max(a.Min.Z, b.Min.Z));
        var max = new V3(Math.Min(a.Max.X, b.Max.X), Math.Min(a.Max.Y, b.Max.Y), Math.Min(a.Max.Z, b.Max.Z));
        return min.X <= max.X && min.Y <= max.Y && min.Z <= max.Z ? new Box3(min, max) : null;
    }

    // Grows a box about its centre to at least a size along every axis, so a small part fills no more than a close-up.
    private static Box3 AtLeast(Box3 box, double size)
    {
        V3 c = box.Centre;
        V3 h = box.Size * 0.5;
        var half = new V3(Math.Max(h.X, size * 0.5), Math.Max(h.Y, size * 0.5), Math.Max(h.Z, size * 0.5));
        return new Box3(c - half, c + half);
    }

    // A flat focus, such as a stage that lies on the ground, is seen from higher up than a tall stack.
    private static double ElevationOf(Box3 box, AssemblyCameraOptions options)
    {
        V3 size = box.Size;
        double across = Math.Max(size.Y, size.Z);
        double flat = Math.Clamp((across / Math.Max(size.X, 1e-3) - 0.5) / 1.5, 0.0, 1.0);
        return options.ElevationTallDeg + (options.ElevationFlatDeg - options.ElevationTallDeg) * flat;
    }

    // Lowers every value from the index on to the smallest value that follows it, so the values after the index only grow
    // toward the last value.
    private static void NoOvershoot(double[] values, int from)
    {
        for (int i = values.Length - 2; i >= from; i--)
            values[i] = Math.Min(values[i], values[i + 1]);
    }

    // The lowest curve on or above the values whose slope stays within SizeRate per second.
    private static double[] Calm(double[] values)
    {
        double drop = SizeRate * SampleStep;
        var result = (double[])values.Clone();
        for (int i = result.Length - 2; i >= 0; i--)
            result[i] = Math.Max(result[i], result[i + 1] - drop);
        for (int i = 1; i < result.Length; i++)
            result[i] = Math.Max(result[i], result[i - 1] - drop);
        return result;
    }

    // Fills every dip of the values that is shorter than twice CloseSeconds (a closing: the largest value of a window,
    // then the smallest of those), so the camera does not move in for a short close-up between two wide views.
    private static double[] Close(double[] values)
    {
        int reach = (int)Math.Ceiling(CloseSeconds / SampleStep);
        double[] wide = Window(values, reach, Math.Max);
        return Window(wide, reach, Math.Min);
    }

    private static double[] Window(double[] values, int reach, Func<double, double, double> pick)
    {
        var result = new double[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            double v = values[i];
            for (int j = Math.Max(0, i - reach); j <= Math.Min(values.Length - 1, i + reach); j++)
                v = pick(v, values[j]);
            result[i] = v;
        }

        return result;
    }

    private static double[] Smooth(double[] values, double sigmaSeconds)
    {
        int reach = (int)Math.Ceiling(3.0 * sigmaSeconds / SampleStep);
        var weights = new double[reach + 1];
        for (int k = 0; k <= reach; k++)
        {
            double s = k * SampleStep / sigmaSeconds;
            weights[k] = Math.Exp(-0.5 * s * s);
        }

        var result = new double[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            double sum = 0.0, weight = 0.0;
            for (int k = -reach; k <= reach; k++)
            {
                // The ends hold their value, so the smoothing does not pull the first and last samples inward.
                int j = Math.Clamp(i + k, 0, values.Length - 1);
                double w = weights[Math.Abs(k)];
                sum += values[j] * w;
                weight += w;
            }

            result[i] = sum / weight;
        }

        return result;
    }

    #endregion

    #region Azimuth

    // The azimuths in degrees of the start and the end. The start looks across the bay, where the first stage lies
    // and pieces wait, and across the side pieces, so neither hides behind the stack. The end is the view of the
    // finished vehicle closest to the start in which the side pieces stand apart and the ground gear stands behind
    // and beside the vehicle, a three-quarter view. The turn between them is at least DriftDeg.
    private static (double Start, double End) Azimuths(AssemblyInput input, AssemblyPlan plan, AssemblyCameraOptions options)
    {
        V3? bayDirection = BayOf(plan);
        double? bay = bayDirection is V3 b ? AzimuthOf(b) : null;
        bool lying = plan.Steps.Any(s => s.Kind == StepKind.Erect);
        var sides = new List<double>();
        var grounds = new List<double>();
        Box3? body = null;
        foreach (AssemblyPiece piece in plan.Pieces)
        {
            if (piece.Kind == PieceKind.Ground || PieceBox(input, piece) is not Box3 box)
                continue;
            body = body is Box3 u ? Box3.Union(u, box) : box;
        }

        V3 axis = body?.Centre ?? V3.Zero;
        double radius = Math.Max(body?.Radius ?? 1.0, 0.5);
        foreach (AssemblyPiece piece in plan.Pieces)
        {
            if (piece.Kind is not (PieceKind.Ground or PieceKind.Side) || PieceBox(input, piece) is not Box3 box)
                continue;
            var offset = new V3(0.0, box.Centre.Y - axis.Y, box.Centre.Z - axis.Z);
            if (offset.Length < 0.2 * radius)
                continue;
            (piece.Kind == PieceKind.Ground ? grounds : sides).Add(AzimuthOf(offset));
        }

        if (bay == null && sides.Count == 0 && grounds.Count == 0)
            return Spread(options.StartDeg, options.StartDeg, options.DriftDeg);

        double Build(double a)
        {
            double score = 0.0;
            if (bay is double y)
                score += (lying ? 2.5 : 1.5) * AbsSin(a - y) + 0.4 * Cos(a - y);
            foreach (double s in sides)
                score += AbsSin(a - s);
            foreach (double g in grounds)
                score += 0.5 * AbsSin(a - g) - 2.0 * Math.Max(0.0, Cos(a - g) - 0.2);
            return score;
        }

        double Finish(double a)
        {
            double score = bay is double y ? 0.4 * Cos(a - y) : 0.0;
            foreach (double s in sides)
                score += AbsSin(a - s);
            // The ground gear stands 120 degrees around from the camera, behind and beside the vehicle.
            foreach (double g in grounds)
                score -= 1.5 * Math.Abs(Cos(a - g) + 0.5);
            return score;
        }

        double start = Best(Build);
        double bestEnd = Enumerable.Range(0, 360).Max(d => Finish(d));
        double end = Enumerable.Range(0, 360).Where(d => Finish(d) >= bestEnd - 0.15)
            .OrderBy(d => Math.Abs(Wrap(d - start))).ThenBy(d => d).First();
        return Spread(start, start + Wrap(end - start), options.DriftDeg);
    }

    // Widens a turn to at least the drift, half at each end, so the camera always moves a little.
    private static (double Start, double End) Spread(double start, double end, double drift)
    {
        double turn = end - start;
        if (Math.Abs(turn) >= drift)
            return (start, end);
        double sign = turn >= 0.0 ? 1.0 : -1.0;
        double extra = (drift - Math.Abs(turn)) * 0.5;
        return (start - sign * extra, end + sign * extra);
    }

    private static double Best(Func<double, double> score)
    {
        int best = 0;
        double top = double.MinValue;
        for (int d = 0; d < 360; d++)
        {
            double s = score(d);
            if (s > top + 1e-9)
            {
                top = s;
                best = d;
            }
        }

        return best;
    }

    private static Box3? PieceBox(AssemblyInput input, AssemblyPiece piece)
    {
        Box3? box = null;
        foreach (int key in piece.Parts)
        {
            if (key < 0 || key >= input.Parts.Count)
                continue;
            Box3 part = input.Parts[key].Bounds;
            box = box is Box3 b ? Box3.Union(b, part) : part;
        }

        return box;
    }

    private static double AzimuthOf(V3 across) => Math.Atan2(across.Y, across.Z) * 180.0 / Math.PI;

    private static double AbsSin(double degrees) => Math.Abs(Math.Sin(degrees * Math.PI / 180.0));

    private static double Cos(double degrees) => Math.Cos(degrees * Math.PI / 180.0);

    // An angle in degrees in (-180, 180].
    private static double Wrap(double degrees)
    {
        double a = degrees % 360.0;
        if (a > 180.0)
            a -= 360.0;
        else if (a <= -180.0)
            a += 360.0;
        return a;
    }

    private static V3? BayOf(AssemblyPlan plan)
    {
        if (plan.Options.Bay is V3 given && new V3(0.0, given.Y, given.Z).Length > 1e-6)
            return new V3(0.0, given.Y, given.Z).NormalizedOr(-V3.UnitZ);
        V3 sum = V3.Zero;
        foreach (AssemblyPiece piece in plan.Pieces)
        {
            if (piece.Kind is PieceKind.Stage or PieceKind.Payload or PieceKind.Other)
            {
                var across = new V3(0.0, piece.Spot.T.Y, piece.Spot.T.Z);
                if (across.Length > 1e-3)
                    sum += across.NormalizedOr(V3.Zero);
            }

            if (plan.PieceTracks.TryGetValue(piece.Id, out List<AssemblySegment>? track) && track.Count > 0 && track[0].From.Q.Angle > 1e-3)
            {
                V3 lying = track[0].From.Q.Rotate(V3.UnitX);
                var across = new V3(0.0, lying.Y, lying.Z);
                if (across.Length > 1e-3)
                    sum += across.NormalizedOr(V3.Zero);
            }
        }

        return sum.Length > 1e-6 ? sum.NormalizedOr(-V3.UnitZ) : null;
    }

    #endregion

    private static Box3 WholeBox(AssemblyInput input)
    {
        if (input.Parts.Count == 0)
            return new Box3(V3.Zero, V3.Zero);
        Box3 box = input.Parts[0].Bounds;
        foreach (AssemblyPart part in input.Parts)
            box = Box3.Union(box, part.Bounds);
        return box;
    }
}
