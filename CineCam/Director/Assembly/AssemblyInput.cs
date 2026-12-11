namespace CineCam.Director.Assembly;

/// <summary>How a part joins its tree parent.</summary>
public enum JointKind
{
    Stack,
    Surface,
    Internal,
    None,
}

[Flags]
public enum PartTags
{
    None = 0,
    Engine = 1,
    Tank = 2,
    Decoupler = 4,
    Command = 8,
    Leg = 16,
    Rcs = 32,
    Ground = 64,
    Interior = 128,
}

/// <summary>
/// One full part of a vehicle. Positions and boxes are in the vehicle assembly frame in metres, with +X up
/// (toward the nose) for a vehicle on the pad.
/// </summary>
public sealed class AssemblyPart
{
    /// <summary>The depth-first order of the full parts from the root, which is 0.</summary>
    public int Key { get; set; }

    /// <summary>The key of the tree parent, -1 for the root.</summary>
    public int Parent { get; set; } = -1;

    public string TemplateId { get; set; } = "";

    public string Name { get; set; } = "";

    public V3 Position { get; set; }

    /// <summary>The final rotation from the part frame to the vehicle frame.</summary>
    public Q4 Rotation { get; set; } = Q4.Identity;

    public V3 BoundsMin { get; set; }

    public V3 BoundsMax { get; set; }

    public JointKind Joint { get; set; } = JointKind.Stack;

    public PartTags Tags { get; set; }

    /// <summary>The symmetry group, shared by all copies that the editor placed together, or -1.</summary>
    public int Symmetry { get; set; } = -1;

    public bool Has(PartTags tag) => (Tags & tag) != 0;

    public Box3 Bounds => new(BoundsMin, BoundsMax);
}

/// <summary>A tree edge between the parts A and B that an enabled decoupler separates.</summary>
public sealed record AssemblyCut(int A, int B, int Sequence);

/// <summary>The game-free model of a vehicle that the assembly planner reads.</summary>
public sealed class AssemblyInput
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    public string Vehicle { get; set; } = "";

    /// <summary>Where the input came from: "game", "vehicle.xml" or "recording".</summary>
    public string Source { get; set; } = "";

    /// <summary>The parts, where the index of each part is its key.</summary>
    public List<AssemblyPart> Parts { get; set; } = [];

    public List<AssemblyCut> Cuts { get; set; } = [];

    /// <summary>The problems that make the input unusable, or an empty list.</summary>
    public List<string> Validate()
    {
        var problems = new List<string>();
        if (Parts.Count == 0)
            problems.Add("the vehicle has no parts");
        int roots = 0;
        for (int i = 0; i < Parts.Count; i++)
        {
            AssemblyPart part = Parts[i];
            if (part.Key != i)
                problems.Add($"part {i} has the key {part.Key}");
            if (part.Parent == -1)
                roots++;
            else if (part.Parent < 0 || part.Parent >= Parts.Count || part.Parent == i)
                problems.Add($"part {i} has the parent {part.Parent}, which is not a part");
        }

        if (Parts.Count > 0 && roots != 1)
            problems.Add($"the vehicle has {roots} roots");
        if (problems.Count == 0)
        {
            // A parent chain that comes back to its start is a loop and not a tree.
            for (int i = 0; i < Parts.Count; i++)
            {
                int steps = 0;
                for (int p = i; p != -1 && steps <= Parts.Count; p = Parts[p].Parent)
                    steps++;
                if (steps > Parts.Count)
                {
                    problems.Add($"the parent chain of part {i} is a loop");
                    break;
                }
            }
        }

        return problems;
    }
}

/// <summary>An axis-aligned box.</summary>
public readonly record struct Box3(V3 Min, V3 Max)
{
    public V3 Centre => (Min + Max) * 0.5;

    public V3 Size => Max - Min;

    public double Volume
    {
        get
        {
            V3 size = Size;
            return Math.Max(size.X, 0.0) * Math.Max(size.Y, 0.0) * Math.Max(size.Z, 0.0);
        }
    }

    /// <summary>The half of the larger width across the X axis.</summary>
    public double Radius => Math.Max(Size.Y, Size.Z) * 0.5;

    public double Diagonal => Size.Length;

    public static Box3 Union(Box3 a, Box3 b) => new(
        new V3(Math.Min(a.Min.X, b.Min.X), Math.Min(a.Min.Y, b.Min.Y), Math.Min(a.Min.Z, b.Min.Z)),
        new V3(Math.Max(a.Max.X, b.Max.X), Math.Max(a.Max.Y, b.Max.Y), Math.Max(a.Max.Z, b.Max.Z)));

    public bool Contains(V3 p) =>
        p.X >= Min.X && p.X <= Max.X && p.Y >= Min.Y && p.Y <= Max.Y && p.Z >= Min.Z && p.Z <= Max.Z;

    public static double OverlapVolume(Box3 a, Box3 b)
    {
        double x = Math.Min(a.Max.X, b.Max.X) - Math.Max(a.Min.X, b.Min.X);
        double y = Math.Min(a.Max.Y, b.Max.Y) - Math.Max(a.Min.Y, b.Min.Y);
        double z = Math.Min(a.Max.Z, b.Max.Z) - Math.Max(a.Min.Z, b.Min.Z);
        return x > 0.0 && y > 0.0 && z > 0.0 ? x * y * z : 0.0;
    }

    /// <summary>The extent of the box along a unit direction.</summary>
    public double ExtentAlong(V3 direction)
    {
        V3 size = Size;
        return Math.Abs(direction.X) * size.X + Math.Abs(direction.Y) * size.Y + Math.Abs(direction.Z) * size.Z;
    }

    /// <summary>The box around this box after a rigid transform.</summary>
    public Box3 Transformed(Q4 q, V3 t)
    {
        V3 lo = new(double.MaxValue, double.MaxValue, double.MaxValue);
        V3 hi = new(double.MinValue, double.MinValue, double.MinValue);
        for (int i = 0; i < 8; i++)
        {
            var corner = new V3((i & 1) == 0 ? Min.X : Max.X, (i & 2) == 0 ? Min.Y : Max.Y, (i & 4) == 0 ? Min.Z : Max.Z);
            V3 p = q.Rotate(corner) + t;
            lo = new V3(Math.Min(lo.X, p.X), Math.Min(lo.Y, p.Y), Math.Min(lo.Z, p.Z));
            hi = new V3(Math.Max(hi.X, p.X), Math.Max(hi.Y, p.Y), Math.Max(hi.Z, p.Z));
        }

        return new Box3(lo, hi);
    }
}
