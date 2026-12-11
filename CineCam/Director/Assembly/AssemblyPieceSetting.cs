using System.Text.Json;

namespace CineCam.Director.Assembly;

/// <summary>How a piece comes to its place, as a choice of the user.</summary>
public enum PieceMotion
{
    /// <summary>The planner chooses by the kind of the piece.</summary>
    Auto,

    /// <summary>Built in the bay, lifted above everything placed, carried across and lowered.</summary>
    Crane,

    /// <summary>Built part by part where it stands at the end. A piece of one part comes in as a part does.</summary>
    InPlace,

    /// <summary>Built on the ground beside its neighbor, raised to its height and slid in across the axis.</summary>
    Slide,
}

/// <summary>What a piece of a plan does, for the editor and the order list of a plan.</summary>
public enum PieceMove
{
    /// <summary>Built part by part at its final place.</summary>
    InPlace,

    /// <summary>The base piece, built lying in the bay and then raised.</summary>
    Raise,

    /// <summary>Lifted by the crane from the bay.</summary>
    Crane,

    /// <summary>Slid in across the axis of its neighbor.</summary>
    Slide,

    /// <summary>A shell that closes radially around the payload.</summary>
    Close,

    /// <summary>A piece of one part that comes in as a part does.</summary>
    Part,

    /// <summary>In place from the start of the assembly.</summary>
    Present,
}

/// <summary>
/// A choice of the user for one piece of an assembly: its place in the order, its motion, its pace, or that it is
/// in place from the start. The key names the piece by its lowest part, see <see cref="AssemblyOrderEntry.Key"/>.
/// </summary>
public sealed class AssemblyPieceSetting
{
    public const double MinPace = 0.25;
    public const double MaxPace = 4.0;

    public string Key { get; set; } = "";

    /// <summary>The wanted place in the order list of the plan, 0 first, or null for the place of the planner.</summary>
    public int? Order { get; set; }

    public PieceMotion Motion { get; set; } = PieceMotion.Auto;

    /// <summary>True shows the piece in place from the start, so it is not built.</summary>
    public bool Skip { get; set; }

    /// <summary>A factor on the time of every step of the piece: 2 is half as fast. The target length of the take still scales the whole plan.</summary>
    public double Pace { get; set; } = 1.0;

    public Dictionary<string, JsonElement> Extras { get; } = new();

    /// <summary>True when the setting changes nothing, so a writer can leave it out.</summary>
    public bool IsDefault => Order == null && Motion == PieceMotion.Auto && !Skip && Pace == 1.0 && Extras.Count == 0;

    public AssemblyPieceSetting Clone()
    {
        var copy = new AssemblyPieceSetting { Key = Key, Order = Order, Motion = Motion, Skip = Skip, Pace = Pace };
        foreach (var pair in Extras)
            copy.Extras[pair.Key] = pair.Value;
        return copy;
    }
}

/// <summary>
/// One line of the order of a plan: the pieces that move in one step (one piece, or the copies of a symmetry set or
/// a shell group), in the order in which the plan builds them.
/// </summary>
public sealed class AssemblyOrderEntry
{
    /// <summary>
    /// The stable name of the line: the key of the lowest part of its first piece and the template id of that part,
    /// such as "12:FuelTankA". Part keys follow the depth-first order of the part tree, so the name stays the same
    /// for one vehicle across game starts and in a replay of its recording.
    /// </summary>
    public string Key { get; set; } = "";

    /// <summary>The names of every piece of the line, <see cref="Key"/> first. A setting may name any of them.</summary>
    public List<string> Keys { get; set; } = [];

    public List<int> Pieces { get; set; } = [];

    public PieceKind Kind { get; set; }

    public string Label { get; set; } = "";

    /// <summary>Ground gear and the base piece keep their places at the start of the order.</summary>
    public bool Fixed { get; set; }

    /// <summary>The motion that the user chose.</summary>
    public PieceMotion Motion { get; set; } = PieceMotion.Auto;

    /// <summary>What the plan does with the line.</summary>
    public PieceMove Move { get; set; }

    public bool Skip { get; set; }

    public double Pace { get; set; } = 1.0;

    /// <summary>The place that a setting asked for, or null.</summary>
    public int? Requested { get; set; }

    /// <summary>Why the line is not where a setting asked for it, or an empty text.</summary>
    public string Note { get; set; } = "";
}
