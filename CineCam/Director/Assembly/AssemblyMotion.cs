namespace CineCam.Director.Assembly;

public enum AssemblyEase
{
    Linear,
    EaseOutCubic,
    EaseInOutSine,
}

/// <summary>
/// A rigid offset in the vehicle frame: a point at its final place x moves to Q * (x - Pivot) + Pivot + T.
/// The identity offset leaves every point at its final place.
/// </summary>
public readonly record struct Rigid(Q4 Q, V3 T, V3 Pivot)
{
    public static readonly Rigid Identity = new(Q4.Identity, V3.Zero, V3.Zero);

    public static Rigid Translation(V3 t) => new(Q4.Identity, t, V3.Zero);

    public V3 Apply(V3 x) => Q.Rotate(x - Pivot) + Pivot + T;

    /// <summary>The same offset as a rotation about the origin and a translation.</summary>
    public PartPose Fold(bool visible = true) => new(visible, Q, Pivot + T - Q.Rotate(Pivot));

    public static Rigid Lerp(Rigid a, Rigid b, double f) =>
        new(Q4.Slerp(a.Q, b.Q, f), V3.Lerp(a.T, b.T, f), V3.Lerp(a.Pivot, b.Pivot, f));
}

/// <summary>One move of a track from <see cref="From"/> at T0 to <see cref="To"/> at T1.</summary>
public sealed record AssemblySegment(double T0, double T1, Rigid From, Rigid To, AssemblyEase Ease);

/// <summary>The offset of a part at one time, with x_now = Q * x_final + T.</summary>
public readonly record struct PartPose(bool Visible, Q4 Q, V3 T)
{
    public static readonly PartPose Hidden = new(false, Q4.Identity, V3.Zero);

    public V3 Apply(V3 x) => Q.Rotate(x) + T;

    /// <summary>This offset applied after another one.</summary>
    public PartPose After(PartPose first) => new(Visible && first.Visible, Q * first.Q, Q.Rotate(first.T) + T);
}

public static class AssemblyMotion
{
    public static double Apply(AssemblyEase ease, double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        return ease switch
        {
            AssemblyEase.EaseOutCubic => 1.0 - (1.0 - t) * (1.0 - t) * (1.0 - t),
            AssemblyEase.EaseInOutSine => (1.0 - Math.Cos(Math.PI * t)) * 0.5,
            _ => t,
        };
    }

    /// <summary>
    /// The offset of a track at a time. Before the first segment the track holds the start of that segment,
    /// between two segments the end of the earlier one, and after the last segment its end.
    /// </summary>
    public static Rigid Evaluate(IReadOnlyList<AssemblySegment>? track, double time)
    {
        if (track == null || track.Count == 0)
            return Rigid.Identity;
        if (time <= track[0].T0)
            return track[0].From;
        Rigid held = track[0].From;
        foreach (AssemblySegment segment in track)
        {
            if (time < segment.T0)
                return held;
            if (time <= segment.T1)
            {
                double span = segment.T1 - segment.T0;
                double f = span > 1e-9 ? Apply(segment.Ease, (time - segment.T0) / span) : 1.0;
                return Rigid.Lerp(segment.From, segment.To, f);
            }

            held = segment.To;
        }

        return held;
    }
}
