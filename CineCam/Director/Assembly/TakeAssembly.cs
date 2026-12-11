using System.Globalization;
using System.Text.Json;

namespace CineCam.Director.Assembly;

/// <summary>Who moves the camera while the assembly plays.</summary>
public enum AssemblyCameraMode
{
    /// <summary>The shots of the take move the camera.</summary>
    Shots,

    /// <summary>An automatic orbit around the piece that moves and the stack that is placed, see <see cref="AssemblyFocus"/>.</summary>
    Auto,
}

/// <summary>
/// The assembly of a take: the vehicle is built piece by piece while it stands on the pad. The take defines it,
/// so a recording of the take needs no new data, because the recording holds the vehicle definition.
/// </summary>
public sealed class TakeAssembly
{
    public const double MinTargetDuration = 5.0;
    public const double MaxTargetDuration = 3600.0;

    /// <summary>The bay directions that the file can name. Each is across the axis of the vehicle.</summary>
    public static readonly string[] BayNames = ["+y", "-y", "+z", "-z"];

    /// <summary>When the assembly starts. "After" is the start of the take.</summary>
    public Trigger At { get; set; } = Trigger.After();

    /// <summary>The length in seconds that the plan is scaled to, or null for the length of the plan.</summary>
    public double? TargetDuration { get; set; }

    public ErectMode Erect { get; set; } = ErectMode.Auto;

    /// <summary>One of <see cref="BayNames"/>, or null for the automatic side.</summary>
    public string? Bay { get; set; }

    /// <summary>True hides the real vehicle while the assembly plays, so only the moving copies show.</summary>
    public bool HideVehicle { get; set; } = true;

    public AssemblyCameraMode Camera { get; set; } = AssemblyCameraMode.Shots;

    /// <summary>True draws the cable and the hook of the crane while a piece hangs on it.</summary>
    public bool Crane { get; set; } = true;

    /// <summary>The choices of the user for single pieces. Empty keeps the automatic plan.</summary>
    public List<AssemblyPieceSetting> Pieces { get; set; } = [];

    public Dictionary<string, JsonElement> Extras { get; } = new();

    /// <summary>The bay direction of a name of <see cref="BayNames"/>, or false for another text.</summary>
    public static bool TryParseBay(string? text, out V3 direction)
    {
        direction = V3.Zero;
        switch (text?.Trim().ToLowerInvariant())
        {
            case "+y" or "y":
                direction = V3.UnitY;
                return true;
            case "-y":
                direction = -V3.UnitY;
                return true;
            case "+z" or "z":
                direction = V3.UnitZ;
                return true;
            case "-z":
                direction = -V3.UnitZ;
                return true;
            default:
                return false;
        }
    }

    /// <summary>The planner options of this assembly.</summary>
    public AssemblyOptions Options()
    {
        var options = new AssemblyOptions
        {
            Erect = Erect,
            TargetDuration = TargetDuration,
            Pieces = Pieces.Where(p => !p.IsDefault).Select(p => p.Clone()).ToList(),
        };
        if (TryParseBay(Bay, out V3 bay))
            options.Bay = bay;
        return options;
    }

    /// <summary>A text that changes whenever a field that the plan depends on changes.</summary>
    public string PlanKey()
    {
        var text = new System.Text.StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{Erect}|{Bay}|{TargetDuration}");
        foreach (AssemblyPieceSetting p in Pieces)
            text.Append(CultureInfo.InvariantCulture, $"|{p.Key};{p.Order};{p.Motion};{p.Skip};{p.Pace:R}");
        return text.ToString();
    }

    public TakeAssembly Clone()
    {
        var copy = new TakeAssembly
        {
            At = new Trigger { Kind = At.Kind, Time = At.Time, Event = At.Event, Delay = At.Delay },
            TargetDuration = TargetDuration,
            Erect = Erect,
            Bay = Bay,
            HideVehicle = HideVehicle,
            Camera = Camera,
            Crane = Crane,
            Pieces = Pieces.Select(p => p.Clone()).ToList(),
        };
        foreach (var pair in Extras)
            copy.Extras[pair.Key] = pair.Value;
        return copy;
    }
}

/// <summary>When the assembly of a take starts, by the rules of the other triggers of a take.</summary>
public sealed class AssemblyClock
{
    private readonly Trigger _at;
    private readonly EventName? _event;
    private double? _start;

    /// <exception cref="ArgumentException">The event of the trigger is not a known event or alias.</exception>
    public AssemblyClock(TakeAssembly assembly, IReadOnlyDictionary<string, string> aliases)
    {
        _at = assembly.At;
        if (_at.Kind == TriggerKind.Event)
        {
            if (!EventName.TryResolve(_at.Event, aliases, out EventName name, out string error))
                throw new ArgumentException(UiText.WithPrefix("assembly.at: ", error));
            _event = name;
        }
    }

    /// <summary>The take time at which the assembly starts, once it is known.</summary>
    public double? Start => _start;

    /// <summary>
    /// The take time at which the assembly starts, or null while its event has not come. An event that came gives
    /// its time plus the delay, but never a time before the moment the event was seen, because the take cannot go
    /// back. Once known, the start stays.
    /// </summary>
    public double? Resolve(double takeTime, IReadOnlyDictionary<string, double> eventTimes)
    {
        if (_start.HasValue)
            return _start;
        switch (_at.Kind)
        {
            case TriggerKind.After:
                _start = 0.0;
                break;
            case TriggerKind.Time:
                _start = _at.Time;
                break;
            default:
                if (_event is EventName name && eventTimes.TryGetValue(name.Canonical, out double seen))
                    _start = Math.Max(seen + _at.Delay, Math.Min(seen, takeTime));
                break;
        }

        return _start;
    }
}

/// <summary>What the assembly shows at one take time.</summary>
public enum AssemblyPhase
{
    /// <summary>The start has not come.</summary>
    Waiting,

    /// <summary>The copies are drawn.</summary>
    Playing,

    /// <summary>The plan is over and the real vehicle shows again.</summary>
    Done,
}

public static class AssemblyTiming
{
    /// <summary>The phase and the plan time at a take time, for an assembly that starts at <paramref name="start"/>.</summary>
    public static AssemblyPhase Phase(double? start, double duration, double takeTime, out double planTime)
    {
        planTime = 0.0;
        if (start is not double begin || takeTime < begin)
            return AssemblyPhase.Waiting;
        planTime = takeTime - begin;
        if (planTime >= duration)
        {
            planTime = duration;
            return AssemblyPhase.Done;
        }

        return AssemblyPhase.Playing;
    }

    /// <summary>
    /// The rows of the event log for the plan time span (from, to]: "start" when the span passes 0, "piece" for each
    /// step that moves whole pieces or raises the base piece, and "end" when the span reaches the end of the plan.
    /// </summary>
    public static List<(string Name, string Detail)> Rows(AssemblyPlan plan, double from, double to)
    {
        var rows = new List<(string Name, string Detail)>();
        if (to < from)
            return rows;
        if (from < 0.0 && to >= 0.0)
            rows.Add(("start", string.Create(CultureInfo.InvariantCulture,
                $"vehicle={plan.Vehicle}; parts={plan.PartCount}; pieces={plan.Pieces.Count}; steps={plan.Steps.Count}; duration={plan.Duration:F2}; warnings={plan.Warnings.Count}")));
        foreach (AssemblyStep step in plan.Steps)
        {
            if (step.Kind is not (StepKind.Piece or StepKind.Erect) || step.Start <= from || step.Start > to)
                continue;
            string pieces = string.Join(",", step.Pieces.Select(p => "P" + p.ToString(CultureInfo.InvariantCulture)));
            rows.Add(("piece", string.Create(CultureInfo.InvariantCulture,
                $"step={step.Id}; kind={step.Kind.ToString().ToLowerInvariant()}; pieces={pieces}; start={step.Start:F2}; end={step.End:F2}; label={step.Label}")));
        }

        if (from < plan.Duration && to >= plan.Duration)
            rows.Add(("end", string.Create(CultureInfo.InvariantCulture, $"duration={plan.Duration:F2}")));
        return rows;
    }
}
