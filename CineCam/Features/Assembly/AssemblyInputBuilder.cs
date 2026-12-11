using Brutal.Numerics;
using CineCam.Director;
using CineCam.Director.Assembly;
using KSA;

namespace CineCam.Features.Assembly;

/// <summary>
/// Builds the game-free <see cref="AssemblyInput"/> of a part tree, by the same rules as tools/assembly_input.py
/// reads a vehicle.xml, so that the planner gives one order for both.
/// </summary>
internal static class AssemblyInputBuilder
{
    /// <summary>
    /// A decoupler and the part that it holds touch at one point when their link is real. A saved connector index
    /// that names another connector of a newer part template gives two points far apart.
    /// </summary>
    public const double StaleLinkMetres = 0.3;

    private static readonly string[] GroundWords = ["holddown", "strongback", "clamp", "tower", "ground", "launchpad"];

    /// <summary>
    /// The full parts in key order: depth first from the root, as PartTreeIterator walks them, which is the order of
    /// the PartRef elements of a saved vehicle. PartTree.Parts keeps another order after a stage left.
    /// </summary>
    public static List<Part> Order(PartTree tree)
    {
        var parts = new List<Part>(tree.Count);
        var iterator = new PartTreeIterator(tree.Root);
        while (iterator.GetNextNode() is { } part)
            parts.Add(part);
        return parts;
    }

    public static AssemblyInput Build(PartTree tree, string vehicle, string source, List<string> warnings) =>
        Build(Order(tree), vehicle, source, warnings);

    public static AssemblyInput Build(List<Part> order, string vehicle, string source, List<string> warnings)
    {
        var keys = new Dictionary<Part, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < order.Count; i++)
            keys[order[i]] = i;

        var input = new AssemblyInput { Vehicle = vehicle, Source = source };
        var boxes = new Box3[order.Count];
        for (int i = 0; i < order.Count; i++)
        {
            Part part = order[i];
            boxes[i] = Bounds(part, warnings);
            input.Parts.Add(new AssemblyPart
            {
                Key = i,
                Parent = part.TreeParent is { } parent && keys.TryGetValue(parent, out int p) ? p : -1,
                TemplateId = part.Template?.Id ?? part.Id,
                Name = part.DisplayName,
                Position = ToV3(part.PositionVehicleAsmb),
                Rotation = ToQ4(part.Asmb2VehicleAsmb),
                BoundsMin = boxes[i].Min,
                BoundsMax = boxes[i].Max,
            });
        }

        for (int i = 0; i < order.Count; i++)
        {
            input.Parts[i].Tags = Tags(order[i]);
            input.Parts[i].Joint = Joint(order[i], input.Parts[i].Tags);
        }

        int[] groups = SymmetryGroups(order, keys);
        for (int i = 0; i < order.Count; i++)
            input.Parts[i].Symmetry = groups[i];

        var seen = new HashSet<(int, int)>();
        for (int i = 0; i < order.Count; i++)
        {
            foreach ((int a, int b, int sequence) in Cuts(order[i], keys, boxes, warnings))
            {
                if (seen.Add((Math.Min(a, b), Math.Max(a, b))))
                    input.Cuts.Add(new AssemblyCut(a, b, sequence));
            }
        }

        return input;
    }

    // Part.BoundingBoxPartAsmb holds the MeshView meshes of all subparts in the frame of the full part, so its eight
    // corners go through the part matrix. A part without a MeshView mesh gets a cube of 0.5 m, as in the offline tool.
    private static Box3 Bounds(Part part, List<string> warnings)
    {
        (double3 min, double3 max) = part.BoundingBoxPartAsmb;
        if (!(min.X <= max.X && min.Y <= max.Y && min.Z <= max.Z))
        {
            warnings.Add($"part {part.Id} ({part.Template?.Id}) has no mesh, it gets a 0.5 m cube");
            V3 centre = ToV3(part.PositionVehicleAsmb);
            var half = new V3(0.25, 0.25, 0.25);
            return new Box3(centre - half, centre + half);
        }

        double4x4 matrix = part.MatrixAsmb2VehicleAsmb;
        V3 lo = new(double.MaxValue, double.MaxValue, double.MaxValue);
        V3 hi = new(double.MinValue, double.MinValue, double.MinValue);
        for (int c = 0; c < 8; c++)
        {
            var corner = new double3((c & 1) == 0 ? min.X : max.X, (c & 2) == 0 ? min.Y : max.Y, (c & 4) == 0 ? min.Z : max.Z);
            V3 p = ToV3(corner.Transform(matrix));
            lo = new V3(Math.Min(lo.X, p.X), Math.Min(lo.Y, p.Y), Math.Min(lo.Z, p.Z));
            hi = new V3(Math.Max(hi.X, p.X), Math.Max(hi.Y, p.Y), Math.Max(hi.Z, p.Z));
        }

        return new Box3(lo, hi);
    }

    // The same words and modules as the offline tool reads from the part XML: an RCS block carries rocket modules
    // too, but only a main engine makes a piece a stage.
    private static PartTags Tags(Part part)
    {
        ModuleList modules = part.SubtreeModules;
        string id = part.Template?.Id ?? part.Id;
        string low = id.ToLowerInvariant();
        PartTags tags = PartTags.None;
        if (modules.HasAny<Control>() || modules.HasAny<Avionics>() || modules.HasAny<IVASeat>())
            tags |= PartTags.Command;
        if (modules.HasAny<Tank>())
            tags |= PartTags.Tank;
        if (modules.HasAny<Decoupler>())
            tags |= PartTags.Decoupler;
        if (id.Contains("Leg", StringComparison.Ordinal) || HasEditorTag(part, "Landing"))
            tags |= PartTags.Leg;
        if (low.Contains("rcs", StringComparison.Ordinal) || HasEditorTag(part, "RCS"))
            tags |= PartTags.Rcs;
        else if (modules.HasAny<EngineController>() || modules.HasAny<RocketCore>() || modules.HasAny<SolidGrainSegment>())
            tags |= PartTags.Engine;
        if (GroundWords.Any(word => low.Contains(word, StringComparison.Ordinal)))
            tags |= PartTags.Ground;
        if (part.IsAttachedInternal)
            tags |= PartTags.Interior;
        return tags;
    }

    private static bool HasEditorTag(Part part, string tag)
    {
        if (part.Template?.EditorTags.Any(t => t.Tag == tag) == true)
            return true;
        foreach (Part sub in part.SubParts)
        {
            if (sub.Template?.EditorTags.Any(t => t.Tag == tag) == true)
                return true;
        }

        return false;
    }

    // Part.RegenerateConnectionsFromPartInstance connects two connectors when both parts saved the link, a connector
    // to the other part when one did, and Connection.ConnectSurfaceMount (a free ToSurface connector or the part
    // itself) when none did. So a part end of the connection means a link that was not saved from both sides.
    private static JointKind Joint(Part part, PartTags tags)
    {
        if (part.TreeParent is not { } parent)
            return JointKind.None;
        if ((tags & PartTags.Interior) != 0)
            return JointKind.Internal;
        Part.Connector.Flag flags = 0;
        bool connectorEnd = false, found = false;
        foreach (Part.Connection connection in part.Connections)
        {
            if (!ReferenceEquals(connection.OtherPart(part).FullPart, parent))
                continue;
            found = true;
            for (int i = 0; i < 2; i++)
            {
                if (connection.Connectors[i] is Part.Connector connector)
                {
                    connectorEnd = true;
                    flags |= connector.Flags;
                }
            }
        }

        if ((flags & Part.Connector.Flag.Internal) != 0)
            return JointKind.Internal;
        if (!found || !connectorEnd || (flags & (Part.Connector.Flag.ToSurface | Part.Connector.Flag.FromSurface)) != 0)
            return JointKind.Surface;
        return JointKind.Stack;
    }

    // The members of all layers of one SymmetryLink are one group, numbered in key order of their first member. The base
    // of a layer is the part that the copies sit on, not a copy, so it stays out.
    private static int[] SymmetryGroups(List<Part> order, Dictionary<Part, int> keys)
    {
        int count = order.Count;
        var root = new int[count];
        for (int i = 0; i < count; i++)
            root[i] = i;
        var member = new bool[count];

        int Find(int i)
        {
            while (root[i] != i)
            {
                root[i] = root[root[i]];
                i = root[i];
            }

            return i;
        }

        for (int i = 0; i < count; i++)
        {
            if (order[i].SymmetryLink is not { Symmetries: { } layers })
                continue;
            var group = new List<int> { i };
            foreach (Part.SymmetryData layer in layers)
            {
                if (layer.Parts == null)
                    continue;
                foreach (Part other in layer.Parts)
                {
                    if (keys.TryGetValue(other, out int k))
                        group.Add(k);
                }
            }

            if (group.Distinct().Count() < 2)
                continue;
            foreach (int k in group)
            {
                member[k] = true;
                int ra = Find(group[0]), rb = Find(k);
                if (ra != rb)
                    root[Math.Max(ra, rb)] = Math.Min(ra, rb);
            }
        }

        var ids = new Dictionary<int, int>();
        var result = new int[count];
        for (int i = 0; i < count; i++)
        {
            if (!member[i])
            {
                result[i] = -1;
                continue;
            }

            int r = Find(i);
            if (!ids.TryGetValue(r, out int id))
                ids[r] = id = ids.Count;
            result[i] = id;
        }

        return result;
    }

    private static List<(int A, int B, int Sequence)> Cuts(Part part, Dictionary<Part, int> keys, Box3[] boxes, List<string> warnings)
    {
        int key = keys[part];
        var cuts = new List<(int A, int B, int Sequence)>();
        foreach (Decoupler decoupler in part.SubtreeModules.Get<Decoupler>().ToArray())
        {
            if (!decoupler.IsEnabled || decoupler.Connector?.Connection is not { } connection)
                continue;
            Part.Connection.IConnector far = connection.OtherConnector(decoupler.Connector);
            Part other = far.ConnectionPart.FullPart;
            if (ReferenceEquals(other, part) || !keys.TryGetValue(other, out int otherKey))
                continue;
            if (!ReferenceEquals(other, part.TreeParent) && !part.TreeChildren.Contains(other))
            {
                warnings.Add($"decoupler of part {part.Id} links to part {other.Id}, which is not a tree neighbor; no cut");
                continue;
            }

            V3 point = ConnectorPoint(decoupler.Connector);
            if (far is Part.Connector farConnector)
            {
                double gap = (point - ConnectorPoint(farConnector)).Length;
                if (gap > StaleLinkMetres)
                {
                    warnings.Add($"decoupler {decoupler.Connector.Id} of part {part.Id} and connector {farConnector.Id} of part {other.Id} are {gap:F2} m apart; the saved link is stale, no cut");
                    continue;
                }
            }
            else
            {
                Box3 box = boxes[otherKey];
                double dx = Math.Max(Math.Max(box.Min.X - point.X, 0.0), point.X - box.Max.X);
                double dy = Math.Max(Math.Max(box.Min.Y - point.Y, 0.0), point.Y - box.Max.Y);
                double dz = Math.Max(Math.Max(box.Min.Z - point.Z, 0.0), point.Z - box.Max.Z);
                double gap = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (gap > StaleLinkMetres)
                {
                    warnings.Add($"decoupler {decoupler.Connector.Id} of part {part.Id} is {gap:F2} m away from part {other.Id}; no cut");
                    continue;
                }
            }

            cuts.Add((key, otherKey, decoupler.Sequence));
        }

        return cuts;
    }

    // As Part.Connector.PositionVehicleAsmb, but through the vehicle pose of the owning part, so that a connector of a
    // subpart lands in the vehicle frame too.
    private static V3 ConnectorPoint(Part.Connector connector) =>
        ToV3(connector.Parent.PositionVehicleAsmb + connector.PositionParentAsmb.Transform(connector.Parent.Asmb2VehicleAsmb));

    public static V3 ToV3(double3 v) => new(v.X, v.Y, v.Z);

    public static Q4 ToQ4(doubleQuat q) => new(q.X, q.Y, q.Z, q.W);

    public static doubleQuat ToQuat(Q4 q) => new(q.X, q.Y, q.Z, q.W);

    public static double3 ToDouble3(V3 v) => new(v.X, v.Y, v.Z);
}
