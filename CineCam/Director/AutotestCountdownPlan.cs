using System.Globalization;
using System.Text;
using System.Text.Json;

namespace CineCam.Director;

/// <summary>
/// One take of the countdown self test. <see cref="Camera"/> "launch" frames the count, the ignition and the climb,
/// "pad" holds one view of the pad for <see cref="TakeSeconds"/>.
/// </summary>
public sealed record CountdownTestTake(string Name, double Length, bool Ignite, string Position)
{
    public double WaitTimeout { get; init; } = 20.0;
    public bool Offline { get; init; }
    public string Grab { get; init; } = "swapchain";
    public string Folder { get; init; } = "";
    public double Fps { get; init; } = AutotestCountdownPlan.Fps;
    public bool FromCheckpoint { get; init; }
    public double? SpeedTo { get; init; }
    public string Camera { get; init; } = "pad";
    public double TakeSeconds { get; init; } = 6.0;

    /// <summary>The look of the clock, as the shot file names it.</summary>
    public string Style { get; init; } = "webcast";

    /// <summary>Scripted holds as countdown values and seconds.</summary>
    public (double At, double Seconds)[] Holds { get; init; } = [];

    /// <summary>True takes T-0 from the launch time that a flight computer publishes.</summary>
    public bool ProviderT0 { get; init; }
}

/// <summary>
/// The countdown scenario of the in-game self test: the takes as shot file text and the checks of their event logs.
/// The code uses no game type.
/// </summary>
public static class AutotestCountdownPlan
{
    public const string Scenario = "countdown";
    public const string Checkpoint = "cinecam-autotest-countdown";
    public const double Fps = 30.0;

    /// <summary>The length of the count of the main take. It is longer than 10 s, so the radio lines before T-10 play too.</summary>
    public const double MainLength = 15.0;

    /// <summary>The take time at which the test launches by hand in the observe take, two seconds before T-0.</summary>
    public const double EarlyLaunchAt = 6.0;

    public const double EarlyLength = 8.0;

    /// <summary>
    /// The stages in their order. "zero" moves the throttle to its least value, "throttle" to full, "checkpoint"
    /// saves the game and "quick" runs the countdown of the Quick page, all without a take.
    /// </summary>
    public static readonly string[] Stages =
        { "abort", "zero", "guard", "clean", "quick", "speed", "throttle", "checkpoint", "main", "bottom", "top", "early", "replay" };

    /// <summary>The clock styles, as the shot file names them.</summary>
    public static readonly string[] Styles = { "webcast", "minimal", "glass", "console" };

    /// <summary>
    /// The stages that compare the clock styles, which run only when a stage list names them: "night" moves the time
    /// of day to the night and plays a short count in each style on the pad, "stylesrec" records a launch with a hold
    /// and "styles" renders its replay once in each style.
    /// </summary>
    public static readonly string[] StyleStages = { "night", "stylesrec", "styles" };

    /// <summary>The stages that load the checkpoint before their take.</summary>
    public static bool NeedsCheckpoint(string stage) => stage is "bottom" or "top" or "early";

    /// <summary>The stages of a stage list text, in the order of <see cref="Stages"/>. Empty or null gives all.</summary>
    public static List<string> ParseStages(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Stages.ToList();
        var wanted = new HashSet<string>(text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase);
        var stages = new List<string>();
        // The night comes first, because a vehicle that flew cannot count on the pad again.
        if (wanted.Contains("night"))
        {
            stages.Add("night");
            stages.AddRange(Styles.Select(s => "night-" + s));
        }

        stages.AddRange(Stages.Where(wanted.Contains));
        stages.AddRange(StyleStages.Skip(1).Where(wanted.Contains));
        return stages;
    }

    public static CountdownTestTake Take(string stage, string root) => stage switch
    {
        "abort" => new CountdownTestTake("cdAbort", 3.0, false, "bottom-right") { WaitTimeout = 3.0, TakeSeconds = 13.0 },
        "guard" => new CountdownTestTake("cdGuard", 3.0, true, "bottom-left") { TakeSeconds = 10.0 },
        "speed" => new CountdownTestTake("cdSpeed", 4.0, true, "top") { SpeedTo = 2.0, TakeSeconds = 10.0 },
        "clean" => new CountdownTestTake("cdClean", 4.0, false, "bottom") { Offline = true, Grab = "clean", Folder = Path.Combine(root, "clean"), TakeSeconds = 2.0 },
        "main" => new CountdownTestTake("cdMain", MainLength, true, "bottom") { Camera = "launch" },
        "bottom" => new CountdownTestTake("cdBottom", MainLength, true, "bottom") { Camera = "launch", Offline = true, Folder = Path.Combine(root, "bottom"), FromCheckpoint = true },
        "top" => new CountdownTestTake("cdTop", MainLength, true, "top") { Camera = "launch", Offline = true, Folder = Path.Combine(root, "top"), FromCheckpoint = true },
        "early" => new CountdownTestTake("cdEarly", EarlyLength, false, "bottom") { Camera = "launch", FromCheckpoint = true },
        "stylesrec" => new CountdownTestTake("cdStyles", 12.0, true, "bottom") { Camera = "launch", Holds = [(-5.0, 3.0)] },
        _ when stage.StartsWith("night-", StringComparison.Ordinal) =>
            new CountdownTestTake("cdNight" + char.ToUpperInvariant(stage[6]) + stage[7..], 10.0, false, "bottom")
            {
                Style = stage[6..], Holds = [(-6.0, 2.0)], TakeSeconds = 7.0, Camera = "pad",
            },
        _ => throw new ArgumentException("no take for the stage " + stage, nameof(stage)),
    };

    // The camera distance that suits the vehicle, as in the other self test takes.
    private static double Reach(double height) => Math.Max(height * 1.1, 12.0);

    public static string ShotFile(CountdownTestTake take, double vehicleHeight)
    {
        double h = Math.Max(vehicleHeight, 5.0);
        double r = Reach(h);
        var sb = new StringBuilder();
        sb.Append("{\n  \"fps\": ").Append(N(take.Fps)).Append(",\n  \"hideUi\": true,\n");
        if (take.Offline)
            sb.Append("  \"capture\": { \"mode\": \"offline\", \"fps\": ").Append(N(take.Fps)).Append(", \"folder\": ")
                .Append(Quote(take.Folder.Replace('\\', '/'))).Append(", \"grab\": ").Append(Quote(take.Grab)).Append(" },\n");
        sb.Append("  \"takes\": [\n    {\n      \"name\": ").Append(Quote(take.Name)).Append(",\n      \"default\": true,\n");
        if (take.FromCheckpoint)
            sb.Append("      \"checkpoint\": ").Append(Quote(Checkpoint)).Append(",\n      \"autoStart\": true,\n      \"autoStartDelay\": 1,\n");
        sb.Append("      \"camera\": [\n");
        string[] shots = take.Camera == "launch"
            ? new[]
            {
                $"        {{ \"type\": \"orbit\", \"target\": \"site\", \"center\": [0, 0, 0], \"radius\": {N(r * 1.7)}, \"height\": {N(h * 0.25)}, \"startDeg\": 200, \"degPerSec\": 2.5, \"lookAt\": {Vec(h * 0.45, 0, 0)}, \"duration\": {N(take.Length - 3.0)}, \"fov\": 40 }}",
                $"        {{ \"type\": \"tripod\", \"target\": \"site\", \"position\": {Vec(2, -r * 1.0, -r * 0.7)}, \"lookAt\": {Vec(h * 0.45, 0, 0)}, \"duration\": 9, \"fov\": 50, \"at\": {N(take.Length - 3.0)}, \"transition\": {{ \"type\": \"blend\", \"seconds\": 0.5 }} }}",
                $"        {{ \"type\": \"track\", \"target\": \"site\", \"position\": {Vec(3, -r * 2.2, -r * 1.4)}, \"duration\": 9, \"fov\": 35, \"transition\": {{ \"type\": \"blend\", \"seconds\": 1.0 }}, \"at\": {{ \"event\": \"liftoff\", \"delay\": 1.5 }} }}",
            }
            : new[]
            {
                $"        {{ \"type\": \"tripod\", \"target\": \"site\", \"position\": {Vec(2, -r * 1.3, -r * 0.9)}, \"lookAt\": {Vec(h * 0.4, 0, 0)}, \"duration\": {N(take.TakeSeconds)}, \"fov\": 40 }}",
            };
        sb.Append(string.Join(",\n", shots)).Append("\n      ],\n");
        if (take.SpeedTo is double speed)
            sb.Append("      \"speed\": [ { \"at\": 0.5, \"to\": ").Append(N(speed)).Append(", \"ramp\": 0.3 } ],\n");
        sb.Append("      \"countdown\": { \"length\": ").Append(N(take.Length));
        if (take.Ignite)
            sb.Append(", \"ignite\": true");
        if (take.ProviderT0)
            sb.Append(", \"t0\": \"launchProvider\"");
        if (take.WaitTimeout != 20.0)
            sb.Append(", \"waitTimeout\": ").Append(N(take.WaitTimeout));
        if (take.Holds.Length > 0)
            sb.Append(", \"holds\": [ ").Append(string.Join(", ", take.Holds.Select(h => $"{{ \"at\": {N(h.At)}, \"seconds\": {N(h.Seconds)} }}"))).Append(" ]");
        sb.Append(", \"overlay\": { \"position\": ").Append(Quote(take.Position)).Append(", \"style\": ").Append(Quote(take.Style)).Append(" } }\n");
        sb.Append("    }\n  ]\n}\n");
        return sb.ToString();
    }

    #region Checks

    /// <summary>The steps of the count, without the rows of a new launch time of the provider.</summary>
    public static List<CsvRow> Steps(IEnumerable<CsvRow> rows) =>
        rows.Where(r => r.Kind == "countdown" && r.Name != "provider").ToList();

    /// <summary>The steps of the count are these names in this order, at times that never go back.</summary>
    public static AutotestCheck StepsInOrder(IReadOnlyList<CsvRow> rows, params string[] expected)
    {
        List<CsvRow> steps = Steps(rows);
        string seen = string.Join(", ", steps.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.Name}@{s.RealSeconds:F3}")));
        bool names = steps.Select(s => s.Name).SequenceEqual(expected);
        bool ordered = steps.Zip(steps.Skip(1)).All(p => p.Second.RealSeconds >= p.First.RealSeconds - 1e-6);
        return new AutotestCheck("countdown steps", names && ordered, $"expected {string.Join(", ", expected)}; seen {(seen.Length == 0 ? "none" : seen)}");
    }

    public static double? StepTime(IEnumerable<CsvRow> rows, string name) =>
        Steps(rows).Where(r => r.Name == name).Select(r => (double?)r.RealSeconds).FirstOrDefault();

    public static AutotestCheck StepAt(IReadOnlyList<CsvRow> rows, string name, double expected, double tolerance)
    {
        double? time = StepTime(rows, name);
        bool pass = time is double t && Math.Abs(t - expected) <= tolerance;
        return new AutotestCheck($"{name} at {N(expected)} s", pass,
            time is double at ? string.Create(CultureInfo.InvariantCulture, $"{name} at take time {at:F3} s, expected {expected:F3} +- {tolerance:F3}") : $"no {name} step");
    }

    /// <summary>The count ended as aborted with a reason that contains the given text.</summary>
    public static AutotestCheck AbortedWith(IReadOnlyList<CsvRow> rows, string reasonPart)
    {
        CsvRow? abort = Steps(rows).FirstOrDefault(r => r.Name == "abort");
        bool pass = abort != null && abort.Detail.Contains(reasonPart, StringComparison.OrdinalIgnoreCase);
        return new AutotestCheck("abort reason", pass, abort == null ? "no abort step" : $"abort: {abort.Detail} (expected the reason to name \"{reasonPart}\")");
    }

    /// <summary>The engines push first at most <paramref name="maxDelay"/> seconds from T-0, before or after it.</summary>
    public static AutotestCheck ThrustAtT0(double? t0, double? firstThrust, double lastNoThrust, double maxDelay)
    {
        if (t0 is not double zero || firstThrust is not double thrust)
            return new AutotestCheck("thrust at T-0", false, $"T-0 {(t0 == null ? "missing" : "seen")}, thrust {(firstThrust == null ? "never seen" : "seen")}");
        double delay = thrust - zero;
        bool pass = Math.Abs(delay) <= maxDelay + 1e-6;
        return new AutotestCheck("thrust at T-0", pass, string.Create(CultureInfo.InvariantCulture,
            $"T-0 at {zero:F3} s, last frame without thrust at {lastNoThrust:F3} s, first frame with thrust at {thrust:F3} s, delay {delay:F3} s (at most {maxDelay:F3} either way)"));
    }

    /// <summary>No frame of the take had thrust, for a count that must not start the engines.</summary>
    public static AutotestCheck NoThrust(double? firstThrust) =>
        new("no thrust", firstThrust == null, firstThrust is double t ? string.Create(CultureInfo.InvariantCulture, $"thrust at {t:F3} s") : "no frame had thrust");

    #endregion

    private static string N(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Vec(double x, double y, double z) => $"[{N(x)}, {N(y)}, {N(z)}]";

    private static string Quote(string text) => JsonSerializer.Serialize(text);
}
