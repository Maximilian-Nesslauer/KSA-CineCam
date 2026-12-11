namespace CineCam.Director.Assembly;

/// <summary>When the base piece is built lying down and then raised.</summary>
public enum ErectMode
{
    Auto,
    On,
    Off,
}

/// <summary>
/// The tunables of the assembly planner. A value named "...Diagonal" is a fraction of D, the diagonal of the
/// box of the whole vehicle, so that a probe and a heavy rocket move alike. Times are in seconds.
/// </summary>
public sealed class AssemblyOptions
{
    /// <summary>A part with a box volume below this fraction of the largest part of its piece is a detail.</summary>
    public double DetailVolume { get; set; } = 0.02;

    /// <summary>A part whose centre is off the piece axis by more than this fraction of the piece radius is radial.</summary>
    public double RadialFraction { get; set; } = 0.6;

    /// <summary>A step direction snaps to the X axis when its X part is at least this fraction of its length.</summary>
    public double AxialSnap { get; set; } = 0.7;

    /// <summary>The X positions of parts are compared on a grid of this many metres.</summary>
    public double HeightGrid { get; set; } = 0.05;

    public double StartLengthFactor { get; set; } = 0.6;

    public double StartDiagonal { get; set; } = 0.04;

    public double StartMinimum { get; set; } = 0.5;

    public double StartMinimumDiagonal { get; set; } = 0.02;

    public double StartMaximumDiagonal { get; set; } = 0.5;

    /// <summary>A part lowered from above starts at least this many of its own lengths above its place.</summary>
    public double LowerLengthFactor { get; set; } = 1.2;

    public double PartTimeBase { get; set; } = 0.9;

    public double PartTimeLog { get; set; } = 0.35;

    public double PartTimeMinimum { get; set; } = 0.9;

    public double PartTimeMaximum { get; set; } = 2.6;

    /// <summary>A step starts when the step before it reached this fraction of its time.</summary>
    public double Overlap { get; set; } = 0.75;

    public double MarginDiagonal { get; set; } = 0.05;

    public double ClearanceDiagonal { get; set; } = 0.05;

    public double CraneSpeedDiagonal { get; set; } = 0.15;

    public double CraneSpeedMinimum { get; set; } = 2.0;

    public double CraneSegmentMinimum { get; set; } = 1.5;

    public ErectMode Erect { get; set; } = ErectMode.Auto;

    /// <summary>In the auto mode, the base piece is raised when its length is at least this many diameters.</summary>
    public double ErectRatio { get; set; } = 3.0;

    public double ErectTime { get; set; } = 5.0;

    /// <summary>
    /// The direction across the X axis in which pieces wait and the base piece lies before it is raised. When it
    /// is not set, the planner takes the side of the axis or the diagonal that is farthest from the ground gear,
    /// the side pieces and the radial parts of the base piece.
    /// </summary>
    public V3? Bay { get; set; }

    /// <summary>A shell piece starts this many of its radii out from the axis of the piece it joins.</summary>
    public double ShellDistanceFactor { get; set; } = 1.5;

    /// <summary>A side piece is off the axis of its neighbor by more than this fraction of the neighbor radius.</summary>
    public double SideAxisFraction { get; set; } = 0.5;

    /// <summary>A surface part comes in across the axis of its anchor when it is off that axis by more than this fraction of the anchor radius.</summary>
    public double SurfaceAxisFraction { get; set; } = 0.25;

    /// <summary>A piece with landing legs and no piece above it is built from its structure up, with its engines added from below.</summary>
    public bool LanderStructureFirst { get; set; } = true;

    public double Hold { get; set; } = 0.6;

    /// <summary>
    /// The seconds before the first step, in which no part shows. A target duration does not scale it. It gives the
    /// game the frames to build the copy of the vehicle before the first part comes in.
    /// </summary>
    public double LeadIn { get; set; } = 0.5;

    public double EndHold { get; set; } = 2.0;

    /// <summary>When set, every time is scaled so that the plan lasts this many seconds.</summary>
    public double? TargetDuration { get; set; }

    /// <summary>The sweep check warns when a moving part passes through a placed part by more than this fraction of its own volume.</summary>
    public double SweepOverlap { get; set; } = 0.3;

    /// <summary>
    /// The choices of the user for single pieces, which the planner applies within its rules. A setting whose key
    /// names no piece of the vehicle is left out with one warning.
    /// </summary>
    public List<AssemblyPieceSetting> Pieces { get; set; } = [];

    public AssemblyOptions Clone()
    {
        var copy = (AssemblyOptions)MemberwiseClone();
        copy.Pieces = Pieces.Select(p => p.Clone()).ToList();
        return copy;
    }
}
