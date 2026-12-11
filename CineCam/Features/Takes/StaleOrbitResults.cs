using CineCam.Director;
using KSA;

namespace CineCam.Features.Takes;

// Program.PrepareFrame queues the orbit jobs of the celestial bodies for the next step before the frame
// hook of CineCam loads a checkpoint, and Universe.DeserializeSave only waits for those jobs. In the next
// frame Universe.ApplyOrbitSolvers applies their results, so every body goes back to its state at the
// game time from before the load, and Celestial.UpdatePerFrameData turns the planet to that time. While
// the reset holds the sim, CelestialUpdateTask makes no new state for a step of 0 s, so the old state
// stays: a vehicle on the ground then stands west of its pad by the rotation of the planet between the
// save and the load, and the site of the take is measured there.
internal static class StaleOrbitResults
{
    /// <summary>Discards the staged orbit states that do not belong to the next step. Call it in the frame of the load.</summary>
    public static int Discard()
    {
        CelestialSystem? system = Universe.CurrentSystem;
        if (system == null)
            return 0;

        Int128 next = Universe.GetNextSimStep().NextTime.Nanoseconds;
        int discarded = 0;
        foreach (IOrbitSolved body in system.All.OfType<IOrbitSolved>())
        {
            CelestialUpdateTask? task = body.UpdateTask;
            if (task == null || !LoadedStepCheck.IsStale(task.IsResultsReady, task.NewStateVectors?.StateTime.Nanoseconds, next))
                continue;
            // Only the state is stale. The orbit line points of the result stay, because a step of 0 s makes none.
            task.NewStateVectors = null;
            discarded++;
        }

        return discarded;
    }
}
