using Brutal.Logging;
using CineCam.Core;
using CineCam.Director;
using CineCam.Editing;
using CineCam.Features.Replay;
using CineCam.Features.Takes;
using KSA;

namespace CineCam.Features.Quick;

/// <summary>
/// The launch sequence of the Quick page: a take that the mod makes for the controlled vehicle on the pad (see
/// <see cref="LaunchSequence"/>) and runs without the file of the editor. The same take can go into the editor, where
/// every part of it can be changed by hand.
/// </summary>
internal static class QuickSequence
{
    /// <summary>The parts of the sequence. The countdown length, its engine start and its clock come from the Quick countdown settings.</summary>
    public static LaunchSequenceOptions Options { get; } = new();

    private static ShotFile? _started;
    private static string _status = "";

    // The file of the last start request, while no later status replaced its notes of the runner.
    private static ShotFile? _requested;

    /// <summary>The last thing that happened, for the Quick page: why the take did not start or ended early, or the notes of the start.</summary>
    public static string Status => _requested != null && TakeRunner.MadeFileNote is { } note && ReferenceEquals(note.File, _requested) ? note.Text : _status;

    /// <summary>
    /// The take of the sequence that the Quick page started last, which a replay of its recording plays, or null when
    /// the runner did not start it.
    /// </summary>
    public static Take? LastTake => _started != null && ReferenceEquals(TakeRunner.LastMadeFile, _started) ? _started.DefaultTake : null;

    /// <summary>True while the take of the sequence that the Quick page started runs.</summary>
    public static bool IsRunning => _started != null && TakeRunner.Current is { } take && ReferenceEquals(take.File, _started);

    /// <summary>Why a sequence cannot be made now, or null.</summary>
    public static string? Block()
    {
        if (TakeRunner.Current != null)
            return UiText.MessageText("text.1fcc30f7d576", "A take runs. Stop it first.");
        if (TakeRunner.Reset.IsActive)
            return UiText.MessageText("text.61c27e958661", "A reset runs. Wait until it is done.");
        if (ReplaySession.IsPlayingBack)
            return UiText.MessageText("text.7674b73028c8", "A replay is open. Close it first.");
        if (Program.Editor != null || Program.ControlledVehicle is not { IsDisposed: false } vehicle)
            return UiText.MessageText("text.d2d6a7832312", "Select a vehicle in flight.");
        if (vehicle.Parent is not Celestial)
            return UiText.MessageText("text.90a040e5aafb", "The vehicle must be near a planet or a moon.");
        if (!vehicle.Situation.HasAnyContact())
            return UiText.MessageText("sequence.block_ground", "The vehicle must stand on the ground, for example on the launch pad.");
        return null;
    }

    /// <summary>Starts the sequence for the controlled vehicle.</summary>
    public static void Start()
    {
        if (Block() is { } block)
        {
            SetStatus(block);
            return;
        }

        LaunchSequenceResult? made = Make(LaunchSequence.TakeName, out string problem);
        if (made == null)
        {
            SetStatus(problem);
            return;
        }

        ShotFile file = LaunchSequence.File(made.Take, Options.HideUi);
        if (!TakeRunner.RequestStart(file, endWhenAborted: true))
        {
            SetStatus(UiText.MessageText("sequence.not_started", "The sequence did not start, see the log."));
            return;
        }

        _started = file;
        _requested = file;
        _status = made.Notes.Count > 0 ? string.Join(" ", made.Notes) : "";
        if (made.Take.Countdown is { Ignite: true } && Program.ControlledVehicle is { } vehicle
            && Countdown.CountdownIgnition.ControlBlock(vehicle) is { } control)
        {
            // The count aborts at T-0 for the same reason. The note says it at the start, before the assembly runs.
            string note = UiText.Format("sequence.note_no_ignite", $"The countdown cannot start the engines: {control}.");
            _status = _status.Length > 0 ? UiText.Concat(UiText.Concat(_status, " "), note) : note;
            DefaultCategory.Log.Warning($"[CineCam] Launch sequence: the countdown cannot start the engines: {control}.");
        }
        DefaultCategory.Log.Info(FormattableString.Invariant(
            $"[CineCam] Launch sequence: assembly {made.AssemblyLength:F1} s, count at {made.CountdownAt:F1} s, T-0 at {made.T0:F1} s of the take."));
    }

    private static void SetStatus(string text)
    {
        _status = text;
        _requested = null;
    }

    public static void Stop()
    {
        if (IsRunning)
            TakeRunner.RequestStop();
    }

    /// <summary>
    /// The take of a launch sequence for the controlled vehicle where it stands now, or null with the reason. The
    /// launch time that a flight computer published sets T-0 when it is still to come.
    /// </summary>
    public static LaunchSequenceResult? Make(string name, out string problem)
    {
        problem = "";
        if (Program.ControlledVehicle is not { IsDisposed: false } vehicle)
        {
            problem = UiText.MessageText("text.d2d6a7832312", "Select a vehicle in flight.");
            return null;
        }

        SiteFrame? site = SiteFrame.FromVehicle(vehicle, null, null, out string note);
        if (site == null)
        {
            problem = UiText.Format("text.c9d1345a9863", $"No world point frame here: {note}.");
            return null;
        }

        var reader = new VehicleReader(vehicle);
        reader.RefreshExtent(0.0, force: true);
        site.Refresh();
        double? provider = Api.CineCamEvents.PlannedLaunch.SecondsAhead(Universe.GetElapsedSeconds());

        LaunchSequenceOptions options = Options.Clone();
        options.CountdownLength = CineCamSettings.QuickCountdownLength;
        options.Ignite = CineCamSettings.QuickCountdownIgnite;
        options.Style = CineCamSettings.QuickCountdownStyle;
        LaunchSequenceResult made = LaunchSequence.Build(options, new LaunchSequenceInput(reader.Height, reader.Width, reader.Frame(site), provider), name);
        // Without a Landmark near the vehicle the site is the ground under it, which a replay finds again from the anchor.
        made.Take.Anchor = site.Landmark == null ? site.Anchor : null;
        return made;
    }

    // Must not touch ImGui. It runs when the mod unloads.
    public static void Shutdown()
    {
        _started = null;
        _requested = null;
        _status = "";
    }
}
