using Brutal.Logging;
using CineCam.Api;
using CineCam.Director;
using CineCam.Director.Countdown;
using CineCam.Director.Replay;
using CineCam.Features.Replay;
using CineCam.Features.Takes;
using KSA;

namespace CineCam.Features;

// Feeds CineCamEvents from the live take, the replay and the render. All calls come from the main thread.
internal static class ApiFeed
{
    private enum Source { None, Live, Replay, Render }

    private sealed class ReplayRun(ReplayTakePlan plan, int jumps, double last, bool includeFrom)
    {
        public ReplayTakePlan Plan { get; } = plan;
        public int Jumps { get; } = jumps;
        public double Last { get; set; } = last;
        public bool IncludeFrom { get; set; } = includeFrom;
        public int InitialShot { get; set; } = -1;
        public bool InitialPending { get; set; } = true;
    }

    private static Source _source;
    private static ReplayRun? _replay;

    public static void Start() => CineCamEvents.ErrorLog = text => DefaultCategory.Log.Error(text);

    public static void Shutdown()
    {
        _source = Source.None;
        _replay = null;
        CineCamEvents.Reset();
        CineCamEvents.ErrorLog = null;
    }

    /// <summary>Raises <see cref="CineCamEvents.InterfaceChanged"/> when the hidden state of the game interface changed.</summary>
    public static void SyncInterface() =>
        CineCamEvents.SyncInterface(TakeRunner.HidesInterface || ReplaySession.IsRendering || ReplaySession.HidesInterface);

    #region Live

    public static void LiveStarted(ActiveTake take)
    {
        EndRun(Source.Replay, "a live take started");
        if (!ReferenceEquals(TakeRunner.Current, take)) return;
        SyncInterface();
        if (!ReferenceEquals(TakeRunner.Current, take)) return;
        _source = Source.Live;
        CineCamEvents.RaiseTakeStarted(take.Take.Name, take.DryRun ? "dryRun" : "live", take.HidUi, 0.0, []);
    }

    public static void LiveEnded(string reason)
    {
        SyncInterface();
        EndRun(Source.Live, reason);
    }

    public static void LiveEvent(string name, double takeSeconds, double? gameSeconds = null) =>
        Raise(Source.Live, () => CineCamEvents.RaiseFlightEvent(name, takeSeconds, gameSeconds ?? Universe.GetElapsedSeconds()));

    public static void LiveShot(Take take, int index) => Raise(Source.Live, () => Shot(take, index, true));

    public static void LiveCue(string name, double takeSeconds) =>
        Raise(Source.Live, () => CineCamEvents.RaiseCue(name, takeSeconds, Universe.GetElapsedSeconds()));

    /// <summary>A row of the assembly of a live take or a render, see <see cref="CineCamEvents.Assembly"/>.</summary>
    public static void Assembly(string kind, string detail, double takeSeconds) =>
        CineCamEvents.RaiseAssembly(kind, detail, takeSeconds);

    public static void LiveTick(Take take, DirectorFrame frame, double takeSeconds)
    {
        if (_source != Source.Live)
            return;
        CineCamEvents.SetTakeSeconds(takeSeconds);
        if (frame.ShotIndex != CineCamEvents.ShotIndex)
            Shot(take, frame.ShotIndex, false);
    }

    public static void LiveTime(double takeSeconds)
    {
        if (_source == Source.Live) CineCamEvents.SetTakeSeconds(takeSeconds);
    }

    public static void LiveCountdown(CountdownStep step) =>
        Raise(Source.Live, () => CineCamEvents.RaiseCountdown(step.Name, step.Value, step.Time));

    /// <summary>The countdown of the Quick page has no take, so its steps go out whatever runs.</summary>
    public static void QuickCountdown(CountdownStep step)
    {
        if (_source is Source.None or Source.Live)
            CineCamEvents.RaiseCountdown(step.Name, step.Value, step.Time);
    }

    /// <summary>Sets the countdown properties from the clock that shows, for a live take and the Quick page.</summary>
    public static void CountdownState(CountdownView view, double t0GameSeconds)
    {
        if (_source is Source.None or Source.Live)
            SetCountdown(view, t0GameSeconds);
    }

    #endregion

    #region Replay

    // Runs after the replay moved in a frame without a render, with the take time and the seek count from before
    // the move. A run lasts while the replay plays without a jump, so a seek, an edit of the take, a pause and the
    // end each end it. A new run starts where the play started in this frame, so a play from the take start
    // gives the items at 0 too.
    public static void ReplayFrame(ReplayScene scene, double before, int jumpsBefore, bool wasPlaying, int initialShot)
    {
        if (_source is Source.Live or Source.Render)
            return;
        ReplayTakePlayer player = scene.Player;
        bool playing = player.IsPlaying && player.Plan.Take != null && ReplaySession.TakeName != null;
        bool traversed = wasPlaying && player.Plan.Take != null && ReplaySession.TakeName != null
            && player.Jumps == jumpsBefore && player.Time >= before;
        if (_replay is { } run)
        {
            bool jumped = player.Jumps != run.Jumps || !ReferenceEquals(player.Plan, run.Plan) || player.Time < run.Last;
            if (!jumped)
                Step(scene, run);
            if (!ReferenceEquals(ReplaySession.Scene, scene) || _source is Source.Live or Source.Render) return;
            if (jumped || !playing)
            {
                string reason = jumped ? "the replay moved to another time or the take changed"
                    : player.Time >= player.Duration ? "the end of the replay" : "the replay paused";
                EndRun(Source.Replay, reason);
                if (!ReferenceEquals(ReplaySession.Scene, scene)) return;
                if (!jumped && !playing) return;
            }
        }

        if (_replay == null && (playing || traversed))
        {
            double start = player.Jumps == jumpsBefore && before <= player.Time ? before : player.Time;
            StartReplayRun(scene, start, player.Jumps == jumpsBefore ? initialShot : player.Frame?.ShotIndex ?? -1);
            if (_replay is not { } started || !Current(scene, started)) return;
            Step(scene, started);
            if (Current(scene, started) && !playing) EndRun(Source.Replay, "the end of the replay");
        }
    }

    public static void ReplayOpened(string recording)
    {
        SyncInterface();
        CineCamEvents.RaiseReplayOpened(recording);
    }

    public static void ReplayClosed()
    {
        EndRun(Source.Replay, "the replay closed");
        SyncInterface();
        CineCamEvents.RaiseReplayClosed();
    }

    // The frame is already at the time after the move, so the shot that runs at the start is the one of the frame
    // unless it started in the move, which the first step reports.
    private static void StartReplayRun(ReplayScene scene, double time, int initialShot)
    {
        ReplayTakePlayer player = scene.Player;
        Take take = player.Plan.Take!;
        bool fromStart = time <= 1e-9;
        var run = new ReplayRun(player.Plan, player.Jumps, time, fromStart) { InitialShot = initialShot };
        _replay = run;
        _source = Source.Replay;
        SyncInterface();
        if (!Current(scene, run)) return;
        IEnumerable<string> passed = ReplayFeed.CuesUntil(player.Plan, time)
            .Where(cue => !fromStart || cue.TakeSeconds < time).Select(cue => cue.Name);
        CineCamEvents.RaiseTakeStarted(take.Name, "replay", CineCamEvents.InterfaceHidden, time, passed);
    }

    private static void Step(ReplayScene scene, ReplayRun run)
    {
        ReplayTakePlayer player = scene.Player;
        double time = player.Time;
        if (time == run.Last && !run.IncludeFrom && !run.InitialPending)
            return;
        List<FeedItem> due = ReplayFeed.Due(run.Plan, run.Last, time, run.IncludeFrom);
        bool moved = time > run.Last;
        run.Last = time;
        run.IncludeFrom = false;
        CineCamEvents.SetTakeSeconds(time);
        double start = scene.Flight.StartTime;
        foreach (FeedItem item in due.Where(item => item.Kind == FeedKind.Event))
        {
            CineCamEvents.RaiseFlightEvent(item.Name, item.TakeSeconds, start + run.Plan.RecordingTime(item.TakeSeconds));
            if (!Current(scene, run)) return;
        }
        SetCountdown(run.Plan.Countdown?.Track.At(time) ?? CountdownView.None, double.NaN);
        foreach (FeedItem item in due.Where(item => item.Kind == FeedKind.Countdown))
        {
            CineCamEvents.RaiseCountdown(item.Name, item.Value, item.TakeSeconds);
            if (!Current(scene, run)) return;
        }
        var announced = new HashSet<int>();
        if (run.InitialShot >= 0 && run.Plan.Take is { } initialTake)
        {
            int initial = run.InitialShot;
            run.InitialShot = -1;
            announced.Add(initial);
            Shot(initialTake, initial, true);
            if (!Current(scene, run)) return;
        }
        if ((moved || announced.Count > 0 || run.InitialPending) && player.Frame is { } frame && run.Plan.Take is { } take)
        {
            foreach (int index in frame.StartedShots)
            {
                if (announced.Add(index)) Shot(take, index, true);
                if (!Current(scene, run)) return;
            }
            if (run.InitialPending && frame.ShotIndex >= 0 && announced.Add(frame.ShotIndex))
            {
                Shot(take, frame.ShotIndex, true);
                if (!Current(scene, run)) return;
            }
            if (frame.ShotIndex != CineCamEvents.ShotIndex)
                Shot(take, frame.ShotIndex, false);
        }
        run.InitialPending = false;

        foreach (FeedItem item in due.Where(item => item.Kind == FeedKind.Cue))
        {
            CineCamEvents.RaiseCue(item.Name, item.TakeSeconds, start + run.Plan.RecordingTime(item.TakeSeconds));
            if (!Current(scene, run)) return;
        }
    }

    private static bool Current(ReplayScene scene, ReplayRun run) =>
        ReferenceEquals(ReplaySession.Scene, scene) && ReferenceEquals(_replay, run) && _source == Source.Replay
        && scene.Player.Jumps == run.Jumps && ReferenceEquals(scene.Player.Plan, run.Plan);

    #endregion

    #region Render

    public static void RenderStarted(string take, string folder, ReplayTakePlan plan, double start)
    {
        EndRun(Source.Replay, "a render started");
        if (!ReplaySession.OwnsRender(plan, folder)) return;
        _source = Source.Render;
        CineCamEvents.RaiseRenderStarted(take, folder);
        if (!ReplaySession.OwnsRender(plan, folder)) return;
        SyncInterface();
        if (!ReplaySession.OwnsRender(plan, folder)) return;
        // ReplayRenderLog.TimedRows gives a cue at the first picture a row of its own, so only the cues before it count as passed.
        IEnumerable<string> passed = ReplayFeed.CuesUntil(plan, start).Where(cue => cue.TakeSeconds < start - 1e-9).Select(cue => cue.Name);
        CineCamEvents.RaiseTakeStarted(take, "render", true, start, passed);
    }

    /// <summary>The rows are the event and cue rows of one picture, the frame is the director frame of that picture.</summary>
    public static void RenderPicture(ReplayTakePlan plan, double flightStart, double takeSeconds, IEnumerable<ReplayRenderRow> rows,
        DirectorFrame? frame, bool first)
    {
        if (_source != Source.Render)
            return;
        CineCamEvents.SetTakeSeconds(takeSeconds);
        List<ReplayRenderRow> list = rows.ToList();
        foreach (ReplayRenderRow row in list.Where(row => row.Kind == "event"))
            CineCamEvents.RaiseFlightEvent(row.Name, row.TakeSeconds, flightStart + plan.RecordingTime(row.TakeSeconds));
        SetCountdown(plan.Countdown?.Track.At(takeSeconds) ?? CountdownView.None, double.NaN);
        foreach (ReplayRenderRow row in list.Where(row => row.Kind == "countdown" && row.Value.HasValue))
            CineCamEvents.RaiseCountdown(row.Name, row.Value!.Value, row.TakeSeconds);
        if (frame != null && plan.Take is { } take)
        {
            if (first && frame.ShotIndex >= 0 && !frame.StartedShots.Contains(frame.ShotIndex))
                Shot(take, frame.ShotIndex, true);
            foreach (int index in frame.StartedShots)
                Shot(take, index, true);
            if (frame.ShotIndex != CineCamEvents.ShotIndex)
                Shot(take, frame.ShotIndex, false);
        }

        foreach (ReplayRenderRow row in list.Where(row => row.Kind == "cue"))
            CineCamEvents.RaiseCue(row.Name, row.TakeSeconds, flightStart + plan.RecordingTime(row.TakeSeconds));
    }

    public static void RenderEnded(string take, string folder, string reason)
    {
        SyncInterface();
        EndRun(Source.Render, reason);
        CineCamEvents.RaiseRenderEnded(take, folder, reason);
    }

    #endregion

    private static void EndRun(Source source, string reason)
    {
        if (_source != source)
            return;
        _source = Source.None;
        _replay = null;
        CineCamEvents.SetCountdown("", 0.0, 0.0, 0.0);
        CineCamEvents.RaiseTakeEnded(reason);
    }

    private static void SetCountdown(CountdownView view, double t0GameSeconds)
    {
        CountdownStatus status = view.Status == CountdownStatus.Done ? view.Face : view.Status;
        string name = view.Status == CountdownStatus.Armed || view.Visible ? CountdownText.StatusName(status) : "";
        CineCamEvents.SetCountdown(name, view.Value, view.Length, t0GameSeconds);
    }

    private static void Raise(Source source, Action raise)
    {
        if (_source == source)
            raise();
    }

    private static void Shot(Take take, int index, bool started)
    {
        if (index < 0 || index >= take.Shots.Count)
        {
            CineCamEvents.SetShot(-1, "", "");
            return;
        }

        Shot shot = take.Shots[index];
        string type = shot.Type.ToString().ToLowerInvariant();
        if (started)
            CineCamEvents.RaiseShotStarted(index, type, shot.Name);
        else
            CineCamEvents.SetShot(index, type, shot.Name);
    }
}
