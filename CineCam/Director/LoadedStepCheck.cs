namespace CineCam.Director;

/// <summary>
/// Decides whether an orbit result that the game computed before a save load still fits the game time
/// after the load. The game applies a staged result in the next frame and moves the body to its time,
/// so a result is valid only when its time is the end of the step that the game applies next.
/// </summary>
public static class LoadedStepCheck
{
    /// <summary>
    /// True when a ready result carries a state at another time than the next step. A ready result
    /// without a state (a step of 0 s) changes nothing and is kept.
    /// </summary>
    public static bool IsStale(bool resultsReady, Int128? stagedNanoseconds, Int128 nextStepNanoseconds) =>
        resultsReady && stagedNanoseconds is { } staged && staged != nextStepNanoseconds;
}
