using System.Globalization;
using System.Text;

namespace CineCam.Director.Assembly;

/// <summary>The role of a sub-assembly, in the order in which a frontier candidate of each kind comes first.</summary>
public enum PieceKind
{
    Ground,
    Side,
    Stage,
    Other,
    Payload,
    Shell,
}

public enum StepKind
{
    /// <summary>One part comes to its place.</summary>
    Part,

    /// <summary>The copies of a symmetry group come to their places together.</summary>
    Group,

    /// <summary>Whole pieces move to their places.</summary>
    Piece,

    /// <summary>The base piece is raised from lying to standing.</summary>
    Erect,
}

/// <summary>A sub-assembly: the parts that no enabled decoupler separates.</summary>
public sealed class AssemblyPiece
{
    public int Id { get; set; }

    public PieceKind Kind { get; set; }

    public List<int> Parts { get; set; } = [];

    /// <summary>The offset of the piece while it is built, before it moves to its place.</summary>
    public Rigid Spot { get; set; } = Rigid.Identity;

    /// <summary>The piece it joins when it moves to its place, or -1.</summary>
    public int Neighbor { get; set; } = -1;

    public string Label { get; set; } = "";
}

public sealed class AssemblyStep
{
    public int Id { get; set; }

    public StepKind Kind { get; set; }

    /// <summary>The parts that become visible in this step. A part is in exactly one step.</summary>
    public List<int> Parts { get; set; } = [];

    /// <summary>The pieces that this step moves, or the pieces of its parts.</summary>
    public List<int> Pieces { get; set; } = [];

    public double Start { get; set; }

    public double End { get; set; }

    /// <summary>The steps that place the anchors of this step; it starts when they have ended.</summary>
    public List<int> After { get; set; } = [];

    public string Label { get; set; } = "";

    /// <summary>True for a piece move that hangs on the crane: a lift over from the bay or a slide in from the side.</summary>
    public bool Crane { get; set; }
}

/// <summary>
/// The order and motion of an assembly. Every offset is a rigid transform in the vehicle frame and the final
/// pose of every part is the identity offset.
/// </summary>
public sealed class AssemblyPlan
{
    public const int CurrentVersion = 1;

    private int[]? _pieceOfPart;

    public int Version { get; set; } = CurrentVersion;

    public string Vehicle { get; set; } = "";

    public int PartCount { get; set; }

    public double Duration { get; set; }

    public AssemblyOptions Options { get; set; } = new();

    public List<AssemblyPiece> Pieces { get; set; } = [];

    public List<AssemblyStep> Steps { get; set; } = [];

    /// <summary>The lines of pieces in the order in which they are built, with the settings of the user that apply.</summary>
    public List<AssemblyOrderEntry> Order { get; set; } = [];

    /// <summary>The time at which each part becomes visible, by part key.</summary>
    public Dictionary<int, double> Appear { get; set; } = [];

    /// <summary>The offset of each part relative to its piece, by part key.</summary>
    public Dictionary<int, List<AssemblySegment>> PartTracks { get; set; } = [];

    /// <summary>The offset of each piece, by piece id.</summary>
    public Dictionary<int, List<AssemblySegment>> PieceTracks { get; set; } = [];

    public List<string> Warnings { get; set; } = [];

    public int PieceOf(int key)
    {
        if (_pieceOfPart == null || _pieceOfPart.Length != PartCount)
        {
            var map = new int[PartCount];
            Array.Fill(map, -1);
            foreach (AssemblyPiece piece in Pieces)
            {
                foreach (int part in piece.Parts)
                {
                    if (part >= 0 && part < map.Length)
                        map[part] = piece.Id;
                }
            }

            _pieceOfPart = map;
        }

        return key >= 0 && key < _pieceOfPart.Length ? _pieceOfPart[key] : -1;
    }

    /// <summary>The offset of a part at a time: the piece offset composed after the part offset.</summary>
    public PartPose Evaluate(int key, double time)
    {
        bool visible = Appear.TryGetValue(key, out double appear) && time >= appear;
        PartPose part = AssemblyMotion.Evaluate(PartTracks.GetValueOrDefault(key), time).Fold();
        int piece = PieceOf(key);
        PartPose whole = piece >= 0
            ? AssemblyMotion.Evaluate(PieceTracks.GetValueOrDefault(piece), time).Fold()
            : new PartPose(true, Q4.Identity, V3.Zero);
        PartPose pose = whole.After(part);
        return pose with { Visible = visible };
    }

    /// <summary>A plain text list of the pieces and the steps, for reports and the editor.</summary>
    public string Describe()
    {
        var text = new StringBuilder();
        CultureInfo inv = CultureInfo.InvariantCulture;
        text.Append(inv, $"Assembly of \"{Vehicle}\": {PartCount} parts, {Pieces.Count} pieces, {Steps.Count} steps, {Duration:0.0} s");
        text.AppendLine();
        text.AppendLine("Pieces:");
        foreach (AssemblyPiece piece in Pieces)
        {
            string joins = piece.Neighbor >= 0 ? $", joins P{piece.Neighbor}" : "";
            text.Append(inv, $"  P{piece.Id} {piece.Kind.ToString().ToLowerInvariant()}{joins}: {piece.Label}");
            text.AppendLine();
        }

        foreach (AssemblyOrderEntry entry in Order.Where(e => e.Requested.HasValue || e.Motion != PieceMotion.Auto || e.Skip || e.Pace != 1.0 || e.Note.Length > 0))
        {
            text.Append(inv, $"  setting {entry.Key}: move {entry.Move.ToString().ToLowerInvariant()}, motion {entry.Motion.ToString().ToLowerInvariant()}, pace {entry.Pace:0.##}");
            if (entry.Requested is int requested)
                text.Append(inv, $", asked place {requested}, place {Order.IndexOf(entry)}");
            if (entry.Skip)
                text.Append(", in place from the start");
            if (entry.Note.Length > 0)
                text.Append(", ").Append(entry.Note);
            text.AppendLine();
        }

        text.AppendLine("Steps:");
        foreach (AssemblyStep step in Steps)
        {
            string pieces = string.Join(",", step.Pieces.Select(p => "P" + p.ToString(inv)));
            text.Append(inv, $"  {step.Start,7:0.00} - {step.End,7:0.00}  {step.Kind.ToString().ToLowerInvariant(),-6} {pieces,-8} {step.Label}");
            text.AppendLine();
        }

        if (Warnings.Count > 0)
        {
            text.AppendLine("Warnings:");
            foreach (string warning in Warnings)
                text.AppendLine("  - " + warning);
        }

        return text.ToString();
    }
}
