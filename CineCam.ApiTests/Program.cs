using CineCam.Api;
using CineCam.Director;
using CineCam.Director.Replay;
using CineCam.Features;
using CineCam.Features.Replay;

int failed = 0;
void Check(string name, Action action)
{
    try { action(); Console.WriteLine("PASS " + name); }
    catch (Exception ex) { failed++; Console.WriteLine("FAIL " + name + ": " + ex.Message); }
}
void Expect(bool condition, string text) { if (!condition) throw new Exception(text); }

ReplayScene Scene(double duration, double eventTime, double start, string eventName = "mark", CineCam.Director.Countdown.LaunchCountdown? countdown = null)
{
    ApiFeed.Shutdown();
    ReplaySession.IsRendering = false;
    var flight = new ReplayFlight("game", "system", "body", 1000,
        [new ReplayActor(0, "vehicle", [new ReplaySegment(0, "parts",
            [new ReplaySample(0, new V3(600010, 0, 0), new ReplayRotation(0, 0, 0, 1), []),
             new ReplaySample(duration, new V3(600010, 0, 0), new ReplayRotation(0, 0, 0, 1), [])])])], [])
        { Events = [new ReplayEvent(eventTime, eventName)] };
    var world = new ReplayWorld(flight, 600000, segment => ReplayShape.FromBounds(V3.Zero, new V3(10, 1, 1), null));
    var file = new ShotFile();
    var take = new Take { Name = "test", Countdown = countdown };
    take.Shots.Add(new Shot { Type = ShotType.Tripod, Duration = duration, Position = new V3(10, 20, 30), LookAt = new V3(1, 0, 0) });
    take.Actions.Add(new TakeAction { Kind = ActionKind.Cue, Name = "overlay-in", At = Trigger.AtTime(eventTime) });
    file.Takes.Add(take);
    var player = new ReplayTakePlayer(world);
    player.Load(take, file, ReplaySite.At(world.Start));
    player.Seek(start);
    player.SetPlaying(true);
    var scene = new ReplayScene(player);
    ReplaySession.Scene = scene;
    ReplaySession.TakeName = take.Name;
    ApiFeed.ReplayOpened("recording");
    return scene;
}

List<string> Observe()
{
    var seen = new List<string>();
    CineCamEvents.TakeStarted += (_, _, _) => seen.Add("start");
    CineCamEvents.FlightEvent += (name, _, _) => seen.Add("event:" + name);
    CineCamEvents.ShotStarted += (index, _, _) => seen.Add("shot:" + index);
    CineCamEvents.Cue += (name, _, _) => seen.Add("cue:" + name);
    CineCamEvents.TakeEnded += (_, _, _) => seen.Add("end");
    CineCamEvents.ReplayClosed += _ => seen.Add("closed");
    CineCamEvents.Countdown += (step, _, _) => seen.Add("countdown:" + step);
    return seen;
}

void Tick(ReplayScene scene, double dt)
{
    var player = scene.Player;
    double before = player.Time;
    int jumps = player.Jumps, shot = player.Frame?.ShotIndex ?? -1;
    bool playing = player.IsPlaying;
    player.Advance(dt);
    ApiFeed.ReplayFrame(scene, before, jumps, playing, shot);
}
void Close()
{
    ReplaySession.Scene = null;
    ApiFeed.ReplayClosed();
}

Check("first playback interval retains final events and cues", () =>
{
    var scene = Scene(1, 1, 0.99);
    var seen = Observe();
    Tick(scene, 1);
    Expect(seen.SequenceEqual(["start", "event:mark", "shot:0", "cue:overlay-in", "end"]), string.Join(",", seen));
});
Check("an active starting shot follows the interval flight events", () =>
{
    var scene = Scene(2, 0.75, 0.5);
    var seen = Observe();
    Tick(scene, 0.5);
    Expect(seen.SequenceEqual(["start", "event:mark", "shot:0", "cue:overlay-in"]), string.Join(",", seen));
});
Check("an existing run publishes its end interval once", () =>
{
    var scene = Scene(1, 1, 0.4);
    var seen = Observe();
    Tick(scene, 0.1);
    seen.Clear();
    Tick(scene, 1);
    Expect(seen.SequenceEqual(["event:mark", "cue:overlay-in", "end"]), string.Join(",", seen));
});
Check("closing in TakeStarted does not restart a disposed replay", () =>
{
    var scene = Scene(2, 0.75, 0.5);
    var seen = Observe();
    CineCamEvents.TakeStarted += (_, _, _) => Close();
    Tick(scene, 0.5);
    Expect(seen.SequenceEqual(["start", "end", "closed"]) && !CineCamEvents.IsTakeRunning, string.Join(",", seen));
});
Check("closing in a flight event suppresses stale shot and cue dispatch", () =>
{
    var scene = Scene(2, 0.75, 0.5);
    var seen = Observe();
    CineCamEvents.FlightEvent += (_, _, _) => Close();
    Tick(scene, 0.5);
    Expect(seen.SequenceEqual(["start", "event:mark", "end", "closed"]) && !CineCamEvents.IsTakeRunning, string.Join(",", seen));
});
Check("closing from a jump end prevents an old-scene restart", () =>
{
    var scene = Scene(2, 1.8, 0.2);
    var seen = Observe();
    Tick(scene, 0.1);
    seen.Clear();
    CineCamEvents.TakeEnded += (_, _, _) => Close();
    scene.Player.Seek(0.5);
    Tick(scene, 0.1);
    Expect(seen.SequenceEqual(["end", "closed"]) && !CineCamEvents.IsTakeRunning, string.Join(",", seen));
});
Check("live event callbacks observe the current frame rather than the previous tick", () =>
{
    ApiFeed.Shutdown();
    var active = new CineCam.Features.Takes.ActiveTake(new Take { Name = "live" }, false, false);
    CineCam.Features.Takes.TakeRunner.Current = active;
    ApiFeed.LiveStarted(active);
    double observed = -1, eventTime = -1;
    CineCamEvents.FlightEvent += (_, time, _) => { observed = CineCamEvents.TakeSeconds; eventTime = time; };
    ApiFeed.LiveTime(3);
    ApiFeed.LiveEvent("maxq", 1, 1001);
    Expect(observed == 3 && eventTime == 1, "current frame state and delayed peak time must remain distinct");
});
Check("render start keeps its documented interface and take ordering", () =>
{
    var scene = Scene(2, 1, 0);
    var seen = new List<string>();
    ReplaySession.IsRendering = true;
    ReplaySession.RenderPlan = scene.Player.Plan;
    ReplaySession.RenderFolder = "render";
    CineCamEvents.RenderStarted += (_, _) => seen.Add("render");
    CineCamEvents.InterfaceChanged += hidden => seen.Add(hidden ? "hidden" : "shown");
    CineCamEvents.TakeStarted += (_, _, _) => seen.Add("take");
    ApiFeed.RenderStarted("test", "render", scene.Player.Plan, 0);
    Expect(seen.SequenceEqual(["render", "hidden", "take"]), string.Join(",", seen));
});
Check("closing a render from RenderStarted cannot publish an orphan take", () =>
{
    var scene = Scene(2, 1, 0);
    var seen = Observe();
    ReplaySession.IsRendering = true;
    ReplaySession.RenderPlan = scene.Player.Plan;
    ReplaySession.RenderFolder = "render";
    CineCamEvents.RenderEnded += (_, _, _) => seen.Add("render_end");
    CineCamEvents.RenderStarted += (_, _) =>
    {
        seen.Add("render");
        ReplaySession.IsRendering = false;
        ReplaySession.Scene = null;
        ApiFeed.RenderEnded("test", "render", "closed");
        ApiFeed.ReplayClosed();
    };
    ApiFeed.RenderStarted("test", "render", scene.Player.Plan, 0);
    Expect(seen.SequenceEqual(["render", "render_end", "closed"]) && !CineCamEvents.IsTakeRunning,
        string.Join(",", seen));
});
Check("countdown steps come after the flight events and before the shots and the cues", () =>
{
    var scene = Scene(3, 2, 1.5, "ignition", new CineCam.Director.Countdown.LaunchCountdown { Length = 1 });
    var seen = Observe();
    Tick(scene, 1);
    Expect(seen.SequenceEqual(["start", "event:ignition", "countdown:t0", "countdown:ignition", "shot:0", "cue:overlay-in"]), string.Join(",", seen));
    Expect(CineCamEvents.CountdownStatus == "flight" && Math.Abs(CineCamEvents.CountdownSeconds - 0.5) < 1e-9 && CineCamEvents.CountdownLength == 1,
        $"{CineCamEvents.CountdownStatus} {CineCamEvents.CountdownSeconds} {CineCamEvents.CountdownLength}");
    Expect(double.IsNaN(CineCamEvents.CountdownT0GameSeconds), "a replay has no T-0 for a flight computer");
    Close();
    Expect(CineCamEvents.CountdownStatus == "" && double.IsNaN(CineCamEvents.CountdownSeconds), "the end of the run clears the countdown");
});
Check("the countdown of the Quick page raises without a take, but not into a replay run", () =>
{
    ApiFeed.Shutdown();
    var steps = new List<string>();
    CineCamEvents.Countdown += (step, value, time) => steps.Add($"{step}:{value}:{time}");
    ApiFeed.QuickCountdown(new CineCam.Director.Countdown.CountdownStep("start", 0, -10));
    var scene = Scene(2, 1, 0.5);
    CineCamEvents.Countdown += (step, value, time) => steps.Add($"{step}:{value}:{time}");
    Tick(scene, 0.1);
    ApiFeed.QuickCountdown(new CineCam.Director.Countdown.CountdownStep("hold", 1, -5));
    Expect(steps.SequenceEqual(["start:-10:0"]), string.Join(",", steps));
    Close();
});
Check("a flight computer publishes and clears its planned launch, and bad values are ignored", () =>
{
    ApiFeed.Shutdown();
    var errors = new List<string>();
    CineCamEvents.ErrorLog = errors.Add;
    Expect(double.IsNaN(CineCamEvents.PlannedLaunchGameSeconds) && CineCamEvents.PlannedLaunchSource == "", "nothing at the start");
    int version = CineCamEvents.PlannedLaunchVersion;
    CineCamEvents.PublishPlannedLaunch(" Pilot ", 1234.5);
    Expect(CineCamEvents.PlannedLaunchGameSeconds == 1234.5 && CineCamEvents.PlannedLaunchSource == "Pilot" && CineCamEvents.PlannedLaunchVersion == version + 1, "published, the name trimmed");
    CineCamEvents.PublishPlannedLaunch("Pilot", 1234.5);
    Expect(CineCamEvents.PlannedLaunchVersion == version + 1, "the same value is no change");
    CineCamEvents.PublishPlannedLaunch("Other", 2000.0);
    Expect(CineCamEvents.PlannedLaunchSource == "Other" && CineCamEvents.PlannedLaunchGameSeconds == 2000.0, "the last publisher wins");
    CineCamEvents.ClearPlannedLaunch("Pilot");
    Expect(CineCamEvents.PlannedLaunchSource == "Other", "another source cannot clear it");
    CineCamEvents.PublishPlannedLaunch("Other", double.NaN);
    CineCamEvents.PublishPlannedLaunch("Other", double.PositiveInfinity);
    CineCamEvents.PublishPlannedLaunch("", 10.0);
    CineCamEvents.PublishPlannedLaunch(new string('x', CineCamEvents.MaxSourceLength + 1), 10.0);
    Expect(CineCamEvents.PlannedLaunchGameSeconds == 2000.0 && errors.Count == 3, "bad values are ignored and logged once per source: " + errors.Count);
    CineCamEvents.ClearPlannedLaunch("Other");
    Expect(double.IsNaN(CineCamEvents.PlannedLaunchGameSeconds) && CineCamEvents.PlannedLaunchSource == "", "cleared by its source");
    var api = typeof(CineCamEvents);
    var publish = api.GetMethod("PublishPlannedLaunch", [typeof(string), typeof(double)]);
    var clear = api.GetMethod("ClearPlannedLaunch", [typeof(string)]);
    publish!.Invoke(null, ["Reflected", 99.0]);
    Expect(api.GetProperty("PlannedLaunchGameSeconds")!.GetValue(null) is 99.0 && api.GetProperty("PlannedLaunchSource")!.GetValue(null) is "Reflected", "a call by reflection");
    clear!.Invoke(null, ["Reflected"]);
    CineCamEvents.PublishPlannedLaunch("Pilot", 5.0);
    ApiFeed.Shutdown();
    Expect(double.IsNaN(CineCamEvents.PlannedLaunchGameSeconds), "the unload clears it");
    CineCamEvents.ErrorLog = null;
});
Check("a planned launch is usable only while it is ahead of the game time", () =>
{
    var none = new CineCamEvents.PlannedLaunchValue("", double.NaN, 0);
    Expect(none.SecondsAhead(100.0) == null && !none.HasPassed(100.0), "nothing published");
    var ahead = new CineCamEvents.PlannedLaunchValue("Pilot", 130.0, 1);
    Expect(ahead.SecondsAhead(100.0) == 30.0 && !ahead.HasPassed(100.0), "ahead");
    Expect(ahead.SecondsAhead(130.0) == null && ahead.HasPassed(130.0), "at the time it has passed");
    Expect(ahead.SecondsAhead(200.0) == null && ahead.HasPassed(200.0), "passed");
});
Check("a reader on another thread sees the source and the time of one planned launch", () =>
{
    ApiFeed.Shutdown();
    bool torn = false;
    var stop = new ManualResetEventSlim();
    var reader = new Thread(() =>
    {
        while (!stop.IsSet)
        {
            CineCamEvents.PlannedLaunchValue launch = CineCamEvents.PlannedLaunch;
            if (launch.Source == "A" && launch.GameSeconds != 1.0 || launch.Source == "B" && launch.GameSeconds != 2.0)
                torn = true;
        }
    });
    reader.Start();
    for (int i = 0; i < 20000; i++)
        CineCamEvents.PublishPlannedLaunch(i % 2 == 0 ? "A" : "B", i % 2 == 0 ? 1.0 : 2.0);
    stop.Set();
    reader.Join();
    Expect(!torn, "a source with the time of another call");
    ApiFeed.Shutdown();
});
ApiFeed.Shutdown();
Console.WriteLine(failed == 0 ? "All API feed tests passed." : $"{failed} API feed tests failed.");
return failed == 0 ? 0 : 1;
