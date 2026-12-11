using System.Globalization;

namespace CineCam.Director;

/// <summary>
/// The regression scenario of the in-game self test: one game start that runs the stages of the other scenarios one
/// after another on the same game, so a whole release is checked with few game starts. The code uses no game type.
/// </summary>
public static class AutotestRegressionPlan
{
    public const string Scenario = "regression";

    /// <summary>
    /// The stages in their order. "probe" reads a static flag of another mod that the variable of the probe names,
    /// "checkpoint" saves the game on the pad, "provider" and "standby" count to a launch time that the test publishes
    /// as a flight computer would, "base" plays the takes A and B, "reset" loads the checkpoint and plays a countdown
    /// that starts the engines, "spawn" puts the saved vehicle on the pad, "assembly" plays its assembly with the piece
    /// settings as a live take, "seqabort" runs a launch sequence of the Quick page without the assembly and aborts its
    /// count, "sequence" runs the launch sequence with the assembly and "replay" renders the recording of it.
    /// </summary>
    public static readonly string[] Stages = { "probe", "checkpoint", "provider", "standby", "base", "reset", "spawn", "assembly", "seqabort", "sequence", "replay" };

    /// <summary>The source name with which the test publishes its launch times.</summary>
    public const string ProviderSource = "CineCam self test";

    /// <summary>The launch time of the provider take, in seconds after the take start, before the test moves it.</summary>
    public const double ProviderLead = 14.0;

    public const double ProviderMoveAt = 3.0;

    /// <summary>The move of the launch time at <see cref="ProviderMoveAt"/>, in seconds. It is larger than the retime tolerance of the count.</summary>
    public const double ProviderMove = -2.0;

    /// <summary>The launch time of the standby take, far enough away that the clear comes long before T-0.</summary>
    public const double StandbyLead = 25.0;

    public const double StandbyClearAt = 3.0;

    /// <summary>The game seconds that at least pass between the save of the checkpoint and its load.</summary>
    public const double ResetMinGameSeconds = 60.0;

    /// <summary>The vehicle stands at most this far from the place of the save after the reset.</summary>
    public const double ResetMaxShiftMeters = 50.0;

    /// <summary>A frame longer than this is a hitch that a viewer sees.</summary>
    public const double HitchMs = 100.0;

    public const double SequenceAssembly = 20.0;
    public const double SequenceHold = 2.0;
    public const double SequenceAfterLiftoff = 12.0;

    /// <summary>The abort of the count of the seqabort stage, in seconds after the count started.</summary>
    public const double SequenceAbortAfter = 3.0;

    /// <summary>
    /// The take of a launch sequence whose count was aborted ended some seconds after the abort, while the clock showed
    /// ABORT, with the abort as its reason.
    /// </summary>
    public static AutotestCheck EndsAfterAbort(IReadOnlyList<CsvRow> rows, string endReason, double endSeconds, double showSeconds)
    {
        double? abort = AutotestCountdownPlan.StepTime(rows, "abort");
        bool reason = endReason.Contains("the countdown was aborted", StringComparison.Ordinal);
        double after = abort is double at ? endSeconds - at : double.NaN;
        bool pass = reason && abort != null && Math.Abs(after - showSeconds) <= 1.0;
        return new AutotestCheck("take ends after the abort", pass, string.Create(CultureInfo.InvariantCulture,
            $"abort at {abort?.ToString("F2", CultureInfo.InvariantCulture) ?? "none"} s, take end at {endSeconds:F2} s ({after:F2} s later, expected {showSeconds:F1} +- 1), end reason: {endReason}"));
    }

    /// <summary>
    /// The start of a take has at most one cut: the first frames may hold the camera from before the take while the
    /// assembly copy is built, then the take camera cuts in once and never goes back to the old view. The positions are
    /// in one site frame, in meters; a step of more than 2 m between two frames counts as a cut.
    /// </summary>
    public static AutotestCheck OpeningShot(V3? before, IReadOnlyList<V3> first)
    {
        if (before is not V3 from || first.Count < 3)
            return new AutotestCheck("one cut into the take", false, $"camera before the take {(before == null ? "unknown" : "known")}, {first.Count} first frames seen");
        // The step from the camera before the take into the first frame counts too, so a cut on the first frame is seen.
        var path = new List<V3>(first.Count + 1) { from };
        path.AddRange(first);
        int cuts = path.Zip(path.Skip(1)).Count(p => (p.Second - p.First).Length > 2.0);
        int left = -1;
        for (int i = 0; i < first.Count; i++)
        {
            if ((first[i] - from).Length > 1.0)
            {
                left = i;
                break;
            }
        }
        bool back = left >= 0 && first.Skip(left).Any(p => (p - from).Length <= 1.0);
        bool pass = left >= 0 && cuts <= 1 && !back;
        return new AutotestCheck("one cut into the take", pass, string.Create(CultureInfo.InvariantCulture,
            $"{first.Count} first frames: {cuts} cut(s), the take camera from frame {left + 1}{(back ? ", then back to the camera from before" : "")}"));
    }

    /// <summary>The pictures a second of the replay render, low so the render stays short.</summary>
    public const double RenderFps = 12.0;

    /// <summary>The stages of a stage list text, in the order of <see cref="Stages"/>. Empty or null gives all.</summary>
    public static List<string> ParseStages(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Stages.ToList();
        var wanted = new HashSet<string>(text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase);
        return Stages.Where(wanted.Contains).ToList();
    }

    /// <summary>A take on the pad whose count takes T-0 from the launch time of a flight computer. The test stops it.</summary>
    public static CountdownTestTake ProviderTake(string name) =>
        new(name, 10.0, false, "bottom") { ProviderT0 = true, Style = "minimal", TakeSeconds = 40.0 };

    /// <summary>The steps of the count include these names, in any order.</summary>
    public static AutotestCheck HasSteps(IReadOnlyList<CsvRow> rows, params string[] names)
    {
        List<string> seen = AutotestCountdownPlan.Steps(rows).Select(r => r.Name).ToList();
        string[] missing = names.Where(n => !seen.Contains(n)).ToArray();
        return new AutotestCheck("countdown steps", missing.Length == 0,
            $"expected {string.Join(", ", names)}; seen {(seen.Count == 0 ? "none" : string.Join(", ", seen))}");
    }

    /// <summary>The steps of the count have none of these names.</summary>
    public static AutotestCheck LacksSteps(IReadOnlyList<CsvRow> rows, params string[] names)
    {
        string[] found = AutotestCountdownPlan.Steps(rows).Select(r => r.Name).Where(names.Contains).Distinct().ToArray();
        return new AutotestCheck("no " + string.Join(", ", names), found.Length == 0, found.Length == 0 ? "none seen" : "seen " + string.Join(", ", found));
    }

    /// <summary>The number of steps with this name.</summary>
    public static int StepCount(IReadOnlyList<CsvRow> rows, string name) => AutotestCountdownPlan.Steps(rows).Count(r => r.Name == name);

    /// <summary>The first step of this name came at the game time <paramref name="expected"/>, within the tolerance.</summary>
    public static AutotestCheck StepAtGameTime(IReadOnlyList<CsvRow> rows, string name, double expected, double tolerance)
    {
        CsvRow? row = AutotestCountdownPlan.Steps(rows).FirstOrDefault(r => r.Name == name);
        bool pass = row != null && Math.Abs(row.GameSeconds - expected) <= tolerance;
        return new AutotestCheck($"{name} at the published time", pass, row == null
            ? $"no {name} step"
            : string.Create(CultureInfo.InvariantCulture, $"{name} at game time {row.GameSeconds:F3} s, published {expected:F3} s, difference {row.GameSeconds - expected:F3} (at most {tolerance:F3})"));
    }

    /// <summary>
    /// No frame from the start of the build of the assembly copy to some frames after it, and no frame at the end of the
    /// assembly, took longer than <see cref="HitchMs"/>.
    /// </summary>
    public static AutotestCheck NoHitch(int buildFrames, double buildMaxMs, double endMaxMs, double medianMs)
    {
        bool pass = buildFrames > 0 && buildMaxMs <= HitchMs && endMaxMs <= HitchMs;
        return new AutotestCheck("no hitch at the assembly", pass, string.Create(CultureInfo.InvariantCulture,
            $"copy built in {buildFrames} frames, longest frame {buildMaxMs:F1} ms at the build and {endMaxMs:F1} ms at the end (at most {HitchMs:F0}), median frame {medianMs:F1} ms"));
    }

    public static double Median(IReadOnlyCollection<double> values)
    {
        if (values.Count == 0)
            return double.NaN;
        double[] sorted = values.OrderBy(v => v).ToArray();
        int middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : 0.5 * (sorted[middle - 1] + sorted[middle]);
    }
}
