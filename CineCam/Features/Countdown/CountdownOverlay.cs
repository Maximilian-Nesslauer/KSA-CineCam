using Brutal.ImGuiApi;
using Brutal.Numerics;
using CineCam.Core;
using CineCam.Director.Countdown;
using CineCam.Features.Replay;
using CineCam.Features.Takes;
using CineCam.Features.Ui;
using KSA;

namespace CineCam.Features.Countdown;

/// <summary>
/// Draws the countdown clock in one of the styles of <see cref="CountdownStyle"/>: the digits, a status line with a
/// lamp, the progress of the count and the reason of an abort. This part holds the console style, a
/// smaller and translucent copy of the bezel of the stock console windows with the digits in the gauge font. It
/// draws on the main overlay draw list after Program.DrawFps, which the game calls also while the interface is
/// hidden, so the clock is in a take with a hidden interface and in a render with the screen grab, but not in a
/// clean grab. Every size follows the height of the picture, so the clock has the same share of a picture at any size.
/// </summary>
internal static partial class CountdownOverlay
{
    // The sizes in pixels of a picture 1080 pixels high.
    private const float ReferenceHeight = 1080f;
    private const float DigitPx = 72f;
    private const float StatusPx = 28f;
    private const float NotePx = 26f;
    private const float PaddingPx = 18f;
    private const float GapPx = 7f;
    private const float BarPx = 5f;
    private const float EdgePx = 56f;
    // The menu bar and the top gauge row of the stock HUD end about here when the interface shows.
    private const float TopUiEdgePx = 104f;
    private const float MinWidthPx = 300f;
    private const float PanelAlpha = 0.62f;
    // The console style is this much smaller than its sizes in pixels below.
    private const float ConsoleScale = 0.8f;
    private const double BlinkSeconds = 1.2;

    // The Quick page counts while the interface shows, and the stock HUD puts its control panels along the bottom
    // edge, over the clock, because the clock is drawn behind the windows. So its clock sits at the top.
    private static readonly CountdownOverlaySpec QuickOverlay = new() { Position = CountdownPosition.Top };

    public static void Draw()
    {
        try
        {
            if (Source(out CountdownView view, out CountdownOverlaySpec spec, out double time, out CountdownTrack? track) && view.Visible && spec.Show)
            {
                string? note = view.Face == CountdownStatus.Aborted ? AbortReason(track, time) : null;
                bool noteRow = CountdownText.ReservesNoteRow(spec.Style);
                if (spec.Style == CountdownStyle.Console)
                    DrawClock(view, spec, note, noteRow, time);
                else
                    DrawStyled(view, spec, note == null ? null : UiText.Render(note), noteRow, time);
            }
        }
        catch (Exception ex)
        {
            LogHelper.ErrorOnce("countdown-overlay", $"[CineCam] The countdown clock could not be drawn: {ex}");
        }
    }

    // The live take wins, then the Quick page, then the replay. A replay that does not render shows the clock only
    // while its interface is hidden or the window and the timeline are closed, because the clock would cover the
    // controls of the replay.
    private static bool Source(out CountdownView view, out CountdownOverlaySpec spec, out double time, out CountdownTrack? track)
    {
        if (TakeRunner.Current is { Preview: null, LaunchCountdown: { } run } take)
        {
            time = take.Seconds;
            view = run.View(time);
            spec = run.Spec.Overlay;
            track = run.Machine.Track;
            return true;
        }

        if (QuickCountdown.Current is { } quick)
        {
            time = QuickCountdown.Seconds;
            view = quick.View(time);
            QuickOverlay.Style = CineCamSettings.QuickCountdownStyle;
            spec = QuickOverlay;
            track = quick.Machine.Track;
            return true;
        }

        if (ReplaySession.Scene is { Player.Plan.Countdown: { } plan } scene
            && (ReplaySession.IsRendering || ReplaySession.HidesInterface || (!CineCamWindow.IsOpen && LiveTimeline.IsCollapsed)))
        {
            time = scene.TakeTime;
            view = plan.Track.At(time);
            spec = plan.Spec.Overlay;
            track = plan.Track;
            return true;
        }

        view = CountdownView.None;
        spec = QuickOverlay;
        time = 0.0;
        track = null;
        return false;
    }

    // The reason of the last abort up to the time, with a capital first letter, or null when the step has none.
    private static string? AbortReason(CountdownTrack? track, double time)
    {
        if (track == null)
            return null;
        IReadOnlyList<CountdownStep> steps = track.Steps;
        for (int i = steps.Count - 1; i >= 0; i--)
        {
            if (steps[i].Time > time || steps[i].Name != CountdownSteps.Abort)
                continue;
            string reason = steps[i].Detail.Trim();
            return reason.Length == 0 ? null : char.ToUpperInvariant(reason[0]) + reason[1..];
        }

        return null;
    }

    // The panel has the width of the clock and always keeps one line for the reason of an abort, so it does not change
    // its size during a count. A long reason wraps to a second line.
    private static void DrawClock(CountdownView view, CountdownOverlaySpec spec, string? note, bool noteRow, double time)
    {
        ConsoleStyle.EnsureInitialized();
        ImDrawListPtr list = ImGuiHelper.GetMainOverlayDrawList();
        ImGuiViewportPtr viewport = ImGui.GetMainViewport();
        float2 origin = viewport.Pos;
        float2 screen = viewport.Size;
        float u = screen.Y / ReferenceHeight * (float)spec.Scale * ConsoleScale;
        float alpha = (float)view.Alpha;
        CountdownStatus face = view.Face;
        bool after = CountdownText.IsAfterT0(face);
        string clock = CountdownText.Clock(view.Value, after);
        string status = UiText.Render(CountdownText.Status(face));
        uint ink = StatusInk(face);

        float pad = PaddingPx * u, gap = GapPx * u, bar = BarPx * u;

        // The width comes from zeros in place of the digits, so the panel keeps its size while the digits change.
        float2 clockSize, statusSize;
        float clockWidth;
        ConsoleStyle.PushGaugeFont(DigitPx * u);
        try
        {
            clockSize = new float2(ClockWidth(clock), ImGui.CalcTextSize("0").Y);
            clockWidth = ClockWidth(ZeroDigits(clock));
        }
        finally { ConsoleStyle.PopFont(); }

        float statusScale = StatusPx * u / Math.Max(ConsoleStyle.InterfaceFontSize, 1f);
        ConsoleStyle.PushLabelFont(statusScale);
        try
        {
            statusSize = ImGui.CalcTextSize(status);
        }
        finally { ConsoleStyle.PopFont(); }
        float lamp = statusSize.Y * 0.55f;

        float width = Math.Max(clockWidth, statusSize.X + lamp + gap) + pad * 2f;
        width = Math.Min(Math.Max(width, MinWidthPx * u), screen.X * 0.7f);

        float noteScale = NotePx * u / Math.Max(ConsoleStyle.InterfaceFontSize, 1f);
        List<string> noteLines = new();
        float noteLine = 0f;
        if (note != null || noteRow)
        {
            ConsoleStyle.PushLabelFont(noteScale);
            try
            {
                noteLine = ImGui.CalcTextSize("0").Y;
                if (note != null)
                    noteLines = WrapNote(UiText.Render(note), width - pad * 2f);
            }
            finally { ConsoleStyle.PopFont(); }
        }

        float height = pad + clockSize.Y + gap + statusSize.Y + gap * 1.5f + bar + pad;
        if (note != null || noteRow)
            height += pad * 0.75f + gap * 1.25f + noteLine * Math.Max(noteLines.Count, 1);

        float edge = EdgePx * u;
        float top = Program.DrawUI ? Math.Max(edge, TopUiEdgePx * screen.Y / ReferenceHeight) : edge;
        float x = spec.Position switch
        {
            CountdownPosition.BottomLeft => origin.X + edge,
            CountdownPosition.BottomRight => origin.X + screen.X - edge - width,
            _ => origin.X + (screen.X - width) * 0.5f,
        };
        float y = spec.Position == CountdownPosition.Top ? origin.Y + top : origin.Y + screen.Y - edge - height;
        var min = new float2(x, y);
        var max = new float2(x + width, y + height);
        DrawBezel(list, min, max, u, alpha);

        float cursor = y + pad;
        ConsoleStyle.PushGaugeFont(DigitPx * u);
        try
        {
            DrawClockText(list, new float2(x + (width - clockSize.X) * 0.5f, cursor), clock, DigitPx * u, ConsoleStyle.ApplyAlpha(ConsoleStyle.TextPrimaryU32, alpha));
        }
        finally { ConsoleStyle.PopFont(); }
        cursor += clockSize.Y + gap;

        // The lamp of a hold blinks on the take time, so a render gives the same pictures at any frame rate.
        float lampAlpha = face == CountdownStatus.Hold ? (float)(0.6 + 0.4 * Math.Cos(2.0 * Math.PI * time / BlinkSeconds)) : 1f;
        float lineWidth = lamp + gap + statusSize.X;
        float lineX = x + (width - lineWidth) * 0.5f;
        list.AddCircleFilled(new float2(lineX + lamp * 0.5f, cursor + statusSize.Y * 0.5f), lamp * 0.5f, ConsoleStyle.ApplyAlpha(ink, alpha * lampAlpha));
        ConsoleStyle.PushLabelFont(statusScale);
        try
        {
            list.AddText(new float2(lineX + lamp + gap, cursor), ConsoleStyle.ApplyAlpha(ink, alpha), status);
        }
        finally { ConsoleStyle.PopFont(); }
        cursor += statusSize.Y + gap * 1.5f;

        var barMin = new float2(x + pad, cursor);
        var barMax = new float2(x + width - pad, cursor + bar);
        list.AddRectFilled(barMin, barMax, ConsoleStyle.ApplyAlpha(ConsoleStyle.InsetU32, alpha), bar * 0.5f);
        float share = after ? 1f : (float)view.Progress;
        if (share > 0f)
            list.AddRectFilled(barMin, new float2(barMin.X + (barMax.X - barMin.X) * share, barMax.Y), ConsoleStyle.ApplyAlpha(ink, alpha), bar * 0.5f);
        cursor += bar;

        if (note == null && !noteRow)
            return;
        cursor += pad * 0.75f;
        list.AddLine(new float2(x + pad, cursor), new float2(x + width - pad, cursor), ConsoleStyle.ApplyAlpha(ConsoleStyle.HairlineU32, alpha), Math.Max(1f, u));
        cursor += gap * 1.25f;
        if (noteLines.Count == 0)
            return;
        ConsoleStyle.PushLabelFont(noteScale);
        try
        {
            foreach (string shown in noteLines)
            {
                float shownWidth = ImGui.CalcTextSize(shown).X;
                list.AddText(new float2(x + (width - shownWidth) * 0.5f, cursor), ConsoleStyle.ApplyAlpha(ConsoleStyle.TextLabelU32, alpha), shown);
                cursor += noteLine;
            }
        }
        finally { ConsoleStyle.PopFont(); }
    }

    // Up to two lines that fit the room, split at spaces, in the font that is pushed now. The rest of a text that
    // needs more is cut on the second line.
    private static List<string> WrapNote(string text, float room)
    {
        var lines = new List<string>();
        if (ImGui.CalcTextSize(text).X <= room)
        {
            lines.Add(text);
            return lines;
        }

        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string first = "";
        int used = 0;
        for (; used < words.Length; used++)
        {
            string next = first.Length == 0 ? words[used] : first + " " + words[used];
            if (first.Length > 0 && ImGui.CalcTextSize(next).X > room)
                break;
            first = next;
        }

        lines.Add(ImGui.CalcTextSize(first).X <= room ? first : Widgets.FitWords(first, room));
        if (used < words.Length)
            lines.Add(Widgets.FitWords(string.Join(' ', words, used, words.Length - used), room));
        return lines;
    }

    // The bezel of ConsoleStyle.DrawPanelBezel, which draws only into the list of the current window.
    private static void DrawBezel(ImDrawListPtr list, float2 min, float2 max, float u, float alpha)
    {
        float rounding = 8f * u;
        float line = Math.Max(1f, u);
        list.AddRectFilled(min, max, ConsoleStyle.ApplyAlpha(ConsoleStyle.PanelU32, alpha * PanelAlpha), rounding, ImDrawFlags.RoundCornersAll);
        list.AddRect(min, max, ConsoleStyle.ApplyAlpha(ConsoleStyle.FrameU32, alpha), rounding, ImDrawFlags.RoundCornersAll, line);
        list.AddLine(new float2(min.X + rounding, min.Y + line), new float2(max.X - rounding, min.Y + line), ConsoleStyle.ApplyAlpha(ConsoleStyle.TopHighlightU32, alpha), line);
        list.AddLine(new float2(min.X + rounding, max.Y - line), new float2(max.X - rounding, max.Y - line), ConsoleStyle.ApplyAlpha(ConsoleStyle.BottomShadeU32, alpha), line);
    }

    private static uint StatusInk(CountdownStatus status) => status switch
    {
        CountdownStatus.Counting or CountdownStatus.Liftoff => ConsoleStyle.PositiveU32,
        CountdownStatus.Aborted => ConsoleStyle.DangerU32,
        _ => ConsoleStyle.PendingU32,
    };

    // The gauge font has no ink for '-', '+' and ':', so the clock draws them as bars and dots that follow the
    // stroke and the ink height of the digits. Both need the gauge font pushed.
    // The minus and the plus take the same room, so the panel keeps its width at T-0.
    private static float SeparatorWidth(char c, float digit) => c == ':' ? digit * 0.42f : digit * 0.66f;

    // The advance of a glyph. The T ends at its ink and a small gap, because its advance leaves a wide gap before
    // the sign.
    private static float Advance(char c, float digit)
    {
        if (c is '-' or '+' or ':')
            return SeparatorWidth(c, digit);
        float advance = ImGui.CalcTextSize(c.ToString()).X;
        if (c != 'T')
            return advance;
        ImFontBakedPtr baked = ImGui.GetFontBaked();
        ImFontGlyphPtr glyph = baked.IsNull() ? default : baked.FindGlyph('T');
        return glyph.IsNull() ? advance : Math.Min(advance, glyph.X1 + digit * 0.08f);
    }

    private static float ClockWidth(string text)
    {
        float digit = ImGui.CalcTextSize("0").X;
        float width = 0f;
        foreach (char c in text)
            width += Advance(c, digit);
        return width;
    }

    private static void DrawClockText(ImDrawListPtr list, float2 at, string text, float size, uint color)
    {
        float digit = ImGui.CalcTextSize("0").X;
        ConsoleStyle.GetGaugeInkExtents(size, out float inkTop, out float inkHeight);
        float stroke = Math.Max(1f, inkHeight * 0.12f);
        float middle = at.Y + inkTop + inkHeight * 0.5f;
        // The ink of a digit does not fill its advance, so a separator centres between the ink of its neighbours.
        ImFontBakedPtr baked = ImGui.GetFontBaked();
        ImFontGlyphPtr zero = baked.IsNull() ? default : baked.FindGlyph('0');
        float leftBearing = zero.IsNull() ? 0f : zero.X0;
        float rightBearing = zero.IsNull() ? 0f : digit - zero.X1;
        float x = at.X;
        char previous = ' ';
        foreach (char c in text)
        {
            if (c is '-' or '+' or ':')
            {
                float cell = SeparatorWidth(c, digit);
                float inkBefore = previous == 'T' ? digit * 0.08f : rightBearing;
                float center = x + (cell + leftBearing - inkBefore) * 0.5f;
                if (c == ':')
                {
                    float dot = stroke * 1.15f;
                    foreach (float share in new[] { 0.3f, 0.72f })
                    {
                        float y = at.Y + inkTop + inkHeight * share;
                        list.AddRectFilled(new float2(center - dot * 0.5f, y - dot * 0.5f), new float2(center + dot * 0.5f, y + dot * 0.5f), color);
                    }
                }
                else
                {
                    float half = digit * (c == '+' ? 0.26f : 0.22f);
                    list.AddRectFilled(new float2(center - half, middle - stroke * 0.5f), new float2(center + half, middle + stroke * 0.5f), color);
                    if (c == '+')
                        list.AddRectFilled(new float2(center - stroke * 0.5f, middle - half), new float2(center + stroke * 0.5f, middle + half), color);
                }

                x += cell;
                previous = c;
                continue;
            }

            list.AddText(new float2(x, at.Y), color, c.ToString());
            x += Advance(c, digit);
            previous = c;
        }
    }

    private static string ZeroDigits(string text) =>
        string.Create(text.Length, text, (span, source) =>
        {
            for (int i = 0; i < source.Length; i++)
                span[i] = char.IsAsciiDigit(source[i]) ? '0' : source[i];
        });
}
