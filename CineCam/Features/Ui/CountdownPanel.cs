using CineCam.Core;
using CineCam.Director;
using CineCam.Director.Countdown;
using CineCam.Editing;
using CineCam.Features.Countdown;
using CineCam.Features.Takes;

namespace CineCam.Features.Ui;

// The launch countdown in the take setup and on the Quick page.
internal static class CountdownPanel
{
    private enum StartKind { TakeStart, Time, Event, Manual }

    private static readonly StartKind[] StartKinds = [StartKind.TakeStart, StartKind.Time, StartKind.Event, StartKind.Manual];
    private static readonly CountdownPosition[] Positions = [CountdownPosition.Bottom, CountdownPosition.Top, CountdownPosition.BottomLeft, CountdownPosition.BottomRight];
    private static readonly CountdownStyle[] Styles = [CountdownStyle.Webcast, CountdownStyle.Minimal, CountdownStyle.Glass, CountdownStyle.Console];

    private static readonly string NoIgnitionNote = UiText.MessageText("text.countdown_ui_observe",
        "The countdown follows the launch: start the engines yourself or with a flight computer, and the clock goes to T+ at the ignition. Without an ignition in the wait after T-0 it ends as aborted.");

    private static readonly string ProviderTip = UiText.MessageText("text.countdown_ui_provider_tip",
        "The count ends at the launch time of a flight computer mod instead of after its length, and the flight computer launches.");

    private static readonly string IgniteTip = UiText.MessageText("text.countdown_ui_ignite_tip",
        "At T-0 CineCam presses the engine start and the staging key once, after it checked that the vehicle stands on the ground, no sequence fired, no engine runs, the burn mode is manual, the throttle is above 0 and the sim runs at 1x. Do not use it together with a flight computer that launches by itself.");

    #region Take setup

    public static void DrawTake(EditSession session)
    {
        if (session.Take is not { } take)
            return;
        Widgets.Section(UiText.MessageText("text.countdown_ui_title", "Launch countdown"));
        bool on = take.Countdown != null;
        if (Widgets.Check(UiText.Concat(UiText.MessageText("text.countdown_ui_on", "Countdown in this take"), "##countdown-take-on"), ref on,
                UiText.MessageText("text.countdown_ui_on_tip", "Shows a launch clock with T-minus, holds and T-plus in the take, its recording, the replay and the render.")))
        {
            take.Countdown = on ? new LaunchCountdown() : null;
            session.Changed();
        }

        if (take.Countdown is not { } countdown)
            return;
        bool changed = false;

        double length = countdown.Length;
        if (Widgets.Num(UiText.Concat(UiText.MessageText("text.countdown_ui_length", "Length (s)"), "##countdown-take-length"), ref length, 0.5f, LaunchCountdown.MinLength, LaunchCountdown.MaxLength, "%.0f"))
        {
            countdown.Length = Math.Round(length);
            countdown.Holds.RemoveAll(h => h.At < -countdown.Length);
            changed = true;
        }

        changed |= DrawStart(session, countdown);

        bool provider = countdown.T0 == CountdownT0Source.LaunchProvider;
        if (Widgets.Check(UiText.Concat(UiText.MessageText("text.countdown_ui_provider", "T-0 from the flight computer"), "##countdown-take-provider"), ref provider, ProviderTip))
        {
            countdown.T0 = provider ? CountdownT0Source.LaunchProvider : CountdownT0Source.Take;
            changed = true;
        }

        if (provider)
        {
            Widgets.Muted(ProviderNote());
            changed |= DrawTimes(countdown);
            changed |= DrawOverlay(countdown.Overlay);
            if (changed)
                session.Changed();
            return;
        }

        bool ignite = countdown.Ignite;
        if (Widgets.Check(UiText.Concat(UiText.MessageText("text.countdown_ui_ignite", "Start the engines at T-0"), "##countdown-take-ignite"), ref ignite, IgniteTip))
        {
            countdown.Ignite = ignite;
            changed = true;
        }

        if (countdown.Ignite)
        {
            double sequence = countdown.Sequence ?? 0;
            if (Widgets.Num(UiText.Concat(UiText.MessageText("text.countdown_ui_sequence", "Sequence at T-0 (0 for any)"), "##countdown-take-sequence"), ref sequence, 0.05f, 0.0, 999.0, "%.0f",
                    UiText.MessageText("text.countdown_ui_sequence_tip", "The sequence that must be the next one at T-0. Another one stops the count as aborted.")))
            {
                countdown.Sequence = sequence >= 1.0 ? (int)Math.Round(sequence) : null;
                changed = true;
            }
        }
        else
        {
            Widgets.Muted(NoIgnitionNote);
        }

        changed |= DrawHolds(countdown);
        changed |= DrawTimes(countdown);
        changed |= DrawOverlay(countdown.Overlay);
        Widgets.Muted(UiText.MessageText("text.countdown_ui_time_note", "The count runs on the take time and stands still while the sim stands still. A speed key changes the game speed, not the pace of the count."));
        if (changed)
            session.Changed();
    }

    private static bool DrawTimes(LaunchCountdown countdown)
    {
        bool changed = false;
        double showAfter = countdown.ShowAfter;
        if (Widgets.Num(UiText.Concat(UiText.MessageText("text.countdown_ui_show_after", "Clock after the ignition (s)"), "##countdown-take-show_after"), ref showAfter, 0.2f, 0.0, LaunchCountdown.MaxShowAfter, "%.0f"))
        {
            countdown.ShowAfter = Math.Round(showAfter);
            changed = true;
        }

        double wait = countdown.WaitTimeout;
        if (Widgets.Num(UiText.Concat(UiText.MessageText("text.countdown_ui_wait", "Wait for the ignition (s)"), "##countdown-take-wait"), ref wait, 0.2f, LaunchCountdown.MinWaitTimeout, LaunchCountdown.MaxWaitTimeout, "%.0f",
                UiText.MessageText("text.countdown_ui_wait_tip", "Seconds at T-0 without an ignition, after which the count ends as aborted.")))
        {
            countdown.WaitTimeout = Math.Round(wait);
            changed = true;
        }

        return changed;
    }

    // The source of the launch time when one is published, so the player sees that the choice has an effect.
    private static string ProviderNote()
    {
        string source = Api.CineCamEvents.PlannedLaunchSource;
        string note = UiText.MessageText("text.countdown_ui_provider_note",
            "The count ends at the launch time that a flight computer mod publishes, and follows it when it moves. CineCam does not start the engines, and the count does not hold. Without a launch time the clock waits and ends as aborted after the wait.");
        return source.Length == 0 ? UiText.Concat(note, UiText.MessageText("text.countdown_ui_provider_none", " No flight computer has published a launch time now."))
            : UiText.Concat(note, UiText.Format("text.countdown_ui_provider_source", $" Launch time now from: {source}."));
    }

    private static bool DrawStart(EditSession session, LaunchCountdown countdown)
    {
        StartKind kind = countdown.At switch
        {
            null => StartKind.Manual,
            { Kind: TriggerKind.Event } => StartKind.Event,
            { Kind: TriggerKind.Time, Time: 0.0 } => StartKind.TakeStart,
            _ => StartKind.Time,
        };
        bool changed = false;
        if (Widgets.Choice(UiText.Concat(UiText.MessageText("text.countdown_ui_start", "Start"), "##countdown-take-start"), ref kind, StartKinds, StartName))
        {
            countdown.At = kind switch
            {
                StartKind.Manual => null,
                StartKind.Event => Trigger.OnEvent("mark"),
                StartKind.Time => Trigger.AtTime(5.0),
                _ => Trigger.AtTime(0.0),
            };
            changed = true;
        }

        if (countdown.At is { Kind: TriggerKind.Time } time && kind == StartKind.Time)
        {
            double at = time.Time;
            if (Widgets.Num(UiText.Concat(UiText.MessageText("text.dd7b3505020a", "Take time (s)"), "##countdown-take-tdd7b3505020a"), ref at, 0.1f, 0.0, Take.MaxPauseAt, "%.1f"))
            {
                time.Time = Math.Max(at, 0.0);
                changed = true;
            }
        }
        else if (countdown.At is { Kind: TriggerKind.Event } trigger)
        {
            if (Widgets.Text(UiText.Concat(UiText.MessageText("text.4e1f49a9c8ae", "Event"), "##countdown-take-t4e1f49a9c8ae"), "##countdown-event", trigger.Event, out string name, 64,
                    UiText.MessageText("text.countdown_ui_start_event_tip", "A flight event, for example mark (the mark key) or sequence:1.")))
            {
                trigger.Event = name.Trim();
                changed = true;
            }

            if (!EventName.TryResolve(trigger.Event, session.Document?.Events ?? new Dictionary<string, string>(), out _, out string error))
                Widgets.Reason(error);
            double delay = trigger.Delay;
            if (Widgets.Num(UiText.Concat(UiText.MessageText("text.countdown_ui_start_delay", "Seconds after the event"), "##countdown-take-start_delay"), ref delay, 0.1f, 0.0, 3600.0, "%.1f"))
            {
                trigger.Delay = delay;
                changed = true;
            }
        }
        else if (kind == StartKind.Manual)
        {
            Widgets.Muted(UiText.MessageText("text.countdown_ui_manual", "Start it with the countdown key, the START button of the timeline or the console command cinecam_countdown start."));
        }

        return changed;
    }

    private static bool DrawHolds(LaunchCountdown countdown)
    {
        bool changed = false;
        for (int i = 0; i < countdown.Holds.Count; i++)
        {
            CountdownHold hold = countdown.Holds[i];
            double at = -hold.At;
            if (Widgets.Num(UiText.Concat(UiText.Format("text.countdown_ui_hold_at", $"Hold {i + 1} at T-minus (s)"), $"##countdown-hold-at-{i}"), ref at, 0.1f, 0.1, countdown.Length, "%.1f"))
            {
                double value = -Math.Round(at, 1);
                if (!countdown.Holds.Any(h => !ReferenceEquals(h, hold) && h.At == value))
                {
                    hold.At = value;
                    changed = true;
                }
            }

            double seconds = hold.Seconds;
            if (Widgets.Num(UiText.Concat(UiText.Format("text.countdown_ui_hold_seconds", $"Hold {i + 1} length (s)"), $"##countdown-hold-seconds-{i}"), ref seconds, 0.1f, 0.1, LaunchCountdown.MaxHoldSeconds, "%.1f"))
            {
                hold.Seconds = Math.Max(Math.Round(seconds, 1), 0.1);
                changed = true;
            }

            if (Widgets.Button(UiText.Concat(UiText.Format("text.countdown_ui_hold_remove", $"REMOVE HOLD {i + 1}"), $"##countdown-hold-remove-{i}")))
            {
                countdown.Holds.RemoveAt(i);
                return true;
            }
        }

        double free = Enumerable.Range(1, (int)countdown.Length).Select(v => -(double)v).Reverse()
            .Where(v => v > -countdown.Length || countdown.Length <= 1.0).FirstOrDefault(v => countdown.Holds.All(h => h.At != v), double.NaN);
        if (Widgets.Button(UiText.MessageText("text.countdown_ui_hold_add", "ADD HOLD"), !double.IsNaN(free),
                UiText.MessageText("text.countdown_ui_hold_add_tip", "A built-in hold: the count stops at a T-minus value for some seconds, then goes on. A hold by the player waits until the player resumes.")))
        {
            countdown.Holds.Add(new CountdownHold { At = Math.Min(free, -1.0), Seconds = 5.0 });
            countdown.Holds.Sort((a, b) => a.At.CompareTo(b.At));
            changed = true;
        }

        return changed;
    }

    private static bool DrawOverlay(CountdownOverlaySpec overlay)
    {
        bool changed = false;
        bool show = overlay.Show;
        if (Widgets.Check(UiText.Concat(UiText.MessageText("text.countdown_ui_overlay", "Show the clock"), "##countdown-take-overlay"), ref show,
                UiText.MessageText("text.countdown_ui_overlay_tip", "The clock is in the pictures of a screen grab, not of a clean grab.")))
        {
            overlay.Show = show;
            changed = true;
        }

        if (!overlay.Show)
            return changed;
        CountdownPosition position = overlay.Position;
        if (Widgets.Choice(UiText.Concat(UiText.MessageText("text.countdown_ui_position", "Clock position"), "##countdown-take-position"), ref position, Positions, PositionName))
        {
            overlay.Position = position;
            changed = true;
        }

        CountdownStyle style = overlay.Style;
        if (Widgets.Choice(UiText.Concat(UiText.MessageText("text.countdown_ui_style", "Clock look"), "##countdown-take-style"), ref style, Styles, StyleName))
        {
            overlay.Style = style;
            changed = true;
        }

        double scale = overlay.Scale;
        if (Widgets.Num(UiText.Concat(UiText.MessageText("text.countdown_ui_scale", "Clock size"), "##countdown-take-scale"), ref scale, 0.01f, CountdownOverlaySpec.MinScale, CountdownOverlaySpec.MaxScale, "%.2f"))
        {
            overlay.Scale = Math.Round(scale, 2);
            changed = true;
        }

        return changed;
    }

    #endregion

    #region Quick page

    public static void DrawQuick()
    {
        Widgets.Section(UiText.MessageText("text.countdown_ui_title", "Launch countdown"));
        int length = CineCamSettings.QuickCountdownLength;
        List<int> lengths = CineCamSettings.QuickCountdownLengths.ToList();
        if (!lengths.Contains(length))
            lengths.Add(length);
        if (Widgets.Choice(UiText.MessageText("text.countdown_ui_length", "Length (s)"), ref length, lengths, n => UiText.Format("text.countdown_ui_seconds", $"{n} s")))
            CineCamSettings.SetQuickCountdown(length, CineCamSettings.QuickCountdownIgnite);
        CountdownStyle quickStyle = CineCamSettings.QuickCountdownStyle;
        if (Widgets.Choice(UiText.Concat(UiText.MessageText("text.countdown_ui_style", "Clock look"), "##quick-countdown-style"), ref quickStyle, Styles, StyleName))
            CineCamSettings.SetQuickCountdownStyle(quickStyle);
        bool provider = QuickCountdown.UseLaunchProvider;
        if ((provider || Api.CineCamEvents.PlannedLaunchSource.Length > 0)
            && Widgets.Check(UiText.Concat(UiText.MessageText("text.countdown_ui_provider", "T-0 from the flight computer"), "##quick-countdown-provider"), ref provider, ProviderTip))
            QuickCountdown.UseLaunchProvider = provider;
        bool ignite = CineCamSettings.QuickCountdownIgnite;
        if (!provider && Widgets.Check(UiText.MessageText("text.countdown_ui_ignite", "Start the engines at T-0"), ref ignite, IgniteTip))
            CineCamSettings.SetQuickCountdown(CineCamSettings.QuickCountdownLength, ignite);

        CountdownRun? run = QuickCountdown.Current;
        string? block = QuickCountdown.StartBlock();
        bool canStart = block == null && (run == null || run.Machine.CanStart);
        if (Widgets.Button(UiText.Concat(UiText.MessageText("text.countdown_ui_start_button", "START"), "##quick-countdown-start"), canStart, block ?? UiText.MessageText("text.countdown_ui_start_button_tip", "Starts the count. The countdown key does the same.")))
            QuickCountdown.Request(CountdownRequest.Start);
        DrawControls(run, QuickCountdown.Request, "q1");
        if (run != null)
            Widgets.Label(ClockLine(run.View(QuickCountdown.Seconds)), Widgets.GoodColor);
        if (QuickCountdown.Status.Length > 0)
            Widgets.Muted(QuickCountdown.Status);
        if (provider)
            Widgets.Muted(ProviderNote());
        else if (!ignite)
            Widgets.Muted(NoIgnitionNote);
    }

    // The hold, resume and abort buttons of a running count, on the same line as the button before.
    public static void DrawControls(CountdownRun? run, Action<CountdownRequest> request, string id)
    {
        CountdownStatus status = run?.Machine.Status ?? CountdownStatus.Off;
        Widgets.SameLine();
        if (status == CountdownStatus.Hold)
        {
            if (Widgets.Button(UiText.Concat(UiText.MessageText("text.0747c96a23db", "RESUME"), $"##countdown-resume-{id}")))
                request(CountdownRequest.Resume);
        }
        else if (Widgets.Button(UiText.Concat(UiText.MessageText("text.countdown_status_hold", "HOLD"), $"##countdown-hold-{id}"),
                     run?.Machine.CanHold == true))
        {
            request(CountdownRequest.Hold);
        }

        Widgets.SameLine();
        if (Widgets.Button(UiText.Concat(UiText.MessageText("text.countdown_status_abort", "ABORT"), $"##countdown-abort-{id}"), run?.Machine.IsCounting == true, null, Widgets.Tone.Danger))
            request(CountdownRequest.Abort);
    }

    public static string ClockLine(CountdownView view)
    {
        CountdownStatus face = view.Status == CountdownStatus.Done ? view.Face : view.Status;
        if (face is CountdownStatus.Off or CountdownStatus.Armed or CountdownStatus.Done)
            return UiText.MessageText("text.5fa7aac5375c", "Ready");
        return UiText.Concat(UiText.Concat(CountdownText.Clock(view.Value, CountdownText.IsAfterT0(face)), "  "), CountdownText.Status(face));
    }

    #endregion

    private static string StartName(StartKind kind) => kind switch
    {
        StartKind.Time => UiText.MessageText("text.countdown_ui_start_time_kind", "At a take time"),
        StartKind.Event => UiText.MessageText("text.countdown_ui_start_event_kind", "At an event"),
        StartKind.Manual => UiText.MessageText("text.countdown_ui_start_manual", "By the player"),
        _ => UiText.MessageText("text.countdown_ui_start_take", "At the take start"),
    };

    private static string StyleName(CountdownStyle style) => style switch
    {
        CountdownStyle.Minimal => UiText.MessageText("text.countdown_ui_style_minimal", "Minimal"),
        CountdownStyle.Glass => UiText.MessageText("text.countdown_ui_style_glass", "Glass"),
        CountdownStyle.Console => UiText.MessageText("text.countdown_ui_style_console", "Console"),
        _ => UiText.MessageText("text.countdown_ui_style_webcast", "Webcast"),
    };

    private static string PositionName(CountdownPosition position) => position switch
    {
        CountdownPosition.Top => UiText.MessageText("text.countdown_ui_top", "Top"),
        CountdownPosition.BottomLeft => UiText.MessageText("text.countdown_ui_bottom_left", "Bottom left"),
        CountdownPosition.BottomRight => UiText.MessageText("text.countdown_ui_bottom_right", "Bottom right"),
        _ => UiText.MessageText("text.countdown_ui_bottom", "Bottom"),
    };
}
