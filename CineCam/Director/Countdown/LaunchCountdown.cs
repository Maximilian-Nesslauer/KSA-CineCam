using System.Text.Json;

namespace CineCam.Director.Countdown;

public enum CountdownPosition { Bottom, Top, BottomLeft, BottomRight }

/// <summary>
/// The look of the clock. <see cref="Webcast"/> has no box: a soft dark band at the edge of the picture, a small
/// "T-" and large digits. <see cref="Minimal"/> is the digits and a status dot with a soft shadow, <see cref="Glass"/>
/// a small translucent panel with a thin border and <see cref="Console"/> the bezel of the stock console windows.
/// </summary>
public enum CountdownStyle { Webcast, Minimal, Glass, Console }

/// <summary>
/// Where T-0 comes from. <see cref="Take"/> counts the length of the countdown on take time. <see cref="LaunchProvider"/>
/// ends the count at the launch time that a flight computer mod publishes (CineCamEvents.PublishPlannedLaunch).
/// </summary>
public enum CountdownT0Source { Take, LaunchProvider }

/// <summary>A scripted hold: the count stops at the countdown value <see cref="At"/> for <see cref="Seconds"/>.</summary>
public sealed class CountdownHold
{
    /// <summary>A countdown value from minus the length up to but not including 0, for example -10 for T-10.</summary>
    public double At { get; set; }

    public double Seconds { get; set; }

    public Dictionary<string, JsonElement> Extras { get; } = new();

    public CountdownHold Clone()
    {
        var copy = new CountdownHold { At = At, Seconds = Seconds };
        foreach (var pair in Extras)
            copy.Extras[pair.Key] = pair.Value;
        return copy;
    }
}

public sealed class CountdownOverlaySpec
{
    public const double MinScale = 0.25;
    public const double MaxScale = 4.0;

    public bool Show { get; set; } = true;

    public CountdownPosition Position { get; set; } = CountdownPosition.Bottom;

    public CountdownStyle Style { get; set; } = CountdownStyle.Minimal;

    /// <summary>A multiple of the size that follows the height of the picture.</summary>
    public double Scale { get; set; } = 1.0;

    public Dictionary<string, JsonElement> Extras { get; } = new();

    public bool IsDefault => Show && Position == CountdownPosition.Bottom && Style == CountdownStyle.Minimal && Scale == 1.0 && Extras.Count == 0;

    public CountdownOverlaySpec Clone()
    {
        var copy = new CountdownOverlaySpec { Show = Show, Position = Position, Style = Style, Scale = Scale };
        foreach (var pair in Extras)
            copy.Extras[pair.Key] = pair.Value;
        return copy;
    }
}

/// <summary>
/// The launch countdown of a take. It counts on take time from minus <see cref="Length"/> to T-0 and then
/// shows the time since the ignition. By default it only follows a launch that the player or another mod
/// starts; with <see cref="Ignite"/> it starts the engines at T-0 itself.
/// </summary>
public sealed class LaunchCountdown
{
    public const double DefaultLength = 10.0;
    public const double MinLength = 1.0;
    public const double MaxLength = 3600.0;
    public const double DefaultShowAfter = 10.0;
    public const double MaxShowAfter = 600.0;
    public const double DefaultWaitTimeout = 20.0;
    public const double MinWaitTimeout = 1.0;
    public const double MaxWaitTimeout = 600.0;
    public const double MaxHoldSeconds = 3600.0;

    /// <summary>The largest <see cref="IgniteLead"/> in frames.</summary>
    public const int MaxIgniteLead = 10;

    public double Length { get; set; } = DefaultLength;

    /// <summary>When the count starts, or null when it waits for the player (key, console or button).</summary>
    public Trigger? At { get; set; } = Trigger.AtTime(0.0);

    /// <summary>Starts the engines at T-0. A count with T-0 from the launch provider never does, because the provider launches.</summary>
    public bool Ignite { get; set; }

    public CountdownT0Source T0 { get; set; } = CountdownT0Source.Take;

    /// <summary>True when the count may start the engines itself.</summary>
    public bool OwnsIgnition => Ignite && T0 == CountdownT0Source.Take;

    /// <summary>The sequence that the staging key must fire at T-0 when <see cref="Ignite"/> is set, or null for any.</summary>
    public int? Sequence { get; set; }

    /// <summary>
    /// The frames by which the engine start of <see cref="Ignite"/> comes before T-0, so that the first thrust lands on
    /// T-0, or null for the frames that CineCam measured on this vehicle (see <see cref="IgnitionTiming"/>). 0 sends at T-0.
    /// </summary>
    public int? IgniteLead { get; set; }

    /// <summary>In the order of the count, the earliest first.</summary>
    public List<CountdownHold> Holds { get; } = new();

    /// <summary>Seconds that the clock stays after the ignition, counting up.</summary>
    public double ShowAfter { get; set; } = DefaultShowAfter;

    /// <summary>Seconds after T-0 without an ignition after which the count ends as aborted.</summary>
    public double WaitTimeout { get; set; } = DefaultWaitTimeout;

    public CountdownOverlaySpec Overlay { get; set; } = new();

    public Dictionary<string, JsonElement> Extras { get; } = new();

    /// <summary>The seconds of all scripted holds, which the count adds before T-0.</summary>
    public double HoldSeconds => Holds.Sum(h => h.Seconds);

    public LaunchCountdown Clone()
    {
        var copy = new LaunchCountdown
        {
            Length = Length,
            At = At == null ? null : new Trigger { Kind = At.Kind, Time = At.Time, Event = At.Event, Delay = At.Delay },
            Ignite = Ignite,
            T0 = T0,
            Sequence = Sequence,
            IgniteLead = IgniteLead,
            ShowAfter = ShowAfter,
            WaitTimeout = WaitTimeout,
            Overlay = Overlay.Clone(),
        };
        copy.Holds.AddRange(Holds.Select(h => h.Clone()));
        foreach (var pair in Extras)
            copy.Extras[pair.Key] = pair.Value;
        return copy;
    }
}
