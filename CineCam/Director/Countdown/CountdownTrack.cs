namespace CineCam.Director.Countdown;

/// <summary>
/// <see cref="Armed"/> waits for the start and shows nothing. <see cref="Waiting"/> is T-0 without an ignition,
/// <see cref="Igniting"/> is T-0 after CineCam sent the engine start. <see cref="Standby"/> holds a count whose T-0
/// comes from a flight computer while it has published no launch time. <see cref="Done"/> fades the clock out.
/// </summary>
public enum CountdownStatus { Off, Armed, Counting, Hold, Waiting, Igniting, Flight, Liftoff, Aborted, Done, Standby }

/// <summary>The names of the steps in the event log, the recording and the API.</summary>
public static class CountdownSteps
{
    public const string Start = "start";
    public const string Hold = "hold";
    public const string Resume = "resume";
    public const string Abort = "abort";
    public const string T0 = "t0";
    public const string Ignite = "ignite";
    public const string Early = "early";
    public const string Ignition = "ignition";
    public const string Liftoff = "liftoff";

    /// <summary>A count with T-0 from the launch provider lost its launch time and holds.</summary>
    public const string Standby = "standby";

    /// <summary>A count with T-0 from the launch provider got a new launch time; the value is the new countdown value.</summary>
    public const string Retime = "retime";

    public static readonly string[] All = [Start, Hold, Resume, Abort, T0, Ignite, Early, Ignition, Liftoff, Standby, Retime];

    public static bool IsKnown(string? name) => name != null && Array.IndexOf(All, name) >= 0;
}

/// <summary>A change of the countdown at a take time. <see cref="Value"/> is the countdown value, negative before T-0.</summary>
public readonly record struct CountdownStep(string Name, double Time, double Value, string Detail = "");

/// <summary>
/// The value goes on at <see cref="Rate"/> countdown seconds per take second from <see cref="Time"/>.
/// <see cref="ShownAt"/> is the take time at which the clock appeared, for the fade in.
/// </summary>
public readonly record struct CountdownKey(double Time, double Value, double Rate, CountdownStatus Status, double ShownAt);

/// <summary>
/// What the overlay draws at a take time. <see cref="Face"/> is the status that the clock shows, which is the
/// status before the fade out while <see cref="Status"/> is <see cref="CountdownStatus.Done"/>.
/// </summary>
public readonly record struct CountdownView(CountdownStatus Status, CountdownStatus Face, double Value, double Alpha, double Length)
{
    public static readonly CountdownView None = new(CountdownStatus.Off, CountdownStatus.Off, 0.0, 0.0, 0.0);

    public bool Visible => Alpha > 0.0 && Face is not (CountdownStatus.Off or CountdownStatus.Armed or CountdownStatus.Done);

    /// <summary>The share of the count that is over, from 0 at the start to 1 at T-0.</summary>
    public double Progress => Length > 0.0 ? Math.Clamp(1.0 + Value / Length, 0.0, 1.0) : 0.0;
}

/// <summary>
/// The keys of one countdown over take time. A live take adds them as the count goes on, a replay builds them
/// all at once, and both look the value up with <see cref="At"/>, so a seek needs no state.
/// </summary>
public sealed class CountdownTrack
{
    public const double FadeInSeconds = 0.4;
    public const double FadeOutSeconds = 0.8;

    private readonly List<CountdownKey> _keys = new();
    private readonly List<CountdownStep> _steps = new();

    public CountdownTrack(double length)
    {
        Length = length;
    }

    /// <summary>The length of the count, for the progress bar.</summary>
    public double Length { get; set; }

    public IReadOnlyList<CountdownKey> Keys => _keys;

    public IReadOnlyList<CountdownStep> Steps => _steps;

    /// <summary>A key earlier than the last one is moved to the time of the last one, so the keys stay in order.</summary>
    public void Add(CountdownKey key)
    {
        if (_keys.Count > 0 && key.Time < _keys[^1].Time)
            key = key with { Time = _keys[^1].Time };
        _keys.Add(key);
    }

    public void AddStep(CountdownStep step) => _steps.Add(step);

    public CountdownView At(double time)
    {
        int index = KeyAt(time);
        if (index < 0)
            return CountdownView.None;
        CountdownKey key = _keys[index];
        double value = key.Value + key.Rate * (time - key.Time);
        if (key.Status == CountdownStatus.Done)
        {
            double fade = 1.0 - (time - key.Time) / FadeOutSeconds;
            if (fade <= 0.0 || index == 0)
                return CountdownView.None with { Status = CountdownStatus.Done };
            CountdownKey before = _keys[index - 1];
            double frozen = before.Value + before.Rate * (key.Time - before.Time);
            return new CountdownView(CountdownStatus.Done, before.Status, frozen, Math.Min(fade, FadeIn(before, key.Time)), Length);
        }

        return new CountdownView(key.Status, key.Status, value, FadeIn(key, time), Length);
    }

    /// <summary>The first take time from <paramref name="from"/> on at which a counting key reaches the value, or null.</summary>
    public double? TimeOfValue(double value, double from)
    {
        for (int i = 0; i < _keys.Count; i++)
        {
            CountdownKey key = _keys[i];
            double end = i + 1 < _keys.Count ? _keys[i + 1].Time : double.PositiveInfinity;
            if (end < from || key.Status is not (CountdownStatus.Counting or CountdownStatus.Hold or CountdownStatus.Standby or CountdownStatus.Flight or CountdownStatus.Liftoff))
                continue;
            double time;
            if (key.Rate > 0.0)
            {
                if (value < key.Value - 1e-9)
                    continue;
                time = key.Time + (value - key.Value) / key.Rate;
            }
            else if (Math.Abs(value - key.Value) <= 1e-9)
            {
                time = key.Time;
            }
            else
            {
                continue;
            }

            if (time >= from - 1e-9 && time <= end + 1e-9)
                return Math.Max(time, from);
        }

        return null;
    }

    private static double FadeIn(CountdownKey key, double time) => Math.Clamp((time - key.ShownAt) / FadeInSeconds, 0.0, 1.0);

    // The last key at or before the time, or -1.
    private int KeyAt(double time)
    {
        int lo = 0, hi = _keys.Count - 1, found = -1;
        while (lo <= hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (_keys[mid].Time <= time)
            {
                found = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return found;
    }
}
