using Brutal.Logging;
using CineCam.Director;
using CineCam.Director.Assembly;
using CineCam.Director.Replay;

namespace CineCam.Features.Assembly;

/// <summary>
/// The assembly of a take in a replay and a render. The take defines it and the recording holds the vehicle
/// definition of each segment, so the copy is built from the recorded segment that the take follows.
/// </summary>
internal sealed class ReplayAssembly : IDisposable
{
    private readonly Dictionary<ReplaySegment, AssemblyBuild?> _builds = new(ReferenceEqualityComparer.Instance);
    private string _optionsKey = "";

    /// <summary>The assembly of the take that plays, or null.</summary>
    public TakeAssembly? Settings { get; private set; }

    /// <summary>The take time at which the assembly starts, or null when its event is not in the recording.</summary>
    public double? Start { get; private set; }

    /// <summary>The copy that was drawn last, which keeps the plan for the rows after the end.</summary>
    public AssemblyShow? LastShow { get; private set; }

    /// <summary>Reads the assembly of a resolved take. A change of its options builds the copies again.</summary>
    public void Configure(ReplayTakePlan plan)
    {
        Settings = plan.Take?.Assembly;
        Start = null;
        if (Settings is not { } settings || plan.File == null)
        {
            Settings = null;
            Clear();
            _optionsKey = "";
            return;
        }

        try
        {
            // The plan knows every event time, so the start needs no take time of its own.
            Start = new AssemblyClock(settings, plan.File.Events).Resolve(double.PositiveInfinity, plan.EventTimes);
        }
        catch (ArgumentException ex)
        {
            DefaultCategory.Log.Warning($"[CineCam] The replay plays no assembly: {ex.Message}");
            Settings = null;
            return;
        }

        string key = settings.PlanKey();
        if (key != _optionsKey)
        {
            Clear();
            _optionsKey = key;
        }
    }

    /// <summary>
    /// The copy of a recorded segment, or null while it is built over the frames of the calls or when it cannot be
    /// built. The first call starts the build. With <paramref name="finish"/> the copy is done in this call.
    /// </summary>
    public AssemblyShow? ShowFor(ReplaySegment segment, string vehicle, bool finish)
    {
        if (Settings is not { } settings)
            return null;
        if (!_builds.TryGetValue(segment, out AssemblyBuild? build))
        {
            try
            {
                var warnings = new List<string>();
                build = AssemblyBuild.Begin(segment.Definition, vehicle, "recording", settings.Options(), warnings);
                foreach (string warning in warnings)
                    DefaultCategory.Log.Info($"[CineCam] Replay assembly of {vehicle}: {warning}");
            }
            catch (Exception ex)
            {
                // The copy is only a part of the picture, so no error of the game code that builds it may close the replay.
                DefaultCategory.Log.Warning($"[CineCam] The replay plays no assembly for a segment at {segment.Start:0.###} s: {ex}");
            }

            _builds[segment] = build;
        }

        if (build == null || build.Show != null)
            return build?.Show;
        if (build.Advance(finish) is not { } show)
            return null;
        foreach (string warning in show.Plan.Warnings)
            DefaultCategory.Log.Info($"[CineCam] Replay assembly of {vehicle}: {warning}");
        LastShow = show;
        return show;
    }

    public void Remember(AssemblyShow show) => LastShow = show;

    /// <summary>The rows of the event log for the take time span (from, to], see <see cref="AssemblyTiming.Rows"/>.</summary>
    public List<(string Name, string Detail)> Rows(double from, double to) =>
        Start is double start && LastShow is { } show ? AssemblyTiming.Rows(show.Plan, from - start, to - start) : [];

    private void Clear()
    {
        foreach (AssemblyBuild? build in _builds.Values)
        {
            if (build?.Show is { } show)
                show.Dispose();
            else
                build?.Dispose();
        }

        _builds.Clear();
        LastShow = null;
    }

    public void Dispose() => Clear();
}
