using System.Globalization;

namespace CineCam.Director.Countdown;

public static class CountdownText
{
    /// <summary>
    /// True when the clock panel keeps a line for the reason of an abort at all times, so its size never changes when
    /// the reason appears. The glass and console looks do, because their panel is a visible box. Webcast and minimal
    /// draw only text, so they take room for the reason only while it shows.
    /// </summary>
    public static bool ReservesNoteRow(CountdownStyle style) => style is CountdownStyle.Glass or CountdownStyle.Console;

    /// <summary>
    /// "T-00:10" before T-0 and "T+00:05" after it. The count shows the whole seconds left rounded up, so the
    /// clock reads T-00:00 only at T-0, and the time after T-0 shows the whole seconds passed. An hour or more
    /// adds the hours, "T-1:00:00".
    /// </summary>
    public static string Clock(double value, bool afterT0)
    {
        double seconds = afterT0 ? Math.Floor(Math.Max(value, 0.0) + 1e-9) : Math.Ceiling(Math.Max(-value, 0.0) - 1e-9);
        long total = (long)Math.Min(seconds, 359999.0);
        string sign = afterT0 ? "+" : "-";
        return total >= 3600
            ? string.Create(CultureInfo.InvariantCulture, $"T{sign}{total / 3600}:{total / 60 % 60:00}:{total % 60:00}")
            : string.Create(CultureInfo.InvariantCulture, $"T{sign}{total / 60:00}:{total % 60:00}");
    }

    /// <summary>
    /// Why the game takes no engine start and no staging from the vehicle, or null. The arguments are the names of
    /// the game ControlAuthority and SignalStatus. Only Full allows them, and every other authority with a control
    /// module comes from a loss of signal, because the game gives None for every other cause.
    /// </summary>
    public static string? NoFullControl(string authority, string? signal)
    {
        if (authority == "Full")
            return null;
        if (authority == "None")
            return "the vehicle has no control";
        string cause = signal is null or "" or "Connected" or "NotTracked" ? "" : $" ({EventText.Words(signal)})";
        return $"the vehicle has no signal{cause}, so the game takes no engine start or staging from it";
    }

    public static bool IsAfterT0(CountdownStatus status) => status is CountdownStatus.Flight or CountdownStatus.Liftoff;

    /// <summary>The status line of the clock, or empty.</summary>
    public static string Status(CountdownStatus status) => status switch
    {
        CountdownStatus.Counting => UiText.MessageText("text.countdown_status_go", "GO"),
        CountdownStatus.Hold => UiText.MessageText("text.countdown_status_hold", "HOLD"),
        CountdownStatus.Standby => UiText.MessageText("text.countdown_status_standby", "WAITING FOR THE FLIGHT COMPUTER"),
        CountdownStatus.Waiting => UiText.MessageText("text.countdown_status_waiting", "WAITING FOR IGNITION"),
        CountdownStatus.Igniting or CountdownStatus.Flight => UiText.MessageText("text.countdown_status_ignition", "IGNITION"),
        CountdownStatus.Liftoff => UiText.MessageText("text.countdown_status_liftoff", "LIFTOFF"),
        CountdownStatus.Aborted => UiText.MessageText("text.countdown_status_abort", "ABORT"),
        _ => "",
    };

    /// <summary>The status for other mods: armed, counting, hold, standby, waiting, igniting, flight, liftoff, aborted, or empty when no clock shows.</summary>
    public static string StatusName(CountdownStatus status) => status switch
    {
        CountdownStatus.Off or CountdownStatus.Done => "",
        _ => status.ToString().ToLowerInvariant(),
    };
}
